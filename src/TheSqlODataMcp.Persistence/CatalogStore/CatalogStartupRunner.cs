using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>The configuration the startup pipeline needs; kept free of host/HTTP concerns.</summary>
public sealed record CatalogStartupInputs(
    CatalogBootstrapMode Mode,
    string? BootstrapMarkdownPath,
    string? BootstrapYamlPath);

public enum CatalogStartupOutcome
{
    /// <summary>A catalog revision is active and exposed; readiness may be reported.</summary>
    Ready,

    /// <summary>The control store could not be opened, migrated or read. Transient: retry.</summary>
    RetryControlStore,

    /// <summary>The configured source could not be introspected. Transient: retry.</summary>
    RetrySource,

    /// <summary>No revision is active and the mode is Disabled. Permanent until an operator changes it.</summary>
    CatalogMissing,

    /// <summary>The stored, configured or merged catalog is invalid. Permanent: retry would loop.</summary>
    CatalogInvalid,
}

/// <summary>
/// One attempt of the handoff §16 sequence after liveness is available: migrate/read the control store,
/// load the last active revision, import the configured overlay, introspect, merge/validate, activate and
/// expose only a <see cref="CatalogReadView"/>. It lives outside the web assembly so the host never
/// declares a member over the internal merged/technical catalog graphs (TS-01 boundary).
/// </summary>
public sealed record CatalogStartupResult(
    CatalogStartupOutcome Outcome,
    CatalogReadView? Catalog,
    long? RevisionId,
    DateTimeOffset? ActivatedAt,
    int EntityCount,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> ErrorCodes);

/// <summary>
/// Runs the catalog startup pipeline against a real control store and catalog source. Every expected
/// failure is reported as a <see cref="CatalogStartupOutcome"/>; only truly unexpected exceptions escape.
/// </summary>
public sealed class CatalogStartupRunner
{
    private const long MaxMarkdownBytes = 8L * 1024 * 1024;
    private const long MaxYamlBytes = 4L * 1024 * 1024;
    private const int MaxReportedErrorCodes = 3;

    private readonly ControlStoreDbContext dbContext;
    private readonly ITechnicalCatalogSource source;
    private readonly CatalogStartupInputs inputs;

    public CatalogStartupRunner(
        ControlStoreDbContext dbContext,
        ITechnicalCatalogSource source,
        CatalogStartupInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(inputs);

        this.dbContext = dbContext;
        this.source = source;
        this.inputs = inputs;
    }

    public async Task<CatalogStartupResult> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await ControlStoreMigration.MigrateAsync(dbContext, now, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsControlStoreFailure(exception))
        {
            return Failure(CatalogStartupOutcome.RetryControlStore, "control-store.unavailable");
        }

        var store = new CatalogRevisionStore(dbContext);
        StoredCatalogRevision? active;
        try
        {
            active = await store.GetActiveAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsControlStoreFailure(exception))
        {
            return Failure(CatalogStartupOutcome.RetryControlStore, "control-store.unavailable");
        }

        if (inputs.Mode == CatalogBootstrapMode.Disabled)
        {
            return active is null
                ? Failure(CatalogStartupOutcome.CatalogMissing, "catalog.missing")
                : Serve(active, []);
        }

        TechnicalCatalog technicalCatalog;
        try
        {
            technicalCatalog = await source.IntrospectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (CatalogSourceUnavailableException)
        {
            return Failure(CatalogStartupOutcome.RetrySource, "source.unavailable");
        }

        SemanticOverlay? overlay;
        string[] overlayErrors;
        try
        {
            (overlay, overlayErrors) = await LoadOverlayAsync(technicalCatalog, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return RejectCandidate(active, ["catalog.bootstrapUnreadable"]);
        }

        if (overlayErrors.Length > 0)
        {
            return RejectCandidate(active, overlayErrors);
        }

        var coordinator = new CatalogBootstrapCoordinator(store);
        CatalogBootstrapOutcome outcome;
        try
        {
            outcome = await coordinator
                .RunWithOutcomeAsync(inputs.Mode, technicalCatalog, overlay, now, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (CatalogActivationRejectedException)
        {
            return active is null
                ? Failure(CatalogStartupOutcome.CatalogInvalid, "catalog.activationRejected")
                : Serve(active, [CatalogStartupWarningCodes.CatalogActivationRejected]);
        }
        catch (Exception exception) when (IsControlStoreFailure(exception))
        {
            return Failure(CatalogStartupOutcome.RetryControlStore, "control-store.unavailable");
        }

        if (outcome.Candidate is { Succeeded: false } failed)
        {
            return RejectCandidate(active, Describe(failed));
        }

        var selected = outcome.Active ?? active;
        return selected is null
            ? Failure(CatalogStartupOutcome.CatalogMissing, "catalog.missing")
            : Serve(selected, []);
    }

    private async Task<(SemanticOverlay? Overlay, string[] Errors)> LoadOverlayAsync(
        TechnicalCatalog technicalCatalog,
        CancellationToken cancellationToken)
    {
        if (inputs.BootstrapYamlPath is not null)
        {
            var yaml = await ReadBoundedAsync(inputs.BootstrapYamlPath, MaxYamlBytes, cancellationToken).ConfigureAwait(false);
            if (yaml is null)
            {
                return (null, ["catalog.bootstrapFileTooLarge"]);
            }

            var markdown = inputs.BootstrapMarkdownPath is null
                ? string.Empty
                : await ReadBoundedAsync(inputs.BootstrapMarkdownPath, MaxMarkdownBytes, cancellationToken).ConfigureAwait(false);
            if (markdown is null)
            {
                return (null, ["catalog.bootstrapFileTooLarge"]);
            }

            var import = SemanticOverlayImporter.ImportYamlAndMarkdown(yaml, markdown, technicalCatalog);
            return import.Succeeded
                ? (import.Overlay, [])
                : (null, Describe(import));
        }

        if (inputs.BootstrapMarkdownPath is not null)
        {
            var markdown = await ReadBoundedAsync(inputs.BootstrapMarkdownPath, MaxMarkdownBytes, cancellationToken).ConfigureAwait(false);
            if (markdown is null)
            {
                return (null, ["catalog.bootstrapFileTooLarge"]);
            }

            var import = SemanticOverlayImporter.ImportMarkdownWithFrontMatter(markdown, technicalCatalog);
            return import.Succeeded
                ? (import.Overlay, [])
                : (null, Describe(import));
        }

        return (null, []);
    }

    private static CatalogStartupResult Serve(StoredCatalogRevision stored, IReadOnlyList<string> warnings)
    {
        CatalogRevision revision;
        try
        {
            revision = CatalogRevisionMapper.ToDomain(stored);
        }
        catch (ArgumentException)
        {
            return Failure(CatalogStartupOutcome.CatalogInvalid, "catalog.storedInvalid");
        }

        if (!revision.Succeeded || revision.MergedCatalog is null)
        {
            return Failure(CatalogStartupOutcome.CatalogInvalid, "catalog.storedInvalid");
        }

        var view = new CatalogReadView(revision.MergedCatalog);
        return new CatalogStartupResult(
            CatalogStartupOutcome.Ready,
            view,
            stored.Id,
            stored.ActivatedAt,
            view.Catalog.Entities.Count,
            warnings,
            []);
    }

    private static CatalogStartupResult RejectCandidate(StoredCatalogRevision? active, string[] errorCodes)
    {
        if (active is null)
        {
            return Failure(CatalogStartupOutcome.CatalogInvalid, errorCodes.Length == 0 ? "catalog.invalid" : errorCodes[0]);
        }

        var result = Serve(active, [CatalogStartupWarningCodes.CatalogRefreshFailed]);
        return result.Outcome == CatalogStartupOutcome.Ready
            ? result with { ErrorCodes = errorCodes }
            : result;
    }

    private static CatalogStartupResult Failure(CatalogStartupOutcome outcome, string errorCode) =>
        new(outcome, null, null, null, 0, [], [errorCode]);

    private static string[] Describe(SemanticOverlayImportResult result) =>
        result.Errors.Take(MaxReportedErrorCodes).Select(static error => error.Code).ToArray();

    private static string[] Describe(StoredCatalogRevision failed)
    {
        try
        {
            return CatalogRevisionMapper.DeserializeErrors(failed.ValidationResultJson!)
                .Take(MaxReportedErrorCodes)
                .Select(static error => error.Code)
                .ToArray();
        }
        catch (ArgumentException)
        {
            return ["catalog.invalid"];
        }
    }

    private static async Task<string?> ReadBoundedAsync(string path, long maxBytes, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > maxBytes)
        {
            return null;
        }

        return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a failure belongs to the control store (so startup retries) rather than to the catalog itself. EF wraps
    /// the provider exception (for example SQLite "database is locked" while another writer holds the file) in a
    /// <see cref="DbUpdateException"/>, so the whole exception chain is inspected.
    /// </summary>
    public static bool IsControlStoreFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException or IOException)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Stable warning codes surfaced by startup; no object names, no secrets.</summary>
public static class CatalogStartupWarningCodes
{
    public const string CatalogRefreshFailed = "catalog-refresh-failed";
    public const string CatalogActivationRejected = "catalog-activation-rejected";
}
