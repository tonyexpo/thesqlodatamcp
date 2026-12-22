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
/// The source could not be reached or did not answer within its timeout, or it refused the gateway's identity.
/// A transient failure (<see cref="IsPermanent"/> false) is retried by the host; a permanent one (a rejected login
/// or a missing permission) is reported with an actionable <see cref="Code"/> and not retried in a hot loop
/// (Q3-03). The code is a stable token that never carries a server, database or credential.
/// </summary>
public sealed class CatalogSourceUnavailableException : Exception
{
    public const string UnavailableCode = "source.unavailable";
    public const string LoginFailedCode = "source.loginFailed";
    public const string PermissionDeniedCode = "source.permissionDenied";

    public CatalogSourceUnavailableException(string message, Exception? innerException = null)
        : this(message, innerException, UnavailableCode, isPermanent: false)
    {
    }

    public CatalogSourceUnavailableException(string message, Exception? innerException, string code, bool isPermanent)
        : base(message, innerException)
    {
        Code = code;
        IsPermanent = isPermanent;
    }

    /// <summary>A stable machine-readable reason (<c>source.*</c>).</summary>
    public string Code { get; }

    /// <summary>True when retrying cannot help until an operator fixes the source identity or its permissions.</summary>
    public bool IsPermanent { get; }
}
