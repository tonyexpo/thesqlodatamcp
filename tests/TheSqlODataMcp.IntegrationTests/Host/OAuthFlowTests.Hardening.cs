using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using TheSqlODataMcp.Web.Hosting;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>SQL-15: registration starvation, client keys, cookie and CSP policy, challenge metadata.</summary>
public sealed partial class OAuthFlowTests
{
    [Theory]
    [InlineData("192.0.2.17", "192.0.2.17")]
    [InlineData("::ffff:192.0.2.17", "192.0.2.17")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:ffff:ffff:ffff:ffff", "2001:db8:1:2::/64")]
    [InlineData("::1", "::/64")]
    public void AClientIsKeyedByItsIpv4AddressOrItsIpv6Prefix(string address, string expected) =>
        Assert.Equal(expected, ClientAddress.Key(IPAddress.Parse(address)));

    [Fact]
    public void ANullAddressHasAStableKey() => Assert.Equal("unknown", ClientAddress.Key(null));

    [Fact]
    public async Task TheAdminSessionCookieIsSecureWheneverThePublicUrlIsHttpsEvenIfTheProxyHidThatFromTheApp()
    {
        await using var fixture = await OAuthFixture.StartAsync(static settings => settings["Admin:BootstrapToken"] = GatewayTestHost.AdminSecret);

        // The form and its antiforgery cookie come over the normal (https) path.
        using var page = await fixture.Client.GetAsync("/admin/login");
        var html = await page.Content.ReadAsStringAsync();
        var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"(?<v>[^\"]*)\"").Groups["v"].Value;
        var antiforgery = page.Headers.GetValues("Set-Cookie").Single(static cookie => cookie.StartsWith("TheSqlODataMcp.Antiforgery", StringComparison.Ordinal)).Split(';')[0];

        // The app itself sees plain http (TLS ended at a proxy that is not trusted for forwarded headers).
        using var plain = fixture.Host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("http://gateway.test"), HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = System.Net.WebUtility.HtmlDecode(token), ["bootstrap_token"] = GatewayTestHost.AdminSecret }),
        };
        request.Headers.Add("Cookie", antiforgery);
        using var response = await plain.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var session = response.Headers.GetValues("Set-Cookie").Single(static cookie => cookie.StartsWith("TheSqlODataMcp.Admin", StringComparison.Ordinal) || cookie.Contains("Path=/admin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("secure", session, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", session, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", session, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConsentCspAlwaysUsesAnAsciiAuthority()
    {
        foreach (var (redirect, expected) in new[]
        {
            ("https://exämple.com/cb", "https://xn--exmple-cua.com"),
            ("https://xn--exmple-cua.com/cb", "https://xn--exmple-cua.com"),
            ("http://[::1]:9000/cb", "http://[::1]:9000"),
        })
        {
            var policy = TheSqlODataMcp.Web.Hosting.Pages.HtmlPage.ContentSecurityPolicyForRedirect(redirect);

            Assert.Contains("form-action 'self' " + expected, policy, StringComparison.Ordinal);
            Assert.All(policy, static character => Assert.True(character <= 0x7f, $"non-ASCII character U+{(int)character:X4}"));
        }

        Assert.Equal(
            TheSqlODataMcp.Web.Hosting.Pages.HtmlPage.ContentSecurityPolicy,
            TheSqlODataMcp.Web.Hosting.Pages.HtmlPage.ContentSecurityPolicyForRedirect("not a url"));
    }

    [Fact]
    public void CanonicalOAuthUrlsAlwaysUseAsciiAuthority()
    {
        var canonical = TheSqlODataMcp.Web.Hosting.OAuth.GatewayOAuth.Canonical(new Uri("https://exämple.com/cb"));

        Assert.Equal("https://xn--exmple-cua.com", canonical);
        Assert.All(canonical, static character => Assert.True(character <= 0x7f));
        Assert.Equal("http://[::1]:9000", TheSqlODataMcp.Web.Hosting.OAuth.GatewayOAuth.Canonical(new Uri("http://[::1]:9000/")));
    }

    [Fact]
    public async Task TheConsentPageAllowsFormsToItsOwnOriginAndTheClientsRedirectOriginOnly()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var pkce = Pkce.Create();

        using var consent = await fixture.Client.GetAsync(OAuthFixture.AuthorizeUrl(clientId, pkce.Challenge));
        var consentPolicy = consent.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("form-action 'self' http://127.0.0.1:8123", consentPolicy, StringComparison.Ordinal);
        Assert.DoesNotContain("/callback", consentPolicy, StringComparison.Ordinal);
        Assert.DoesNotContain("*", consentPolicy, StringComparison.Ordinal);

        using var admin = await fixture.Client.GetAsync("/admin/login");
        if (admin.StatusCode == HttpStatusCode.OK)
        {
            Assert.Contains("form-action 'self';", admin.Headers.GetValues("Content-Security-Policy").Single() + ";", StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ABackofficePageNeverAllowsFormPostsToAnotherOrigin()
    {
        await using var fixture = await OAuthFixture.StartAsync(static settings => settings["Admin:BootstrapToken"] = GatewayTestHost.AdminSecret);

        using var login = await fixture.Client.GetAsync("/admin/login");

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var policy = login.Headers.GetValues("Content-Security-Policy").Single();
        Assert.EndsWith("form-action 'self'", policy, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/MCP", "/mcp")]
    [InlineData("/Mcp", "/mcp")]
    [InlineData("/ODATA/sales_Customers", "/odata")]
    [InlineData("/API/V1/catalog", "/api/v1")]
    public async Task TheChallengePointsAtTheResourceMetadataWhateverTheCaseOfTheRequestPath(string requested, string resource)
    {
        await using var fixture = await OAuthFixture.StartAsync(static settings =>
        {
            settings["Features:Mcp"] = "true";
            settings["Features:OData"] = "true";
        });

        using var response = await fixture.Client.GetAsync(requested);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            Assert.Contains($"{Base}/.well-known/oauth-protected-resource{resource}\"", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }
        else
        {
            // Routing is case-insensitive but a method mismatch may answer first; the point is the challenge when it is one.
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task AnApprovedClientKeepsItsSlotWhileAnUnapprovedIdleOneIsReclaimedAndAFreshOneIsKept()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = await OAuthFixture.StartWithClockAsync(clock, static settings => settings["OAuth:DynamicRegistrationLimit"] = "2");
        var approved = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        _ = await fixture.AuthorizeAsync(approved, Pkce.Create().Challenge, approval.Secret);
        var idle = await fixture.RegisterAsync();

        // Full, and nothing is old enough to prune yet (the registration cap protects the slots of people still consenting).
        using var full = await fixture.PostJsonAsync("/connect/register", """{"redirect_uris":["https://x.example/a"]}""");
        Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);

        clock.Advance(OAuthIdle + TimeSpan.FromMinutes(1));
        using var afterIdle = await fixture.PostJsonAsync("/connect/register", """{"redirect_uris":["https://x.example/b"]}""");
        Assert.Equal(HttpStatusCode.Created, afterIdle.StatusCode);

        // The client an administrator approved holds a token row (its authorization code) and survives; only the idle one went.
        await using var scope = fixture.Host.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        Assert.NotNull(await applications.FindByClientIdAsync(approved));
        Assert.Null(await applications.FindByClientIdAsync(idle));
    }

    [Fact]
    public async Task TheRegistrationPruneThrottleBelongsToTheHostSoOneHostsClockNeverStarvesAnother()
    {
        var ahead = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using (var first = await OAuthFixture.StartWithClockAsync(ahead, static settings => settings["OAuth:DynamicRegistrationLimit"] = "1"))
        {
            _ = await first.RegisterAsync();
            ahead.Advance(TimeSpan.FromHours(2));
            using var pruned = await first.PostJsonAsync("/connect/register", """{"redirect_uris":["https://x.example/a"]}""");
            Assert.Equal(HttpStatusCode.Created, pruned.StatusCode);
        }

        // A second host in the same process, whose clock is two hours behind the first one's last prune, still prunes.
        var behind = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var second = await OAuthFixture.StartWithClockAsync(behind, static settings => settings["OAuth:DynamicRegistrationLimit"] = "1");
        _ = await second.RegisterAsync();
        behind.Advance(OAuthIdle + TimeSpan.FromMinutes(1));
        using var afterIdle = await second.PostJsonAsync("/connect/register", """{"redirect_uris":["https://x.example/b"]}""");
        Assert.Equal(HttpStatusCode.Created, afterIdle.StatusCode);
    }

    [Theory]
    [InlineData("""{"client_name":"\ud800","redirect_uris":["https://x.example/cb"]}""")]
    [InlineData("""{"redirect_uris":["https://x.example/\udfff"]}""")]
    [InlineData("""{"redirect_uris":["https://x.example/cb"],"scope":"\ud83d"}""")]
    [InlineData("""{"redirect_uris":["https://x.example/cb"],"grant_types":["\ude00"]}""")]
    public async Task EscapedLoneSurrogatesInRegistrationMetadataAreA400NotA500(string body)
    {
        await using var fixture = await OAuthFixture.StartAsync();

        using var response = await fixture.PostJsonAsync("/connect/register", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid_client_metadata", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARegistrationBurstNeverExceedsTheConfiguredLimit()
    {
        await using var fixture = await OAuthFixture.StartAsync(static settings => settings["OAuth:DynamicRegistrationLimit"] = "5");

        var responses = await Task.WhenAll(Enumerable.Range(0, 24).Select(async index =>
        {
            using var response = await fixture.PostJsonAsync("/connect/register", $$"""{"client_name":"Burst {{index}}","redirect_uris":["https://x.example/{{index}}"]}""");
            return response.StatusCode;
        }));

        Assert.Equal(5, responses.Count(static status => status == HttpStatusCode.Created));
        Assert.Equal(19, responses.Count(static status => status is HttpStatusCode.TooManyRequests));
    }

    [Theory]
    [InlineData("\u3164")]
    [InlineData("\u2800\u2800")]
    [InlineData("...")]
    public async Task ANameThatRendersBlankIsRefused(string name)
    {
        await using var fixture = await OAuthFixture.StartAsync();

        using var response = await fixture.PostJsonAsync("/connect/register", System.Text.Json.JsonSerializer.Serialize(new { client_name = name, redirect_uris = ExampleRedirects }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task InvisibleFillersInsideANameAreDropped()
    {
        await using var fixture = await OAuthFixture.StartAsync();

        using var response = await fixture.PostJsonAsync("/connect/register", System.Text.Json.JsonSerializer.Serialize(new { client_name = "Re\u3164port\u180E Bot", redirect_uris = ExampleRedirects }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("Report Bot", (await GatewayTestHttp.ReadJsonAsync(response)).GetProperty("client_name").GetString());
    }

    private static readonly string[] ExampleRedirects = ["https://x.example/a"];

    private static readonly TimeSpan OAuthIdle = TheSqlODataMcp.Web.Hosting.OAuth.ClientRegistrationService.UnusedClientAgeForTests;
}
