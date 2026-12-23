using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>SQL-15: the log pipeline never sees tokens, codes, verifiers, secrets, query literals or provider text.</summary>
public sealed partial class OAuthFlowTests
{
    private static readonly HttpStatusCode[] RefusedStatuses = [HttpStatusCode.Unauthorized, HttpStatusCode.UnsupportedMediaType];

    private const string LiteralMarker = "LITERAL-MARKER-91-needle";

    [Fact]
    public async Task NoLogLineCarriesCredentialsLiteralsOrProviderText()
    {
        // Everything at Trace: the floor, not the configured level, must keep third-party payload logging out.
        await using var fixture = await OAuthFixture.StartAsync(static settings =>
        {
            settings["Features:Mcp"] = "true";
            settings["Features:OData"] = "true";
            settings["Features:JsonApi"] = "true";
            settings["Logging:LogLevel:Default"] = "Trace";
            settings["Logging:LogLevel:Microsoft"] = "Trace";
            settings["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace";
            settings["Logging:LogLevel:OpenIddict"] = "Trace";
            settings["Logging:LogLevel:ModelContextProtocol"] = "Trace";
        });

        var clientId = await fixture.RegisterAsync();
        var approval = await fixture.CreateApprovalTokenAsync();
        var pkce = Pkce.Create();
        var code = await fixture.AuthorizeAsync(clientId, pkce.Challenge, approval.Secret, resource: Base + "/odata", scope: "reporting:read offline_access");
        var tokens = await fixture.ExchangeAsync(clientId, code, pkce.Verifier, resource: Base + "/odata");
        var access = tokens.GetProperty("access_token").GetString()!;
        var refresh = tokens.GetProperty("refresh_token").GetString()!;

        // Data requests with a literal in every adapter.
        using var odata = new HttpRequestMessage(HttpMethod.Get, "/odata/sales_Customers?$filter=Name%20eq%20'" + LiteralMarker + "'&$search=" + LiteralMarker);
        odata.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var odataResponse = await fixture.Client.SendAsync(odata);
        Assert.NotEqual(HttpStatusCode.InternalServerError, odataResponse.StatusCode);

        using var json = new HttpRequestMessage(HttpMethod.Post, "/api/v1/query")
        {
            Content = new StringContent("{\"version\":\"1.0\",\"from\":{\"entity\":\"sales.Customers\",\"alias\":\"c\"},\"select\":[{\"expression\":{\"field\":\"c.Name\"},\"alias\":\"n\"}],\"where\":{\"operator\":\"eq\",\"arguments\":[{\"field\":\"c.Name\"},{\"value\":\"" + LiteralMarker + "\"}]},\"page\":{\"limit\":5,\"offset\":0}}", Encoding.UTF8, "application/json"),
        };
        json.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var jsonResponse = await fixture.Client.SendAsync(json);
        Assert.NotEqual(HttpStatusCode.InternalServerError, jsonResponse.StatusCode);

        // A token in the target is not accepted and must not be logged either.
        using var inQuery = await fixture.Client.GetAsync("/odata/sales_Customers?access_token=" + Uri.EscapeDataString(access));
        Assert.Equal(HttpStatusCode.Unauthorized, inQuery.StatusCode);

        // Refresh, then revoke.
        using var refreshed = await fixture.RefreshAsync(clientId, refresh);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        using var revoke = await fixture.PostFormAsync("/connect/revocation", new() { ["client_id"] = clientId, ["token"] = access });
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);

        // Admin: a wrong login, so the secret comparison path runs.
        using var login = await fixture.Client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["bootstrap_token"] = "wrong-" + GatewayTestHost.AdminSecret }));

        var logs = string.Join("\n", fixture.Host.Logs.Everything);
        Assert.NotEmpty(fixture.Host.Logs.Everything);
        foreach (var secret in new[]
        {
            LiteralMarker, access, refresh, code, pkce.Verifier, pkce.Challenge, approval.Secret, GatewayTestHost.AdminSecret,
            "wrong-" + GatewayTestHost.AdminSecret,
        })
        {
            Assert.DoesNotContain(secret, logs, StringComparison.Ordinal);
        }

        // The floor holds: no request-target line from the web server and no payload logging from the protocol libraries.
        Assert.DoesNotContain(fixture.Host.Logs.Everything, static line => line.Contains("Request starting", StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Host.Logs.Everything, static line => line.Contains(" ModelContextProtocol", StringComparison.Ordinal) && line.StartsWith("[Trace]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAccessTokenInTheQueryStringOrAFormBodyIsNotAccepted()
    {
        await using var fixture = await OAuthFixture.StartAsync(static settings =>
        {
            settings["Features:Mcp"] = "true";
            settings["Features:OData"] = "true";
        });
        var (_, access, _) = await fixture.SignInAsync(resource: Base + "/odata");

        // Control: the header works.
        using var header = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog");
        header.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var withHeader = await fixture.Client.SendAsync(header);
        Assert.NotEqual(HttpStatusCode.Unauthorized, withHeader.StatusCode);

        foreach (var path in new[] { "/api/v1/catalog", "/odata", "/odata/$metadata" })
        {
            using var query = await fixture.Client.GetAsync(path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "access_token=" + Uri.EscapeDataString(access));
            Assert.Equal(HttpStatusCode.Unauthorized, query.StatusCode);
        }

        using var form = await fixture.PostFormAsync("/api/v1/query", new() { ["access_token"] = access });
        Assert.Equal(HttpStatusCode.Unauthorized, form.StatusCode);
        using var mcpForm = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["access_token"] = access }) };
        using var mcp = await fixture.Client.SendAsync(mcpForm);
        // The MCP route declares application/json only, so routing answers a form body 415 before authorization runs; either way
        // the token in the body is not used and nothing is served.
        Assert.Contains(mcp.StatusCode, RefusedStatuses);
    }
}
