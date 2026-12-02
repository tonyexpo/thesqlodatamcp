using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TheSqlODataMcp.Web.Hosting;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-07 TS-06: forwarded headers are honoured only from explicitly trusted proxies, spoofed headers
/// from any other peer cannot rewrite scheme/host, and the MCP origin policy is default-deny.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class GatewayTrustTests
{
    [Fact]
    public async Task ForwardedHeadersFromATrustedProxyRewriteSchemeAndHost()
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            new FakeCatalogSource(TestCatalog.Create()),
            settings =>
            {
                settings["Hosting:TrustForwardedHeaders"] = "true";
                settings["Hosting:PublicBaseUrl"] = "https://gateway.test";
                settings["Hosting:TrustedProxies:0"] = "10.1.2.3";
                settings["Hosting:ForwardedHeaderLimit"] = "2";
            });
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, TimeSpan.FromSeconds(15));

        var options = host.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>();
        Assert.Equal(2, options.Value.ForwardLimit);
        Assert.Equal(
            ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
            options.Value.ForwardedHeaders);
        Assert.Equal(new[] { IPAddress.Parse("10.1.2.3") }, options.Value.KnownProxies);
        Assert.Empty(options.Value.KnownIPNetworks);

        var context = CreateContext(IPAddress.Parse("10.1.2.3"));
        await InvokeAsync(options.Value, context);

        Assert.Equal("https", context.Request.Scheme);
        Assert.Equal("public.example", context.Request.Host.Value);
    }

    [Fact]
    public async Task SpoofedForwardedHeadersFromAnUntrustedPeerAreIgnored()
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            new FakeCatalogSource(TestCatalog.Create()),
            settings =>
            {
                settings["Hosting:TrustForwardedHeaders"] = "true";
                settings["Hosting:PublicBaseUrl"] = "https://gateway.test";
                settings["Hosting:TrustedProxies:0"] = "10.1.2.3";
            });
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, TimeSpan.FromSeconds(15));

        var options = host.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>();
        var context = CreateContext(IPAddress.Parse("10.9.9.9"));
        await InvokeAsync(options.Value, context);

        Assert.Equal("http", context.Request.Scheme);
        Assert.Equal("internal:8080", context.Request.Host.Value);
    }

    [Fact]
    public async Task DisabledForwardedHeadersTrustNothingIncludingLoopback()
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()));
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, TimeSpan.FromSeconds(15));

        var options = host.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>();
        Assert.Empty(options.Value.KnownProxies);
        Assert.Empty(options.Value.KnownIPNetworks);
        // ASP.NET Core treats empty lists as "trust every peer", so disabled means headers are not read.
        Assert.Equal(ForwardedHeaders.None, options.Value.ForwardedHeaders);

        var context = CreateContext(IPAddress.Loopback);
        await InvokeAsync(options.Value, context);
        Assert.Equal("http", context.Request.Scheme);
        Assert.Equal("internal:8080", context.Request.Host.Value);
    }

    [Fact]
    public async Task RequestsCannotChangeTheConfiguredPublicBaseUrl()
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()));
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, TimeSpan.FromSeconds(15));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/ready");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "evil.example");
        using var response = await client.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode);

        var settings = host.Services.GetRequiredService<GatewaySettings>();
        Assert.Equal(new Uri("https://gateway.test/"), settings.PublicBaseUrl);

        var forwarded = host.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        Assert.Equal(ForwardedHeaders.None, forwarded.ForwardedHeaders);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("https://app.example", true)]
    [InlineData("https://APP.example", true)]
    [InlineData("https://app.example:443", true)]
    [InlineData("https://other.example", false)]
    [InlineData("http://app.example", false)]
    [InlineData("null", false)]
    [InlineData("not an origin", false)]
    public void McpOriginPolicyIsDefaultDeny(string? origin, bool expected)
    {
        var policy = new McpOriginPolicy([new Uri("https://app.example")]);
        Assert.Equal(expected, policy.IsAllowed(origin));
    }

    [Fact]
    public void EmptyMcpOriginListTrustsOnlyRequestsWithoutAnOrigin()
    {
        var policy = new McpOriginPolicy([]);
        Assert.True(policy.IsAllowed(null));
        Assert.False(policy.IsAllowed("https://app.example"));
    }

    private static DefaultHttpContext CreateContext(IPAddress remoteAddress)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remoteAddress;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("internal:8080");
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        context.Request.Headers["X-Forwarded-Host"] = "public.example";
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static Task InvokeAsync(ForwardedHeadersOptions options, DefaultHttpContext context)
    {
        var middleware = new ForwardedHeadersMiddleware(
            static _ => Task.CompletedTask,
            NullLoggerFactory.Instance,
            Options.Create(options));
        return middleware.Invoke(context);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), "thesqlodatamcp-trust-" + Guid.NewGuid().ToString("N"));

        public TemporaryDirectory()
        {
            Directory.CreateDirectory(path);
            DatabasePath = Path.Combine(path, "gateway.db");
        }

        public string DatabasePath { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
