using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;
using Xunit;

namespace TheSqlODataMcp.Persistence.Tests;

/// <summary>
/// EF Core's SQLite migration lock is a row that is polled forever. A lock left behind by a cancelled or killed
/// migrator (or carried into a restored backup) must not keep the gateway from starting.
/// </summary>
public sealed class ControlStoreMigrationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private readonly string path = Path.Combine(Path.GetTempPath(), $"thesqlodatamcp-migration-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    [Fact]
    public async Task MigrationLeavesTheStoreInWriteAheadLogModeBeforeAnyOtherWriterCanStart()
    {
        // The catalog startup and the key ring initialiser migrate side by side; whichever goes first must leave WAL on,
        // otherwise two writers in rollback-journal mode answer "database is locked" at once (a first-start error log entry).
        await using (var context = NewContext())
        {
            await ControlStoreMigration.MigrateAsync(context, Now, CancellationToken.None);
        }

        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task AStaleLockRowDoesNotBlockMigration()
    {
        SeedLock(Now.AddMinutes(-10));
        await using var context = NewContext();
        using var cancellation = new CancellationTokenSource(Limit);

        // A migration that is waiting on a stale lock never ends and is not cancellable, so bound it from outside.
        await ControlStoreMigration.MigrateAsync(context, Now, cancellation.Token).WaitAsync(Limit);

        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, LockRows());
    }

    [Fact]
    public async Task AFreshLockIsNeverStolenAndNothingPendingNeverTakesTheLock()
    {
        await using var context = NewContext();
        await ControlStoreMigration.MigrateAsync(context, Now, CancellationToken.None);
        SeedLock(Now);
        using var cancellation = new CancellationTokenSource(Limit);

        // Up to date: the migrator neither waits for the lock nor removes a lock that may be live.
        await ControlStoreMigration.MigrateAsync(context, Now.AddSeconds(5), cancellation.Token).WaitAsync(Limit);

        Assert.Equal(1, LockRows());
    }

    [Fact]
    public async Task AFreshOrphanLockIsWaitedOutAndThenRemovedInsteadOfSpinningForever()
    {
        var realNow = DateTimeOffset.UtcNow;
        SeedLock(realNow - ControlStoreMigration.StaleLockAge + TimeSpan.FromSeconds(2));
        await using var context = NewContext();
        using var cancellation = new CancellationTokenSource(Limit);

        await ControlStoreMigration.MigrateAsync(context, realNow, TimeProvider.System, cancellation.Token).WaitAsync(Limit);

        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, LockRows());
    }

    [Fact]
    public async Task WaitingForAFreshLockHonoursCancellationAndNeverMigrates()
    {
        var realNow = DateTimeOffset.UtcNow;
        SeedLock(realNow);
        await using var context = NewContext();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ControlStoreMigration.MigrateAsync(context, realNow, TimeProvider.System, cancellation.Token));

        Assert.Equal(1, LockRows());
        Assert.NotEmpty(await context.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task ADatabaseMigratedByANewerGatewayIsRefusedWhetherOrNotAnythingIsPending()
    {
        await using (var context = NewContext())
        {
            await ControlStoreMigration.MigrateAsync(context, Now, CancellationToken.None);
        }

        await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('29990101000000_FromTheFuture', '99.0.0')";
            await command.ExecuteNonQueryAsync();
        }

        await using var again = NewContext();
        await Assert.ThrowsAsync<ControlStoreNewerThanBinaryException>(() => ControlStoreMigration.MigrateAsync(again, Now, CancellationToken.None));
    }

    [Fact]
    public async Task ConcurrentMigratorsOnOneStoreAllComplete()
    {
        using var cancellation = new CancellationTokenSource(Limit);
        var tasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var context = NewContext();
            await ControlStoreMigration.MigrateAsync(context, Now, cancellation.Token);
        });

        await Task.WhenAll(tasks).WaitAsync(Limit);

        await using var check = NewContext();
        Assert.Empty(await check.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, LockRows());
    }

    private ControlStoreDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ControlStoreDbContext>().UseSqlite($"Data Source={path}").Options);

    private void SeedLock(DateTimeOffset timestamp)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS \"__EFMigrationsLock\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK___EFMigrationsLock\" PRIMARY KEY, \"Timestamp\" TEXT NOT NULL); "
            + "INSERT OR REPLACE INTO \"__EFMigrationsLock\"(\"Id\", \"Timestamp\") VALUES (1, $timestamp);";
        command.Parameters.AddWithValue("$timestamp", timestamp.ToString("yyyy-MM-dd HH:mm:ss.fffffffzzz", System.Globalization.CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private int LockRows()
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM \"__EFMigrationsLock\"";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
