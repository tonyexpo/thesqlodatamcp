using OpenIddict.Abstractions;
using TheSqlODataMcp.Web.Hosting.Security;

namespace TheSqlODataMcp.Web.Hosting.OAuth;

/// <summary>
/// Keeps the OAuth tables bounded: expired and revoked tokens and authorizations older than a week are removed, and
/// dynamically registered clients that nobody approved are dropped after 15 minutes (<see cref="ClientRegistrationService.UnusedClientAge"/>), so abandoned
/// registrations cannot exhaust <c>OAuth:DynamicRegistrationLimit</c>.
/// </summary>
public sealed class OAuthMaintenanceService(
    IServiceScopeFactory scopeFactory,
    GatewayControlStoreState state,
    TimeProvider timeProvider,
    ILogger<OAuthMaintenanceService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(state.IsReady ? Interval : TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
                if (state.IsReady)
                {
                    await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Maintenance is best effort; the next cycle retries.
                GatewayLog.SecurityStoreUnavailable(logger, exception.GetType().Name, (int)Interval.TotalSeconds);
            }
        }
    }

    public async Task<(int Tokens, int Authorizations, int Clients)> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var threshold = timeProvider.GetUtcNow() - Retention;
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        var registration = scope.ServiceProvider.GetRequiredService<ClientRegistrationService>();

        var prunedTokens = (int)await tokens.PruneAsync(threshold, cancellationToken).ConfigureAwait(false);
        var prunedAuthorizations = (int)await authorizations.PruneAsync(threshold, cancellationToken).ConfigureAwait(false);
        var prunedClients = await registration.PruneUnusedAsync(timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        GatewayLog.OAuthPruned(logger, prunedTokens, prunedAuthorizations, prunedClients);
        return (prunedTokens, prunedAuthorizations, prunedClients);
    }
}
