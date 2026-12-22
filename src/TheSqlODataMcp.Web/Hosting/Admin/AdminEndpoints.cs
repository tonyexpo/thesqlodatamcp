using System.Globalization;
using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.Persistence.Security;
using TheSqlODataMcp.Web.Hosting.Security;
using static TheSqlODataMcp.Web.Hosting.Pages.HtmlPage;

namespace TheSqlODataMcp.Web.Hosting.Admin;

/// <summary>
/// Maps the protected backoffice (SQL-11, ADR 0025). Only the sign-in page is anonymous; everything else needs the
/// <see cref="AdminAccess.Policy"/> policy, which accepts the backoffice session cookie and never an OAuth bearer token.
/// Every POST validates an antiforgery token. The surface is absent (404) unless <c>Admin:BootstrapToken</c> is set.
/// </summary>
public static class AdminEndpoints
{
    private const string TokenField = "bootstrap_token";

    public static IEndpointRouteBuilder MapGatewayAdmin(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var settings = endpoints.ServiceProvider.GetRequiredService<GatewaySettings>();
        if (!settings.AdminEnabled)
        {
            return endpoints;
        }

        var group = endpoints.MapGroup(AdminAccess.BasePath).RequireAuthorization(AdminAccess.Policy);
        group.AddEndpointFilter(RequestGuardAsync);

        endpoints.MapGet(AdminAccess.LoginPath, LoginForm).AllowAnonymous().AddEndpointFilter(RequestGuardAsync);
        endpoints.MapPost(AdminAccess.LoginPath, LoginAsync).AllowAnonymous().AddEndpointFilter(RequestGuardAsync);

        group.MapGet("/", DashboardAsync);
        group.MapPost("/logout", LogoutAsync);
        group.MapPost("/source/test", SourceTestAsync);

        group.MapGet("/oauth", OAuthPageAsync);
        group.MapPost("/oauth/revoke-authorization", RevokeAuthorizationAsync);
        group.MapPost("/oauth/revoke-client", RevokeClientAsync);
        group.MapPost("/oauth/delete-client", DeleteClientAsync);
        group.MapPost("/oauth/revoke-all", RevokeAllAsync);

        group.MapGet("/tokens", TokensPageAsync);
        group.MapPost("/tokens/create", CreateTokenAsync);
        group.MapPost("/tokens/revoke", RevokeTokenAsync);

        group.MapGet("/catalog", CatalogPageAsync);
        group.MapPost("/catalog/overlay", OverlayAsync);
        group.MapPost("/catalog/refresh", RefreshAsync);
        group.MapPost("/catalog/recover", RecoverAsync);
        group.MapPost("/catalog/activate", ActivateAsync);
        group.MapPost("/catalog/prune", PruneAsync);
        group.MapGet("/catalog/export", ExportAsync);

        group.MapGet("/audit", AuditPageAsync);
        return endpoints;
    }

    /// <summary>Applies the security headers, caps the body and validates the antiforgery token on every POST.</summary>
    private static async ValueTask<object?> RequestGuardAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        ApplySecurityHeaders(context.Response);
        if (!HttpMethods.IsPost(context.Request.Method))
        {
            return await next(invocation).ConfigureAwait(false);
        }

        var limit = context.Request.Path.StartsWithSegments("/admin/catalog/overlay", StringComparison.OrdinalIgnoreCase)
            ? AdminAccess.MaxUploadBytes
            : AdminAccess.MaxFormBytes;
        if (context.Request.ContentLength > limit)
        {
            return Page("Too large", "<h1>Request too large</h1><p>The request exceeds the allowed size.</p>", StatusCodes.Status413PayloadTooLarge);
        }

        var sizeFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false })
        {
            sizeFeature.MaxRequestBodySize = limit;
        }

        try
        {
            await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException)
        {
            return Page("Request expired", "<h1>Request expired</h1><p>The form is no longer valid. <a href=\"/admin\">Reload the backoffice</a> and try again.</p>", StatusCodes.Status400BadRequest);
        }
        catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException or IOException)
        {
            return Page("Request rejected", "<h1>Request rejected</h1><p>The request body could not be read.</p>", StatusCodes.Status400BadRequest);
        }

        return await next(invocation).ConfigureAwait(false);
    }

    // --- sign-in ----------------------------------------------------------------------------------------------------

    private static IResult LoginForm(HttpContext context)
    {
        var csrf = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context).RequestToken!;
        return Page("Backoffice sign-in", AdminPages.LoginPage(csrf, error: null));
    }

    private static async Task<IResult> LoginAsync(HttpContext context, GatewaySettings settings, AdminSessionRegistry sessions, AdminOperations operations, TimeProvider timeProvider)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
        var presented = form[TokenField].ToString();
        var remote = ClientAddress.Key(context.Connection.RemoteIpAddress);

        if (!MatchesToken(presented, settings.AdminBootstrapToken!))
        {
            GatewayLog.AdminLoginFailed(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("TheSqlODataMcp.Web.Hosting.Admin"), remote);
            var attempts = context.RequestServices.GetRequiredService<AdminLoginFailureAudit>().Record();
            if (attempts > 0)
            {
                await operations.AuditAsync("admin-login", "failed", new Dictionary<string, string?> { ["remote"] = remote, ["attempts"] = attempts.ToString(System.Globalization.CultureInfo.InvariantCulture) }, context.RequestAborted).ConfigureAwait(false);
            }
            var csrf = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context).RequestToken!;
            return Page("Backoffice sign-in", AdminPages.LoginPage(csrf, "Sign-in failed."), StatusCodes.Status401Unauthorized);
        }

        var (sessionId, expiresAt) = sessions.Create();
        var now = timeProvider.GetUtcNow();
        await context.SignInAsync(
            AdminAccess.Scheme,
            AdminHostingExtensions.CreateAdminPrincipal(sessionId),
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = false, IssuedUtc = now, ExpiresUtc = expiresAt }).ConfigureAwait(false);
        await operations.AuditAsync("admin-login", "succeeded", new Dictionary<string, string?> { ["remote"] = remote }, context.RequestAborted).ConfigureAwait(false);
        return Results.Redirect(AdminAccess.BasePath);
    }

    /// <summary>Compares hashes of both values so the comparison time depends on neither the secret nor the guess.</summary>
    internal static bool MatchesToken(string presented, string expected)
    {
        var candidate = presented.Length is 0 or > AdminAccess.MaxTokenLength ? string.Empty : presented;
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(left, right) && candidate.Length > 0;
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, AdminSessionRegistry sessions, AdminOperations operations)
    {
        sessions.End(context.User.FindFirstValue(AdminAccess.SessionClaim));
        await context.SignOutAsync(AdminAccess.Scheme).ConfigureAwait(false);
        await operations.AuditAsync("admin-logout", "succeeded", null, context.RequestAborted).ConfigureAwait(false);
        return Results.Redirect(AdminAccess.LoginPath);
    }

    // --- dashboard and source ---------------------------------------------------------------------------------------

    private static async Task<IResult> DashboardAsync(HttpContext context, GatewaySettings settings, GatewayReadiness readiness, GatewayControlStoreState state, AdminOperations operations)
    {
        var csrf = Csrf(context);
        var status = readiness.Current;
        if (status.IsReady && !state.IsReady)
        {
            status = status with { IsReady = false, Reason = GatewayReadinessReasons.SecurityStoreStarting };
        }

        var tokens = await operations.ListApprovalTokensAsync(context.RequestAborted).ConfigureAwait(false);
        var clients = await operations.ListClientsAsync(context.RequestAborted).ConfigureAwait(false);
        var audit = await operations.RecentAuditAsync(5, context.RequestAborted).ConfigureAwait(false);
        var now = operations.Now;
        var activeTokens = tokens.Count(token => token.RevokedAt is null && (token.ExpiresAt is null || token.ExpiresAt > now));
        return Page(
            "Backoffice",
            AdminPages.Layout(
                csrf,
                "Backoffice",
                AdminPages.Dashboard(csrf, status, settings.PublicBaseUrl is not null, settings.BootstrapMode == CatalogBootstrapMode.Disabled, activeTokens, clients.Count, audit),
                context.Request.Query["done"]));
    }

    private static async Task<IResult> SourceTestAsync(HttpContext context, AdminOperations operations)
    {
        var csrf = Csrf(context);
        var result = await operations.TestSourceAsync(context.RequestAborted).ConfigureAwait(false);
        return result is null
            ? Page("Busy", AdminPages.Busy(csrf), StatusCodes.Status409Conflict)
            : Page("Source test", AdminPages.Layout(csrf, "Source connection", AdminPages.SourceResult(csrf, result)));
    }

    // --- OAuth ------------------------------------------------------------------------------------------------------

    private static async Task<IResult> OAuthPageAsync(HttpContext context, GatewaySettings settings, AdminOperations operations)
    {
        var csrf = Csrf(context);
        var clients = await operations.ListClientsAsync(context.RequestAborted).ConfigureAwait(false);
        var authorizations = await operations.ListAuthorizationsAsync(context.RequestAborted).ConfigureAwait(false);
        return Page("OAuth", AdminPages.Layout(csrf, "OAuth clients and sessions", AdminPages.OAuth(csrf, settings.PublicBaseUrl is not null, clients, authorizations), context.Request.Query["done"]));
    }

    private static async Task<IResult> RevokeAuthorizationAsync(HttpContext context, AdminOperations operations)
    {
        var id = (await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false))["id"].ToString();
        var found = id.Length > 0 && await operations.RevokeAuthorizationAsync(Bound(id), context.RequestAborted).ConfigureAwait(false);
        return Back("/admin/oauth", found ? "authorization-revoked" : "not-found");
    }

    private static async Task<IResult> RevokeClientAsync(HttpContext context, AdminOperations operations)
    {
        var id = (await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false))["id"].ToString();
        if (id.Length == 0)
        {
            return Back("/admin/oauth", "not-found");
        }

        var revoked = await operations.RevokeClientGrantsAsync(Bound(id), context.RequestAborted).ConfigureAwait(false);
        return Back("/admin/oauth", revoked is null ? "not-found" : "client-revoked");
    }

    private static async Task<IResult> DeleteClientAsync(HttpContext context, AdminOperations operations)
    {
        var id = (await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false))["id"].ToString();
        var found = id.Length > 0 && await operations.DeleteClientAsync(Bound(id), context.RequestAborted).ConfigureAwait(false);
        return Back("/admin/oauth", found ? "client-deleted" : "not-found");
    }

    private static async Task<IResult> RevokeAllAsync(HttpContext context, AdminOperations operations)
    {
        await operations.RevokeAllSessionsAsync(context.RequestAborted).ConfigureAwait(false);
        return Back("/admin/oauth", "sessions-revoked");
    }

    // --- approval tokens --------------------------------------------------------------------------------------------

    private static async Task<IResult> TokensPageAsync(HttpContext context, AdminOperations operations) =>
        await RenderTokensAsync(context, operations, error: null, StatusCodes.Status200OK).ConfigureAwait(false);

    private static async Task<IResult> RenderTokensAsync(HttpContext context, AdminOperations operations, string? error, int status)
    {
        var csrf = Csrf(context);
        var tokens = await operations.ListApprovalTokensAsync(context.RequestAborted).ConfigureAwait(false);
        return Page("Approval tokens", AdminPages.Layout(csrf, "Approval tokens", AdminPages.Tokens(csrf, tokens, operations.Now, error), context.Request.Query["done"]), status);
    }

    private static async Task<IResult> CreateTokenAsync(HttpContext context, AdminOperations operations)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
        int? days = null;
        var rawDays = form["days"].ToString().Trim();
        if (rawDays.Length > 0)
        {
            if (!int.TryParse(rawDays, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed is < 1 or > AdminOperations.MaxApprovalTokenDays)
            {
                return await RenderTokensAsync(context, operations, $"Expiry must be a whole number of days from 1 to {AdminOperations.MaxApprovalTokenDays}.", StatusCodes.Status400BadRequest).ConfigureAwait(false);
            }

            days = parsed;
        }

        try
        {
            var created = await operations.CreateApprovalTokenAsync(form["name"].ToString(), days, context.RequestAborted).ConfigureAwait(false);
            return Page("Approval token created", AdminPages.Layout(Csrf(context), "Approval token created", AdminPages.CreatedToken(Csrf(context), created)));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return await RenderTokensAsync(context, operations, exception is ArgumentException ? "The name must be 1-100 characters without control characters." : "The maximum number of active approval tokens is reached; revoke one first.", StatusCodes.Status400BadRequest).ConfigureAwait(false);
        }
    }

    private static async Task<IResult> RevokeTokenAsync(HttpContext context, AdminOperations operations)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
        if (!Guid.TryParse(form["id"].ToString(), out var id))
        {
            return Back("/admin/tokens", "not-found");
        }

        var sessions = await operations.RevokeApprovalTokenAsync(id, context.RequestAborted).ConfigureAwait(false);
        return Back("/admin/tokens", sessions is null ? "not-found" : "token-revoked");
    }

    // --- catalog ----------------------------------------------------------------------------------------------------

    private static async Task<IResult> CatalogPageAsync(HttpContext context, GatewayReadiness readiness, AdminOperations operations)
    {
        var csrf = Csrf(context);
        var revisions = await operations.ListRevisionsAsync(context.RequestAborted).ConfigureAwait(false);
        var overlay = await operations.OverlayInForceAsync(context.RequestAborted).ConfigureAwait(false);
        return Page("Catalog", AdminPages.Layout(csrf, "Catalog", AdminPages.Catalog(csrf, readiness.Current, revisions, overlay), context.Request.Query["done"]));
    }

    private static async Task<IResult> OverlayAsync(HttpContext context, AdminOperations operations)
    {
        var csrf = Csrf(context);
        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException)
        {
            return CatalogResultPage(csrf, "Upload", Failure("catalog.uploadTooLarge"), StatusCodes.Status413PayloadTooLarge);
        }

        var markdownFile = form.Files.GetFile("markdown");
        var yamlFile = form.Files.GetFile("yaml");
        if (markdownFile is null || markdownFile.Length == 0)
        {
            return CatalogResultPage(csrf, "Upload", Failure("catalog.uploadMissing"), StatusCodes.Status400BadRequest);
        }

        if (markdownFile.Length > StoredOverlaySource.MaxMarkdownBytes || (yamlFile?.Length ?? 0) > StoredOverlaySource.MaxYamlBytes)
        {
            return CatalogResultPage(csrf, "Upload", Failure("catalog.uploadTooLarge"), StatusCodes.Status413PayloadTooLarge);
        }

        string markdown;
        string? yaml = null;
        try
        {
            markdown = await ReadUtf8Async(markdownFile, context.RequestAborted).ConfigureAwait(false);
            if (yamlFile is { Length: > 0 })
            {
                yaml = await ReadUtf8Async(yamlFile, context.RequestAborted).ConfigureAwait(false);
            }
        }
        catch (DecoderFallbackException)
        {
            return CatalogResultPage(csrf, "Upload", Failure("catalog.uploadNotText"), StatusCodes.Status400BadRequest);
        }

        var validateOnly = !string.Equals(form["mode"].ToString(), "activate", StringComparison.Ordinal);
        var result = validateOnly
            ? await operations.ValidateOverlayAsync(markdown, yaml, context.RequestAborted).ConfigureAwait(false)
            : await operations.ApplyOverlayAsync(markdown, yaml, context.RequestAborted).ConfigureAwait(false);
        return result is null
            ? Page("Busy", AdminPages.Busy(csrf), StatusCodes.Status409Conflict)
            : CatalogResultPage(csrf, validateOnly ? "Validate overlay" : "Activate overlay", result, ResultStatus(result));
    }

    private static async Task<IResult> RefreshAsync(HttpContext context, AdminOperations operations) =>
        Result(context, "Refresh technical catalog", await operations.RefreshAsync(context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> RecoverAsync(HttpContext context, AdminOperations operations) =>
        Result(context, "Recover last valid revision", await operations.RecoverAsync(context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> ActivateAsync(HttpContext context, AdminOperations operations)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
        if (!long.TryParse(form["revision"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return Back("/admin/catalog", "not-found");
        }

        return Result(context, "Activate revision", await operations.ActivateRevisionAsync(id, context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> PruneAsync(HttpContext context, AdminOperations operations)
    {
        var deleted = await operations.PruneRevisionsAsync(context.RequestAborted).ConfigureAwait(false);
        if (deleted is null)
        {
            return Page("Busy", AdminPages.Busy(Csrf(context)), StatusCodes.Status409Conflict);
        }

        return Page(
            "Revisions pruned",
            AdminPages.Layout(Csrf(context), "Revisions pruned", $"<p class=\"notice\" role=\"status\">{Html(deleted)} old revision(s) deleted.</p><p><a href=\"/admin/catalog\">Back to the catalog</a></p>"));
    }

    private static async Task<IResult> ExportAsync(HttpContext context, AdminOperations operations)
    {
        var json = await operations.ExportCatalogAsync(context.RequestAborted).ConfigureAwait(false);
        if (json is null)
        {
            return Page("No catalog", AdminPages.Layout(Csrf(context), "Export", "<p class=\"error\" role=\"alert\">No catalog revision is active.</p>"), StatusCodes.Status404NotFound);
        }

        context.Response.Headers.ContentDisposition = "attachment; filename=\"catalog.json\"";
        return Results.Text(json, "application/json; charset=utf-8");
    }

    // --- audit ------------------------------------------------------------------------------------------------------

    private static async Task<IResult> AuditPageAsync(HttpContext context, AdminOperations operations)
    {
        var entries = await operations.RecentAuditAsync(100, context.RequestAborted).ConfigureAwait(false);
        return Page("Audit", AdminPages.Layout(Csrf(context), "Audit", AdminPages.Audit(entries)));
    }

    // --- helpers ----------------------------------------------------------------------------------------------------

    private static string Csrf(HttpContext context) =>
        context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context).RequestToken!;

    private static string Bound(string value) => value.Length > 128 ? value[..128] : value;

    private static IResult Back(string path, string notice) => Results.Redirect(path + "?done=" + Uri.EscapeDataString(notice));

    private static CatalogAdminResult Failure(string code) => new(CatalogAdminOutcome.Rejected, null, null, null, 0, [code]);

    private static IResult Result(HttpContext context, string operation, CatalogAdminResult? result) =>
        result is null
            ? Page("Busy", AdminPages.Busy(Csrf(context)), StatusCodes.Status409Conflict)
            : CatalogResultPage(Csrf(context), operation, result, ResultStatus(result));

    private static IResult CatalogResultPage(string csrf, string operation, CatalogAdminResult result, int status) =>
        Page(operation, AdminPages.Layout(csrf, operation, AdminPages.CatalogResult(csrf, result, operation)), status);

    private static int ResultStatus(CatalogAdminResult result) => result.Outcome switch
    {
        CatalogAdminOutcome.Activated or CatalogAdminOutcome.Valid or CatalogAdminOutcome.NothingToRecover => StatusCodes.Status200OK,
        CatalogAdminOutcome.SourceUnavailable or CatalogAdminOutcome.StoreUnavailable => StatusCodes.Status503ServiceUnavailable,
        CatalogAdminOutcome.NotFound => StatusCodes.Status404NotFound,
        _ => StatusCodes.Status422UnprocessableEntity,
    };

    private static async Task<string> ReadUtf8Async(IFormFile file, CancellationToken cancellationToken)
    {
        var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        await using var stream = file.OpenReadStream();
        using var reader = new StreamReader(stream, strict, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }
}
