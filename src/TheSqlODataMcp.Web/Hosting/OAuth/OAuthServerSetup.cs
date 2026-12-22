using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation;
using TheSqlODataMcp.Web.Hosting.Security;

namespace TheSqlODataMcp.Web.Hosting.OAuth;

/// <summary>
/// Applies the settings that are only known at run time to OpenIddict's server options: issuer, resources, token
/// lifetimes and the persisted key ring. It runs when the options are first built, which the control-store gate
/// delays until the key ring is loaded.
/// </summary>
public sealed class OAuthServerSetup(GatewaySettings settings, GatewayCryptoKeyRing keyRing) : IConfigureOptions<OpenIddictServerOptions>
{
    public void Configure(OpenIddictServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Only S256 is offered: "plain" would let a captured code be redeemed with the challenge itself.
        options.CodeChallengeMethods.Clear();
        options.CodeChallengeMethods.Add(OpenIddictConstants.CodeChallengeMethods.Sha256);

        // A refresh token is single use: presenting it again (even inside OpenIddict's default 30 s leeway) is a replay.
        options.RefreshTokenReuseLeeway = TimeSpan.Zero;

        if (settings.PublicBaseUrl is { } baseUrl)
        {
            options.Issuer = new Uri(GatewayOAuth.Canonical(baseUrl), UriKind.Absolute);
            options.AuthorizationCodeLifetime = TimeSpan.FromMinutes(5);
            options.AccessTokenLifetime = TimeSpan.FromMinutes(settings.OAuth.AccessTokenLifetimeMinutes);
            options.RefreshTokenLifetime = TimeSpan.FromDays(settings.OAuth.RefreshTokenLifetimeDays);

            foreach (var resource in GatewayOAuth.Resources(baseUrl))
            {
                options.Resources.Add(new Uri(resource, UriKind.Absolute));
            }

            foreach (var scope in GatewayOAuth.SupportedScopes)
            {
                options.Scopes.Add(scope);
            }
        }

        // The key ring is registered even without a public URL so token validation stays functional (it simply never
        // sees a token); the OAuth routes themselves are not mounted then.
        options.EncryptionCredentials.Add(new EncryptingCredentials(
            keyRing.EncryptionKey,
            SecurityAlgorithms.Aes256KW,
            SecurityAlgorithms.Aes256CbcHmacSha512));

        foreach (var key in keyRing.SigningKeys)
        {
            options.SigningCredentials.Add(new SigningCredentials(key, SecurityAlgorithms.RsaSha256));
        }
    }
}

/// <summary>Lets the AspNetCore integration accept plain http only when the deployment explicitly allows it.</summary>
public sealed class OAuthAspNetCoreSetup(GatewaySettings settings) : IConfigureOptions<OpenIddictServerAspNetCoreOptions>
{
    public void Configure(OpenIddictServerAspNetCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (settings.PublicBaseUrl is { } baseUrl
            && (baseUrl.Scheme == Uri.UriSchemeHttp || settings.AllowInsecureHttp))
        {
            options.DisableTransportSecurityRequirement = true;
        }
    }
}

/// <summary>Validation options: tokens must name this resource server (RFC 8707 audience).</summary>
public sealed class OAuthValidationSetup(GatewaySettings settings) : IConfigureOptions<OpenIddictValidationOptions>
{
    public void Configure(OpenIddictValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (settings.PublicBaseUrl is not { } baseUrl)
        {
            return;
        }

        foreach (var resource in GatewayOAuth.Resources(baseUrl))
        {
            options.Audiences.Add(resource);
        }
    }
}
