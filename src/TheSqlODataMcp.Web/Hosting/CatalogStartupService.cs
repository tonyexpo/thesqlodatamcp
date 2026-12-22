using Microsoft.Extensions.DependencyInjection;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.Web.Hosting.Security;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// The controlled startup loop from handoff §16: liveness is available immediately, then the catalog
/// pipeline runs (control store → last active revision → overlay → introspection → merge/validate →
/// activation → exposed catalog) and only a successful result reports readiness.
///
/// Transient failures (source down, control store busy) retry after <c>Catalog:RetrySeconds</c>;
/// permanent failures (invalid overlay, missing catalog in <c>Disabled</c> mode, corrupt revision) leave
/// readiness false without a hot retry loop.
/// </summary>
public sealed class CatalogStartupService : BackgroundService
{
    /// <summary>Consecutive permanent source rejections tolerated before startup stops retrying.</summary>
    internal const int PermanentSourceAttempts = 3;

    private readonly IServiceScopeFactory scopeFactory;
    private readonly ITechnicalCatalogSource source;
    private readonly GatewaySettings settings;
    private readonly GatewayReadiness readiness;
    private readonly GatewayCatalog catalog;
    private readonly ControlStoreInstanceLock instanceLock;
    private readonly ILogger<CatalogStartupService> logger;

    public CatalogStartupService(
        IServiceScopeFactory scopeFactory,
        ITechnicalCatalogSource source,
        GatewaySettings settings,
        GatewayReadiness readiness,
        GatewayCatalog catalog,
        ControlStoreInstanceLock instanceLock,
        ILogger<CatalogStartupService> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(readiness);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(instanceLock);
        ArgumentNullException.ThrowIfNull(logger);

        this.scopeFactory = scopeFactory;
        this.source = source;
        this.settings = settings;
        this.readiness = readiness;
        this.catalog = catalog;
        this.instanceLock = instanceLock;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        GatewayLog.StartupBegun(logger, settings.BootstrapMode);
        LogTrustConfiguration();
        readiness.ReportStarting();

        // Never migrate or activate under another process that owns the control store. A refused or unusable lock is retried
        // like every other control-store failure: the other instance may exit, an operator may fix the directory.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                instanceLock.Acquire(settings.ControlStoreFilePath);
                break;
            }
            catch (ControlStoreInUseException)
            {
                readiness.ReportNotReady(GatewayReadinessReasons.ControlStoreInUse);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                readiness.ReportNotReady(GatewayReadinessReasons.ControlStoreUnavailable);
                GatewayLog.ControlStoreUnavailable(logger, exception.GetType().Name, settings.BootstrapRetrySeconds);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(settings.BootstrapRetrySeconds), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                GatewayLog.StartupStopped(logger);
                return;
            }
        }

        var rejections = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (catalog.AdministratorActivated)
            {
                GatewayLog.StartupYielded(logger);
                return;
            }

            CatalogStartupResult result;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var runner = new CatalogStartupRunner(
                    scope.ServiceProvider.GetRequiredService<ControlStoreDbContext>(),
                    source,
                    new CatalogStartupInputs(settings.BootstrapMode, settings.BootstrapMarkdownPath, settings.BootstrapYamlPath));

                result = await runner.RunAsync(DateTimeOffset.UtcNow, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                readiness.ReportNotReady(GatewayReadinessReasons.CatalogInvalid);
                GatewayLog.PermanentFailure(logger, exception.GetType().Name);
                return;
            }

            if (catalog.AdministratorActivated)
            {
                GatewayLog.StartupYielded(logger);
                return;
            }

            rejections = result.Outcome == CatalogStartupOutcome.SourceRejected ? rejections + 1 : 0;
            if (Apply(result, rejections))
            {
                return;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(settings.BootstrapRetrySeconds), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        GatewayLog.StartupStopped(logger);
    }

    /// <summary>Projects one pipeline result onto readiness. Returns false when the loop should retry.</summary>
    private bool Apply(CatalogStartupResult result, int rejections)
    {
        switch (result.Outcome)
        {
            case CatalogStartupOutcome.Ready when result.Catalog is not null && result.RevisionId is { } revision:
                catalog.Set(revision, result.Catalog);
                readiness.ReportReady(revision, result.ActivatedAt, result.EntityCount, result.Warnings);
                GatewayLog.Ready(logger, revision, result.EntityCount);
                LogWarnings(result);
                return true;

            case CatalogStartupOutcome.RetryControlStore:
                readiness.ReportNotReady(GatewayReadinessReasons.ControlStoreUnavailable);
                GatewayLog.ControlStoreUnavailable(logger, FirstCode(result), settings.BootstrapRetrySeconds);
                return false;

            case CatalogStartupOutcome.RetrySource:
                readiness.ReportNotReady(GatewayReadinessReasons.SourceUnavailable);
                GatewayLog.SourceUnavailable(logger, FirstCode(result), settings.BootstrapRetrySeconds);
                return false;

            case CatalogStartupOutcome.SourceRejected:
                readiness.ReportNotReady(
                    string.Equals(FirstCode(result), CatalogSourceUnavailableException.LoginFailedCode, StringComparison.Ordinal)
                        ? GatewayReadinessReasons.SourceLoginFailed
                        : GatewayReadinessReasons.SourcePermissionDenied);
                GatewayLog.SourceRejected(logger, FirstCode(result), rejections, PermanentSourceAttempts);

                // A rejected login can also be a database that is still recovering (SQL Server reports both as 18456), so a
                // short bounded grace is retried before the loop stops and an operator has to act.
                return rejections >= PermanentSourceAttempts;

            case CatalogStartupOutcome.CatalogMissing:
                readiness.ReportNotReady(GatewayReadinessReasons.CatalogMissing);
                GatewayLog.CatalogMissing(logger);
                return true;

            default:
                readiness.ReportNotReady(GatewayReadinessReasons.CatalogInvalid);
                if (result.ErrorCodes.Contains("catalog.bootstrapFileTooLarge", StringComparer.Ordinal))
                {
                    GatewayLog.BootstrapFileTooLarge(logger);
                }

                GatewayLog.CandidateRejected(logger, result.ErrorCodes.Count, FirstCode(result));
                return true;
        }
    }

    private void LogWarnings(CatalogStartupResult result)
    {
        foreach (var warning in result.Warnings)
        {
            if (string.Equals(warning, CatalogStartupWarningCodes.CatalogActivationRejected, StringComparison.Ordinal))
            {
                GatewayLog.ActivationRejected(logger, "timestamp-not-monotonic");
            }
            else if (string.Equals(warning, CatalogStartupWarningCodes.CatalogRefreshFailed, StringComparison.Ordinal))
            {
                GatewayLog.CandidateRejected(logger, result.ErrorCodes.Count, FirstCode(result));
            }
        }
    }

    private static string FirstCode(CatalogStartupResult result) =>
        result.ErrorCodes.Count == 0 ? "none" : result.ErrorCodes[0];

    private void LogTrustConfiguration()
    {
        if (settings.AdminEnabled)
        {
            GatewayLog.AdminEnabled(logger);
        }
        else
        {
            GatewayLog.AdminDisabled(logger);
        }

        if (settings.TrustForwardedHeaders)
        {
            GatewayLog.ForwardedHeadersEnabled(
                logger,
                settings.TrustedProxies.Count,
                settings.TrustedNetworks.Count,
                settings.ForwardedHeaderLimit);
        }
    }
}
