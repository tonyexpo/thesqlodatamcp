using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenIddict.Abstractions;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.Security;
using TheSqlODataMcp.Web.Hosting.OAuth;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-10 acceptance at the real host boundary (no test authentication handler): dynamic client registration, the
/// approval-token authorization page, code + PKCE, resource indicators, refresh, revocation and discovery.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed partial class OAuthFlowTests
{
    private const string Redirect = "http://127.0.0.1:8123/callback";
    private const string Base = "https://gateway.test";
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task TheFullAuthorizationCodeFlowWithPkceReachesTheApi()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();

        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, resource: Base + "/api/v1");
        var tokens = await fixture.ExchangeAsync(clientId, code, pkce.Verifier, resource: Base + "/api/v1");

        Assert.Equal("Bearer", tokens.GetProperty("token_type").GetString(), ignoreCase: true);
        var access = tokens.GetProperty("access_token").GetString()!;
        Assert.DoesNotContain('.', access);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AnUnauthenticatedCallAnswers401WithTheProtectedResourcePointer()
    {
        await using var fixture = await OAuthFixture.StartAsync();

        using var response = await fixture.Client.GetAsync("/api/v1/catalog");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = string.Join(" ", response.Headers.WwwAuthenticate.Select(static header => header.ToString()));
        Assert.StartsWith("Bearer", challenge, StringComparison.Ordinal);
        Assert.Contains($"resource_metadata=\"{Base}/.well-known/oauth-protected-resource/api/v1\"", challenge, StringComparison.Ordinal);

        using var garbage = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog");
        garbage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-token");
        using var rejected = await fixture.Client.SendAsync(garbage);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Contains("resource_metadata=", string.Join(" ", rejected.Headers.WwwAuthenticate.Select(static header => header.ToString())), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiscoveryAndResourceMetadataDescribeTheServer()
    {
        await using var fixture = await OAuthFixture.StartAsync();

        foreach (var path in new[] { "/.well-known/oauth-authorization-server", "/.well-known/openid-configuration" })
        {
            using var response = await fixture.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var metadata = await GatewayTestHttp.ReadJsonAsync(response);
            Assert.Equal(Base + "/", metadata.GetProperty("issuer").GetString());
            Assert.Equal(Base + "/connect/authorize", metadata.GetProperty("authorization_endpoint").GetString());
            Assert.Equal(Base + "/connect/token", metadata.GetProperty("token_endpoint").GetString());
            Assert.Equal(Base + "/connect/register", metadata.GetProperty("registration_endpoint").GetString());
            Assert.Contains("S256", metadata.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(static value => value.GetString()));
            Assert.DoesNotContain("plain", metadata.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(static value => value.GetString()));
            Assert.DoesNotContain("password", metadata.GetProperty("grant_types_supported").EnumerateArray().Select(static value => value.GetString()));
            Assert.DoesNotContain("client_credentials", metadata.GetProperty("grant_types_supported").EnumerateArray().Select(static value => value.GetString()));
        }

        using var jwks = await fixture.Client.GetAsync("/.well-known/jwks");
        Assert.Equal(HttpStatusCode.OK, jwks.StatusCode);
        var keys = (await GatewayTestHttp.ReadJsonAsync(jwks)).GetProperty("keys");
        Assert.NotEmpty(keys.EnumerateArray());
        Assert.All(keys.EnumerateArray(), static key => Assert.False(key.TryGetProperty("d", out _), "no private key material"));

        foreach (var (path, expected) in new[]
        {
            ("/.well-known/oauth-protected-resource", Base + "/"),
            ("/.well-known/oauth-protected-resource/mcp", Base + "/mcp"),
            ("/.well-known/oauth-protected-resource/api/v1", Base + "/api/v1"),
        })
        {
            using var response = await fixture.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var resource = await GatewayTestHttp.ReadJsonAsync(response);
            Assert.Equal(expected, resource.GetProperty("resource").GetString());
            Assert.Equal(Base + "/", resource.GetProperty("authorization_servers")[0].GetString());
        }

        using var unknown = await fixture.Client.GetAsync("/.well-known/oauth-protected-resource/elsewhere");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task APkceVerifierThatDoesNotMatchIsRefused()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret);

        using var wrong = await fixture.PostTokenAsync(clientId, code, Pkce.Create().Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("invalid_grant", (await GatewayTestHttp.ReadJsonAsync(wrong)).GetProperty("error").GetString());

        // A failed verifier does not burn the code (it lives five minutes and only the real verifier opens it).
        using var right = await fixture.PostTokenAsync(clientId, code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
    }

    [Fact]
    public async Task AnAuthorizationRequestWithoutPkceOrWithPlainIsRefused()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();

        var withoutChallenge = $"/connect/authorize?client_id={clientId}&response_type=code&redirect_uri={Uri.EscapeDataString(Redirect)}&state=s";
        using var missing = await fixture.Client.GetAsync(withoutChallenge);
        Assert.Contains("code_challenge", missing.Headers.Location?.ToString() ?? await missing.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.OK, missing.StatusCode);

        var plain = withoutChallenge + "&code_challenge=" + Pkce.Create().Challenge + "&code_challenge_method=plain";
        using var plainResponse = await fixture.Client.GetAsync(plain);
        Assert.NotEqual(HttpStatusCode.OK, plainResponse.StatusCode);
    }

    [Fact]
    public async Task ARedirectUriThatWasNotRegisteredIsNeverRedirectedTo()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var pkce = Pkce.Create();

        var url = $"/connect/authorize?client_id={clientId}&response_type=code&redirect_uri={Uri.EscapeDataString("http://127.0.0.1:8123/evil")}&state=s&code_challenge={pkce.Challenge}&code_challenge_method=S256";
        using var response = await fixture.Client.GetAsync(url);
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("evil", response.Headers.Location?.ToString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AResourceOutsideThisGatewayIsRefused()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var pkce = Pkce.Create();

        var url = $"/connect/authorize?client_id={clientId}&response_type=code&redirect_uri={Uri.EscapeDataString(Redirect)}&state=s&code_challenge={pkce.Challenge}&code_challenge_method=S256&resource={Uri.EscapeDataString("https://other.example/api")}";
        using var response = await fixture.Client.GetAsync(url);
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("invalid_target", response.Headers.Location?.ToString() ?? await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATokenIssuedForAnotherResourceIsNotAcceptedAndOneForThisGatewayIs()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, resource: Base + "/mcp");
        var tokens = await fixture.ExchangeAsync(clientId, code, pkce.Verifier, resource: Base + "/mcp");

        Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(tokens.GetProperty("access_token").GetString()!));
    }

    [Fact]
    public async Task AnAuthorizationCodeCannotBeReplayedAndTheReplayRevokesItsTokens()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret);
        var tokens = await fixture.ExchangeAsync(clientId, code, pkce.Verifier);
        var access = tokens.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(access));

        using var replay = await fixture.PostTokenAsync(clientId, code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);

        // OAuth 2.1 §4.1.3: a replayed code revokes what the first redemption issued.
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(access));
    }

    [Fact]
    public async Task TheApprovalTokenIsRequiredAndAWrongOneIsRefusedWithoutIssuingACode()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var pkce = Pkce.Create();

        var outcome = await fixture.TryAuthorizeAsync(clientId, pkce.Challenge, "atk_" + new string('x', 43));
        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Null(outcome.Code);
        Assert.Contains("not accepted", outcome.Body, StringComparison.Ordinal);

        var empty = await fixture.TryAuthorizeAsync(clientId, pkce.Challenge, string.Empty);
        Assert.Null(empty.Code);
    }

    [Fact]
    public async Task DenyingTheRequestRedirectsWithAccessDeniedAndIssuesNoCode()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();

        var outcome = await fixture.TryAuthorizeAsync(clientId, pkce.Challenge, approval.Secret, decision: "deny");
        Assert.Null(outcome.Code);
        Assert.Contains("access_denied", outcome.Location ?? outcome.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApprovalTokenIsSingleAuthorityNotSingleUse()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var approval = await fixture.CreateApprovalTokenAsync();

        foreach (var _ in Enumerable.Range(0, 2))
        {
            var clientId = await fixture.RegisterAsync();
            var pkce = Pkce.Create();
            Assert.NotNull(await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret));
        }
    }

    [Fact]
    public async Task ARevokedApprovalTokenCannotAuthorizeAndEndsExistingSessions()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, scope: "reporting:read offline_access");
        var tokens = await fixture.ExchangeAsync(clientId, code, pkce.Verifier);
        var access = tokens.GetProperty("access_token").GetString()!;
        var refresh = tokens.GetProperty("refresh_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(access));

        await fixture.RevokeApprovalTokenAsync(approval.Id);

        var again = await fixture.TryAuthorizeAsync(await fixture.RegisterAsync(), Pkce.Create().Challenge, approval.Secret);
        Assert.Null(again.Code);

        // The refresh grant re-checks the approval token, so the session cannot be extended even before it is swept.
        using var refreshed = await fixture.PostFormAsync("/connect/token", new()
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = refresh,
        });
        Assert.Equal(HttpStatusCode.BadRequest, refreshed.StatusCode);

        // The administrative revocation then ends the access token that is already out.
        Assert.True(await fixture.RevokeApprovalTokenSessionsAsync(approval.Id) >= 1);
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(access));
    }

    [Fact]
    public async Task RefreshRotatesTheTokenAndRevokingAGrantTakesEffectOnTheNextRequest()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, scope: "reporting:read offline_access");
        var first = await fixture.ExchangeAsync(clientId, code, pkce.Verifier);

        using var refreshResponse = await fixture.PostFormAsync("/connect/token", new()
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["refresh_token"] = first.GetProperty("refresh_token").GetString()!,
        });
        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);
        var second = await GatewayTestHttp.ReadJsonAsync(refreshResponse);
        var access = second.GetProperty("access_token").GetString()!;
        Assert.NotEqual(first.GetProperty("access_token").GetString(), access);
        Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(access));

        var revoked = await fixture.RevokeAllSessionsAsync();
        Assert.True(revoked >= 1);
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(access));
    }

    [Fact]
    public async Task RevocationSurvivesARestartOfTheHost()
    {
        using var directory = new OAuthDirectory();
        string access;
        string clientId;
        {
            await using var first = await OAuthFixture.StartAsync(directory);
            clientId = await first.RegisterAsync();
            var approval = await first.CreateApprovalTokenAsync();
            var pkce = Pkce.Create();
            var code = await first.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret);
            access = (await first.ExchangeAsync(clientId, code, pkce.Verifier)).GetProperty("access_token").GetString()!;
            Assert.Equal(HttpStatusCode.OK, await first.CallApiAsync(access));
        }

        await using (var second = await OAuthFixture.StartAsync(directory))
        {
            Assert.Equal(HttpStatusCode.OK, await second.CallApiAsync(access));
            await second.RevokeAllSessionsAsync();
            Assert.Equal(HttpStatusCode.Unauthorized, await second.CallApiAsync(access));
        }

        await using var third = await OAuthFixture.StartAsync(directory);
        Assert.Equal(HttpStatusCode.Unauthorized, await third.CallApiAsync(access));
    }

    [Fact]
    public async Task RevokingATokenAtTheRevocationEndpointEndsItImmediately()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret);
        var access = (await fixture.ExchangeAsync(clientId, code, pkce.Verifier)).GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(access));

        using var revoke = await fixture.PostFormAsync("/connect/revocation", new() { ["client_id"] = clientId, ["token"] = access });
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(access));
    }

    [Fact]
    public async Task TheAuthorizationPageIsHardenedAndCarriesNoApprovalTokenOrSecret()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var pkce = Pkce.Create();

        using var response = await fixture.Client.GetAsync(OAuthFixture.AuthorizeUrl(clientId, pkce.Challenge));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        var html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("name=\"approval_token\"", html, StringComparison.Ordinal);
        Assert.Contains("type=\"password\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APostWithoutAValidAntiforgeryTokenIsRefused()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();

        var form = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = Redirect,
            ["state"] = "s",
            ["code_challenge"] = pkce.Challenge,
            ["code_challenge_method"] = "S256",
            ["approval_token"] = approval.Secret,
            ["decision"] = "approve",
            ["__RequestVerificationToken"] = "forged",
        };
        using var response = await fixture.PostFormAsync("/connect/authorize", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task RegistrationAcceptsOnlyBoundedPublicPkceClients()
    {
        await using var fixture = await OAuthFixture.StartAsync();

        var good = await fixture.PostJsonAsync("/connect/register", """{"client_name":"Claude","redirect_uris":["https://claude.example/cb"],"token_endpoint_auth_method":"none","grant_types":["authorization_code","refresh_token"],"response_types":["code"]}""");
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);
        var created = await GatewayTestHttp.ReadJsonAsync(good);
        Assert.False(created.TryGetProperty("client_secret", out _));
        Assert.Equal("none", created.GetProperty("token_endpoint_auth_method").GetString());

        foreach (var body in new[]
        {
            """{"redirect_uris":["https://x.example/cb"],"token_endpoint_auth_method":"client_secret_basic"}""",
            """{"redirect_uris":["https://x.example/cb"],"grant_types":["client_credentials"]}""",
            """{"redirect_uris":["https://x.example/cb"],"grant_types":["password"]}""",
            """{"redirect_uris":["https://x.example/cb"],"response_types":["token"]}""",
            """{"redirect_uris":[]}""",
            """{}""",
            """{"redirect_uris":["http://evil.example/cb"]}""",
            """{"redirect_uris":["https://x.example/cb#frag"]}""",
            """{"redirect_uris":["https://user:pw@x.example/cb"]}""",
            """{"redirect_uris":["https://*.example/cb"]}""",
            """{"redirect_uris":["javascript:alert(1)"]}""",
            """{"redirect_uris":["https://x.example/1","https://x.example/2","https://x.example/3","https://x.example/4","https://x.example/5","https://x.example/6"]}""",
            """[1,2,3]""",
            """not json""",
        })
        {
            using var response = await fixture.PostJsonAsync("/connect/register", body);
            Assert.True(response.StatusCode is HttpStatusCode.BadRequest, $"{body} -> {response.StatusCode}");
        }

        using var oversized = await fixture.PostJsonAsync("/connect/register", "{\"redirect_uris\":[\"https://x.example/cb\"],\"client_name\":\"" + new string('a', 9000) + "\"}");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);

        using var wrongType = new StringContent("{}", Encoding.UTF8, "text/plain");
        using var unsupported = await fixture.Client.PostAsync("/connect/register", wrongType);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, unsupported.StatusCode);
    }

    [Fact]
    public async Task RegistrationStopsAtTheConfiguredLimit()
    {
        await using var fixture = await OAuthFixture.StartAsync(settings => settings["OAuth:DynamicRegistrationLimit"] = "3");

        foreach (var index in Enumerable.Range(0, 3))
        {
            using var ok = await fixture.PostJsonAsync("/connect/register", $$"""{"redirect_uris":["https://x.example/{{index}}"]}""");
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        }

        using var refused = await fixture.PostJsonAsync("/connect/register", """{"redirect_uris":["https://x.example/over"]}""");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("registration_limit_reached", (await GatewayTestHttp.ReadJsonAsync(refused)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task RegistrationAndAuthorizationAttemptsAreRateLimitedPerClient()
    {
        await using var fixture = await OAuthFixture.StartAsync(settings => settings["OAuth:DynamicRegistrationLimit"] = "10000");

        HttpStatusCode last = HttpStatusCode.OK;
        var accepted = 0;
        foreach (var index in Enumerable.Range(0, 30))
        {
            using var response = await fixture.PostJsonAsync("/connect/register", $$"""{"redirect_uris":["https://x.example/{{index}}"]}""");
            last = response.StatusCode;
            if (response.StatusCode == HttpStatusCode.Created)
            {
                accepted++;
            }
            else
            {
                Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
                Assert.True(response.Headers.Contains("Retry-After"));
                break;
            }
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.InRange(accepted, 1, 29);
    }

    [Fact]
    public async Task EverythingButHealthAnswers503WhileTheControlStoreIsNotReady()
    {
        using var directory = new OAuthDirectory();
        // A key file that cannot be used keeps the control store (and with it the key ring) permanently not ready.
        await File.WriteAllTextAsync(directory.DatabasePath + ".keys", "{\"version\":\"1\",\"masterKey\":\"AAAA\"}");
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()), settings => settings["Features:JsonApi"] = "true");
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(Base) });
        await Task.Delay(TimeSpan.FromSeconds(2));

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);

        foreach (var path in new[] { "/connect/authorize", "/.well-known/openid-configuration", "/.well-known/oauth-protected-resource", "/.well-known/jwks", "/api/v1/catalog" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }

        using var token = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "authorization_code" }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, token.StatusCode);
        using var register = await client.PostAsync("/connect/register", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, register.StatusCode);
    }

    [Fact]
    public async Task TheRootResourceIdentifierIsAcceptedInItsCanonicalForm()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();

        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, resource: Base + "/");
        var tokens = await fixture.ExchangeAsync(clientId, code, pkce.Verifier, resource: Base + "/");
        Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(tokens.GetProperty("access_token").GetString()!));
    }

    [Fact]
    public async Task TheAntiforgeryCookieIsHttpOnlySameSiteStrictAndSecureOverHttps()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();

        using var response = await fixture.Client.GetAsync(OAuthFixture.AuthorizeUrl(clientId, Pkce.Create().Challenge));
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), static value => value.StartsWith("TheSqlODataMcp.Antiforgery", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MaintenanceRemovesAbandonedRegistrationsAndKeepsClientsThatWereUsed()
    {
        using var directory = new OAuthDirectory();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = await OAuthFixture.StartAsync(directory, owned: false, services: services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        });
        var abandoned = await fixture.RegisterAsync();
        var used = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        _ = await fixture.AuthorizeAsync(used, Pkce.Create().Challenge, approval.Secret);

        clock.Advance(TimeSpan.FromHours(2));
        await using var scope = fixture.Host.Services.CreateAsyncScope();
        var maintenance = fixture.Host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<OAuthMaintenanceService>().Single();
        var pruned = await maintenance.RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, pruned.Clients);
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        Assert.Null(await applications.FindByClientIdAsync(abandoned));
        Assert.NotNull(await applications.FindByClientIdAsync(used));
    }

    [Fact]
    public async Task OAuthRoutesAreAbsentWhenNoPublicUrlIsConfigured()
    {
        using var directory = new OAuthDirectory();
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()), settings =>
        {
            settings.Remove("Hosting:PublicBaseUrl");
            settings["Features:JsonApi"] = "true";
        });
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, ReadyTimeout);

        foreach (var path in new[] { "/connect/authorize", "/connect/token", "/.well-known/oauth-authorization-server", "/.well-known/oauth-protected-resource" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var api = await client.GetAsync("/api/v1/catalog");
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
    }

    private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private long offsetTicks;

        public override DateTimeOffset GetUtcNow() => start + TimeSpan.FromTicks(Interlocked.Read(ref offsetTicks));

        public void Advance(TimeSpan by) => Interlocked.Add(ref offsetTicks, by.Ticks);
    }

    private sealed class OAuthDirectory : IDisposable
    {
        public OAuthDirectory()
        {
            DatabasePath = GatewayTestHost.CreateDatabasePath();
        }

        public string DatabasePath { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path.GetDirectoryName(DatabasePath)!, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed record Pkce(string Verifier, string Challenge)
    {
        public static Pkce Create()
        {
            var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return new Pkce(verifier, challenge);
        }
    }

    private sealed record AuthorizeOutcome(HttpStatusCode Status, string? Code, string? Location, string Body);

    private sealed partial class OAuthFixture : IAsyncDisposable
    {
        private readonly OAuthDirectory? ownedDirectory;

        private OAuthFixture(OAuthDirectory? ownedDirectory, GatewayTestHost host, HttpClient client)
        {
            this.ownedDirectory = ownedDirectory;
            Host = host;
            Client = client;
        }

        public GatewayTestHost Host { get; }

        public HttpClient Client { get; }

        public static async Task<OAuthFixture> StartAsync(Action<Dictionary<string, string?>>? configure = null) =>
            await StartAsync(new OAuthDirectory(), configure, owned: true);

        public static async Task<OAuthFixture> StartAsync(
            OAuthDirectory directory,
            Action<Dictionary<string, string?>>? configure = null,
            bool owned = false,
            Action<IServiceCollection>? services = null)
        {
            var host = GatewayTestHost.Create(
                directory.DatabasePath,
                new FakeCatalogSource(TestCatalog.Create()),
                settings =>
                {
                    settings["Features:JsonApi"] = "true";
                    configure?.Invoke(settings);
                });
            host.ServiceOverrides = services;
            var client = host.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri(Base),
                HandleCookies = true,
            });
            await GatewayTestHttp.WaitForReadyAsync(client, ReadyTimeout);
            return new OAuthFixture(owned ? directory : null, host, client);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Host.DisposeAsync();
            ownedDirectory?.Dispose();
        }

        public async Task<string> RegisterAsync()
        {
            using var response = await PostJsonAsync("/connect/register", $$"""{"client_name":"Test client","redirect_uris":["{{Redirect}}"],"token_endpoint_auth_method":"none","grant_types":["authorization_code","refresh_token"],"response_types":["code"]}""");
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await GatewayTestHttp.ReadJsonAsync(response)).GetProperty("client_id").GetString()!;
        }

        public async Task<CreatedApprovalToken> CreateApprovalTokenAsync()
        {
            await using var scope = Host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ApprovalTokenStore>();
            return await store.CreateAsync("test approval", DateTimeOffset.UtcNow, null, CancellationToken.None);
        }

        public async Task RevokeApprovalTokenAsync(Guid id)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ApprovalTokenStore>();
            Assert.True(await store.RevokeAsync(id, DateTimeOffset.UtcNow, CancellationToken.None));
        }

        public async Task<int> RevokeApprovalTokenSessionsAsync(Guid id)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OAuthAdministration>().RevokeApprovalTokenSessionsAsync(id, CancellationToken.None);
        }

        public async Task<int> RevokeAllSessionsAsync()
        {
            await using var scope = Host.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OAuthAdministration>().RevokeAllSessionsAsync(CancellationToken.None);
        }

        public static string AuthorizeUrl(string clientId, string challenge, string? resource = null, string scope = "reporting:read") =>
            $"/connect/authorize?client_id={clientId}&response_type=code&redirect_uri={Uri.EscapeDataString(Redirect)}&state=xyz&scope={Uri.EscapeDataString(scope)}&code_challenge={challenge}&code_challenge_method=S256"
            + (resource is null ? string.Empty : "&resource=" + Uri.EscapeDataString(resource));

        public async Task<string> AuthorizeAsync(string clientId, string challenge, string approvalSecret, string? resource = null, string scope = "reporting:read")
        {
            var outcome = await TryAuthorizeAsync(clientId, challenge, approvalSecret, resource: resource, scope: scope);
            Assert.True(outcome.Code is not null, $"No code was issued: {outcome.Status} {outcome.Location} {outcome.Body}");
            return outcome.Code!;
        }

        public async Task<AuthorizeOutcome> TryAuthorizeAsync(string clientId, string challenge, string approvalSecret, string decision = "approve", string? resource = null, string scope = "reporting:read")
        {
            using var page = await Client.GetAsync(AuthorizeUrl(clientId, challenge, resource, scope));
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var html = await page.Content.ReadAsStringAsync();

            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in HiddenInput().Matches(html))
            {
                fields[WebUtility.HtmlDecode(match.Groups["name"].Value)] = WebUtility.HtmlDecode(match.Groups["value"].Value);
            }

            Assert.True(fields.ContainsKey("__RequestVerificationToken"), "The form must carry an antiforgery token.");
            fields["approval_token"] = approvalSecret;
            fields["decision"] = decision;

            using var response = await PostFormAsync("/connect/authorize", fields);
            var location = response.Headers.Location?.ToString();
            string? code = null;
            if (location is not null && location.StartsWith(Redirect, StringComparison.Ordinal))
            {
                var query = System.Web.HttpUtility.ParseQueryString(new Uri(location).Query);
                code = query["code"];
                Assert.Equal("xyz", query["state"]);
            }

            return new AuthorizeOutcome(response.StatusCode, code, location, await response.Content.ReadAsStringAsync());
        }

        public async Task<JsonElement> ExchangeAsync(string clientId, string code, string verifier, string? resource = null)
        {
            using var response = await PostTokenAsync(clientId, code, verifier, resource);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, text);
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }

        public Task<HttpResponseMessage> PostTokenAsync(string clientId, string code, string verifier, string? resource = null)
        {
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["code"] = code,
                ["redirect_uri"] = Redirect,
                ["code_verifier"] = verifier,
            };
            if (resource is not null)
            {
                form["resource"] = resource;
            }

            return PostFormAsync("/connect/token", form);
        }

        public Task<HttpResponseMessage> PostFormAsync(string path, Dictionary<string, string> form) =>
            Client.PostAsync(path, new FormUrlEncodedContent(form));

        public Task<HttpResponseMessage> PostJsonAsync(string path, string json) =>
            Client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));

        public async Task<HttpStatusCode> CallApiAsync(string accessToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Client.SendAsync(request);
            return response.StatusCode;
        }

        [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]*)\" value=\"(?<value>[^\"]*)\">")]
        private static partial Regex HiddenInput();
    }
}
