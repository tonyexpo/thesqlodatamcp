using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// Ties <see cref="CatalogBootstrapPolicy"/>, <see cref="CatalogRevisionFactory"/>, and
/// <see cref="CatalogRevisionStore"/> together into the one startup decision the handoff's bootstrap
/// modes exist for: given the currently active revision (if any) and a freshly discovered
/// <see cref="TechnicalCatalog"/>, decide whether to build a new revision, persist it either way, and
/// activate it only if it succeeded. Introspecting the live source and loading the semantic overlay are
/// the caller's responsibility — this type stays provider-agnostic, matching
/// <see cref="CatalogRevisionFactory"/>.
/// </summary>
public sealed class CatalogBootstrapCoordinator
{
    private readonly CatalogRevisionStore store;

    public CatalogBootstrapCoordinator(CatalogRevisionStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
    }

    /// <summary>
    /// Returns the revision that should now be treated as active: the newly built-and-activated one if
    /// <paramref name="mode"/> called for a rebuild and it succeeded, otherwise the previously active
    /// revision unchanged (null if none has ever existed).
    /// </summary>
    public async Task<StoredCatalogRevision?> RunAsync(
        CatalogBootstrapMode mode,
        TechnicalCatalog technicalCatalog,
        SemanticOverlay? overlay,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        (await RunWithOutcomeAsync(mode, technicalCatalog, overlay, now, cancellationToken).ConfigureAwait(false)).Active;

    /// <summary>
    /// Same decision and side effects as <see cref="RunAsync"/>, but also reports the candidate that was
    /// built and saved, if any. The host uses this to tell "the mode chose not to rebuild" apart from
    /// "a rebuild was attempted and validation failed", which <see cref="RunAsync"/> collapses into the
    /// same returned active revision.
    /// </summary>
    public async Task<CatalogBootstrapOutcome> RunWithOutcomeAsync(
        CatalogBootstrapMode mode,
        TechnicalCatalog technicalCatalog,
        SemanticOverlay? overlay,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(technicalCatalog);

        var active = await store.GetActiveAsync(cancellationToken).ConfigureAwait(false);

        if (mode == CatalogBootstrapMode.Disabled)
        {
            return new CatalogBootstrapOutcome(active, Candidate: null);
        }

        // ImportIfChanged must compare the candidate revision's whole outcome, not only the technical hash: an
        // overlay-only edit (exposure, description, relationship) leaves the physical catalog identical but changes
        // what the gateway may expose (TS-03). AlwaysImport still needs a candidate to save.
        CatalogRevision? candidate = null;
        var changed = true;

        if (active is null || mode is CatalogBootstrapMode.ImportIfChanged or CatalogBootstrapMode.AlwaysImport)
        {
            candidate = CatalogRevisionFactory.Create(technicalCatalog, overlay, now);
            var candidateStored = CatalogRevisionMapper.ToStored(technicalCatalog, candidate);
            changed = active is null || !SameOutcome(active, candidateStored);
        }

        if (!CatalogBootstrapPolicy.ShouldImport(mode, active is not null, changed))
        {
            return new CatalogBootstrapOutcome(active, Candidate: null);
        }

        candidate ??= CatalogRevisionFactory.Create(technicalCatalog, overlay, now);
        var id = await store.SaveAsync(technicalCatalog, candidate, cancellationToken).ConfigureAwait(false);
        var storedCandidate = await store.GetAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The catalog revision {id} was saved but could not be read back.");

        if (!candidate.Succeeded)
        {
            return new CatalogBootstrapOutcome(active, storedCandidate);
        }

        await store.ActivateAsync(id, now, cancellationToken).ConfigureAwait(false);
        var activated = await store.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return new CatalogBootstrapOutcome(activated, activated);
    }

    private static bool SameOutcome(StoredCatalogRevision active, StoredCatalogRevision candidate) =>
        active.Status == candidate.Status
        && string.Equals(active.TechnicalHash, candidate.TechnicalHash, StringComparison.Ordinal)
        && string.Equals(active.MergedHash, candidate.MergedHash, StringComparison.Ordinal)
        && string.Equals(active.ValidationResultJson, candidate.ValidationResultJson, StringComparison.Ordinal);
}
