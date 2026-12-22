using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Persistence.CatalogStore;

public enum CatalogAdminOutcome
{
    /// <summary>The operation produced and activated a revision; <see cref="CatalogAdminResult.Catalog"/> is the exposed view.</summary>
    Activated,

    /// <summary>A dry run succeeded: the overlay would merge cleanly. Nothing was stored or activated.</summary>
    Valid,

    /// <summary>The overlay, the merged catalog or the requested revision is invalid; the active revision is unchanged.</summary>
    Rejected,

    /// <summary>The revision requested does not exist or cannot be activated.</summary>
    NotFound,

    /// <summary>The source could not be reached; transient.</summary>
    SourceUnavailable,

    /// <summary>The source refused the gateway identity; an operator must fix it.</summary>
    SourceRejected,

    /// <summary>The active revision is already valid, so recovery had nothing to do.</summary>
    NothingToRecover,

    /// <summary>Recovery found no valid stored revision to serve.</summary>
    NoValidRevision,

    /// <summary>The control store failed; retry.</summary>
    StoreUnavailable,
}

/// <summary>The outcome of one administrator catalog operation. It carries only the exposed read view and stable codes.</summary>
public sealed record CatalogAdminResult(
    CatalogAdminOutcome Outcome,
    CatalogReadView? Catalog,
    long? RevisionId,
    DateTimeOffset? ActivatedAt,
    int EntityCount,
    IReadOnlyList<string> ErrorCodes)
{
    public bool ServesCatalog => Outcome is CatalogAdminOutcome.Activated or CatalogAdminOutcome.NothingToRecover && Catalog is not null && RevisionId is not null;
}

/// <summary>A catalog revision as shown to administrators: identity and status only, never catalog content.</summary>
public sealed record CatalogRevisionSummary(
    long Id,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt,
    bool Succeeded,
    bool IsActive,
    IReadOnlyList<string> ErrorCodes);

/// <summary>The result of a bounded source connectivity test: a reachable flag and a stable code, never a message.</summary>
public sealed record SourceTestResult(bool Reachable, string Code, bool Permanent, int EntityCount);

/// <summary>
/// Administrator catalog operations (SQL-11, ADR 0025): overlay validation and activation, technical refresh,
/// last-valid recovery, rollback, source test, canonical export and revision retention. It lives next to the startup
/// pipeline so the web assembly never holds an internal merged/technical catalog graph (TS-01). Callers serialize
/// operations; this type does not.
/// </summary>
public sealed class CatalogAdministration(
    ControlStoreDbContext dbContext,
    ITechnicalCatalogSource source,
    CatalogStartupInputs bootstrapInputs)
{
    public const int MaxListedRevisions = 50;
    public const int DefaultRetainedRevisions = 20;
    public const int MinRetainedRevisions = 3;
    private const int MaxReportedErrorCodes = 3;

    /// <summary>Introspects the source once to prove connectivity and the gateway identity. Never reports a provider message.</summary>
    public async Task<SourceTestResult> TestSourceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var catalog = await source.IntrospectAsync(cancellationToken).ConfigureAwait(false);
            return new SourceTestResult(true, "source.ok", false, catalog.Entities.Count);
        }
        catch (CatalogSourceUnavailableException exception)
        {
            return new SourceTestResult(false, exception.Code, exception.IsPermanent, 0);
        }
    }

    /// <summary>Dry run: merges the uploaded overlay with a fresh technical catalog and stores nothing.</summary>
    public async Task<CatalogAdminResult> ValidateOverlayAsync(string markdown, string? yaml, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var technical = await TryIntrospectAsync(cancellationToken).ConfigureAwait(false);
        if (technical.Failure is { } failure)
        {
            return failure;
        }

        var (overlay, errors) = BootstrapOverlayLoader.Import(markdown, yaml, technical.Catalog!);
        if (errors.Length > 0)
        {
            return Rejected(errors);
        }

        var revision = CatalogRevisionFactory.Create(technical.Catalog!, overlay, now);
        return revision.Succeeded
            ? new CatalogAdminResult(CatalogAdminOutcome.Valid, null, null, null, new CatalogReadView(revision.MergedCatalog!).Catalog.Entities.Count, [])
            : Rejected(revision.Errors.Take(MaxReportedErrorCodes).Select(static error => error.Code).ToArray());
    }

    /// <summary>
    /// Merges the uploaded overlay with a fresh technical catalog, stores the revision and activates it when valid. An
    /// invalid overlay is recorded as a failed revision and never disturbs the active one (last-valid guarantee).
    /// </summary>
    public async Task<CatalogAdminResult> ApplyOverlayAsync(string markdown, string? yaml, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var technical = await TryIntrospectAsync(cancellationToken).ConfigureAwait(false);
        if (technical.Failure is { } failure)
        {
            return failure;
        }

        var (overlay, errors) = BootstrapOverlayLoader.Import(markdown, yaml, technical.Catalog!);
        if (errors.Length > 0)
        {
            return Rejected(errors);
        }

        return await BuildAndActivateAsync(technical.Catalog!, overlay, new StoredOverlaySource(now, markdown, yaml, null), now, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Re-introspects the source and rebuilds the catalog with the overlay that produced the active revision (the
    /// latest uploaded one, otherwise the configured bootstrap files). It also rebuilds a corrupt or missing stored
    /// revision, and serves the gateway again after a source outage (Q3-10).
    /// </summary>
    public async Task<CatalogAdminResult> RefreshTechnicalAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var technical = await TryIntrospectAsync(cancellationToken).ConfigureAwait(false);
        if (technical.Failure is { } failure)
        {
            return failure;
        }

        SemanticOverlay? overlay;
        string[] errors;
        StoredOverlaySource? inForce;
        try
        {
            inForce = await OverlaySourceLog.NewestEffectiveAsync(dbContext, cancellationToken).ConfigureAwait(false);
            (overlay, errors) = await BootstrapOverlayLoader.LoadEffectiveAsync(dbContext, bootstrapInputs, technical.Catalog!, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Rejected(["catalog.bootstrapUnreadable"]);
        }
        catch (Exception exception) when (CatalogStartupRunner.IsControlStoreFailure(exception))
        {
            return Failed(CatalogAdminOutcome.StoreUnavailable, "control-store.unavailable");
        }

        return errors.Length > 0
            ? Rejected(errors)
            : await BuildAndActivateAsync(technical.Catalog!, overlay, inForce, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Serves the newest stored revision that still maps to a valid merged catalog when the active one is corrupt or
    /// missing. When the active revision is valid there is nothing to recover (use <see cref="ActivateRevisionAsync"/> to
    /// roll back deliberately).
    /// </summary>
    public async Task<CatalogAdminResult> RecoverLastValidAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            var store = new CatalogRevisionStore(dbContext);
            var active = await store.GetActiveAsync(cancellationToken).ConfigureAwait(false);
            if (active is not null && TryServe(active) is { } current)
            {
                return current with { Outcome = CatalogAdminOutcome.NothingToRecover };
            }

            var succeeded = await dbContext.CatalogRevisions.AsNoTracking()
                .Where(revision => revision.Status == CatalogRevisionStatus.Succeeded)
                .Select(revision => revision.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            foreach (var id in succeeded.OrderByDescending(static id => id))
            {
                var candidate = await store.GetAsync(id, cancellationToken).ConfigureAwait(false);
                if (candidate is null || TryServe(candidate) is null)
                {
                    continue;
                }

                return await ActivateRevisionAsync(id, now, cancellationToken).ConfigureAwait(false);
            }

            return Failed(CatalogAdminOutcome.NoValidRevision, "catalog.noValidRevision");
        }
        catch (Exception exception) when (CatalogStartupRunner.IsControlStoreFailure(exception))
        {
            return Failed(CatalogAdminOutcome.StoreUnavailable, "control-store.unavailable");
        }
    }

    /// <summary>Deliberately re-activates one stored, valid revision (rollback). A failed or corrupt revision is refused.</summary>
    public async Task<CatalogAdminResult> ActivateRevisionAsync(long revisionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            var store = new CatalogRevisionStore(dbContext);
            var stored = await store.GetAsync(revisionId, cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                return Failed(CatalogAdminOutcome.NotFound, "catalog.revisionNotFound");
            }

            if (!stored.Succeeded || TryServe(stored) is null)
            {
                return Failed(CatalogAdminOutcome.Rejected, "catalog.revisionNotActivatable");
            }

            // The overlay in force follows the revision: re-log the text that built it (or a marker), atomically with the
            // activation, so a later restart or refresh rebuilds what the operator rolled back to rather than undoing it.
            var builtWith = await OverlaySourceLog.ForRevisionAsync(dbContext, revisionId, cancellationToken).ConfigureAwait(false);
            await using (var transaction = await dbContext.Database.BeginTransactionAsync(CancellationToken.None).ConfigureAwait(false))
            {
                await store.ActivateAsync(revisionId, now, CancellationToken.None).ConfigureAwait(false);
                await OverlaySourceLog.RecordAsync(dbContext, revisionId, builtWith, now, CancellationToken.None).ConfigureAwait(false);
                await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            var activated = await store.GetAsync(revisionId, CancellationToken.None).ConfigureAwait(false);
            return activated is not null && TryServe(activated) is { } served
                ? served
                : Failed(CatalogAdminOutcome.Rejected, "catalog.revisionNotActivatable");
        }
        catch (CatalogActivationRejectedException)
        {
            return Failed(CatalogAdminOutcome.Rejected, "catalog.activationRejected");
        }
        catch (Exception exception) when (CatalogStartupRunner.IsControlStoreFailure(exception))
        {
            return Failed(CatalogAdminOutcome.StoreUnavailable, "control-store.unavailable");
        }
    }

    public async Task<IReadOnlyList<CatalogRevisionSummary>> ListRevisionsAsync(int take, CancellationToken cancellationToken)
    {
        var count = Math.Clamp(take, 1, MaxListedRevisions);
        var store = new CatalogRevisionStore(dbContext);
        var activeId = (await store.GetActiveAsync(cancellationToken).ConfigureAwait(false))?.Id;

        // Project the columns the list needs; the catalog JSON blobs stay in the database. Failed rows keep their
        // validation JSON so the error codes can be shown, and it is small.
        var rows = await dbContext.CatalogRevisions.AsNoTracking()
            .OrderByDescending(revision => revision.Id)
            .Take(count)
            .Select(revision => new { revision.Id, revision.CreatedAt, revision.ActivatedAt, revision.Status, revision.ValidationResultJson })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.Select(row => new CatalogRevisionSummary(
                row.Id,
                row.CreatedAt,
                row.ActivatedAt,
                row.Status == CatalogRevisionStatus.Succeeded,
                row.Id == activeId,
                row.ValidationResultJson is null ? [] : DescribeErrors(row.ValidationResultJson)))
            .ToArray();
    }

    /// <summary>The canonical merged-catalog JSON of the active revision, or null when none is active.</summary>
    public async Task<string?> ExportActiveMergedCatalogAsync(CancellationToken cancellationToken) =>
        (await new CatalogRevisionStore(dbContext).GetActiveAsync(cancellationToken).ConfigureAwait(false))?.MergedCatalogJson;

    /// <summary>
    /// Deletes the oldest revisions, keeping the newest <paramref name="keep"/>, the active revision and the newest valid
    /// one, and trims stored overlay sources (ADR-0014-LIM). Returns the number of revisions deleted.
    /// </summary>
    public async Task<int> PruneRevisionsAsync(int keep, CancellationToken cancellationToken)
    {
        var retained = Math.Max(keep, MinRetainedRevisions);
        var store = new CatalogRevisionStore(dbContext);
        var deleted = await store.PruneAsync(retained, cancellationToken).ConfigureAwait(false);

        await OverlaySourceLog.DropOrphansAsync(dbContext, cancellationToken).ConfigureAwait(false);

        return deleted;
    }

    private async Task<CatalogAdminResult> BuildAndActivateAsync(
        TechnicalCatalog technicalCatalog,
        SemanticOverlay? overlay,
        StoredOverlaySource? overlaySource,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            var store = new CatalogRevisionStore(dbContext);
            var candidate = CatalogRevisionFactory.Create(technicalCatalog, overlay, now);
            var id = await store.SaveAsync(technicalCatalog, candidate, cancellationToken).ConfigureAwait(false);
            if (!candidate.Succeeded)
            {
                return Rejected(candidate.Errors.Take(MaxReportedErrorCodes).Select(static error => error.Code).ToArray());
            }

            // Activation and its overlay log row commit together, and are not cancellable once the candidate is stored, so an
            // aborted request can never leave an activated revision without the overlay that built it.
            try
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync(CancellationToken.None).ConfigureAwait(false);
                await store.ActivateAsync(id, now, CancellationToken.None).ConfigureAwait(false);
                await OverlaySourceLog.RecordAsync(dbContext, id, overlaySource, now, CancellationToken.None).ConfigureAwait(false);
                await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (CatalogActivationRejectedException)
            {
                return Failed(CatalogAdminOutcome.Rejected, "catalog.activationRejected");
            }

            var activated = await store.GetAsync(id, CancellationToken.None).ConfigureAwait(false);
            return activated is not null && TryServe(activated) is { } served
                ? served
                : Failed(CatalogAdminOutcome.Rejected, "catalog.storedInvalid");
        }
        catch (Exception exception) when (CatalogStartupRunner.IsControlStoreFailure(exception))
        {
            return Failed(CatalogAdminOutcome.StoreUnavailable, "control-store.unavailable");
        }
    }

    private static CatalogAdminResult? TryServe(StoredCatalogRevision stored)
    {
        CatalogRevision revision;
        try
        {
            revision = CatalogRevisionMapper.ToDomain(stored);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        if (!revision.Succeeded || revision.MergedCatalog is null)
        {
            return null;
        }

        var view = new CatalogReadView(revision.MergedCatalog);
        return new CatalogAdminResult(CatalogAdminOutcome.Activated, view, stored.Id, stored.ActivatedAt, view.Catalog.Entities.Count, []);
    }

    public async Task<string> DescribeOverlayInForceAsync(CancellationToken cancellationToken)
    {
        var uploaded = (await OverlaySourceLog.NewestEffectiveAsync(dbContext, cancellationToken).ConfigureAwait(false))?.UploadedAt;
        return uploaded is { } at
            ? "uploaded " + at.ToString("u", System.Globalization.CultureInfo.InvariantCulture)
            : bootstrapInputs.BootstrapMarkdownPath is not null || bootstrapInputs.BootstrapYamlPath is not null
                ? "bootstrap files"
                : "none";
    }

    private async Task<(TechnicalCatalog? Catalog, CatalogAdminResult? Failure)> TryIntrospectAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await source.IntrospectAsync(cancellationToken).ConfigureAwait(false), null);
        }
        catch (CatalogSourceUnavailableException exception)
        {
            return (null, Failed(exception.IsPermanent ? CatalogAdminOutcome.SourceRejected : CatalogAdminOutcome.SourceUnavailable, exception.Code));
        }
    }

    private static string[] DescribeErrors(string validationResultJson)
    {
        try
        {
            return CatalogRevisionMapper.DeserializeErrors(validationResultJson).Take(MaxReportedErrorCodes).Select(static error => error.Code).ToArray();
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        {
            return ["catalog.invalid"];
        }
    }

    private static CatalogAdminResult Rejected(string[] codes) =>
        new(CatalogAdminOutcome.Rejected, null, null, null, 0, codes.Length == 0 ? ["catalog.invalid"] : codes);

    private static CatalogAdminResult Failed(CatalogAdminOutcome outcome, string code) =>
        new(outcome, null, null, null, 0, [code]);
}
