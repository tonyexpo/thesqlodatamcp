namespace TheSqlODataMcp.Core.Catalog;

/// <summary>
/// A provider diagnostic attached to a <see cref="TechnicalCatalog"/>. Warnings are structural catalog
/// metadata: they are persisted with the catalog, included in its canonical JSON, and counted by its hash.
/// A warning never hides a structural error; an invalid row still fails with a named error.
/// </summary>
public sealed class CatalogWarning
{
    public CatalogWarning(string code, string subject, string message)
    {
        Code = TechnicalCatalog.RequireIdentifier(code, nameof(code));
        Subject = TechnicalCatalog.RequireIdentifier(subject, nameof(subject));
        Message = TechnicalCatalog.RequireIdentifier(message, nameof(message));
    }

    /// <summary>A stable, provider-neutral diagnostic code such as <c>catalog.foreignKeyTargetExcluded</c>.</summary>
    public string Code { get; }

    /// <summary>The object the warning is about, in <c>schema.object[.column]</c> form.</summary>
    public string Subject { get; }

    public string Message { get; }
}
