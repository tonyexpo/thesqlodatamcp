using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TheSqlODataMcp.Core.Catalog;
using Xunit;
using static TheSqlODataMcp.IntegrationTests.Host.OAuthFlowTests;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-11 acceptance at the real host boundary: the protected backoffice rejects unauthorized, cross-site and expired
/// requests, validates uploads, recovers the last valid catalog and revokes OAuth access immediately.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed partial class AdminBackofficeTests
{
    private const string AdminToken = GatewayTestHost.AdminSecret;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private static readonly string[] AdminPostPaths =
    [
        "/admin/logout", "/admin/source/test", "/admin/oauth/revoke-authorization", "/admin/oauth/revoke-client",
        "/admin/oauth/delete-client", "/admin/oauth/revoke-all", "/admin/tokens/create", "/admin/tokens/revoke",
        "/admin/catalog/overlay", "/admin/catalog/refresh", "/admin/catalog/recover", "/admin/catalog/activate", "/admin/catalog/prune",
    ];

    private static readonly string[] AdminGetPaths =
    [
        "/admin", "/admin/", "/admin/oauth", "/admin/tokens", "/admin/catalog", "/admin/catalog/export", "/admin/audit",
    ];

    // --- exposure and authentication ------------------------------------------------------------------------------------

    [Fact]
    public async Task TheBackofficeDoesNotExistWithoutABootstrapToken()
    {
        await using var admin = await AdminFixture.StartAsync(token: string.Empty);

        foreach (var path in AdminGetPaths.Append("/admin/login").Append("/ADMIN/login"))
        {
            using var response = await admin.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var post = await admin.Client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["bootstrap_token"] = AdminToken }));
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    [Fact]
    public async Task EveryBackofficeRouteExceptSignInRequiresTheAdminPolicy()
    {
        await using var admin = await AdminFixture.StartAsync();
        var sources = admin.Fixture.Host.Services.GetServices<EndpointDataSource>();
        var routes = sources.SelectMany(static source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(static endpoint => endpoint.RoutePattern.RawText?.StartsWith("/admin", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();

        // Pinned inventory: a new backoffice route (and above all any raw-SQL or token-listing route) must be added here
        // deliberately.
        string[] expected =
        [
            "/admin/login", "/admin/login", "/admin/", "/admin/logout", "/admin/source/test", "/admin/oauth", "/admin/oauth/revoke-authorization",
            "/admin/oauth/revoke-client", "/admin/oauth/delete-client", "/admin/oauth/revoke-all", "/admin/tokens", "/admin/tokens/create",
            "/admin/tokens/revoke", "/admin/catalog", "/admin/catalog/overlay", "/admin/catalog/refresh", "/admin/catalog/recover",
            "/admin/catalog/activate", "/admin/catalog/prune", "/admin/catalog/export", "/admin/audit",
        ];
        Assert.Equal(
            expected.Order(StringComparer.Ordinal).ToArray(),
            routes.Select(static route => route.RoutePattern.RawText!).Order(StringComparer.Ordinal).ToArray());
        foreach (var route in routes)
        {
            var text = route.RoutePattern.RawText!;
            if (string.Equals(text, "/admin/login", StringComparison.OrdinalIgnoreCase))
            {
                Assert.NotNull(route.Metadata.GetMetadata<IAllowAnonymous>());
                continue;
            }

            var policies = route.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(static data => data.Policy).ToList();
            Assert.Contains("GatewayAdmin", policies);
            Assert.Null(route.Metadata.GetMetadata<IAllowAnonymous>());
        }
    }

    [Fact]
    public async Task AnonymousRequestsAreRedirectedOrRefusedAndTouchNothing()
    {
        await using var admin = await AdminFixture.StartAsync();

        foreach (var path in AdminGetPaths)
        {
            using var response = await admin.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/admin/login", response.Headers.Location?.OriginalString.Split('?')[0]);
        }

        foreach (var path in AdminPostPaths)
        {
            using var response = await admin.Client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Empty(await admin.AuditActionsAsync());
    }

    [Fact]
    public async Task SignInIssuesAHardenedShortSessionCookieAndHardenedPages()
    {
        await using var admin = await AdminFixture.StartAsync();

        using var login = await admin.Client.GetAsync("/admin/login");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        AssertHardenedPage(login);

        using var signedIn = await admin.SignInAsync();
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        var cookie = Assert.Single(signedIn.Headers.GetValues("Set-Cookie"), static value => value.StartsWith("TheSqlODataMcp.Admin=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/admin", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expires=", cookie, StringComparison.OrdinalIgnoreCase);

        using var dashboard = await admin.Client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        AssertHardenedPage(dashboard);
        var html = await dashboard.Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(AdminToken, html, StringComparison.Ordinal);
        Assert.Contains("Backoffice", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongEmptyAndOversizedTokensAreRefusedWithoutASession()
    {
        await using var admin = await AdminFixture.StartAsync();

        foreach (var attempt in new[] { "wrong-token-value", string.Empty, new string('x', 600), AdminToken + "x", AdminToken[..^1] })
        {
            using var response = await admin.PostLoginAsync(attempt);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.DoesNotContain("TheSqlODataMcp.Admin=", response.Headers.TryGetValues("Set-Cookie", out var cookies) ? string.Join(";", cookies) : string.Empty, StringComparison.Ordinal);
            Assert.Contains("Sign-in failed", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using var dashboard = await admin.Client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, dashboard.StatusCode);
    }

    [Fact]
    public async Task SignInWithoutAnAntiforgeryTokenIsRejected()
    {
        await using var admin = await AdminFixture.StartAsync();

        using var response = await admin.Client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["bootstrap_token"] = AdminToken }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var forged = await admin.Client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["bootstrap_token"] = AdminToken,
            ["__RequestVerificationToken"] = "forged-token",
        }));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        using var dashboard = await admin.Client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, dashboard.StatusCode);
    }

    [Fact]
    public async Task BruteForceSignInIsRateLimitedPerClient()
    {
        await using var admin = await AdminFixture.StartAsync();

        for (var i = 0; i < 5; i++)
        {
            using var response = await admin.PostLoginAsync("guess-" + i);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var limited = await admin.PostLoginAsync("guess-6");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        using var evenTheRightToken = await admin.PostLoginAsync(AdminToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, evenTheRightToken.StatusCode);
        // The five failures stand for one audit row: anonymous traffic cannot push real history out of the bounded table.
        Assert.Equal(1, (await admin.AuditActionsAsync()).Count(static action => action == "admin-login/failed"));
    }

    [Fact]
    public async Task FailedSignInsAreAuditedAtMostOncePerMinuteAndCarryTheirCount()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var admin = await AdminFixture.StartAsync(clock: clock);

        for (var i = 0; i < 3; i++)
        {
            using var failed = await admin.PostLoginAsync("guess-" + i);
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        Assert.Equal(1, (await admin.AuditActionsAsync()).Count(static action => action == "admin-login/failed"));

        // The guessed secrets never reach the log.
        Assert.DoesNotContain(admin.Fixture.Host.Logs.Everything, static line => line.Contains("guess-", StringComparison.Ordinal));

        // Every attempt is logged, even those the audit row does not stand alone for.
        Assert.Equal(3, admin.Fixture.Host.Logs.Messages.Count(static message => message.StartsWith("A backoffice sign-in failed", StringComparison.Ordinal)));

        clock.Advance(TimeSpan.FromSeconds(61));
        using var later = await admin.PostLoginAsync("guess-later");
        Assert.Equal(HttpStatusCode.Unauthorized, later.StatusCode);
        Assert.Equal(2, (await admin.AuditActionsAsync()).Count(static action => action == "admin-login/failed"));

        // The first row stands for one attempt; the pending two plus the new one are written by the second row.
        var attempts = await admin.AuditDetailsAsync("admin-login/failed");
        Assert.Equal(["1", "3"], attempts);
    }

    // --- sessions -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASessionExpiresAfterThirtyMinutesAndIsNeverExtended()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var admin = await AdminFixture.StartAsync(clock: clock);
        using var signedIn = await admin.SignInAsync();
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);

        clock.Advance(TimeSpan.FromMinutes(29));
        using (var stillValid = await admin.Client.GetAsync("/admin"))
        {
            Assert.Equal(HttpStatusCode.OK, stillValid.StatusCode);
        }

        // Activity inside the window does not slide the expiry: one more minute and a bit ends the session.
        clock.Advance(TimeSpan.FromMinutes(1.5));
        using (var expired = await admin.Client.GetAsync("/admin"))
        {
            Assert.Equal(HttpStatusCode.Redirect, expired.StatusCode);
            Assert.Equal("/admin/login", expired.Headers.Location?.OriginalString.Split('?')[0]);
        }

        using var expiredPost = await admin.Client.PostAsync("/admin/tokens/create", new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = "late" }));
        Assert.Equal(HttpStatusCode.Unauthorized, expiredPost.StatusCode);
        Assert.Empty((await admin.Fixture.AdminAsync(oauth => oauth.ListClientsAsync(CancellationToken.None))));
        Assert.DoesNotContain("approval-token-create", await admin.AuditActionsAsync());
    }

    [Fact]
    public async Task LogoutEndsTheSessionEvenIfTheCookieIsReplayed()
    {
        await using var admin = await AdminFixture.StartAsync();
        using var signedIn = await admin.SignInAsync();
        var cookie = AdminFixture.CookieHeader(signedIn);

        using (var replay = AdminFixture.NewCookieRequest("/admin", cookie))
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.Client.SendAsync(replay)).StatusCode);
        }

        using var logout = await admin.PostAsync("/admin/logout", []);
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);

        using var stolen = AdminFixture.NewCookieRequest("/admin", cookie);
        using var response = await admin.Client.SendAsync(stolen);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/login", response.Headers.Location?.OriginalString.Split('?')[0]);
    }

    [Fact]
    public async Task ARestartInvalidatesEverySession()
    {
        using var directory = new OAuthDirectory();
        string cookie;
        await using (var first = await AdminFixture.StartAsync(directory: directory))
        {
            using var signedIn = await first.SignInAsync();
            cookie = AdminFixture.CookieHeader(signedIn);
        }

        await using var second = await AdminFixture.StartAsync(directory: directory);
        using var request = AdminFixture.NewCookieRequest("/admin", cookie);
        using var response = await second.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task AnOAuthBearerTokenNeverOpensTheBackofficeAndTheAdminCookieNeverCallsTheDataApi()
    {
        await using var admin = await AdminFixture.StartAsync();
        var (_, access, _) = await admin.Fixture.SignInAsync();

        using (var bearer = new HttpRequestMessage(HttpMethod.Get, "/admin"))
        {
            bearer.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var response = await admin.Client.SendAsync(bearer);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        }

        using (var bearerPost = new HttpRequestMessage(HttpMethod.Post, "/admin/oauth/revoke-all"))
        {
            bearerPost.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var response = await admin.Client.SendAsync(bearerPost);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, await admin.Fixture.CallApiAsync(access));

        using var signedIn = await admin.SignInAsync();
        var cookie = AdminFixture.CookieHeader(signedIn);
        using var api = AdminFixture.NewCookieRequest("/api/v1/catalog", cookie);
        using var apiResponse = await admin.Client.SendAsync(api);
        Assert.Equal(HttpStatusCode.Unauthorized, apiResponse.StatusCode);
    }

    // --- CSRF ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EveryStateChangingPostNeedsAValidAntiforgeryToken()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();
        var created = await admin.Fixture.CreateApprovalTokenAsync();

        foreach (var path in AdminPostPaths.Where(static path => path != "/admin/catalog/overlay"))
        {
            using var missing = await admin.Client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = created.Id.ToString("D"), ["name"] = "x" }));
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            Assert.Contains("Request expired", await missing.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            using var wrong = await admin.Client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["id"] = created.Id.ToString("D"),
                ["__RequestVerificationToken"] = "CfDJ8-forged",
            }));
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }

        using var upload = new MultipartFormDataContent { { new StringContent("activate"), "mode" } };
        using var uploadResponse = await admin.Client.PostAsync("/admin/catalog/overlay", upload);
        Assert.Equal(HttpStatusCode.BadRequest, uploadResponse.StatusCode);

        // Nothing happened: the token is still usable, still logged in, and nothing was audited as an action.
        Assert.True((await admin.Fixture.AdminAsync(_ => Task.FromResult(true))));
        var audit = await admin.AuditActionsAsync();
        Assert.DoesNotContain("approval-token-revoke", audit);
        Assert.DoesNotContain("oauth-revoke-all", audit);
        Assert.DoesNotContain("admin-logout", audit);
        using var dashboard = await admin.Client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
    }

    [Fact]
    public async Task ATokenFromAnotherSessionOfTheSameHostCannotDriveThisSession()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();

        // A second browser of the same host (same key ring, its own cookie jar) signs in and obtains a valid token.
        using var other = admin.Fixture.Host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://gateway.test"),
            HandleCookies = true,
        });
        var loginPage = await other.GetStringAsync("/admin/login");
        var loginCsrf = WebUtility.HtmlDecode(CsrfField().Match(loginPage).Groups["value"].Value);
        using var otherLogin = await other.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = loginCsrf,
            ["bootstrap_token"] = AdminToken,
        }));
        Assert.Equal(HttpStatusCode.Redirect, otherLogin.StatusCode);
        var foreign = WebUtility.HtmlDecode(CsrfField().Match(await other.GetStringAsync("/admin")).Groups["value"].Value);

        // The foreign token is valid in its own session ...
        using (var own = await other.PostAsync("/admin/oauth/revoke-all", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = foreign })))
        {
            Assert.Equal(HttpStatusCode.Redirect, own.StatusCode);
        }

        // ... and useless in this one.
        using var response = await admin.PostRawAsync("/admin/oauth/revoke-all", new Dictionary<string, string> { ["__RequestVerificationToken"] = foreign });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task OversizedFormBodiesAreRejectedBeforeAnyAction()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();
        var csrf = await admin.CsrfAsync("/admin");

        using var response = await admin.PostRawAsync("/admin/tokens/create", new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["name"] = new string('a', 40_000),
        });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(0, await admin.ApprovalTokenCountAsync());
    }

    [Fact]
    public async Task AnOverlongFormAnswers400OnEveryAnonymousPostInsteadOfAnUnhandledException()
    {
        await using var admin = await AdminFixture.StartAsync();
        var huge = new Dictionary<string, string> { ["value"] = new string('a', 40_000) };

        foreach (var path in new[] { "/connect/token", "/connect/authorize", "/connect/revocation", "/admin/login", "/api/v1/query" })
        {
            using var response = await admin.Client.PostAsync(path, new FormUrlEncodedContent(huge));
            // The backoffice caps its own bodies and says so (413); every other anonymous post never reads the form before it is
            // authorized or refused (OAuth endpoints answer 400, the API 401, an access token in the form body no longer counts), and none of them is an unhandled exception.
            var expected = path switch
            {
                "/admin/login" => HttpStatusCode.RequestEntityTooLarge,
                "/api/v1/query" => HttpStatusCode.Unauthorized,
                _ => HttpStatusCode.BadRequest,
            };
            Assert.True(response.StatusCode == expected, path + " " + response.StatusCode);
        }

        // The host keeps serving after the rejected requests.
        using var ready = await admin.Client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
    }

    // --- approval tokens and revocation -------------------------------------------------------------------------------

    [Fact]
    public async Task ApprovalTokensAreShownOnceAndNeverListed()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();

        using var created = await admin.PostAsync("/admin/tokens/create", new() { ["name"] = "Claude desktop", ["days"] = "30" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var html = await created.Content.ReadAsStringAsync();
        var secret = SecretPattern().Match(html).Groups["secret"].Value;
        Assert.StartsWith("atk_", secret, StringComparison.Ordinal);
        Assert.Equal(47, secret.Length);

        var listing = await admin.GetHtmlAsync("/admin/tokens");
        Assert.Contains("Claude desktop", listing, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, listing, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, await admin.GetHtmlAsync("/admin"), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, await admin.GetHtmlAsync("/admin/audit"), StringComparison.Ordinal);

        // The secret really works for the OAuth approval step, and the store kept only a hash of it.
        var (_, access, _) = await admin.Fixture.SignInAsync(secret);
        Assert.Equal(HttpStatusCode.OK, await admin.Fixture.CallApiAsync(access));
        Assert.DoesNotContain(secret, await admin.DumpDatabaseAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidApprovalTokenFormsAreRefusedWithoutCreatingAnything()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();

        foreach (var form in new[]
        {
            new Dictionary<string, string> { ["name"] = string.Empty },
            new Dictionary<string, string> { ["name"] = "line\nbreak" },
            new Dictionary<string, string> { ["name"] = new string('n', 101) },
            new Dictionary<string, string> { ["name"] = "ok", ["days"] = "0" },
            new Dictionary<string, string> { ["name"] = "ok", ["days"] = "366" },
            new Dictionary<string, string> { ["name"] = "ok", ["days"] = "-5" },
            new Dictionary<string, string> { ["name"] = "ok", ["days"] = "abc" },
        })
        {
            using var response = await admin.PostAsync("/admin/tokens/create", form);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Equal(0, await admin.ApprovalTokenCountAsync());
    }

    [Fact]
    public async Task HostileNamesAreEncodedEverywhere()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();
        const string Hostile = "<script>alert(1)</script>\"'&";

        using var created = await admin.PostAsync("/admin/tokens/create", new() { ["name"] = Hostile });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        foreach (var path in new[] { "/admin/tokens", "/admin/audit" })
        {
            var html = await admin.GetHtmlAsync(path);
            Assert.DoesNotContain("<script>alert", html, StringComparison.Ordinal);
        }

        var tokens = await admin.GetHtmlAsync("/admin/tokens");
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", tokens, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnonymouslyRegisteredClientNamesAreEncodedOnTheOAuthPage()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();
        const string Hostile = "<img src=x onerror=alert(1)>\"'&<b>";
        var clientId = await admin.Fixture.RegisterNamedAsync(Hostile, "http://127.0.0.1:8123/callback");
        var approval = await admin.Fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        await admin.Fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret);

        var html = await admin.GetHtmlAsync("/admin/oauth");

        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html, StringComparison.Ordinal);
        Assert.Contains("&amp;", html, StringComparison.Ordinal);
        Assert.Contains("&quot;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("onerror=alert(1)>\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RevokingAnUnknownClientIsReportedAsNotFoundAndAuditedAsFailed()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();

        using var response = await admin.PostAsync("/admin/oauth/revoke-client", new() { ["id"] = "does-not-exist" });

        Assert.Contains("done=not-found", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Contains("oauth-revoke-client/failed", await admin.AuditActionsAsync());
        Assert.DoesNotContain("oauth-revoke-client/succeeded", await admin.AuditActionsAsync());
    }

    [Fact]
    public async Task RevokingAnApprovalTokenDeniesItsOAuthSessionsOnTheNextRequest()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();

        var approval = await admin.Fixture.CreateApprovalTokenAsync();
        var (clientId, access, refresh) = await admin.Fixture.SignInAsync(approval.Secret);
        var other = await admin.Fixture.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, await admin.Fixture.CallApiAsync(access));
        Assert.Equal(HttpStatusCode.OK, await admin.Fixture.CallApiAsync(other.Access));

        using var revoked = await admin.PostAsync("/admin/tokens/revoke", new() { ["id"] = approval.Id.ToString("D") });
        Assert.Equal(HttpStatusCode.Redirect, revoked.StatusCode);
        Assert.Contains("done=token-revoked", revoked.Headers.Location!.OriginalString, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Unauthorized, await admin.Fixture.CallApiAsync(access));
        using (var refreshed = await admin.Fixture.RefreshAsync(clientId, refresh))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refreshed.StatusCode);
        }

        // Another approval token's session is untouched, and the revoked secret cannot approve anything new.
        Assert.Equal(HttpStatusCode.OK, await admin.Fixture.CallApiAsync(other.Access));
        var outcome = await admin.Fixture.TryAuthorizeAsync(clientId, Pkce.Create().Challenge, approval.Secret);
        Assert.Null(outcome.Code);
        var audit = await admin.AuditActionsAsync();
        Assert.Contains("approval-token-revoke/succeeded", audit);
    }

    [Fact]
    public async Task RevokingAnAuthorizationAClientOrEverySessionTakesEffectImmediately()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();

        var first = await admin.Fixture.SignInAsync();
        var second = await admin.Fixture.SignInAsync();
        var third = await admin.Fixture.SignInAsync();

        var oauthPage = await admin.GetHtmlAsync("/admin/oauth");
        Assert.DoesNotContain(first.Access, oauthPage, StringComparison.Ordinal);
        Assert.DoesNotContain(first.Refresh, oauthPage, StringComparison.Ordinal);
        Assert.Contains("Test client", oauthPage, StringComparison.Ordinal);

        var authorizationId = await admin.Fixture.AuthorizationIdOfAsync(first.ClientId);
        using (var response = await admin.PostAsync("/admin/oauth/revoke-authorization", new() { ["id"] = authorizationId }))
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await admin.Fixture.CallApiAsync(first.Access));
        Assert.Equal(HttpStatusCode.OK, await admin.Fixture.CallApiAsync(second.Access));

        var secondApplication = await admin.Fixture.ApplicationIdAsync(second.ClientId);
        using (var response = await admin.PostAsync("/admin/oauth/revoke-client", new() { ["id"] = secondApplication }))
        {
            Assert.Contains("done=client-revoked", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await admin.Fixture.CallApiAsync(second.Access));
        Assert.Equal(HttpStatusCode.OK, await admin.Fixture.CallApiAsync(third.Access));

        using (var all = await admin.PostAsync("/admin/oauth/revoke-all", []))
        {
            Assert.Contains("done=sessions-revoked", all.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await admin.Fixture.CallApiAsync(third.Access));
        var audit = await admin.AuditActionsAsync();
        Assert.Contains("oauth-revoke-authorization/succeeded", audit);
        Assert.Contains("oauth-revoke-client/succeeded", audit);
        Assert.Contains("oauth-revoke-all/succeeded", audit);
    }

    [Fact]
    public async Task DeletingAClientRemovesItAndItsSessions()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();
        var session = await admin.Fixture.SignInAsync();
        var applicationId = await admin.Fixture.ApplicationIdAsync(session.ClientId);

        using (var response = await admin.PostAsync("/admin/oauth/delete-client", new() { ["id"] = applicationId }))
        {
            Assert.Contains("done=client-deleted", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await admin.Fixture.CallApiAsync(session.Access));
        Assert.DoesNotContain("Test client", await admin.GetHtmlAsync("/admin/oauth"), StringComparison.Ordinal);
        using var again = await admin.PostAsync("/admin/oauth/delete-client", new() { ["id"] = applicationId });
        Assert.Contains("done=not-found", again.Headers.Location!.OriginalString, StringComparison.Ordinal);
    }

    // --- catalog ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ValidatingAnOverlayChangesNothingAndActivatingItChangesWhatIsServed()
    {
        await using var admin = await AdminFixture.StartAsync(source: new FakeCatalogSource(TestCatalogWithHidden.Create()));
        await admin.SignInAndAssertAsync();
        var baseline = await admin.RevisionCountAsync();
        var before = await admin.ReadyAsync();
        Assert.Equal(3, before.Entities);

        using (var validated = await admin.UploadAsync("validate", TestCatalogWithHidden.HideSecretsOverlay))
        {
            Assert.Equal(HttpStatusCode.OK, validated.StatusCode);
            var html = await validated.Content.ReadAsStringAsync();
            Assert.Contains("Nothing was stored", html, StringComparison.Ordinal);
            Assert.Contains("2 exposed entities", html, StringComparison.Ordinal);
        }

        var unchanged = await admin.ReadyAsync();
        Assert.Equal(before, unchanged);
        Assert.Equal(baseline, await admin.RevisionCountAsync());
        Assert.Contains("Secrets", await admin.ApiCatalogAsync(), StringComparison.Ordinal);

        using (var activated = await admin.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay))
        {
            Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
            Assert.Contains("the revision is active and served", await activated.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var after = await admin.ReadyAsync();
        Assert.Equal(2, after.Entities);
        Assert.True(after.Revision > before.Revision);
        Assert.DoesNotContain("Secrets", await admin.ApiCatalogAsync(), StringComparison.Ordinal);
        Assert.Equal(baseline + 1, await admin.RevisionCountAsync());
        Assert.Contains("catalog-activate/succeeded", await admin.AuditActionsAsync());
    }

    [Theory]
    [InlineData("not an overlay at all", "overlay.frontMatterMissing")]
    [InlineData("---\ncatalogVersion: \"1.0\"\nentities:\n  - source: \"sales.Nope\"\n    exposed: false\n---\n# x\n", "overlay.")]
    [InlineData("---\n: : :\n  - [\n---\n", "overlay.")]
    [InlineData("---\ncatalogVersion: \"1.0\"\nrawSql: \"select 1\"\n---\n", "overlay.")]
    public async Task InvalidOverlaysAreRejectedAndTheLastValidCatalogKeepsServing(string overlay, string expectedCodePrefix)
    {
        await using var admin = await AdminFixture.StartAsync(source: new FakeCatalogSource(TestCatalogWithHidden.Create()));
        await admin.SignInAndAssertAsync();
        var baseline = await admin.RevisionCountAsync();
        var before = await admin.ReadyAsync();

        foreach (var mode in new[] { "validate", "activate" })
        {
            using var response = await admin.UploadAsync(mode, overlay);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains(expectedCodePrefix, html, StringComparison.Ordinal);
            Assert.Contains("rejected, the active revision is unchanged", html, StringComparison.Ordinal);
            Assert.DoesNotContain("select 1", html, StringComparison.Ordinal);
        }

        Assert.Equal(before, await admin.ReadyAsync());
        Assert.Contains("Secrets", await admin.ApiCatalogAsync(), StringComparison.Ordinal);
        Assert.Equal(baseline, await admin.RevisionCountAsync());
        Assert.Contains("catalog-activate/failed", await admin.AuditActionsAsync());
    }

    [Fact]
    public async Task UploadsThatAreMissingNotTextOrTooLargeAreRefusedBeforeParsing()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();
        var baseline = await admin.RevisionCountAsync();
        var before = await admin.ReadyAsync();

        using (var missing = await admin.UploadAsync("activate", markdown: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            Assert.Contains("catalog.uploadMissing", await missing.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var binary = await admin.UploadAsync("activate", markdownBytes: [0xc3, 0x28, 0xa0, 0xa1, 0xe2, 0x28, 0xa1]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, binary.StatusCode);
            Assert.Contains("catalog.uploadNotText", await binary.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var large = await admin.UploadAsync("activate", markdownBytes: new byte[9 * 1024 * 1024 + 1]))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
            Assert.Contains("catalog.uploadTooLarge", await large.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var huge = await admin.UploadAsync("activate", markdownBytes: new byte[15 * 1024 * 1024]))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
        }

        using (var bigYaml = await admin.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay, yamlBytes: new byte[5 * 1024 * 1024]))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, bigYaml.StatusCode);
        }

        Assert.Equal(before, await admin.ReadyAsync());
        Assert.Equal(baseline, await admin.RevisionCountAsync());
    }

    [Fact]
    public async Task RefreshRebuildsFromTheSourceAndKeepsTheUploadedOverlay()
    {
        var source = new MutableSource(TestCatalogWithHidden.Create());
        await using var admin = await AdminFixture.StartAsync(source: source);
        await admin.SignInAndAssertAsync();
        using (var activated = await admin.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay))
        {
            Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        }

        var before = await admin.ReadyAsync();
        Assert.Equal(2, before.Entities);

        source.Catalog = TestCatalogWithHidden.CreateWithExtraTable("Invoices");
        using var refreshed = await admin.PostAsync("/admin/catalog/refresh", []);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        var after = await admin.ReadyAsync();
        Assert.True(after.Revision > before.Revision);
        Assert.Equal(3, after.Entities);
        var api = await admin.ApiCatalogAsync();
        Assert.Contains("Invoices", api, StringComparison.Ordinal);
        Assert.DoesNotContain("Secrets", api, StringComparison.Ordinal);
        Assert.Contains("catalog-refresh/succeeded", await admin.AuditActionsAsync());
    }

    [Fact]
    public async Task ARefreshWhileTheSourceIsDownKeepsServingTheLastValidCatalog()
    {
        var source = new MutableSource(TestCatalog.Create());
        await using var admin = await AdminFixture.StartAsync(source: source);
        await admin.SignInAndAssertAsync();
        var before = await admin.ReadyAsync();

        source.Failure = new CatalogSourceUnavailableException("Server=secret-host;Password=hunter2 refused the connection");
        using var refreshed = await admin.PostAsync("/admin/catalog/refresh", []);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refreshed.StatusCode);
        var html = await refreshed.Content.ReadAsStringAsync();
        Assert.Contains("source.unavailable", html, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", html, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-host", html, StringComparison.Ordinal);

        Assert.Equal(before, await admin.ReadyAsync());
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task APermanentSourceRejectionIsReportedWithAnActionableReasonAndRecoversThroughRefresh()
    {
        var source = new MutableSource(TestCatalog.Create())
        {
            Failure = new CatalogSourceUnavailableException("login failed for user 'gateway'", null, CatalogSourceUnavailableException.LoginFailedCode, isPermanent: true),
        };
        await using var admin = await AdminFixture.StartAsync(source: source, waitForReady: false);
        var reason = await GatewayTestHttp.WaitForReasonAsync(admin.Client, "source-login-failed", Limit);
        Assert.Equal("not-ready", reason.GetProperty("status").GetString());

        // A rejected login may be a database that is still recovering, so startup retries a bounded number of times
        // (three attempts one second apart) and then stops: no hot loop and no endless retry.
        var deadline = DateTime.UtcNow + Limit;
        while (source.Attempts < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.Equal(3, source.Attempts);
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        Assert.Equal(3, source.Attempts);

        await admin.SignInAndAssertAsync();
        using (var test = await admin.PostAsync("/admin/source/test", []))
        {
            var html = await test.Content.ReadAsStringAsync();
            Assert.Contains("source.loginFailed", html, StringComparison.Ordinal);
            Assert.Contains("permanent until an operator fixes", html, StringComparison.Ordinal);
            Assert.DoesNotContain("login failed for user", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("&#x27;gateway&#x27;", html, StringComparison.Ordinal);
        }

        using (var failedRefresh = await admin.PostAsync("/admin/catalog/refresh", []))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, failedRefresh.StatusCode);
        }

        source.Failure = null;
        using var refreshed = await admin.PostAsync("/admin/catalog/refresh", []);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var ready = await admin.ReadyAsync();
        Assert.True(ready.Entities > 0);
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task TheSourceTestReportsOnlyAStableCode()
    {
        var source = new MutableSource(TestCatalog.Create());
        await using var admin = await AdminFixture.StartAsync(source: source);
        await admin.SignInAndAssertAsync();

        using (var ok = await admin.PostAsync("/admin/source/test", []))
        {
            var html = await ok.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Contains("source.ok", html, StringComparison.Ordinal);
        }

        source.Failure = new CatalogSourceUnavailableException("Server=secret-host,1433;User Id=sa;Password=hunter2");
        using var down = await admin.PostAsync("/admin/source/test", []);
        var failure = await down.Content.ReadAsStringAsync();
        Assert.Contains("source.unavailable", failure, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", failure, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-host", failure, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", string.Join("\n", admin.Fixture.Host.Logs.Messages), StringComparison.Ordinal);
        var audit = await admin.GetHtmlAsync("/admin/audit");
        Assert.DoesNotContain("hunter2", audit, StringComparison.Ordinal);
        Assert.Contains("source-test", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AConcurrentHeavyOperationIsRefusedWithoutBlockingTheBackoffice()
    {
        var gate = new TaskCompletionSource<TechnicalCatalog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new MutableSource(TestCatalog.Create());
        await using var admin = await AdminFixture.StartAsync(source: source);
        await admin.SignInAndAssertAsync();

        source.Gate = gate;
        var slow = admin.PostAsync("/admin/catalog/refresh", []);
        await source.WaitForBlockedCallAsync(Limit);

        using (var concurrent = await admin.PostAsync("/admin/source/test", []))
        {
            Assert.Equal(HttpStatusCode.Conflict, concurrent.StatusCode);
        }

        using (var page = await admin.Client.GetAsync("/admin/catalog"))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }

        gate.SetResult(TestCatalog.Create());
        using var finished = await slow;
        Assert.Equal(HttpStatusCode.OK, finished.StatusCode);
        using var after = await admin.PostAsync("/admin/source/test", []);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task RecoverReplacesACorruptActiveRevisionWithTheNewestValidOneWithoutARestart()
    {
        await using var admin = await AdminFixture.StartAsync(source: new FakeCatalogSource(TestCatalogWithHidden.Create()));
        await admin.SignInAndAssertAsync();
        var original = await admin.ReadyAsync();
        using (var activated = await admin.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay))
        {
            Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        }

        var active = await admin.ReadyAsync();
        using (var healthy = await admin.PostAsync("/admin/catalog/recover", []))
        {
            Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);
            Assert.Contains("nothing to recover", await healthy.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(active, await admin.ReadyAsync());

        await admin.CorruptRevisionAsync(active.Revision);
        using var recovered = await admin.PostAsync("/admin/catalog/recover", []);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var after = await admin.ReadyAsync();
        Assert.Equal(original.Revision, after.Revision);
        Assert.Equal(3, after.Entities);
        Assert.Contains("catalog-recover/succeeded", await admin.AuditActionsAsync());
    }

    [Fact]
    public async Task ACorruptActiveRevisionAtStartupLeavesTheGatewayNotReadyUntilTheBackofficeRecoversIt()
    {
        using var directory = new OAuthDirectory();
        long goodRevision;
        await using (var first = await AdminFixture.StartAsync(directory: directory, source: new FakeCatalogSource(TestCatalogWithHidden.Create())))
        {
            await first.SignInAndAssertAsync();
            goodRevision = (await first.ReadyAsync()).Revision;
            using var activated = await first.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay);
            Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
            await first.CorruptRevisionAsync((await first.ReadyAsync()).Revision);
        }

        await using var admin = await AdminFixture.StartAsync(directory: directory, source: new FakeCatalogSource(TestCatalogWithHidden.Create()), mode: "Disabled", waitForReady: false);
        await GatewayTestHttp.WaitForReasonAsync(admin.Client, "catalog-invalid", Limit);

        await admin.SignInAndAssertAsync();
        using var recovered = await admin.PostAsync("/admin/catalog/recover", []);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var ready = await admin.ReadyAsync();
        Assert.Equal(goodRevision, ready.Revision);
        Assert.Equal(HttpStatusCode.OK, await admin.ApiStatusAsync());
    }

    [Fact]
    public async Task RollbackActivatesAnEarlierValidRevisionAndRefusesFailedOrMissingOnes()
    {
        await using var admin = await AdminFixture.StartAsync(source: new FakeCatalogSource(TestCatalogWithHidden.Create()));
        await admin.SignInAndAssertAsync();
        var original = await admin.ReadyAsync();
        using (var activated = await admin.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay))
        {
            Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        }

        Assert.Equal(2, (await admin.ReadyAsync()).Entities);

        using (var rollback = await admin.PostAsync("/admin/catalog/activate", new() { ["revision"] = original.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) }))
        {
            Assert.Equal(HttpStatusCode.OK, rollback.StatusCode);
        }

        var after = await admin.ReadyAsync();
        Assert.Equal(original.Revision, after.Revision);
        Assert.Equal(3, after.Entities);
        Assert.Contains("Secrets", await admin.ApiCatalogAsync(), StringComparison.Ordinal);

        using (var missing = await admin.PostAsync("/admin/catalog/activate", new() { ["revision"] = "9999" }))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var junk = await admin.PostAsync("/admin/catalog/activate", new() { ["revision"] = "1; DROP TABLE CatalogRevisions" }))
        {
            Assert.Contains("done=not-found", junk.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }

        Assert.Equal(original.Revision, (await admin.ReadyAsync()).Revision);
    }

    [Fact]
    public async Task AnUploadedOverlaySurvivesARestartAndNeverReExposesWhatWasHidden()
    {
        using var directory = new OAuthDirectory();
        long activeRevision;
        await using (var first = await AdminFixture.StartAsync(directory: directory, source: new FakeCatalogSource(TestCatalogWithHidden.Create())))
        {
            await first.SignInAndAssertAsync();
            using var activated = await first.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay);
            Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
            activeRevision = (await first.ReadyAsync()).Revision;
        }

        // Default bootstrap mode (ImportIfChanged) and no bootstrap files: the stored overlay is still in force.
        await using var second = await AdminFixture.StartAsync(directory: directory, source: new FakeCatalogSource(TestCatalogWithHidden.Create()), mode: "ImportIfChanged");
        var ready = await second.ReadyAsync();
        Assert.Equal(2, ready.Entities);
        Assert.Equal(activeRevision, ready.Revision);
        Assert.DoesNotContain("Secrets", await second.ApiCatalogAsync(), StringComparison.Ordinal);
        await second.SignInAndAssertAsync();
        Assert.Contains("In force: uploaded", await second.GetHtmlAsync("/admin/catalog"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABackofficeActivationIsNeverOverwrittenByTheStartupRetryLoop()
    {
        using var directory = new OAuthDirectory();
        await using (var first = await AdminFixture.StartAsync(directory: directory, source: new FakeCatalogSource(TestCatalog.Create())))
        {
            Assert.Equal(1, (await first.ReadyAsync()).Entities);
        }

        var source = new MutableSource(TestCatalog.Create()) { Failure = new CatalogSourceUnavailableException("down") };
        await using var admin = await AdminFixture.StartAsync(directory: directory, source: source, waitForReady: false);
        await GatewayTestHttp.WaitForReasonAsync(admin.Client, "source-unavailable", Limit);

        await admin.SignInAndAssertAsync();
        using (var recovered = await admin.PostAsync("/admin/catalog/recover", []))
        {
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
            Assert.Contains("is being served", await recovered.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/health/ready")).StatusCode);

        // The startup loop (one second between attempts) must not flip readiness back, now or when the source returns.
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/health/ready")).StatusCode);
        var attempts = source.Attempts;
        source.Failure = null;
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Equal(attempts, source.Attempts);
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task TheExportIsTheCanonicalMergedCatalogOfTheActiveRevision()
    {
        await using var admin = await AdminFixture.StartAsync(source: new FakeCatalogSource(TestCatalogWithHidden.Create()));
        await admin.SignInAndAssertAsync();
        using (var activated = await admin.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay))
        {
            Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        }

        using var export = await admin.Client.GetAsync("/admin/catalog/export");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Equal("application/json", export.Content.Headers.ContentType?.MediaType);
        Assert.Contains("attachment", export.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
        Assert.Equal("no-store", export.Headers.CacheControl?.ToString());
        var body = await export.Content.ReadAsStringAsync();
        Assert.Equal(await admin.ActiveMergedJsonAsync(), body);
        using var document = JsonDocument.Parse(body);
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        Assert.Contains("catalog-export/succeeded", await admin.AuditActionsAsync());
    }

    [Fact]
    public async Task PruningNeverRemovesTheActiveRevision()
    {
        await using var admin = await AdminFixture.StartAsync();
        await admin.SignInAndAssertAsync();
        var baseline = await admin.RevisionCountAsync();
        for (var i = 0; i < 4; i++)
        {
            using var refreshed = await admin.PostAsync("/admin/catalog/refresh", []);
            Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        }

        Assert.Equal(baseline + 4, await admin.RevisionCountAsync());
        using var pruned = await admin.PostAsync("/admin/catalog/prune", []);
        Assert.Equal(HttpStatusCode.OK, pruned.StatusCode);
        Assert.Contains("0 old revision(s) deleted", await pruned.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(baseline + 4, await admin.RevisionCountAsync());
        Assert.Equal(HttpStatusCode.OK, await admin.ApiStatusAsync());
    }

    // --- audit and hygiene --------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheAuditRecordsEveryActionWithoutSecretsOrFileContent()
    {
        await using var admin = await AdminFixture.StartAsync(source: new FakeCatalogSource(TestCatalogWithHidden.Create()));
        await admin.SignInAndAssertAsync();
        using var created = await admin.PostAsync("/admin/tokens/create", new() { ["name"] = "audited" });
        var secret = SecretPattern().Match(await created.Content.ReadAsStringAsync()).Groups["secret"].Value;
        using var uploaded = await admin.UploadAsync("activate", TestCatalogWithHidden.HideSecretsOverlay);
        using var test = await admin.PostAsync("/admin/source/test", []);
        using var revokeAll = await admin.PostAsync("/admin/oauth/revoke-all", []);

        var audit = await admin.GetHtmlAsync("/admin/audit");
        foreach (var expected in new[] { "admin-login", "approval-token-create", "catalog-activate", "source-test", "oauth-revoke-all" })
        {
            Assert.Contains(expected, audit, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(secret, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(AdminToken, audit, StringComparison.Ordinal);
        Assert.DoesNotContain("Internal narrative", audit, StringComparison.Ordinal);
        Assert.DoesNotContain(GatewayTestHost.SourceSecret, audit, StringComparison.Ordinal);

        var dump = await admin.DumpDatabaseAsync();
        Assert.DoesNotContain(AdminToken, dump, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, dump, StringComparison.Ordinal);
        var logs = string.Join("\n", admin.Fixture.Host.Logs.Messages);
        Assert.DoesNotContain(AdminToken, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, logs, StringComparison.Ordinal);
        Assert.DoesNotContain("CONNECTION-SECRET", logs, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSessionRegistryCapsLiveSessionsEvictsTheOldestAndHonoursExpiry()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var registry = new TheSqlODataMcp.Web.Hosting.Admin.AdminSessionRegistry(clock);
        var ids = new List<string>();
        for (var i = 0; i < 11; i++)
        {
            ids.Add(registry.Create().Id);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.False(registry.IsValid(ids[0]));
        Assert.All(ids.Skip(1), id => Assert.True(registry.IsValid(id)));
        Assert.False(registry.IsValid(null));
        Assert.False(registry.IsValid("unknown"));

        registry.End(ids[1]);
        Assert.False(registry.IsValid(ids[1]));

        clock.Advance(TimeSpan.FromMinutes(TheSqlODataMcp.Web.Hosting.Admin.AdminAccess.SessionMinutes));
        Assert.All(ids, id => Assert.False(registry.IsValid(id)));
    }

    // --- helpers ------------------------------------------------------------------------------------------------------

    private static void AssertHardenedPage(HttpResponseMessage response)
    {
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'none'", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src", policy, StringComparison.Ordinal);
    }

    [GeneratedRegex("<input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"(?<value>[^\"]*)\">")]
    private static partial Regex CsrfField();

    [GeneratedRegex("id=\"secret\">(?<secret>atk_[A-Za-z0-9_-]+)</p>")]
    private static partial Regex SecretPattern();

    private sealed record ReadyState(long Revision, int Entities);

    private sealed class MutableSource(TechnicalCatalog catalog) : ITechnicalCatalogSource
    {
        private int attempts;
        private readonly TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TechnicalCatalog Catalog { get; set; } = catalog;

        public Exception? Failure { get; set; }

        public TaskCompletionSource<TechnicalCatalog>? Gate { get; set; }

        public int Attempts => Volatile.Read(ref attempts);

        public Task WaitForBlockedCallAsync(TimeSpan timeout) => blocked.Task.WaitAsync(timeout);

        public async Task<TechnicalCatalog> IntrospectAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref attempts);
            if (Failure is { } failure)
            {
                throw failure;
            }

            if (Gate is { } gate)
            {
                blocked.TrySetResult();
                return await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return Catalog;
        }
    }

    private sealed class AdminFixture : IAsyncDisposable
    {
        private readonly OAuthDirectory? ownedDirectory;
        private readonly string databasePath;

        private AdminFixture(OAuthFixture fixture, OAuthDirectory? ownedDirectory, string databasePath)
        {
            Fixture = fixture;
            this.ownedDirectory = ownedDirectory;
            this.databasePath = databasePath;
        }

        public OAuthFixture Fixture { get; }

        public HttpClient Client => Fixture.Client;

        public static async Task<AdminFixture> StartAsync(
            string? token = AdminToken,
            ITechnicalCatalogSource? source = null,
            MutableTimeProvider? clock = null,
            OAuthDirectory? directory = null,
            string? mode = null,
            bool waitForReady = true)
        {
            var owned = directory is null ? new OAuthDirectory() : null;
            var used = directory ?? owned!;
            var fixture = await OAuthFixture.StartAsync(
                used,
                settings =>
                {
                    settings["Admin:BootstrapToken"] = token;
                    if (mode is not null)
                    {
                        settings["Catalog:BootstrapMode"] = mode;
                    }
                },
                owned: false,
                services: services =>
                {
                    if (source is not null)
                    {
                        services.RemoveAll<ITechnicalCatalogSource>();
                        services.AddSingleton(source);
                    }

                    if (clock is not null)
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton<TimeProvider>(clock);
                    }
                },
                waitForReady: waitForReady);
            return new AdminFixture(fixture, owned, used.DatabasePath);
        }

        public async ValueTask DisposeAsync()
        {
            await Fixture.DisposeAsync();
            ownedDirectory?.Dispose();
        }

        public static string CookieHeader(HttpResponseMessage signedIn)
        {
            var set = signedIn.Headers.GetValues("Set-Cookie").Single(static value => value.StartsWith("TheSqlODataMcp.Admin=", StringComparison.Ordinal));
            return set.Split(';')[0];
        }

        public static HttpRequestMessage NewCookieRequest(string path, string cookie)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", cookie);
            return request;
        }

        public async Task<string> CsrfAsync(string page)
        {
            var html = await GetHtmlAsync(page);
            var match = CsrfField().Match(html);
            Assert.True(match.Success, "The page must carry an antiforgery token: " + page);
            return WebUtility.HtmlDecode(match.Groups["value"].Value);
        }

        public async Task<string> GetHtmlAsync(string path)
        {
            using var response = await Client.GetAsync(path);
            Assert.True(response.IsSuccessStatusCode, $"{path} answered {(int)response.StatusCode}");
            return await response.Content.ReadAsStringAsync();
        }

        public async Task<HttpResponseMessage> PostLoginAsync(string token)
        {
            using var page = await Client.GetAsync("/admin/login");
            var match = CsrfField().Match(await page.Content.ReadAsStringAsync());
            Assert.True(match.Success);
            return await PostRawAsync("/admin/login", new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(match.Groups["value"].Value),
                ["bootstrap_token"] = token,
            });
        }

        public Task<HttpResponseMessage> SignInAsync(string? token = null) => PostLoginAsync(token ?? AdminToken);

        public async Task SignInAndAssertAsync()
        {
            using var response = await SignInAsync();
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        }

        public Task<HttpResponseMessage> PostRawAsync(string path, Dictionary<string, string> fields) =>
            Client.PostAsync(path, new FormUrlEncodedContent(fields));

        public async Task<HttpResponseMessage> PostAsync(string path, Dictionary<string, string> fields)
        {
            var csrf = await CsrfAsync("/admin");
            var all = new Dictionary<string, string>(fields) { ["__RequestVerificationToken"] = csrf };
            return await PostRawAsync(path, all);
        }

        public async Task<HttpResponseMessage> UploadAsync(string mode, string? markdown = null, byte[]? markdownBytes = null, byte[]? yamlBytes = null)
        {
            var csrf = await CsrfAsync("/admin/catalog");
            var content = new MultipartFormDataContent
            {
                { new StringContent(csrf), "__RequestVerificationToken" },
                { new StringContent(mode), "mode" },
            };
            var bytes = markdownBytes ?? (markdown is null ? null : Encoding.UTF8.GetBytes(markdown));
            if (bytes is not null)
            {
                content.Add(new ByteArrayContent(bytes), "markdown", "overlay.md");
            }

            if (yamlBytes is not null)
            {
                content.Add(new ByteArrayContent(yamlBytes), "yaml", "overlay.yaml");
            }

            return await Client.PostAsync("/admin/catalog/overlay", content);
        }

        public async Task<ReadyState> ReadyAsync()
        {
            var json = await GatewayTestHttp.WaitForReadyAsync(Client, Limit);
            return new ReadyState(json.GetProperty("catalogRevision").GetInt64(), json.GetProperty("entities").GetInt32());
        }

        public async Task<string> ApiCatalogAsync()
        {
            var (_, access, _) = await Fixture.SignInAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var response = await Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        public async Task<HttpStatusCode> ApiStatusAsync()
        {
            var (_, access, _) = await Fixture.SignInAsync();
            return await Fixture.CallApiAsync(access);
        }

        public async Task<IReadOnlyList<string>> AuditActionsAsync() =>
            await QueryAsync("SELECT Action || '/' || Outcome FROM AdminAuditEvents ORDER BY Id");

        public async Task<IReadOnlyList<string>> AuditDetailsAsync(string actionAndOutcome) =>
            await QueryAsync($"SELECT json_extract(DetailsJson, '$.attempts') FROM AdminAuditEvents WHERE Action || '/' || Outcome = '{actionAndOutcome}' ORDER BY Id");

        public async Task<int> ApprovalTokenCountAsync() =>
            int.Parse((await QueryAsync("SELECT COUNT(*) FROM ApprovalTokens")).Single(), System.Globalization.CultureInfo.InvariantCulture);

        public async Task<int> RevisionCountAsync() =>
            int.Parse((await QueryAsync("SELECT COUNT(*) FROM CatalogRevisions")).Single(), System.Globalization.CultureInfo.InvariantCulture);

        public async Task<string> ActiveMergedJsonAsync() =>
            (await QueryAsync("SELECT MergedCatalogJson FROM CatalogRevisions WHERE ActivatedAt IS NOT NULL ORDER BY Id DESC LIMIT 1")).Single();

        public async Task CorruptRevisionAsync(long id)
        {
            await using var connection = new SqliteConnection($"Data Source={databasePath}");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE CatalogRevisions SET MergedCatalogJson = '{\"broken\":true}' WHERE Id = $id";
            command.Parameters.AddWithValue("$id", id);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        public async Task<string> DumpDatabaseAsync()
        {
            var tables = await QueryAsync("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE '__EF%'");
            var builder = new StringBuilder();
            foreach (var table in tables)
            {
                await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly");
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"SELECT * FROM \"{table}\"";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        builder.Append(reader.IsDBNull(i) ? string.Empty : reader.GetValue(i) is byte[] bytes ? Convert.ToBase64String(bytes) : reader.GetValue(i)).Append('|');
                    }

                    builder.AppendLine();
                }
            }

            return builder.ToString();
        }

        private async Task<IReadOnlyList<string>> QueryAsync(string sql)
        {
            await using var connection = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var rows = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            }

            return rows;
        }
    }
}
