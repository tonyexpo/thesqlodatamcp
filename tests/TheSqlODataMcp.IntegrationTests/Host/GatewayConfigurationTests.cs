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

    [Theory]
    [InlineData("MaxPageSize", 5_001, "Query:MaxPageSize")]
    [InlineData("MaxJoins", 9, "Query:MaxJoins")]
    [InlineData("MaxGroupByFields", 13, "Query:MaxGroupByFields")]
    [InlineData("MaxExpressionDepth", 32, "Query:MaxExpressionDepth")]
    public void QueryLimitsAboveThePublishedBoundsFailValidation(string property, int value, string expected)
    {
        var query = new QuerySection();
        typeof(QuerySection).GetProperty(property)!.SetValue(query, value);
        var options = new GatewayOptions
        {
            DataSource = new DataSourceSection
            {
                ConnectionString = "Server=unused;Database=unused;User Id=user;Password=secret",
                IncludedSchemas = ["dbo"],
            },
            ControlStore = new ControlStoreSection { ConnectionString = "Data Source=unused.db" },
            Query = query,
        };

        var result = new GatewayOptionsValidator(AppContext.BaseDirectory).Validate(name: null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures ?? [], failure => failure.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void QueryLimitsAtThePublishedBoundsAreValid()
    {
        var options = new GatewayOptions
        {
            DataSource = new DataSourceSection
            {
                ConnectionString = "Server=unused;Database=unused;User Id=user;Password=secret",
                IncludedSchemas = ["dbo"],
            },
            ControlStore = new ControlStoreSection { ConnectionString = "Data Source=unused.db" },
            Query = new QuerySection { MaxPageSize = 5_000, MaxJoins = 8, MaxGroupByFields = 12, MaxExpressionDepth = 31 },
            Features = new FeaturesSection { OData = true },
            OData = new ODataSection { PageSize = 4_999 },
        };

        var result = new GatewayOptionsValidator(AppContext.BaseDirectory).Validate(name: null, options);

        Assert.False(result.Failed, string.Join("; ", result.Failures ?? []));
    }

    [Fact]
    public void InternationalizedPublicBaseUrlIsRefusedAndItsAsciiPunycodeFormIsAccepted()
    {
        static GatewayOptions OptionsWith(string publicBaseUrl) => new()
        {
            DataSource = new DataSourceSection
            {
                ConnectionString = "Server=unused;Database=unused;User Id=user;Password=secret",
                IncludedSchemas = ["dbo"],
            },
            ControlStore = new ControlStoreSection { ConnectionString = "Data Source=unused.db" },
            Hosting = new HostingSection { PublicBaseUrl = publicBaseUrl },
        };

        var validator = new GatewayOptionsValidator(AppContext.BaseDirectory);

        var unicode = validator.Validate(name: null, OptionsWith("https://exämple.com"));
        Assert.True(unicode.Failed);
        Assert.Contains(unicode.Failures ?? [], failure => failure.Contains("Hosting:PublicBaseUrl", StringComparison.Ordinal) && failure.Contains("ASCII", StringComparison.Ordinal));

        var punycode = validator.Validate(name: null, OptionsWith("https://xn--exmple-cua.com"));
        Assert.False(punycode.Failed, string.Join("; ", punycode.Failures ?? []));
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
    [InlineData("<generate: openssl rand -base64 48>")]
    [InlineData("<a-placeholder-copied-from-a-guide-0123456789>")]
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

    [Theory]
    [InlineData("Hostng:PublicBaseUrl", "Hostng", "Hosting")]
    [InlineData("Feature:OData", "Feature", "Features")]
    [InlineData("Oauth2:DynamicRegistrationLimit", "Oauth2", "OAuth")]
    public async Task AMisspelledTopLevelSectionFailsStartupWithASuggestion(string key, string unknown, string suggestion)
    {
        var message = await CaptureStartupFailureAsync(settings => settings[key] = "x");

        Assert.NotNull(message);
        Assert.Contains($"Unknown configuration section '{unknown}'", message, StringComparison.Ordinal);
        Assert.Contains($"Did you mean '{suggestion}'?", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnrelatedSectionsAndLeafValuesAreNotMistakenForTypos()
    {
        // Host sections and plain environment-style leaves (PATH, HOME, ...) must never trip the typo check.
        var message = await CaptureStartupFailureAsync(settings =>
        {
            settings["Kestrel:Limits:MaxConcurrentConnections"] = "100";
            settings["HostFiltering:AllowedHosts"] = "*";
            settings["SOME_ENVIRONMENT_VARIABLE"] = "value";
        });

        Assert.Null(message);
    }

    [Fact]
    public async Task OnlyNearMissesInEnvironmentVariablesAreReportedAndOtherProgramsVariablesAreIgnored()
    {
        var unrelated = "__UNRELATED_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var typo = "Hostng__PublicBaseUrl";
        Environment.SetEnvironmentVariable(unrelated + "__X", "1"); // an unnamed parent section, as a Nix profile creates
        try
        {
            var clean = await CaptureStartupFailureAsync(static _ => { });
            Assert.Null(clean);

            Environment.SetEnvironmentVariable(typo, "https://x.example");
            var failed = await CaptureStartupFailureAsync(static _ => { });
            Assert.NotNull(failed);
            Assert.Contains("Unknown configuration section 'Hostng'", failed, StringComparison.Ordinal);
            Assert.DoesNotContain("UNRELATED", failed, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(unrelated + "__X", null);
            Environment.SetEnvironmentVariable(typo, null);
        }
    }

    [Theory]
    [InlineData("Smtp__Host")]
    [InlineData("Docker__Host")]
    [InlineData("Quartz__Jobs__0")]
    [InlineData("Proxy__Url")]
    public async Task EnvironmentVariablesOfOtherProgramsAreNotMistakenForTypos(string name)
    {
        // CFG-01: a loose edit-distance threshold would reject unrelated sections that merely look a little like Mcp, Query or Admin.
        Environment.SetEnvironmentVariable(name, "1");
        try
        {
            Assert.Null(await CaptureStartupFailureAsync(static _ => { }));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void ConfigurationFailuresAreReportedWithoutAStackTraceOrSecrets()
    {
        var errors = new[] { "DataSource:ConnectionString is required.", "Query:DefaultPageSize must be between 1 and 5000." };
        Assert.True(GatewayStartupFailure.TryGetErrors(new GatewayConfigurationException(errors), out var fromGateway));
        Assert.Equal(errors, fromGateway);
        Assert.True(GatewayStartupFailure.TryGetErrors(
            new Microsoft.Extensions.Options.OptionsValidationException("name", typeof(GatewayOptions), errors), out var fromOptions));
        Assert.Equal(errors, fromOptions);
        Assert.False(GatewayStartupFailure.TryGetErrors(new InvalidOperationException("a real defect"), out _));

        using var writer = new StringWriter();
        var exitCode = GatewayStartupFailure.Report(errors, writer);

        var text = writer.ToString();
        Assert.Equal(78, exitCode);
        Assert.Contains("cannot start", text, StringComparison.Ordinal);
        Assert.Contains(" - DataSource:ConnectionString is required.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("range")]
    [InlineData("typo")]
    [InlineData("malformedFile")]
    public async Task ARealProcessWithInvalidConfigurationExitsWithCode78AndPrintsNoStackTrace(string mode)
    {
        var misspelledSection = mode == "typo";
        // The real entry point, in a child process: the pipeline is built and the host started exactly as for an operator.
        var runtimeConfig = Path.Combine(AppContext.BaseDirectory, "TheSqlODataMcp.IntegrationTests.runtimeconfig.json");
        var depsFile = Path.Combine(AppContext.BaseDirectory, "TheSqlODataMcp.IntegrationTests.deps.json");
        var web = Path.Combine(AppContext.BaseDirectory, "TheSqlODataMcp.Web.dll");
        Assert.True(File.Exists(runtimeConfig) && File.Exists(depsFile) && File.Exists(web), "the host assembly and its runtime files must be in the test output");

        using var directory = new TemporaryDirectory();
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(directory.DatabasePath)!,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "exec", "--runtimeconfig", runtimeConfig, "--depsfile", depsFile, web })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DataSource__ConnectionString"] = "Server=unused;User Id=u;Password=never-printed-secret";
        start.Environment["DataSource__IncludedSchemas__0"] = "sales";
        start.Environment["ControlStore__ConnectionString"] = $"Data Source={directory.DatabasePath}";
        if (mode == "malformedFile")
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(directory.DatabasePath)!, "appsettings.json"), "{ \"DataSource\": { not json");
        }

        if (misspelledSection)
        {
            start.Environment["Hostng__PublicBaseUrl"] = "https://x.example";
        }
        else if (mode == "range")
        {
            start.Environment["Query__DefaultPageSize"] = "999999";
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            var error = await process.StandardError.ReadToEndAsync(timeout.Token);
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            Assert.Equal(78, process.ExitCode);
            Assert.Contains("cannot start: the configuration is invalid", error, StringComparison.Ordinal);
            Assert.Contains(
                mode switch
                {
                    "typo" => "Unknown configuration section 'Hostng'",
                    "malformedFile" => "Failed to load configuration from file",
                    _ => "Query:DefaultPageSize",
                },
                error,
                StringComparison.Ordinal);
            Assert.DoesNotContain("Unhandled exception", error + output, StringComparison.Ordinal);
            Assert.DoesNotContain("   at ", error + output, StringComparison.Ordinal);
            Assert.DoesNotContain("never-printed-secret", error + output, StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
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
