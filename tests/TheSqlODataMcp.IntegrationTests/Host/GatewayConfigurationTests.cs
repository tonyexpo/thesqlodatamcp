using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-07 TS-06: fail-safe configuration. Every invalid setting must stop startup with a message that
/// names the key, and must never echo a secret. Valid trust configuration must produce the expected
/// forwarded-header trust boundaries.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class GatewayConfigurationTests
{
    [Fact]
    public void MissingSourceConnectionStringFailsStartupNamingTheKey()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings => settings["DataSource:ConnectionString"] = string.Empty);
        Assert.NotNull(message);
        Assert.Contains("DataSource:ConnectionString", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyIncludedSchemasFailsStartup()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings =>
        {
            settings["DataSource:IncludedSchemas:0"] = string.Empty;
            settings.Remove("DataSource:IncludedSchemas:1");
            settings["DataSource:IncludedSchemas"] = null;
        });
        Assert.NotNull(message);
        Assert.Contains("DataSource:IncludedSchemas", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownConfigurationKeyFailsStartup()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings => settings["DataSource:Typo"] = "value");
        Assert.NotNull(message);
        Assert.Contains("DataSource", message!, StringComparison.Ordinal);
        Assert.Contains("Typo", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void InMemoryControlStoreIsRejected()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings => settings["ControlStore:ConnectionString"] = "Data Source=:memory:");
        Assert.NotNull(message);
        Assert.Contains("ControlStore:ConnectionString", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void ShortAdminTokenFailsStartupWithoutEchoingTheToken()
    {
        using var directory = new TemporaryDirectory();
        const string token = "too-short";
        var message = CaptureStartupFailure(settings => settings["Admin:BootstrapToken"] = token);
        Assert.NotNull(message);
        Assert.Contains("Admin:BootstrapToken", message!, StringComparison.Ordinal);
        Assert.DoesNotContain(token, message!, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaceholderAdminTokenFailsStartup()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings => settings["Admin:BootstrapToken"] = "changeme");
        Assert.NotNull(message);
        Assert.Contains("Admin:BootstrapToken", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void ForwardedHeadersWithoutATrustListFailStartup()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings =>
        {
            settings["Hosting:TrustForwardedHeaders"] = "true";
            settings["Hosting:PublicBaseUrl"] = "https://gateway.test";
        });
        Assert.NotNull(message);
        Assert.Contains("Hosting:TrustForwardedHeaders", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void ForwardedHeadersWithoutAPublicBaseUrlFailStartup()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings =>
        {
            settings["Hosting:TrustForwardedHeaders"] = "true";
            settings["Hosting:TrustedProxies:0"] = "10.1.2.3";
            settings["Hosting:PublicBaseUrl"] = string.Empty;
        });
        Assert.NotNull(message);
        Assert.Contains("Hosting:PublicBaseUrl", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void PlainHttpPublicBaseUrlIsRejectedForNonLoopbackHosts()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings => settings["Hosting:PublicBaseUrl"] = "http://gateway.test");
        Assert.NotNull(message);
        Assert.Contains("Hosting:PublicBaseUrl", message!, StringComparison.Ordinal);

        var loopback = CaptureStartupFailure(settings => settings["Hosting:PublicBaseUrl"] = "http://127.0.0.1:5080");
        Assert.Null(loopback);
    }

    [Fact]
    public void InvalidMcpOriginFailsStartup()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings => settings["Mcp:AllowedOrigins:0"] = "https://gateway.test/app");
        Assert.NotNull(message);
        Assert.Contains("Mcp:AllowedOrigins", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidTrustedProxyFailsStartup()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings =>
        {
            settings["Hosting:TrustForwardedHeaders"] = "true";
            settings["Hosting:PublicBaseUrl"] = "https://gateway.test";
            settings["Hosting:TrustedProxies:0"] = "not-an-ip";
        });
        Assert.NotNull(message);
        Assert.Contains("Hosting:TrustedProxies", message!, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidQueryLimitsFailStartup()
    {
        using var directory = new TemporaryDirectory();
        var message = CaptureStartupFailure(settings => settings["Query:DefaultPageSize"] = "5001");
        Assert.NotNull(message);
        Assert.Contains("Query:DefaultPageSize", message!, StringComparison.Ordinal);
    }

    private static string? CaptureStartupFailure(Action<Dictionary<string, string?>> configure)
    {
        using var directory = new TemporaryDirectory();
        using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()), configure);
        var exception = Record.Exception(() => host.CreateClient());
        return exception is null ? null : GatewayTestHttp.Describe(exception);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), "thesqlodatamcp-config-" + Guid.NewGuid().ToString("N"));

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
