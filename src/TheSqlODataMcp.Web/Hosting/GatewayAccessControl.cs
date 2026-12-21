using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>Names the host's data-access authentication scheme and authorization policy.</summary>
public static class GatewayAccess
{
    public const string DenyScheme = "GatewayDeny";
    public const string ApiPolicy = "GatewayApi";
}

/// <summary>
/// Deny-by-default authentication (SQL-08, ADR 0022): until the OAuth validation of SQL-09/10 replaces it,
/// no request can authenticate, so every data route answers 401 and no data is exposed anonymously.
/// </summary>
public sealed class GatewayDenyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Bearer";
        Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }
}
