using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Core.Cqm;

/// <summary>
/// The immutable catalog view and revision identity one query is bound against. The binder captures this
/// object once; a later catalog activation cannot change a query that is already bound.
/// </summary>
public interface ICatalogSnapshot
{
    long RevisionId { get; }

    CatalogReadView View { get; }
}

/// <summary>The concrete snapshot a host supplies from its active catalog revision.</summary>
public sealed class CatalogSnapshot : ICatalogSnapshot
{
    public CatalogSnapshot(long revisionId, CatalogReadView view)
    {
        if (revisionId < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(revisionId), "The revision id cannot be negative.");
        }

        ArgumentNullException.ThrowIfNull(view);
        RevisionId = revisionId;
        View = view;
    }

    public long RevisionId { get; }

    public CatalogReadView View { get; }
}
