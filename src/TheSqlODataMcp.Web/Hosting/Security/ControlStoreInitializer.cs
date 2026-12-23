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
    ControlStoreInstanceLock instanceLock,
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
                // Never keep unproven key material: a corrected key file or configuration must be re-read on the next try.
                holder.Material = null;
                var reason = Classify(exception);
                if (reason is not null)
                {
                    state.MarkFailed(reason);
                    GatewayLog.SecurityStoreBlocked(logger, reason, settings.BootstrapRetrySeconds);
                }
                else
                {
                    state.ClearFailure();
                    GatewayLog.SecurityStoreUnavailable(logger, exception.GetType().Name, settings.BootstrapRetrySeconds);
                }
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

    /// <summary>A stable, operator-actionable readiness reason for the failures that retrying cannot fix; null for transient ones.</summary>
    internal static string? Classify(Exception exception) => exception switch
    {
        GatewayKeyMismatchException or System.Security.Cryptography.CryptographicException => GatewayReadinessReasons.SecurityKeyMismatch,
        ControlStoreNewerThanBinaryException => GatewayReadinessReasons.ControlStoreNewerThanBinary,
        ControlStoreInUseException => GatewayReadinessReasons.ControlStoreInUse,
        _ => null,
    };

    /// <summary>Whether the database already holds sealed keys, so that a missing key file must not be replaced by a new one.</summary>
    private static bool HasEncryptedState(string databasePath)
    {
        if (!File.Exists(databasePath) || new FileInfo(databasePath).Length == 0)
        {
            return false;
        }

        var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
        connection.Open();
        using var exists = connection.CreateCommand();
        exists.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'CryptographicKeys'";
        if (Convert.ToInt64(exists.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 0)
        {
            return false;
        }

        using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM \"CryptographicKeys\"";
        return Convert.ToInt64(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        var databasePath = settings.ControlStoreFilePath;
        instanceLock.Acquire(databasePath);
        GatewayLog.ControlStoreLocation(logger, databasePath);
        FilePermissions.EnsureOwnerOnly(databasePath);

        if (holder.Material is null && settings.MasterKey is null && !File.Exists(settings.KeyFilePath) && HasEncryptedState(databasePath))
        {
            throw new GatewayKeyMismatchException();
        }

        var material = holder.Material ??= settings.MasterKey is { } configured
            ? GatewayKeyMaterial.FromConfiguredKey(configured)
            : GatewayKeyMaterial.FromKeyFile(settings.KeyFilePath);

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ControlStoreDbContext>();
        await ControlStoreMigration.MigrateAsync(dbContext, timeProvider.GetUtcNow(), timeProvider, cancellationToken).ConfigureAwait(false);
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
