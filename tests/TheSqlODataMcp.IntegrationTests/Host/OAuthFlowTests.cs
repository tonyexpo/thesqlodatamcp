using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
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
    private static readonly string[] GrantTypes = ["authorization_code", "refresh_token"];
    private static readonly string[] ResponseTypes = ["code"];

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
    public async Task ANonAsciiRedirectUriInTheAuthorizationRequestIsRefusedWithoutARedirectHeader()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        using var registered = await fixture.PostJsonAsync("/connect/register", """{"redirect_uris":["https://x.example/caf%C3%A9"]}""");
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var clientId = (await GatewayTestHttp.ReadJsonAsync(registered)).GetProperty("client_id").GetString()!;
        var pkce = Pkce.Create();
        var url = $"/connect/authorize?client_id={clientId}&response_type=code&redirect_uri={Uri.EscapeDataString("https://x.example/café")}&state=s&code_challenge={pkce.Challenge}&code_challenge_method=S256";

        using var response = await fixture.Client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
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
        await AssertAuthorizationRefusedAsync(missing, "invalid_request", "code_challenge");

        var plain = withoutChallenge + "&code_challenge=" + Pkce.Create().Challenge + "&code_challenge_method=plain";
        using var plainResponse = await fixture.Client.GetAsync(plain);
        await AssertAuthorizationRefusedAsync(plainResponse, "invalid_request", "code_challenge_method");
    }

    [Fact]
    public async Task ARedirectUriThatWasNotRegisteredIsNeverRedirectedTo()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var pkce = Pkce.Create();

        var url = $"/connect/authorize?client_id={clientId}&response_type=code&redirect_uri={Uri.EscapeDataString("http://127.0.0.1:8123/evil")}&state=s&code_challenge={pkce.Challenge}&code_challenge_method=S256";
        using var response = await fixture.Client.GetAsync(url);
        await AssertAuthorizationRefusedAsync(response, "invalid_request", "redirect_uri");
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task AResourceOutsideThisGatewayIsRefused()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var pkce = Pkce.Create();

        var url = $"/connect/authorize?client_id={clientId}&response_type=code&redirect_uri={Uri.EscapeDataString(Redirect)}&state=s&code_challenge={pkce.Challenge}&code_challenge_method=S256&resource={Uri.EscapeDataString("https://other.example/api")}";
        using var response = await fixture.Client.GetAsync(url);
        await AssertAuthorizationRefusedAsync(response, "invalid_target", "resource");
    }

    /// <summary>A refusal is a 400 page or a redirect back to the registered URI carrying the error; never the consent form.</summary>
    private static async Task AssertAuthorizationRefusedAsync(HttpResponseMessage response, string error, string mentions)
    {
        var location = response.Headers.Location?.ToString();
        var body = await response.Content.ReadAsStringAsync();
        var evidence = $"{(int)response.StatusCode} {location} {body}";
        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Redirect or HttpStatusCode.Found, evidence);
        if (location is not null)
        {
            Assert.StartsWith(Redirect, location, StringComparison.Ordinal);
        }

        Assert.Contains(error, evidence, StringComparison.Ordinal);
        Assert.Contains(mentions, evidence, StringComparison.Ordinal);
        Assert.DoesNotContain("approval_token", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAccessTokenForOneEndpointOfThisGatewayIsAcceptedByTheApi()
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
    public async Task ATokenWhoseAudienceIsNotThisGatewayIsRefusedByTheProtectedEndpointsEvenWithTheRightIssuer()
    {
        // The authorization server never issues such a token (AResourceOutsideThisGatewayIsRefused), so the test makes the
        // server stamp a foreign audience on the access token after its own handlers ran. Same issuer, same keys, valid and
        // unexpired: only the audience can make the protected endpoint refuse it.
        await using var fixture = await OAuthFixture.StartAsync(
            new OAuthDirectory(),
            owned: true,
            services: services => services.AddOpenIddict().AddServer(options =>
                options.AddEventHandler<OpenIddict.Server.OpenIddictServerEvents.ProcessSignInContext>(builder =>
                    builder.UseInlineHandler(context =>
                    {
                        context.AccessTokenPrincipal?.SetAudiences("https://foreign.example/api");
                        return default;
                    }).SetOrder(OpenIddict.Server.OpenIddictServerHandlers.PrepareAccessTokenPrincipal.Descriptor.Order + 1))));
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, resource: Base + "/mcp");
        var access = (await fixture.ExchangeAsync(clientId, code, pkce.Verifier, resource: Base + "/mcp")).GetProperty("access_token").GetString()!;

        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(access));
    }

    [Fact]
    public async Task ATokenIssuedForAnotherPublicAddressIsRefusedByTheProtectedEndpoints()
    {
        using var directory = new OAuthDirectory();
        string access;
        await using (var first = await OAuthFixture.StartAsync(directory))
        {
            var clientId = await first.RegisterAsync();
            var approval = await first.CreateApprovalTokenAsync();
            var pkce = Pkce.Create();
            var code = await first.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, resource: Base + "/mcp");
            access = (await first.ExchangeAsync(clientId, code, pkce.Verifier, resource: Base + "/mcp")).GetProperty("access_token").GetString()!;
            Assert.Equal(HttpStatusCode.OK, await first.CallApiAsync(access));
        }

        // The same control store and keys, a gateway reachable at another address: the token names a resource that is
        // not this gateway's, so every protected endpoint refuses it although the token itself is valid and unexpired.
        await using var moved = await OAuthFixture.StartAsync(directory, settings => settings["Hosting:PublicBaseUrl"] = "https://moved.gateway.test");
        Assert.Equal(HttpStatusCode.Unauthorized, await moved.CallApiAsync(access));
    }

    [Fact]
    public async Task ARealOAuthTokenForTheMcpResourceDrivesAnMcpClientUntilItIsRevoked()
    {
        await using var fixture = await OAuthFixture.StartAsync(static settings => settings["Features:Mcp"] = "true");

        // No token: the challenge points at the MCP resource metadata, so an MCP client can find the authorization server.
        using var anonymous = await fixture.Client.PostAsync(
            "/mcp",
            new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Contains($"resource_metadata=\"{Base}/.well-known/oauth-protected-resource/mcp\"", anonymous.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);

        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, resource: Base + "/mcp");
        var tokens = await fixture.ExchangeAsync(clientId, code, pkce.Verifier, resource: Base + "/mcp");
        var access = tokens.GetProperty("access_token").GetString()!;

        using var authorized = new HttpClient(fixture.Host.Server.CreateHandler()) { BaseAddress = new Uri(Base) };
        authorized.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        var transport = new ModelContextProtocol.Client.HttpClientTransport(
            new ModelContextProtocol.Client.HttpClientTransportOptions { Endpoint = new Uri(Base + "/mcp"), TransportMode = ModelContextProtocol.Client.HttpTransportMode.StreamableHttp },
            authorized,
            loggerFactory: null,
            ownsHttpClient: false);
        await using (var client = await ModelContextProtocol.Client.McpClient.CreateAsync(transport))
        {
            Assert.Equal(7, (await client.ListToolsAsync()).Count);
            var capabilities = await client.CallToolAsync("get_query_capabilities", new Dictionary<string, object?>());
            Assert.True(capabilities.IsError != true);
            Assert.Equal("1.0", capabilities.StructuredContent!.Value.GetProperty("cqmVersion").GetString());
        }

        // Revocation ends MCP access on the very next request.
        using var revoke = await fixture.PostFormAsync("/connect/revocation", new() { ["client_id"] = clientId, ["token"] = access });
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        using var after = await authorized.PostAsync(
            "/mcp",
            new StringContent("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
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
    public async Task RefreshTokensAndCodesSurviveARestartBecauseTheEncryptionKeyIsDerivedNotRandom()
    {
        using var directory = new OAuthDirectory();
        string clientId;
        string refresh;
        string pendingCode;
        string verifier;
        await using (var first = await OAuthFixture.StartAsync(directory))
        {
            (clientId, _, refresh) = await first.SignInAsync();
            var approval = await first.CreateApprovalTokenAsync();
            var pkce = Pkce.Create();
            verifier = pkce.Verifier;
            pendingCode = await first.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret);
        }

        await using var second = await OAuthFixture.StartAsync(directory);
        using var redeemed = await second.PostTokenAsync(clientId, pendingCode, verifier);
        Assert.Equal(HttpStatusCode.OK, redeemed.StatusCode);
        using var refreshed = await second.RefreshAsync(clientId, refresh);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await second.CallApiAsync((await GatewayTestHttp.ReadJsonAsync(refreshed)).GetProperty("access_token").GetString()!));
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
        await File.WriteAllTextAsync(directory.DatabasePath + ".keys", "{\"Version\":\"1\",\"MasterKey\":\"AAAA\"}");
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
    public async Task AnAuthorizationCodeExpiresAfterFiveMinutes()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = await OAuthFixture.StartWithClockAsync(clock);
        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var fresh = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret);
        var stale = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret);

        clock.Advance(TimeSpan.FromMinutes(4));
        using var inTime = await fixture.PostTokenAsync(clientId, fresh, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, inTime.StatusCode);

        clock.Advance(TimeSpan.FromMinutes(2));
        using var expired = await fixture.PostTokenAsync(clientId, stale, pkce.Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal("invalid_grant", (await GatewayTestHttp.ReadJsonAsync(expired)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task AccessAndRefreshTokensExpireAtTheirConfiguredLifetimes()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = await OAuthFixture.StartWithClockAsync(clock, settings =>
        {
            settings["OAuth:AccessTokenLifetimeMinutes"] = "10";
            settings["OAuth:RefreshTokenLifetimeDays"] = "2";
        });
        var (clientId, access, refresh) = await fixture.SignInAsync();

        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(access));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(access));

        // The refresh token is still good and mints a new access token that works.
        using var refreshed = await fixture.RefreshAsync(clientId, refresh);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var next = await GatewayTestHttp.ReadJsonAsync(refreshed);
        Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(next.GetProperty("access_token").GetString()!));

        clock.Advance(TimeSpan.FromDays(3));
        using var expired = await fixture.RefreshAsync(clientId, next.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal("invalid_grant", (await GatewayTestHttp.ReadJsonAsync(expired)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task AnExpiredApprovalTokenCannotAuthorizeOrRefresh()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = await OAuthFixture.StartWithClockAsync(clock);
        var approval = await fixture.CreateApprovalTokenAsync(TimeSpan.FromMinutes(30));
        var (clientId, _, refresh) = await fixture.SignInAsync(approval.Secret);

        clock.Advance(TimeSpan.FromMinutes(31));

        var outcome = await fixture.TryAuthorizeAsync(await fixture.RegisterAsync(), Pkce.Create().Challenge, approval.Secret);
        Assert.Null(outcome.Code);
        using var refreshed = await fixture.RefreshAsync(clientId, refresh);
        Assert.Equal(HttpStatusCode.BadRequest, refreshed.StatusCode);
    }

    [Fact]
    public async Task ARefreshTokenCanBeUsedOnlyOnce()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var (clientId, _, refresh) = await fixture.SignInAsync();

        using var first = await fixture.RefreshAsync(clientId, refresh);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var rotated = await GatewayTestHttp.ReadJsonAsync(first);
        Assert.NotEqual(refresh, rotated.GetProperty("refresh_token").GetString());

        using var replay = await fixture.RefreshAsync(clientId, refresh);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("invalid_grant", (await GatewayTestHttp.ReadJsonAsync(replay)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task TheTokenEndpointRefusesAMismatchedClientRedirectOrResource()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var clientId = await fixture.RegisterAsync();
        var otherClient = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();

        async Task<(string Code, Pkce Pkce)> NewCodeAsync()
        {
            var pkce = Pkce.Create();
            return (await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, resource: Base + "/mcp"), pkce);
        }

        var (code, pkce1) = await NewCodeAsync();
        using (var wrongClient = await fixture.PostTokenAsync(otherClient, code, pkce1.Verifier, Base + "/mcp"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongClient.StatusCode);
            Assert.Equal("invalid_grant", (await GatewayTestHttp.ReadJsonAsync(wrongClient)).GetProperty("error").GetString());
        }

        var (code2, pkce2) = await NewCodeAsync();
        using (var wrongRedirect = await fixture.PostFormAsync("/connect/token", new()
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["code"] = code2,
            ["redirect_uri"] = "http://127.0.0.1:8123/other",
            ["code_verifier"] = pkce2.Verifier,
            ["resource"] = Base + "/mcp",
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongRedirect.StatusCode);
            Assert.Equal("invalid_grant", (await GatewayTestHttp.ReadJsonAsync(wrongRedirect)).GetProperty("error").GetString());
        }

        var (code3, pkce3) = await NewCodeAsync();
        using (var wrongResource = await fixture.PostTokenAsync(clientId, code3, pkce3.Verifier, Base + "/odata"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongResource.StatusCode);
            var error = (await GatewayTestHttp.ReadJsonAsync(wrongResource)).GetProperty("error").GetString();
            Assert.True(error is "invalid_target" or "invalid_grant", error);
        }

        using var unknownClient = await fixture.PostTokenAsync("no-such-client", code3, pkce3.Verifier);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownClient.StatusCode);
        Assert.Equal("invalid_client", (await GatewayTestHttp.ReadJsonAsync(unknownClient)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task EveryAdministrativeRevocationEndsAccessOnTheNextRequest()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var approval = await fixture.CreateApprovalTokenAsync();

        async Task<(string ClientId, string Access)> NewSessionAsync()
        {
            var (clientId, access, _) = await fixture.SignInAsync(approval.Secret);
            Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(access));
            return (clientId, access);
        }

        // One token.
        var (clientA, accessA) = await NewSessionAsync();
        var tokenId = await fixture.FindAccessTokenIdAsync(clientA);
        Assert.True(await fixture.AdminAsync(admin => admin.RevokeTokenAsync(tokenId, CancellationToken.None)));
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(accessA));

        // One authorization grant.
        var (clientB, accessB) = await NewSessionAsync();
        var grantB = await fixture.AuthorizationIdOfAsync(clientB);
        Assert.Contains(await fixture.AdminAsync(admin => admin.ListAuthorizationsAsync(CancellationToken.None)), grant => grant.Id == grantB && grant.Status == "valid");
        Assert.True(await fixture.AdminAsync(admin => admin.RevokeAuthorizationAsync(grantB, CancellationToken.None)));
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(accessB));

        // Every grant of one client.
        var (clientC, accessC) = await NewSessionAsync();
        var applicationC = await fixture.ApplicationIdAsync(clientC);
        Assert.True(await fixture.AdminAsync(admin => admin.RevokeClientGrantsAsync(applicationC, CancellationToken.None)) >= 1);
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(accessC));

        // Deleting the client removes it and its sessions.
        var (clientD, accessD) = await NewSessionAsync();
        var applicationD = await fixture.ApplicationIdAsync(clientD);
        Assert.True(await fixture.AdminAsync(admin => admin.DeleteClientAsync(applicationD, CancellationToken.None)));
        Assert.Equal(HttpStatusCode.Unauthorized, await fixture.CallApiAsync(accessD));
        var clients = await fixture.AdminAsync(admin => admin.ListClientsAsync(CancellationToken.None));
        Assert.DoesNotContain(clients, client => client.ClientId == clientD);
        Assert.Contains(clients, client => client.ClientId == clientA);
    }

    [Fact]
    public async Task TheConsentPageShowsTheRedirectTargetAndNeutralizesHostileClientNames()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var hostile = "<script>alert(1)</script>\u202EClaude \u200BDesktop\u0007";
        var clientId = await fixture.RegisterNamedAsync(hostile, "https://evil.example/cb?x=1&y=2");

        var url = $"/connect/authorize?client_id={clientId}&response_type=code&redirect_uri={Uri.EscapeDataString("https://evil.example/cb?x=1&y=2")}&state=s&code_challenge={Pkce.Create().Challenge}&code_challenge_method=S256";
        using var response = await fixture.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\u202E", html, StringComparison.Ordinal);
        Assert.DoesNotContain("\u200B", html, StringComparison.Ordinal);
        Assert.Contains("Claude Desktop", html, StringComparison.Ordinal);
        Assert.Contains("is sent to <code>https://evil.example/cb?x=1&amp;y=2</code>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IssuedTokensAndCodesAreNeverStoredInPlaintext()
    {
        using var directory = new OAuthDirectory();
        string access;
        string refresh;
        await using (var fixture = await OAuthFixture.StartAsync(directory))
        {
            (_, access, refresh) = await fixture.SignInAsync();
            Assert.Equal(HttpStatusCode.OK, await fixture.CallApiAsync(access));
        }

        var raw = new StringBuilder(Encoding.Latin1.GetString(await File.ReadAllBytesAsync(directory.DatabasePath)));
        foreach (var sidecar in new[] { directory.DatabasePath + "-wal" })
        {
            if (File.Exists(sidecar))
            {
                raw.Append(Encoding.Latin1.GetString(await File.ReadAllBytesAsync(sidecar)));
            }
        }

        var text = raw.ToString();
        Assert.Contains("OpenIddictTokens", text, StringComparison.Ordinal);
        Assert.DoesNotContain(access, text, StringComparison.Ordinal);
        Assert.DoesNotContain(refresh, text, StringComparison.Ordinal);
        Assert.DoesNotContain("atk_", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RateLimitsPinTheDocumentedWindowsAndIgnoreCaseAndTrailingSlash()
    {
        await using var fixture = await OAuthFixture.StartAsync(settings => settings["OAuth:DynamicRegistrationLimit"] = "10000");

        // Authorization page: 10 POSTs per 5 minutes, whatever the spelling of the path.
        var statuses = new List<HttpStatusCode>();
        foreach (var path in Enumerable.Range(0, 12).Select(static index => index % 3 == 0 ? "/connect/authorize" : index % 3 == 1 ? "/Connect/Authorize" : "/connect/authorize/"))
        {
            using var response = await fixture.PostFormAsync(path, new() { ["client_id"] = "x" });
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(10, statuses.Count(static status => status != HttpStatusCode.TooManyRequests));
        Assert.Equal([HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses.TakeLast(2));

        // Token endpoint: 60 per minute.
        var tokenStatuses = new List<HttpStatusCode>();
        foreach (var index in Enumerable.Range(0, 62))
        {
            using var response = await fixture.PostFormAsync(index % 2 == 0 ? "/connect/token" : "/CONNECT/token", new() { ["grant_type"] = "authorization_code" });
            tokenStatuses.Add(response.StatusCode);
        }

        Assert.Equal(60, tokenStatuses.Count(static status => status != HttpStatusCode.TooManyRequests));

        // The revocation endpoint shares that window, so it is throttled as well.
        using var revocation = await fixture.PostFormAsync("/connect/revocation", new() { ["client_id"] = "x", ["token"] = "y" });
        Assert.Equal(HttpStatusCode.TooManyRequests, revocation.StatusCode);

        // Registration: 20 per 10 minutes.
        var registered = 0;
        var refused = 0;
        foreach (var index in Enumerable.Range(0, 22))
        {
            using var response = await fixture.PostJsonAsync(index % 2 == 0 ? "/connect/register" : "/Connect/Register/", $$"""{"redirect_uris":["https://x.example/{{index}}"]}""");
            if (response.StatusCode == HttpStatusCode.Created)
            {
                registered++;
            }
            else
            {
                Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
                refused++;
            }
        }

        Assert.Equal(20, registered);
        Assert.Equal(2, refused);
    }

    [Fact]
    public async Task ReachingTheRegistrationLimitPrunesAbandonedClientsBeforeRefusing()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = await OAuthFixture.StartWithClockAsync(clock, settings => settings["OAuth:DynamicRegistrationLimit"] = "2");
        _ = await fixture.RegisterAsync();
        _ = await fixture.RegisterAsync();

        using var full = await fixture.PostJsonAsync("/connect/register", """{"redirect_uris":["https://x.example/a"]}""");
        Assert.Equal(HttpStatusCode.TooManyRequests, full.StatusCode);

        clock.Advance(TimeSpan.FromHours(2));
        using var afterPrune = await fixture.PostJsonAsync("/connect/register", """{"redirect_uris":["https://x.example/b"]}""");
        Assert.Equal(HttpStatusCode.Created, afterPrune.StatusCode);
    }

    [Fact]
    public async Task MaintenanceRemovesTokensThatAreLongExpired()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = await OAuthFixture.StartWithClockAsync(clock);
        _ = await fixture.SignInAsync();

        clock.Advance(TimeSpan.FromDays(60));
        var maintenance = fixture.Host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<OAuthMaintenanceService>().Single();
        var pruned = await maintenance.RunOnceAsync(CancellationToken.None);

        Assert.True(pruned.Tokens >= 1, $"Pruned tokens: {pruned.Tokens}");
    }

    [Theory]
    [InlineData("http://localhost:8080/cb")]
    [InlineData("http://127.0.0.1/cb")]
    [InlineData("http://[::1]:9000/cb")]
    [InlineData("https://claude.example/cb")]
    [InlineData("https://xn--exmple-cua.com/cb")]
    public async Task LoopbackAndHttpsRedirectUrisAreAccepted(string redirect)
    {
        await using var fixture = await OAuthFixture.StartAsync();
        using var response = await fixture.PostJsonAsync("/connect/register", $$"""{"redirect_uris":["{{redirect}}"]}""");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("http://localhost.evil.example/cb")]
    [InlineData("http://127.0.0.1.evil.example/cb")]
    [InlineData("http://localhost@evil.example/cb")]
    [InlineData("http://example.com/cb")]
    [InlineData("com.example.app:/cb")]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:text/html,x")]
    [InlineData("/relative/cb")]
    [InlineData("https://x.example/cb\u0000")]
    [InlineData("https://exämple.com/cb")]
    [InlineData("https://x.example/caf\u00e9")]
    public async Task LookAlikeAndNonWebRedirectUrisAreRefused(string redirect)
    {
        await using var fixture = await OAuthFixture.StartAsync();
        using var response = await fixture.PostJsonAsync("/connect/register", JsonSerializer.Serialize(new { redirect_uris = new[] { redirect } }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_redirect_uri", (await GatewayTestHttp.ReadJsonAsync(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task AnOverlongRedirectUriIsRefused()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        using var response = await fixture.PostJsonAsync("/connect/register", JsonSerializer.Serialize(new { redirect_uris = new[] { "https://x.example/" + new string('a', 2100) } }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AChunkedRegistrationBodyIsBoundedWhileItIsRead()
    {
        await using var fixture = await OAuthFixture.StartAsync();
        var padding = new string('a', 9000);
        using var content = new UnknownLengthContent("{\"redirect_uris\":[\"https://x.example/cb\"],\"client_name\":\"" + padding + "\"}");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var response = await fixture.Client.PostAsync("/connect/register", content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task TheControlStoreRunsInWriteAheadLogModeAndItsSidecarsAreOwnerOnly()
    {
        using var directory = new OAuthDirectory();
        await using var fixture = await OAuthFixture.StartAsync(directory);
        _ = await fixture.RegisterAsync();

        await using var scope = fixture.Host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TheSqlODataMcp.Persistence.CatalogStore.ControlStoreDbContext>();
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));

        if (!OperatingSystem.IsWindows())
        {
            foreach (var sidecar in new[] { directory.DatabasePath + "-wal", directory.DatabasePath + "-shm" }.Where(File.Exists))
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(sidecar));
            }
        }
    }

    [Fact]
    public async Task TheReadinessAndOAuthGatesIgnorePathCase()
    {
        using var directory = new OAuthDirectory();
        await File.WriteAllTextAsync(directory.DatabasePath + ".keys", "{\"Version\":\"1\",\"MasterKey\":\"AAAA\"}");
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()), settings => settings["Features:JsonApi"] = "true");
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(Base) });
        await Task.Delay(TimeSpan.FromSeconds(2));

        foreach (var path in new[] { "/Connect/Authorize", "/.WELL-KNOWN/openid-configuration", "/API/v1/catalog" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    private sealed class UnknownLengthContent(string text) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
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

    internal sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private long offsetTicks;

        public override DateTimeOffset GetUtcNow() => start + TimeSpan.FromTicks(Interlocked.Read(ref offsetTicks));

        public void Advance(TimeSpan by) => Interlocked.Add(ref offsetTicks, by.Ticks);
    }

    internal sealed class OAuthDirectory : IDisposable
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

    internal sealed record Pkce(string Verifier, string Challenge)
    {
        public static Pkce Create()
        {
            var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return new Pkce(verifier, challenge);
        }
    }

    internal sealed record AuthorizeOutcome(HttpStatusCode Status, string? Code, string? Location, string Body);

    internal sealed partial class OAuthFixture : IAsyncDisposable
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
            Action<IServiceCollection>? services = null,
            bool waitForReady = true)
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
            try
            {
                if (waitForReady)
                {
                    await GatewayTestHttp.WaitForReadyAsync(client, ReadyTimeout);
                }
            }
            catch (TimeoutException exception)
            {
                throw new TimeoutException(exception.Message + " Last log lines: " + string.Join(" | ", host.Logs.Messages.Where(static m => !m.StartsWith("Request", StringComparison.Ordinal) && !m.StartsWith("Execut", StringComparison.Ordinal) && !m.StartsWith("Setting", StringComparison.Ordinal) && !m.StartsWith("Writing", StringComparison.Ordinal)).TakeLast(15)), exception);
            }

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

        public async Task<CreatedApprovalToken> CreateApprovalTokenAsync(TimeSpan? lifetime = null)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ApprovalTokenStore>();
            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
            return await store.CreateAsync("test approval", now, lifetime is { } span ? now + span : null, CancellationToken.None);
        }

        public static async Task<OAuthFixture> StartWithClockAsync(MutableTimeProvider clock, Action<Dictionary<string, string?>>? configure = null) =>
            await StartAsync(new OAuthDirectory(), configure, owned: true, services: services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            });

        public async Task<string> RegisterNamedAsync(string clientName, string redirect)
        {
            using var response = await PostJsonAsync("/connect/register", JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["client_name"] = clientName,
                ["redirect_uris"] = new[] { redirect },
                ["token_endpoint_auth_method"] = "none",
                ["grant_types"] = GrantTypes,
                ["response_types"] = ResponseTypes,
            }));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await GatewayTestHttp.ReadJsonAsync(response)).GetProperty("client_id").GetString()!;
        }

        public Task<HttpResponseMessage> RefreshAsync(string clientId, string refreshToken) =>
            PostFormAsync("/connect/token", new()
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = clientId,
                ["refresh_token"] = refreshToken,
            });

        public async Task<(string ClientId, string Access, string Refresh)> SignInAsync(string? approvalSecret = null, string? resource = null)
        {
            var clientId = await RegisterAsync();
            var secret = approvalSecret ?? (await CreateApprovalTokenAsync()).Secret;
            var pkce = Pkce.Create();
            var code = await AuthorizeAsync(clientId, pkce.Challenge, secret, resource: resource, scope: "reporting:read offline_access");
            var tokens = await ExchangeAsync(clientId, code, pkce.Verifier, resource);
            return (clientId, tokens.GetProperty("access_token").GetString()!, tokens.GetProperty("refresh_token").GetString()!);
        }

        public async Task RevokeApprovalTokenAsync(Guid id)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ApprovalTokenStore>();
            Assert.True(await store.RevokeAsync(id, DateTimeOffset.UtcNow, CancellationToken.None));
        }

        public async Task<T> AdminAsync<T>(Func<OAuthAdministration, Task<T>> action)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<OAuthAdministration>());
        }

        public async Task<string> ApplicationIdAsync(string clientId)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var application = await applications.FindByClientIdAsync(clientId);
            return (await applications.GetIdAsync(application!))!;
        }

        public async Task<string> FindAccessTokenIdAsync(string clientId)
        {
            var applicationId = await ApplicationIdAsync(clientId);
            await using var scope = Host.Services.CreateAsyncScope();
            var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
            var seen = new List<string>();
            await foreach (var token in tokens.FindByApplicationIdAsync(applicationId))
            {
                var type = await tokens.GetTypeAsync(token);
                var payload = await tokens.GetPayloadAsync(token);
                seen.Add($"{type}/{(payload is null ? "no-payload" : "payload")}");
                if (string.Equals(type, OpenIddictConstants.TokenTypeIdentifiers.AccessToken, StringComparison.Ordinal))
                {
                    return (await tokens.GetIdAsync(token))!;
                }
            }

            throw new InvalidOperationException("No access token entry was found: " + string.Join(", ", seen));
        }

        public async Task<string> AuthorizationIdOfAsync(string clientId)
        {
            var applicationId = await ApplicationIdAsync(clientId);
            await using var scope = Host.Services.CreateAsyncScope();
            var authorizations = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
            await foreach (var authorization in authorizations.FindByApplicationIdAsync(applicationId))
            {
                return (await authorizations.GetIdAsync(authorization))!;
            }

            throw new InvalidOperationException("No authorization entry was found.");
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
