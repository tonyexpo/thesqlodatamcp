namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// A requested catalog activation was refused because it would not be selected by
/// <see cref="CatalogRevisionStore.GetActiveAsync"/>: either the timestamp did not increase
/// monotonically (a clock rollback) or an older revision was re-activated. The previously active
/// revision is untouched. This derives from <see cref="InvalidOperationException"/> so existing callers
/// that only know that contract keep working.
/// </summary>
public sealed class CatalogActivationRejectedException : InvalidOperationException
{
    public CatalogActivationRejectedException(string message)
        : base(message)
    {
    }
}
