using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TheSqlODataMcp.Web.Hosting;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-07 TS-06: fail-safe configuration. Every invalid setting must stop startup with a message that
/// names the key, and must never echo a secret. The probe composes the same host pipeline as
/// <c>Program</c> (options + services + start), without the test-server wrapper whose failure path can
/// mask the real validation error with an ObjectDisposedException.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class GatewayConfigurationTests
{
    [Fact]
    public async Task MissingSourceConnectionStringFailsStartupNamingTheKey()
    {
        var message = await CaptureStartupFailureAsync(settings => settings["DataSource:ConnectionString"] = string.Empty);
        Assert.NotNull(message);
        Assert.Contains("DataSource:ConnectionString", message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyIncludedSchemasFailsValidation()
    {
        // The real appsettings.json contributes two entries; probe the validator directly so this asserts
        // the empty-list rule itself rather than the empty-entry rule (Q3b-03).
        var options = new GatewayOptions
        {
            DataSource = new DataSourceSection
            {
                ConnectionString = "Server=unused;Database=unused;User Id=user;Password=secret",
                IncludedSchemas = [],
            },
            ControlStore = new ControlStoreSection { ConnectionString = "Data Source=unused.db" },
        };

        var result = new GatewayOptionsValidator(AppContext.BaseDirectory).Validate(name: null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            result.Failures ?? [],
            failure => failure.Contains("DataSource:IncludedSchemas", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(101, 10_485_760, 64, "MaxConcurrentQueries")]
    [InlineData(0, 10_485_760, 64, "MaxConcurrentQueries")]
    [InlineData(8, 10_485_760, -1, "MaxQueuedQueries")]
    [InlineData(8, 10_485_760, 5_000, "MaxQueuedQueries")]
    [InlineData(100, 20_971_520, 64, "buffered result data")]
    public void ConcurrencyAndResultBudgetsThatCouldExhaustTheHostFailValidation(int concurrent, int resultBytes, int queued, string expected)
    {
        var options = new GatewayOptions
        {
            DataSource = new DataSourceSection
            {
                ConnectionString = "Server=unused;Database=unused;User Id=user;Password=secret",
                IncludedSchemas = ["dbo"],
            },
            ControlStore = new ControlStoreSection { ConnectionString = "Data Source=unused.db" },
            Query = new QuerySection { MaxConcurrentQueries = concurrent, MaxResultBytes = resultBytes, MaxQueuedQueries = queued },
        };

        var result = new GatewayOptionsValidator(AppContext.BaseDirectory).Validate(name: null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures ?? [], failure => failure.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("5000")]
    [InlineData("10000")]
    public void ODataPageSizeOutsideTheQueryBudgetFailsValidation(string pageSize)
    {
        var options = new GatewayOptions
        {
            DataSource = new DataSourceSection
            {
                ConnectionString = "Server=unused;Database=unused;User Id=user;Password=secret",
                IncludedSchemas = ["dbo"],
            },
            ControlStore = new ControlStoreSection { ConnectionString = "Data Source=unused.db" },
            Features = new FeaturesSection { OData = true },
            OData = new ODataSection { PageSize = int.Parse(pageSize, System.Globalization.CultureInfo.InvariantCulture) },
        };

        var result = new GatewayOptionsValidator(AppContext.BaseDirectory).Validate(name: null, options);

        Assert.True(result.Failed);
        Assert.Contains(
            result.Failures ?? [],
            failure => failure.Contains("OData:PageSize", StringComparison.Ordinal));
    }

    [Fact]
    public void ODataPageSizeIsNotValidatedWhileTheAdapterIsOff()
    {
        var options = new GatewayOptions
        {
            DataSource = new DataSourceSection
            {
                ConnectionString = "Server=unused;Database=unused;User Id=user;Password=secret",
                IncludedSchemas = ["dbo"],
            },
            ControlStore = new ControlStoreSection { ConnectionString = "Data Source=unused.db" },
            Query = new QuerySection { MaxRows = 500, MaxPageSize = 400 },
            OData = new ODataSection { PageSize = 1000 },
        };

        Assert.False(new GatewayOptionsValidator(AppContext.BaseDirectory).Validate(name: null, options).Failed);

        options.Features = new FeaturesSection { OData = true };
        var enabled = new GatewayOptionsValidator(AppContext.BaseDirectory).Validate(name: null, options);
        Assert.True(enabled.Failed);
        Assert.Contains(enabled.Failures ?? [], static failure => failure.Contains("OData:PageSize", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnknownConfigurationKeyFailsStartup()
    {
        var message = await CaptureStartupFailureAsync(settings => settings["DataSource:Typo"] = "value");
        Assert.NotNull(message);
        Assert.Contains("DataSource", message, StringComparison.Ordinal);
        Assert.Contains("Typo", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=file::memory:?cache=shared")]
    [InlineData("Data Source=file:memdb1?mode=memory&cache=shared")]
    public async Task InMemoryControlStoreIsRejected(string connectionString)
    {
        var message = await CaptureStartupFailureAsync(settings => settings["ControlStore:ConnectionString"] = connectionString);
        Assert.NotNull(message);
        Assert.Contains("ControlStore:ConnectionString", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ControlStoreDirectoryIsRejected()
    {
        var message = await CaptureStartupFailureAsync(
            settings => settings["ControlStore:ConnectionString"] = $"Data Source={Path.GetTempPath()}");
        Assert.NotNull(message);
        Assert.Contains("ControlStore:ConnectionString", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ShortAdminTokenFailsStartupWithoutEchoingTheToken()
    {
        const string token = "too-short";
        var message = await CaptureStartupFailureAsync(settings => settings["Admin:BootstrapToken"] = token);
        Assert.NotNull(message);
        Assert.Contains("Admin:BootstrapToken", message, StringComparison.Ordinal);
        Assert.DoesNotContain(token, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PlaceholderAdminTokenFailsStartup()
    {
        var message = await CaptureStartupFailureAsync(settings => settings["Admin:BootstrapToken"] = "changeme");
        Assert.NotNull(message);
        Assert.Contains("Admin:BootstrapToken", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("abababababababababababababababababab")]
    [InlineData("my-changeme-token-for-the-admin-surface")]
    [InlineData("Password-Password-Password-Password")]
    public async Task APredictableAdminTokenFailsStartupWithoutEchoingIt(string token)
    {
        var message = await CaptureStartupFailureAsync(settings => settings["Admin:BootstrapToken"] = token);
        Assert.NotNull(message);
        Assert.Contains("Admin:BootstrapToken", message, StringComparison.Ordinal);
        Assert.DoesNotContain(token, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForwardedHeadersWithoutATrustListFailStartup()
    {
        var message = await CaptureStartupFailureAsync(settings =>
        {
            settings["Hosting:TrustForwardedHeaders"] = "true";
            settings["Hosting:PublicBaseUrl"] = "https://gateway.test";
        });
        Assert.NotNull(message);
        Assert.Contains("Hosting:TrustForwardedHeaders", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForwardedHeadersWithoutAPublicBaseUrlFailStartup()
    {
        var message = await CaptureStartupFailureAsync(settings =>
        {
            settings["Hosting:TrustForwardedHeaders"] = "true";
            settings["Hosting:TrustedProxies:0"] = "10.1.2.3";
            settings["Hosting:PublicBaseUrl"] = string.Empty;
        });
        Assert.NotNull(message);
        Assert.Contains("Hosting:PublicBaseUrl", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PlainHttpPublicBaseUrlIsRejectedForNonLoopbackHosts()
    {
        var message = await CaptureStartupFailureAsync(settings => settings["Hosting:PublicBaseUrl"] = "http://gateway.test");
        Assert.NotNull(message);
        Assert.Contains("Hosting:PublicBaseUrl", message, StringComparison.Ordinal);

        var loopback = await CaptureStartupFailureAsync(settings =>
        {
            settings["Hosting:PublicBaseUrl"] = "http://127.0.0.1:5080";
            settings["Catalog:BootstrapMode"] = "Disabled";
        });
        Assert.Null(loopback);
    }

    [Fact]
    public async Task InvalidMcpOriginFailsStartup()
    {
        var message = await CaptureStartupFailureAsync(settings => settings["Mcp:AllowedOrigins:0"] = "https://gateway.test/app");
        Assert.NotNull(message);
        Assert.Contains("Mcp:AllowedOrigins", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidTrustedProxyFailsStartup()
    {
        var message = await CaptureStartupFailureAsync(settings =>
        {
            settings["Hosting:TrustForwardedHeaders"] = "true";
            settings["Hosting:PublicBaseUrl"] = "https://gateway.test";
            settings["Hosting:TrustedProxies:0"] = "not-an-ip";
        });
        Assert.NotNull(message);
        Assert.Contains("Hosting:TrustedProxies", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidQueryLimitsFailStartup()
    {
        var message = await CaptureStartupFailureAsync(settings => settings["Query:DefaultPageSize"] = "5001");
        Assert.NotNull(message);
        Assert.Contains("Query:DefaultPageSize", message, StringComparison.Ordinal);
    }

    private static async Task<string?> CaptureStartupFailureAsync(Action<Dictionary<string, string?>> configure)
    {
        using var directory = new TemporaryDirectory();
        var settings = GatewayTestHost.CreateSettings(directory.DatabasePath);
        configure(settings);
        return await ProbeStartupAsync(settings);
    }

    internal static async Task<string?> ProbeStartupAsync(Dictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Testing",
        });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddGatewayHosting(builder.Configuration, builder.Environment.ContentRootPath);

        WebApplication? app = null;
        try
        {
            app = builder.Build();
            await app.StartAsync();
            return null;
        }
        catch (Exception exception)
        {
            return GatewayTestHttp.Describe(exception);
        }
        finally
        {
            if (app is not null)
            {
                try
                {
                    await app.DisposeAsync();
                }
                catch (Exception)
                {
                    // A dispose failure must never replace the startup result this probe reports.
                }
            }
        }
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
