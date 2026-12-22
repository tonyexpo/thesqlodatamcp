using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;

namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>
/// A cheap, cached liveness probe of the SQLite control store, evaluated by <c>/health/ready</c>. Readiness used to be
/// decided once at startup, so a store that was deleted, replaced by an empty file, corrupted or made unreadable while the
/// gateway ran stayed "ready" while every OAuth and admin request failed. The probe reads a table every healthy store has
/// (a recreated empty file has none), at most once per <see cref="Ttl"/>.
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
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ControlStoreDbContext>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            _ = await dbContext.CryptographicKeys.AsNoTracking().CountAsync(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }
}
