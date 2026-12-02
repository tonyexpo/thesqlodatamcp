namespace TheSqlODataMcp.Core.Catalog;

/// <summary>
/// Discovers the current <see cref="TechnicalCatalog"/> from a live data source. The host depends on this
/// abstraction rather than on a concrete provider so the startup pipeline can be exercised against a
/// deterministic fake, and so a second provider can be added without touching host lifecycle code.
/// </summary>
public interface ITechnicalCatalogSource
{
    /// <summary>
    /// Introspects the source and returns its current technical catalog. A provider wraps its own
    /// transport failures in <see cref="CatalogSourceUnavailableException"/> so the host can distinguish
    /// "source is down, retry later" from "the catalog or configuration is invalid".
    /// </summary>
    Task<TechnicalCatalog> IntrospectAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The source could not be reached or did not answer within its timeout. This is treated as a transient
/// startup failure: liveness stays up, readiness stays false, and the host retries.
/// </summary>
public sealed class CatalogSourceUnavailableException : Exception
{
    public CatalogSourceUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
