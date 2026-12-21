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
