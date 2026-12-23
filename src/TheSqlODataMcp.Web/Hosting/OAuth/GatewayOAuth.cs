using System.Globalization;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace TheSqlODataMcp.Web.Hosting.OAuth;

/// <summary>Names and helpers shared by the standalone OAuth server (SQL-10, ADR 0024).</summary>
public static class GatewayOAuth
{
    public const string AuthorizePath = "/connect/authorize";
    public const string TokenPath = "/connect/token";
    public const string RevocationPath = "/connect/revocation";
    public const string RegistrationPath = "/connect/register";
    public const string ProtectedResourceMetadataPath = "/.well-known/oauth-protected-resource";
    public const string AuthorizationServerMetadataPath = "/.well-known/oauth-authorization-server";
    public const string OpenIdConfigurationPath = "/.well-known/openid-configuration";
    public const string JwksPath = "/.well-known/jwks";

    /// <summary>The one data scope; it grants the same read-only access every authenticated caller has (handoff §14).</summary>
    public const string ReadScope = "reporting:read";

    public const string OfflineAccessScope = Scopes.OfflineAccess;

    public static readonly IReadOnlyList<string> SupportedScopes = [ReadScope, OfflineAccessScope];

    /// <summary>The public base URL without a trailing slash: the canonical issuer and the default protected resource.</summary>
    public static string Canonical(Uri publicBaseUrl)
    {
        ArgumentNullException.ThrowIfNull(publicBaseUrl);
        // Use the IDN (punycode) host so issuer, resource and challenge-header values are ASCII; the configuration
        // validator refuses a non-ASCII PublicBaseUrl too, and this keeps header values safe if built directly.
        var host = publicBaseUrl.HostNameType == UriHostNameType.IPv6
            ? "[" + publicBaseUrl.IdnHost + "]"
            : publicBaseUrl.IdnHost;
        return publicBaseUrl.Scheme + "://" + host
            + (publicBaseUrl.IsDefaultPort ? string.Empty : ":" + publicBaseUrl.Port.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The authorization-server identifier exactly as OpenIddict publishes and signs it (a root issuer keeps its trailing
    /// slash), so the protected-resource metadata, the discovery <c>issuer</c> and the RFC 9207 <c>iss</c> agree byte for byte.
    /// </summary>
    public static string IssuerIdentifier(Uri publicBaseUrl) => new Uri(Canonical(publicBaseUrl), UriKind.Absolute).AbsoluteUri;

    /// <summary>
    /// Resource indicators (RFC 8707) a client may request. They all name this one resource server, so a token for any
    /// of them is accepted by every adapter; the list exists so MCP clients can use their canonical endpoint URL.
    /// </summary>
    public static IReadOnlyList<string> Resources(Uri publicBaseUrl)
    {
        var canonical = Canonical(publicBaseUrl);
        return [IssuerIdentifier(publicBaseUrl), canonical + "/mcp", canonical + "/api/v1", canonical + "/odata"];
    }

    /// <summary>
    /// The RFC 9728 metadata URL for the resource that serves <paramref name="requestPath"/>: the endpoint that was
    /// called, so the metadata's <c>resource</c> is the one the client used. Anything else points at the root resource.
    /// </summary>
    public static string ProtectedResourceMetadataUrl(Uri publicBaseUrl, PathString requestPath = default)
    {
        var url = Canonical(publicBaseUrl) + ProtectedResourceMetadataPath;
        foreach (var suffix in new[] { "/mcp", "/api/v1", "/odata" })
        {
            if (requestPath.StartsWithSegments(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return url + suffix;
            }
        }

        return url;
    }
}
