using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using TheSqlODataMcp.Persistence.Security;
using TheSqlODataMcp.Web.Hosting.Pages;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static TheSqlODataMcp.Web.Hosting.Pages.HtmlPage;

namespace TheSqlODataMcp.Web.Hosting.OAuth;

/// <summary>
/// The application-owned OAuth endpoints (SQL-10, ADR 0024): the approval-token authorization page, the token
/// endpoint that re-validates the approval token, dynamic client registration and RFC 9728 resource metadata.
/// OpenIddict itself serves discovery, JWKS and revocation, and validates every protocol parameter (exact redirect URI,
/// PKCE S256, resource indicators, scopes) before these handlers run.
/// </summary>
public static class OAuthEndpoints
{
    public const string AntiforgeryFormField = "__RequestVerificationToken";
    private const string ApprovalField = "approval_token";
    private const string DecisionField = "decision";
    private const int MaxFormFieldLength = 4096;
    private static readonly string[] BearerMethods = ["header"];
    private static readonly string[] OwnFormFields = [ApprovalField, DecisionField, AntiforgeryFormField];

    public static IEndpointRouteBuilder MapGatewayOAuth(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var settings = endpoints.ServiceProvider.GetRequiredService<GatewaySettings>();
        if (settings.PublicBaseUrl is null)
        {
            return endpoints;
        }

        endpoints.MapMethods(GatewayOAuth.AuthorizePath, ["GET", "POST"], AuthorizeAsync).AllowAnonymous();
        endpoints.MapPost(GatewayOAuth.TokenPath, TokenAsync).AllowAnonymous();
        endpoints.MapPost(GatewayOAuth.RegistrationPath, RegisterAsync).AllowAnonymous();
        endpoints.MapGet(GatewayOAuth.ProtectedResourceMetadataPath, ProtectedResourceMetadata).AllowAnonymous();
        endpoints.MapGet(GatewayOAuth.ProtectedResourceMetadataPath + "/{**resource}", ProtectedResourceMetadata).AllowAnonymous();
        return endpoints;
    }

    private static async Task<IResult> AuthorizeAsync(
        HttpContext context,
        GatewaySettings settings,
        IOpenIddictApplicationManager applications,
        IOpenIddictAuthorizationManager authorizations,
        ApprovalTokenStore approvalTokens,
        IAntiforgery antiforgery,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("TheSqlODataMcp.OAuth");
        var request = context.GetOpenIddictServerRequest();
        if (request is null || string.IsNullOrEmpty(request.ClientId))
        {
            return Results.Problem("The authorization request is not valid.", statusCode: StatusCodes.Status400BadRequest);
        }

        // A non-ASCII redirect_uri must not reach the consent CSP or a redirect Location header; reject it directly
        // rather than emitting an error redirect to an authority Kestrel cannot write into a response header.
        if (!string.IsNullOrEmpty(request.RedirectUri) && !System.Text.Ascii.IsValid(request.RedirectUri))
        {
            return Results.Problem("The authorization request is not valid.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (request.HasPromptValue(PromptValues.None))
        {
            return Fail(Errors.LoginRequired, "Interactive approval is required.");
        }

        var application = await applications.FindByClientIdAsync(request.ClientId, context.RequestAborted).ConfigureAwait(false);
        if (application is null)
        {
            return Fail(Errors.InvalidClient, "The client is not registered.");
        }

        var displayName = await applications.GetDisplayNameAsync(application, context.RequestAborted).ConfigureAwait(false) ?? request.ClientId;
        var scopes = GrantedScopes(request);

        if (HttpMethods.IsGet(context.Request.Method))
        {
            return Form(context, antiforgery, request, displayName, scopes, error: null);
        }

        // POST: antiforgery first, then the user's decision, then the approval token.
        try
        {
            await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException)
        {
            return Page("Request expired", "<h1>Request expired</h1><p>The form is no longer valid. Return to the application and start again.</p>", StatusCodes.Status400BadRequest);
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
        if (string.Equals(form[DecisionField], "deny", StringComparison.Ordinal))
        {
            return Fail(Errors.AccessDenied, "The request was denied.");
        }

        var presented = form[ApprovalField].ToString();
        var grant = await approvalTokens.TryRedeemAsync(presented, timeProvider.GetUtcNow(), context.RequestAborted).ConfigureAwait(false);
        if (grant is null)
        {
            GatewayLog.ApprovalRefused(logger, request.ClientId);
            return Form(context, antiforgery, request, displayName, scopes, "The approval token was not accepted.");
        }

        var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, grant.Id.ToString("D"));
        identity.SetClaim(Claims.Name, grant.Name);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(scopes);
        principal.SetResources(Resources(request, settings));

        var applicationId = await applications.GetIdAsync(application, context.RequestAborted).ConfigureAwait(false);
        var authorization = await authorizations.CreateAsync(
            principal,
            subject: grant.Id.ToString("D"),
            client: applicationId!,
            type: AuthorizationTypes.Permanent,
            scopes: [.. scopes],
            cancellationToken: context.RequestAborted).ConfigureAwait(false);
        principal.SetAuthorizationId(await authorizations.GetIdAsync(authorization, context.RequestAborted).ConfigureAwait(false));
        principal.SetDestinations(static _ => [Destinations.AccessToken]);

        GatewayLog.AuthorizationGranted(logger, request.ClientId, grant.Id);
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> TokenAsync(
        HttpContext context,
        ApprovalTokenStore approvalTokens,
        TimeProvider timeProvider)
    {
        var request = context.GetOpenIddictServerRequest();
        if (request is null || !(request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType()))
        {
            return Fail(Errors.UnsupportedGrantType, "The grant type is not supported.", token: true);
        }

        var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme).ConfigureAwait(false);
        if (result.Principal is not { } principal)
        {
            return Fail(Errors.InvalidGrant, "The grant is not valid.", token: true);
        }

        // RFC 8707 §2.2: a token request may narrow the resources that were granted but never widen them.
        var granted = principal.GetResources().ToHashSet(StringComparer.Ordinal);
        if (request.GetResources().Any(resource => !granted.Contains(resource)))
        {
            return Fail(Errors.InvalidTarget, "The resource was not granted by the authorization.", token: true);
        }

        // Revoking the approval token that authorized a session ends the session at the next code exchange/refresh.
        if (!Guid.TryParse(principal.GetClaim(Claims.Subject), out var approvalId)
            || !await approvalTokens.IsUsableAsync(approvalId, timeProvider.GetUtcNow(), context.RequestAborted).ConfigureAwait(false))
        {
            return Fail(Errors.InvalidGrant, "The approval token behind this grant is no longer valid.", token: true);
        }

        principal.SetDestinations(static _ => [Destinations.AccessToken]);
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> RegisterAsync(HttpContext context, ClientRegistrationService registration)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";

        if (!(context.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return Json(StatusCodes.Status415UnsupportedMediaType, new { error = "invalid_client_metadata", error_description = "Send application/json." });
        }

        var body = await ReadBoundedAsync(context).ConfigureAwait(false);
        if (body is null)
        {
            return Json(StatusCodes.Status413PayloadTooLarge, new { error = "invalid_client_metadata", error_description = "The request body is too large." });
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            return Json(StatusCodes.Status400BadRequest, new { error = "invalid_client_metadata", error_description = "The body is not valid JSON." });
        }

        using (document)
        {
            var outcome = await registration.RegisterAsync(document.RootElement, context.RequestAborted).ConfigureAwait(false);
            return outcome.Succeeded
                ? Json(outcome.StatusCode, outcome.Response!)
                : Json(outcome.StatusCode, new { error = outcome.Error, error_description = outcome.Description });
        }
    }

    private static IResult ProtectedResourceMetadata(HttpContext context, GatewaySettings settings, string? resource = null)
    {
        var baseUrl = settings.PublicBaseUrl!;
        var canonical = GatewayOAuth.Canonical(baseUrl);
        var known = GatewayOAuth.Resources(baseUrl);
        var requested = string.IsNullOrEmpty(resource) ? known[0] : canonical + "/" + resource;
        if (!known.Contains(requested, StringComparer.Ordinal))
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "public, max-age=300";
        return Results.Json(new Dictionary<string, object?>
        {
            ["resource"] = requested,
            ["authorization_servers"] = new List<string> { GatewayOAuth.IssuerIdentifier(baseUrl) },
            ["scopes_supported"] = GatewayOAuth.SupportedScopes,
            ["bearer_methods_supported"] = BearerMethods,
        });
    }

    private static List<string> GrantedScopes(OpenIddictRequest request)
    {
        var scopes = request.GetScopes().Where(scope => GatewayOAuth.SupportedScopes.Contains(scope, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        if (!scopes.Contains(GatewayOAuth.ReadScope, StringComparer.Ordinal))
        {
            scopes.Insert(0, GatewayOAuth.ReadScope);
        }

        return scopes;
    }

    private static string[] Resources(OpenIddictRequest request, GatewaySettings settings)
    {
        var requested = request.GetResources().ToArray();
        return requested.Length > 0 ? requested : [GatewayOAuth.Resources(settings.PublicBaseUrl!)[0]];
    }

    private static IResult Fail(string error, string description, bool token = false)
    {
        var properties = new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        });
        _ = token;
        return Results.Forbid(properties, [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static IResult Json(int status, object body) => Results.Json(body, statusCode: status);

    private static IResult Form(
        HttpContext context,
        IAntiforgery antiforgery,
        OpenIddictRequest request,
        string clientName,
        IReadOnlyList<string> scopes,
        string? error)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        var body = new StringBuilder();
        body.Append("<h1>Authorize ").Append(Html(clientName)).Append("</h1>");
        body.Append("<p><strong>").Append(Html(clientName)).Append("</strong> asks for read-only access to the reporting data of this gateway.</p>");
        if (!string.IsNullOrEmpty(request.RedirectUri))
        {
            body.Append("<p>After you approve, the authorization code is sent to <code>").Append(Html(request.RedirectUri)).Append("</code>. Approve only if you recognise this address.</p>");
        }

        body.Append("<p class=\"muted\">Access requested: ").Append(string.Join(", ", scopes.Select(static scope => "<code>" + Html(scope) + "</code>"))).Append("</p>");
        if (error is not null)
        {
            body.Append("<p class=\"error\" role=\"alert\">").Append(Html(error)).Append("</p>");
        }

        body.Append("<form method=\"post\" action=\"").Append(Html(GatewayOAuth.AuthorizePath)).Append("\" autocomplete=\"off\">");
        body.Append("<input type=\"hidden\" name=\"").Append(AntiforgeryFormField).Append("\" value=\"").Append(Html(tokens.RequestToken)).Append("\">");
        foreach (var (name, value) in request.GetParameters())
        {
            if (OwnFormFields.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            foreach (var text in Values(value))
            {
                if (text.Length <= MaxFormFieldLength)
                {
                    body.Append("<input type=\"hidden\" name=\"").Append(Html(name)).Append("\" value=\"").Append(Html(text)).Append("\">");
                }
            }
        }

        body.Append("<label for=\"approval_token\">Approval token</label>");
        body.Append("<input id=\"approval_token\" name=\"").Append(ApprovalField).Append("\" type=\"password\" required maxlength=\"128\" autocomplete=\"off\">");
        body.Append("<p><button type=\"submit\" name=\"").Append(DecisionField).Append("\" value=\"approve\">Approve</button> ");
        body.Append("<button class=\"secondary\" type=\"submit\" name=\"").Append(DecisionField).Append("\" value=\"deny\" formnovalidate>Deny</button></p>");
        body.Append("</form><p class=\"muted\">Ask the gateway administrator for an approval token. It never gives direct access to data.</p>");
        return Page("Authorize access", body.ToString(), contentSecurityPolicy: HtmlPage.ContentSecurityPolicyForRedirect(request.RedirectUri));
    }

    private static string[] Values(OpenIddictParameter parameter) =>
        (((Microsoft.Extensions.Primitives.StringValues?)parameter) ?? default).Where(static value => value is not null).Select(static value => value!).ToArray();

    private static async Task<byte[]?> ReadBoundedAsync(HttpContext context)
    {
        if (context.Request.ContentLength is > ClientRegistrationService.MaxBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > ClientRegistrationService.MaxBodyBytes)
            {
                return null;
            }
        }

        return buffer.ToArray();
    }
}
