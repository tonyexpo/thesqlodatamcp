using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// The result of one <see cref="CatalogBootstrapCoordinator.RunWithOutcomeAsync"/> call.
/// <see cref="Active"/> is the revision the gateway should serve; <see cref="Candidate"/> is the revision
/// that this call built and saved, or null when the bootstrap mode chose not to rebuild.
/// </summary>
public sealed record CatalogBootstrapOutcome(
    StoredCatalogRevision? Active,
    StoredCatalogRevision? Candidate)
{
    /// <summary>True when a rebuild was attempted in this call, even if it failed validation.</summary>
    public bool Rebuilt => Candidate is not null;
}
