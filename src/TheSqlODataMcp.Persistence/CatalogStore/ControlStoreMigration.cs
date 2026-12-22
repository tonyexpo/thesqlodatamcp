using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// The one way the gateway migrates the SQLite control store. EF Core serializes concurrent migrators with a row in
/// <c>__EFMigrationsLock</c> that it polls forever; a migrator that is cancelled or killed while holding it leaves the
/// row behind and every later start (or a restored backup) then spins without ever migrating. This helper therefore
/// (1) serializes the in-process callers, (2) skips the lock altogether when nothing is pending, (3) never cancels a
/// migration that already started (a local SQLite migration takes milliseconds), and (4) removes a lock row older than
/// <see cref="StaleLockAge"/>, which no live migration of this store can still be holding (v1 runs one instance).
/// </summary>
public static class ControlStoreMigration
{
    public static readonly TimeSpan StaleLockAge = TimeSpan.FromMinutes(1);
    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fffffffzzz";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static Task MigrateAsync(ControlStoreDbContext dbContext, DateTimeOffset now, CancellationToken cancellationToken) =>
        MigrateAsync(dbContext, now, clock: null, cancellationToken);

    /// <param name="dbContext">The control store context.</param>
    /// <param name="now">The current time, used for the first stale-lock check.</param>
    /// <param name="clock">Advances while a fresh orphan lock ages out; the system clock when null.</param>
    /// <param name="cancellationToken">Cancels the wait for a lock to age out, never a migration that already started.</param>
    /// <exception cref="ControlStoreNewerThanBinaryException">The database has applied migrations this binary does not know.</exception>
    public static async Task MigrateAsync(ControlStoreDbContext dbContext, DateTimeOffset now, TimeProvider? clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        clock ??= TimeProvider.System;

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A database migrated by a newer gateway is refused whether or not anything is pending for this binary.
            var applied = await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false);
            var known = dbContext.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
            if (applied.Any(migration => !known.Contains(migration)))
            {
                throw new ControlStoreNewerThanBinaryException();
            }

            var pending = await dbContext.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
            if (!pending.Any())
            {
                await SetWriteAheadLogAsync(dbContext, required: false, cancellationToken).ConfigureAwait(false);
                return;
            }

            // EF's migrator polls its lock row forever. A row left by a crashed migrator is removed once it is older than
            // StaleLockAge; a fresh orphan (a crash seconds ago) is waited out here instead of spinning inside EF.
            var checkAt = now;
            while (!await RemoveStaleLockAsync(dbContext, checkAt, cancellationToken).ConfigureAwait(false))
            {
                await Task.Delay(TimeSpan.FromSeconds(1), clock, cancellationToken).ConfigureAwait(false);
                checkAt = clock.GetUtcNow();
            }

            // Deliberately not cancellable once started: abandoning EF mid-migration would leave its lock row behind.
            await dbContext.Database.MigrateAsync(CancellationToken.None).ConfigureAwait(false);

            // Write-ahead logging is set here, inside the gate and before any other component writes: the catalog startup and
            // the key ring initialiser run side by side, and two writers that start in rollback-journal mode get an instant
            // "database is locked" (and an error log entry on a clean first start) instead of waiting for each other.
            await SetWriteAheadLogAsync(dbContext, required: false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Puts the control store in write-ahead-log mode (persistent in the file). The store is written by the catalog
    /// startup, the OAuth server, Data Protection and the admin surface at once; in the default rollback-journal mode a
    /// reader blocks every writer and SQLite answers "database is locked" instantly when two connections both try to
    /// upgrade, whereas WAL lets readers and one writer proceed together. EF only chooses WAL when it creates the file
    /// itself, and the gateway pre-creates it to restrict its permissions, so the mode is set explicitly here.
    /// A backup of a live store must copy the <c>-wal</c>/<c>-shm</c> files with it (or use the SQLite backup API).
    /// </summary>
    public static Task EnableWriteAheadLogAsync(ControlStoreDbContext dbContext, CancellationToken cancellationToken) =>
        SetWriteAheadLogAsync(dbContext, required: true, cancellationToken);

    /// <param name="dbContext">The control store context.</param>
    /// <param name="required">When false, a database that cannot use WAL (an in-memory one) is left as it is instead of failing.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    private static async Task SetWriteAheadLogAsync(ControlStoreDbContext dbContext, bool required, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        var connection = dbContext.Database.GetDbConnection();
        var wasClosed = connection.State != System.Data.ConnectionState.Open;
        if (wasClosed)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL;";
            var mode = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            if (required && !string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The control store could not be switched to write-ahead logging.");
            }
        }
        finally
        {
            if (wasClosed)
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Removes lock rows older than <see cref="StaleLockAge"/>; returns false while a younger row is still there.</summary>
    private static async Task<bool> RemoveStaleLockAsync(ControlStoreDbContext dbContext, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = (now - StaleLockAge).ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);
        // The table only exists after a previous migrator started; a missing table means there is nothing to remove.
        var exists = await dbContext.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock'")
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);
        if (exists == 0)
        {
            return true;
        }

#pragma warning disable EF1002 // The table name is a constant; the timestamp is a parameter.
        await dbContext.Database
            .ExecuteSqlInterpolatedAsync($"DELETE FROM \"__EFMigrationsLock\" WHERE \"Timestamp\" < {cutoff}", cancellationToken)
            .ConfigureAwait(false);
        var remaining = await dbContext.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM \"__EFMigrationsLock\"")
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);
#pragma warning restore EF1002
        return remaining == 0;
    }
}
