using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.Persistence.Security;
using TheSqlODataMcp.Web.Hosting.OAuth;

namespace TheSqlODataMcp.Web.Hosting.Admin;

/// <summary>
/// The backoffice's operations (SQL-11, ADR 0025). Every operation is audited with identifiers and counts only, never
/// secrets, literals or file content, and every catalog change that activates a revision is applied to the running host
/// atomically (catalog snapshot, then readiness). Revoking an approval token always revokes the sessions it authorized.
/// </summary>
public sealed class AdminOperations(
    ControlStoreDbContext dbContext,
    ITechnicalCatalogSource source,
    GatewaySettings settings,
    GatewayCatalog catalog,
    GatewayReadiness readiness,
    ApprovalTokenStore approvalTokens,
    AdminAuditStore audit,
    OAuthAdministration oauth,
    AdminOperationGate gate,
    TimeProvider timeProvider,
    ILogger<AdminOperations> logger)
{
    private static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(30);

    public const int MaxApprovalTokenDays = 365;

    private CatalogAdministration Catalog =>
        new(dbContext, source, new CatalogStartupInputs(settings.BootstrapMode, settings.BootstrapMarkdownPath, settings.BootstrapYamlPath));

    public DateTimeOffset Now => timeProvider.GetUtcNow();

    /// <summary>Appends an audit event. A busy control store must not turn into an unhandled admin error, so it is logged.</summary>
    public async Task AuditAsync(string action, string outcome, IReadOnlyDictionary<string, string?>? details, CancellationToken cancellationToken)
    {
        try
        {
            await audit.AppendAsync(action, outcome, details, Now, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (CatalogStartupRunner.IsControlStoreFailure(exception))
        {
            GatewayLog.AdminAuditFailed(logger, action);
        }

        GatewayLog.AdminAction(logger, action, outcome);
    }

    public Task<IReadOnlyList<AdminAuditEntry>> RecentAuditAsync(int take, CancellationToken cancellationToken) =>
        audit.ListRecentAsync(take, cancellationToken);

    // --- source -----------------------------------------------------------------------------------------------------

    /// <summary>Null when another heavy operation is running.</summary>
    public async Task<SourceTestResult?> TestSourceAsync(CancellationToken cancellationToken)
    {
        using var entered = await gate.TryEnterAsync(cancellationToken).ConfigureAwait(false);
        if (entered is null)
        {
            return null;
        }

        using var timeout = Timeout(cancellationToken);
        SourceTestResult result;
        try
        {
            result = await Catalog.TestSourceAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = new SourceTestResult(false, "source.timeout", false, 0);
        }

        await AuditAsync("source-test", result.Reachable ? "succeeded" : "failed", Details(("code", result.Code)), cancellationToken).ConfigureAwait(false);
        return result;
    }

    // --- catalog ----------------------------------------------------------------------------------------------------

    public Task<CatalogAdminResult?> ValidateOverlayAsync(string markdown, string? yaml, CancellationToken cancellationToken) =>
        RunCatalogAsync("catalog-validate", (administration, token) => administration.ValidateOverlayAsync(markdown, yaml, Now, token), null, false, cancellationToken);

    public Task<CatalogAdminResult?> ApplyOverlayAsync(string markdown, string? yaml, CancellationToken cancellationToken) =>
        RunCatalogAsync("catalog-activate", (administration, token) => administration.ApplyOverlayAsync(markdown, yaml, Now, token), null, true, cancellationToken);

    public Task<CatalogAdminResult?> RefreshAsync(CancellationToken cancellationToken) =>
        RunCatalogAsync("catalog-refresh", (administration, token) => administration.RefreshTechnicalAsync(Now, token), null, true, cancellationToken);

    public Task<CatalogAdminResult?> RecoverAsync(CancellationToken cancellationToken) =>
        RunCatalogAsync("catalog-recover", (administration, token) => administration.RecoverLastValidAsync(Now, token), null, true, cancellationToken);

    public Task<CatalogAdminResult?> ActivateRevisionAsync(long revisionId, CancellationToken cancellationToken) =>
        RunCatalogAsync("catalog-rollback", (administration, token) => administration.ActivateRevisionAsync(revisionId, Now, token), revisionId, true, cancellationToken);

    /// <summary>Returns the number of revisions deleted, or null when another heavy operation is running.</summary>
    public async Task<int?> PruneRevisionsAsync(CancellationToken cancellationToken)
    {
        using var entered = await gate.TryEnterAsync(cancellationToken).ConfigureAwait(false);
        if (entered is null)
        {
            return null;
        }

        var deleted = await Catalog.PruneRevisionsAsync(CatalogAdministration.DefaultRetainedRevisions, cancellationToken).ConfigureAwait(false);
        await AuditAsync("catalog-prune", "succeeded", Details(("deleted", deleted.ToString(System.Globalization.CultureInfo.InvariantCulture))), cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    /// <summary>Which overlay is in force: <c>uploaded</c> (with its date), <c>bootstrap</c> files or <c>none</c>.</summary>
    public Task<string> OverlayInForceAsync(CancellationToken cancellationToken) => Catalog.DescribeOverlayInForceAsync(cancellationToken);

    public Task<IReadOnlyList<CatalogRevisionSummary>> ListRevisionsAsync(CancellationToken cancellationToken) =>
        Catalog.ListRevisionsAsync(CatalogAdministration.MaxListedRevisions, cancellationToken);

    public async Task<string?> ExportCatalogAsync(CancellationToken cancellationToken)
    {
        var json = await Catalog.ExportActiveMergedCatalogAsync(cancellationToken).ConfigureAwait(false);
        await AuditAsync("catalog-export", json is null ? "failed" : "succeeded", null, cancellationToken).ConfigureAwait(false);
        return json;
    }

    private async Task<CatalogAdminResult?> RunCatalogAsync(
        string action,
        Func<CatalogAdministration, CancellationToken, Task<CatalogAdminResult>> operation,
        long? revisionId,
        bool applyToHost,
        CancellationToken cancellationToken)
    {
        using var entered = await gate.TryEnterAsync(cancellationToken).ConfigureAwait(false);
        if (entered is null)
        {
            return null;
        }

        using var timeout = Timeout(cancellationToken);
        CatalogAdminResult result;
        try
        {
            result = await operation(Catalog, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = new CatalogAdminResult(CatalogAdminOutcome.SourceUnavailable, null, null, null, 0, ["source.timeout"]);
        }

        if (applyToHost && result.ServesCatalog)
        {
            catalog.MarkAdministratorActivated();
            catalog.Set(result.RevisionId!.Value, result.Catalog!);
            readiness.ReportReady(result.RevisionId.Value, result.ActivatedAt, result.EntityCount, []);
        }

        var details = new Dictionary<string, string?>
        {
            ["result"] = result.Outcome.ToString(),
            ["code"] = result.ErrorCodes.Count == 0 ? null : result.ErrorCodes[0],
            ["revision"] = (result.RevisionId ?? revisionId)?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        var succeeded = result.Outcome is CatalogAdminOutcome.Activated or CatalogAdminOutcome.Valid or CatalogAdminOutcome.NothingToRecover;
        await AuditAsync(action, succeeded ? "succeeded" : "failed", details, cancellationToken).ConfigureAwait(false);
        return result;
    }

    // --- approval tokens --------------------------------------------------------------------------------------------

    public async Task<CreatedApprovalToken> CreateApprovalTokenAsync(string name, int? days, CancellationToken cancellationToken)
    {
        var now = Now;
        var expiry = days is { } value ? now.AddDays(Math.Clamp(value, 1, MaxApprovalTokenDays)) : (DateTimeOffset?)null;
        var created = await approvalTokens.CreateAsync(name, now, expiry, cancellationToken).ConfigureAwait(false);
        await AuditAsync("approval-token-create", "succeeded", Details(("id", created.Id.ToString("D"))), cancellationToken).ConfigureAwait(false);
        return created;
    }

    /// <summary>
    /// Revokes an approval token <em>and</em> every OAuth session it authorized, so the denial is immediate: the token can
    /// no longer approve anything and access/refresh tokens issued under it stop working on their next use.
    /// </summary>
    public async Task<int?> RevokeApprovalTokenAsync(Guid id, CancellationToken cancellationToken)
    {
        // Once started, the revocation and its session sweep must not be split by a client disconnect: a revoked token
        // whose access tokens still work would leave the operator with no retry button.
        cancellationToken.ThrowIfCancellationRequested();
        var found = await approvalTokens.RevokeAsync(id, Now, CancellationToken.None).ConfigureAwait(false);
        var sessions = await oauth.RevokeApprovalTokenSessionsAsync(id, CancellationToken.None).ConfigureAwait(false);
        await AuditAsync(
            "approval-token-revoke",
            found ? "succeeded" : "failed",
            Details(("id", id.ToString("D")), ("sessions", sessions.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            CancellationToken.None).ConfigureAwait(false);
        return found ? sessions : null;
    }

    public Task<IReadOnlyList<ApprovalTokenSummary>> ListApprovalTokensAsync(CancellationToken cancellationToken) =>
        approvalTokens.ListAsync(cancellationToken);

    // --- OAuth clients and sessions -----------------------------------------------------------------------------------

    public Task<IReadOnlyList<OAuthClientSummary>> ListClientsAsync(CancellationToken cancellationToken) =>
        oauth.ListClientsAsync(cancellationToken);

    public Task<IReadOnlyList<OAuthAuthorizationSummary>> ListAuthorizationsAsync(CancellationToken cancellationToken) =>
        oauth.ListAuthorizationsAsync(cancellationToken);

    public async Task<bool> RevokeAuthorizationAsync(string authorizationId, CancellationToken cancellationToken)
    {
        var found = await oauth.RevokeAuthorizationAsync(authorizationId, cancellationToken).ConfigureAwait(false);
        await AuditAsync("oauth-revoke-authorization", found ? "succeeded" : "failed", Details(("authorization", authorizationId)), cancellationToken).ConfigureAwait(false);
        return found;
    }

    /// <summary>Null when the client does not exist.</summary>
    public async Task<int?> RevokeClientGrantsAsync(string applicationId, CancellationToken cancellationToken)
    {
        if (!await oauth.ClientExistsAsync(applicationId, cancellationToken).ConfigureAwait(false))
        {
            await AuditAsync("oauth-revoke-client", "failed", Details(("client", applicationId)), cancellationToken).ConfigureAwait(false);
            return null;
        }

        var count = await oauth.RevokeClientGrantsAsync(applicationId, cancellationToken).ConfigureAwait(false);
        await AuditAsync("oauth-revoke-client", "succeeded", Details(("client", applicationId), ("grants", count.ToString(System.Globalization.CultureInfo.InvariantCulture))), cancellationToken).ConfigureAwait(false);
        return count;
    }

    public async Task<bool> DeleteClientAsync(string applicationId, CancellationToken cancellationToken)
    {
        var found = await oauth.DeleteClientAsync(applicationId, cancellationToken).ConfigureAwait(false);
        await AuditAsync("oauth-delete-client", found ? "succeeded" : "failed", Details(("client", applicationId)), cancellationToken).ConfigureAwait(false);
        return found;
    }

    public async Task<int> RevokeAllSessionsAsync(CancellationToken cancellationToken)
    {
        var count = await oauth.RevokeAllSessionsAsync(cancellationToken).ConfigureAwait(false);
        await AuditAsync("oauth-revoke-all", "succeeded", Details(("grants", count.ToString(System.Globalization.CultureInfo.InvariantCulture))), cancellationToken).ConfigureAwait(false);
        return count;
    }

    private static CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SourceTimeout);
        return timeout;
    }

    private static Dictionary<string, string?> Details(params (string Key, string? Value)[] pairs) =>
        pairs.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal);
}
