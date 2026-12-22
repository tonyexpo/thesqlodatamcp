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

    public static async Task MigrateAsync(ControlStoreDbContext dbContext, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var pending = await dbContext.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
            if (!pending.Any())
            {
                return;
            }

            await RemoveStaleLockAsync(dbContext, now, cancellationToken).ConfigureAwait(false);

            // Deliberately not cancellable once started: abandoning EF mid-migration would leave its lock row behind.
            await dbContext.Database.MigrateAsync(CancellationToken.None).ConfigureAwait(false);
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
    public static async Task EnableWriteAheadLogAsync(ControlStoreDbContext dbContext, CancellationToken cancellationToken)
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
            if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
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

    private static async Task RemoveStaleLockAsync(ControlStoreDbContext dbContext, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = (now - StaleLockAge).ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);
        // The table only exists after a previous migrator started; a missing table means there is nothing to remove.
        var exists = await dbContext.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock'")
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);
        if (exists == 0)
        {
            return;
        }

#pragma warning disable EF1002 // The table name is a constant; the timestamp is a parameter.
        await dbContext.Database
            .ExecuteSqlInterpolatedAsync($"DELETE FROM \"__EFMigrationsLock\" WHERE \"Timestamp\" < {cutoff}", cancellationToken)
            .ConfigureAwait(false);
#pragma warning restore EF1002
    }
}
