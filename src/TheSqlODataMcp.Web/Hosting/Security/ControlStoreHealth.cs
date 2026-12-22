using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;

namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>
/// A cheap, cached liveness probe of the SQLite control store, evaluated by <c>/health/ready</c>. Readiness used to be
/// decided once at startup, so a store that was deleted, replaced by an empty file, corrupted or made unreadable while the
/// gateway ran stayed "ready" while every OAuth and admin request failed. The probe reads a table every healthy store has
/// (a recreated empty file has none) and takes the write lock briefly (a read-only file or directory fails), at most once per
/// <see cref="Ttl"/>. A full disk is not detectable without writing data: it surfaces as a 503 on the writing request and
/// recovers by itself once space is freed.
/// </summary>
public sealed class ControlStoreHealth(IServiceScopeFactory scopeFactory, TimeProvider timeProvider) : IDisposable
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim gate = new(1, 1);
    private DateTimeOffset checkedAt = DateTimeOffset.MinValue;
    private bool healthy = true;

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (now - checkedAt < Ttl)
        {
            return healthy;
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            now = timeProvider.GetUtcNow();
            if (now - checkedAt < Ttl)
            {
                return healthy;
            }

            healthy = await ProbeAsync(cancellationToken).ConfigureAwait(false);
            checkedAt = now;
            return healthy;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();

    private async Task<bool> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            string? connectionString;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                connectionString = scope.ServiceProvider.GetRequiredService<ControlStoreDbContext>().Database.GetConnectionString();
            }

            // A fresh, unpooled connection that may not create the file: a pooled connection would keep reading a deleted or
            // replaced file through its old handle and report "ready" while new state goes nowhere.
            var builder = new SqliteConnectionStringBuilder(connectionString)
            {
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = 2,
            };
            await using var connection = new SqliteConnection(builder.ToString());
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await connection.OpenAsync(timeout.Token).ConfigureAwait(false);

            await using (var read = connection.CreateCommand())
            {
                // A recreated, empty or foreign file has no such table.
                read.CommandText = "SELECT COUNT(*) FROM \"CryptographicKeys\"";
                _ = await read.ExecuteScalarAsync(timeout.Token).ConfigureAwait(false);
            }

            try
            {
                // Taking the write lock fails on a read-only file or directory; it is released at once.
                await using var begin = connection.CreateCommand();
                begin.CommandText = "BEGIN IMMEDIATE; ROLLBACK;";
                _ = await begin.ExecuteNonQueryAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode is SqliteBusy or SqliteLocked)
            {
                // Another writer holds the lock right now: busy is not broken.
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Drop pooled handles to the file that failed the probe, so the next request reopens whatever is there now.
            SqliteConnection.ClearAllPools();
            return false;
        }
    }

    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
}
