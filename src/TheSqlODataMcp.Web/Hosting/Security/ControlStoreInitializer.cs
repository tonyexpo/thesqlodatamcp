using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.Persistence.Security;

namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>
/// Opens and migrates the control store, restricts its file permissions, loads or creates the signing keys and
/// only then marks the control store ready. It is independent of the reporting source: OAuth, token validation and
/// the backoffice must not wait for (or fail with) a source outage (handoff §16). A transient failure retries after
/// <c>Catalog:RetrySeconds</c>; a configuration problem such as a key file that cannot be read stays logged and
/// keeps the security surface unavailable instead of running without keys.
/// </summary>
public sealed class ControlStoreInitializer(
    IServiceScopeFactory scopeFactory,
    GatewaySettings settings,
    GatewayCryptoKeyRing keyRing,
    GatewayControlStoreState state,
    GatewayKeyMaterialHolder holder,
    TimeProvider timeProvider,
    ILogger<ControlStoreInitializer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await InitializeAsync(stoppingToken).ConfigureAwait(false);
                state.MarkReady();
                GatewayLog.ControlStoreReady(logger, holder.Material?.Source ?? "unknown");
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                GatewayLog.SecurityStoreUnavailable(logger, exception.GetType().Name, settings.BootstrapRetrySeconds);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(settings.BootstrapRetrySeconds), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var databasePath = settings.ControlStoreFilePath;
        FilePermissions.EnsureOwnerOnly(databasePath);

        var material = holder.Material ??= settings.MasterKey is { } configured
            ? GatewayKeyMaterial.FromConfiguredKey(configured)
            : GatewayKeyMaterial.FromKeyFile(settings.KeyFilePath);

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ControlStoreDbContext>();
        await ControlStoreMigration.MigrateAsync(dbContext, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        await ControlStoreMigration.EnableWriteAheadLogAsync(dbContext, cancellationToken).ConfigureAwait(false);

        var store = new CryptographicKeyStore(dbContext);
        var signingKeys = await store.LoadOrCreateSigningKeysAsync(
            material.Derive("signing-key-encryption-v1"),
            timeProvider.GetUtcNow(),
            cancellationToken).ConfigureAwait(false);

        keyRing.Load(material, signingKeys);
        FilePermissions.RestrictToOwner(databasePath);
        FilePermissions.RestrictToOwner(databasePath + "-wal");
        FilePermissions.RestrictToOwner(databasePath + "-shm");
    }
}

/// <summary>Holds the master key material once resolved so the Data Protection decryptor can reach it.</summary>
public sealed class GatewayKeyMaterialHolder
{
    public GatewayKeyMaterial? Material { get; set; }
}
