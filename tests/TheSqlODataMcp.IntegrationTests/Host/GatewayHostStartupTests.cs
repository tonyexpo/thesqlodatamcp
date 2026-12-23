using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.Web.Hosting;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-07 acceptance: host lifecycle, control-store migration, bootstrap/validation/activation order,
/// readiness semantics, restart, clock rollback, invalid bootstrap and fail-safe configuration.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class GatewayHostStartupTests
{
    private static readonly TimeSpan ReadinessTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task LivenessAnswersWhileStartupIsBlockedAndReadinessWaits()
    {
        using var directory = new TemporaryDirectory();
        var source = new BlockingCatalogSource();
        await using var host = GatewayTestHost.Create(directory.DatabasePath, source);
        using var client = host.CreateClient();

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        using var notReady = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, notReady.StatusCode);
        var body = await GatewayTestHttp.ReadJsonAsync(notReady);
        Assert.Equal("not-ready", body.GetProperty("status").GetString());
        Assert.Equal("starting", body.GetProperty("reason").GetString());

        source.Gate.SetResult(TestCatalog.Create());

        var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
        Assert.Equal("ready", ready.GetProperty("status").GetString());
        Assert.Equal(1, ready.GetProperty("entities").GetInt32());
        Assert.True(ready.GetProperty("catalogRevision").GetInt64() > 0);
    }

    [Fact]
    public async Task ImportIfEmptyBuildsActivatesAndServesTheCatalog()
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()));
        using var client = host.CreateClient();

        var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
        Assert.Equal("ready", ready.GetProperty("status").GetString());
        Assert.Empty(ready.GetProperty("warnings").EnumerateArray());

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("no-store", live.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task RestartReusesThePersistedActiveRevision()
    {
        using var directory = new TemporaryDirectory();
        long firstRevision;

        await using (var first = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create())))
        {
            using var client = first.CreateClient();
            var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
            firstRevision = ready.GetProperty("catalogRevision").GetInt64();
        }

        var secondSource = new FakeCatalogSource(TestCatalog.Create());
        await using (var second = GatewayTestHost.Create(
            directory.DatabasePath,
            secondSource,
            settings => settings["Catalog:BootstrapMode"] = "ImportIfChanged"))
        {
            using var client = second.CreateClient();
            var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
            Assert.Equal(firstRevision, ready.GetProperty("catalogRevision").GetInt64());
            Assert.Equal(1, secondSource.Attempts);
        }
    }

    [Fact]
    public async Task DisabledModeWithoutAnActiveRevisionIsNotReady()
    {
        using var directory = new TemporaryDirectory();
        var source = new FakeCatalogSource(TestCatalog.Create());
        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            source,
            settings => settings["Catalog:BootstrapMode"] = "Disabled");
        using var client = host.CreateClient();

        var body = await GatewayTestHttp.WaitForReasonAsync(client, GatewayReadinessReasons.CatalogMissing, ReadinessTimeout);
        Assert.Equal("not-ready", body.GetProperty("status").GetString());
        Assert.Equal(0, source.Attempts);

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task DisabledModeWithAnActiveRevisionNeverIntrospects()
    {
        using var directory = new TemporaryDirectory();
        var seeded = await GatewayTestDatabase.SeedActiveRevisionAsync(directory.DatabasePath, DateTimeOffset.UtcNow.AddMinutes(-5));

        var source = new FakeCatalogSource(_ => throw new InvalidOperationException("Disabled mode must not introspect."));
        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            source,
            settings => settings["Catalog:BootstrapMode"] = "Disabled");
        using var client = host.CreateClient();

        var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
        Assert.Equal(seeded, ready.GetProperty("catalogRevision").GetInt64());
        Assert.Equal(0, source.Attempts);
    }

    [Fact]
    public async Task SourceOutageRetriesUntilTheSourceRecovers()
    {
        using var directory = new TemporaryDirectory();
        var source = new FakeCatalogSource(attempt => attempt < 3
            ? Task.FromException<TechnicalCatalog>(new CatalogSourceUnavailableException("source is down"))
            : Task.FromResult(TestCatalog.Create()));

        await using var host = GatewayTestHost.Create(directory.DatabasePath, source);
        using var client = host.CreateClient();

        using var notReady = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, notReady.StatusCode);

        var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
        Assert.Equal("ready", ready.GetProperty("status").GetString());
        Assert.Equal(3, source.Attempts);
    }

    [Fact]
    public async Task ASeparateYamlAndMarkdownBootstrapPairIsAppliedThroughConfigurationToARunningHost()
    {
        const string yaml = "catalogVersion: \"1.0\"\nentities:\n  - source: \"sales.Secrets\"\n    exposed: false\n";

        using var control = new TemporaryDirectory();
        await using (var plain = GatewayTestHost.Create(control.DatabasePath, new FakeCatalogSource(TestCatalogWithHidden.Create())))
        {
            using var plainClient = plain.CreateClient();
            var baseline = await GatewayTestHttp.WaitForReadyAsync(plainClient, ReadinessTimeout);
            Assert.Equal(3, baseline.GetProperty("entities").GetInt32());
        }

        using var directory = new TemporaryDirectory();
        var yamlPath = directory.WriteFile("catalog.yaml", yaml);
        var markdownPath = directory.WriteFile("catalog.md", "# Internal narrative\n");

        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            new FakeCatalogSource(TestCatalogWithHidden.Create()),
            settings =>
            {
                settings["Catalog:BootstrapYamlPath"] = yamlPath;
                settings["Catalog:BootstrapMarkdownPath"] = markdownPath;
            });
        using var client = host.CreateClient();

        var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
        Assert.Equal(2, ready.GetProperty("entities").GetInt32());
    }

    [Fact]
    public async Task InvalidBootstrapWithoutAnActiveRevisionIsNotReadyAndDoesNotRetry()
    {
        using var directory = new TemporaryDirectory();
        var overlayPath = directory.WriteFile("catalog.md", "---\ncatalogVersion: \"1.0\"\nnotARealKey: true\n---\n# Catalog\n");
        var source = new FakeCatalogSource(TestCatalog.Create());

        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            source,
            settings => settings["Catalog:BootstrapMarkdownPath"] = overlayPath);
        using var client = host.CreateClient();

        await GatewayTestHttp.WaitForReasonAsync(client, GatewayReadinessReasons.CatalogInvalid, ReadinessTimeout);
        Assert.Equal(1, source.Attempts);

        await Task.Delay(TimeSpan.FromMilliseconds(1_500));
        Assert.Equal(1, source.Attempts);
    }

    [Fact]
    public async Task InvalidBootstrapKeepsTheLastValidRevisionServing()
    {
        using var directory = new TemporaryDirectory();
        var seeded = await GatewayTestDatabase.SeedActiveRevisionAsync(directory.DatabasePath, DateTimeOffset.UtcNow.AddMinutes(-5));
        var overlayPath = directory.WriteFile("catalog.md", "this is not an overlay document");
        var source = new FakeCatalogSource(TestCatalog.Create());

        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            source,
            settings => settings["Catalog:BootstrapMarkdownPath"] = overlayPath);
        using var client = host.CreateClient();

        var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
        Assert.Equal(seeded, ready.GetProperty("catalogRevision").GetInt64());
        Assert.Contains(
            CatalogStartupWarningCodes.CatalogRefreshFailed,
            ready.GetProperty("warnings").EnumerateArray().Select(static item => item.GetString()));
    }

    [Fact]
    public async Task ClockRollbackKeepsTheLastValidRevisionInsteadOfActivatingANewerCandidate()
    {
        using var directory = new TemporaryDirectory();
        var seeded = await GatewayTestDatabase.SeedActiveRevisionAsync(
            directory.DatabasePath,
            DateTimeOffset.UtcNow.AddHours(1));

        // A different catalog guarantees the coordinator attempts a rebuild, which the store must refuse
        // because the effective clock is behind the active revision.
        var source = new FakeCatalogSource(TestCatalog.Create("crm"));
        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            source,
            settings => settings["Catalog:BootstrapMode"] = "ImportIfChanged");
        using var client = host.CreateClient();

        var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
        Assert.Equal(seeded, ready.GetProperty("catalogRevision").GetInt64());
        Assert.Contains(
            CatalogStartupWarningCodes.CatalogActivationRejected,
            ready.GetProperty("warnings").EnumerateArray().Select(static item => item.GetString()));
    }

    [Fact]
    public async Task OldControlStoreDatabaseIsMigratedBeforeServing()
    {
        using var directory = new TemporaryDirectory();
        await GatewayTestDatabase.ApplyInitialMigrationOnlyAsync(directory.DatabasePath);

        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()));
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);

        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<ControlStoreDbContext>()
            .UseSqlite($"Data Source={directory.DatabasePath}")
            .Options;
        await using var dbContext = new ControlStoreDbContext(options);
        Assert.Empty(await dbContext.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task EmptyAdminTokenDisablesTheAdministratorSurface()
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()));
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);

        var settings = host.Services.GetRequiredService<GatewaySettings>();
        Assert.False(settings.AdminEnabled);
        Assert.Null(settings.AdminBootstrapToken);

        using var admin = await client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.NotFound, admin.StatusCode);
    }

    [Theory]
    [InlineData("Mcp")]
    [InlineData("OData")]
    [InlineData("JsonApi")]
    [InlineData("HttpQueryMethod")]
    public async Task UnimplementedDataSurfacesAreAbsentAndDenyByDefault(string surface)
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()));
        using var client = host.CreateClient();
        var ready = await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);
        Assert.DoesNotContain("Customers", ready.ToString(), StringComparison.Ordinal);

        using var response = await client.GetAsync("/" + surface.ToLowerInvariant());
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ReadinessCarriesNoCatalogNamesOrObjectIdentities()
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(directory.DatabasePath, new FakeCatalogSource(TestCatalog.Create()));
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);

        using var response = await client.GetAsync("/health/ready");
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Customers", text, StringComparison.Ordinal);
        Assert.DoesNotContain("sales", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CustomerId", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LogsNeverContainSecrets()
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            new FakeCatalogSource(TestCatalog.Create()),
            settings => settings["Admin:BootstrapToken"] = GatewayTestHost.AdminSecret);
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, ReadinessTimeout);

        var logs = string.Join(Environment.NewLine, host.Logs.Messages);
        Assert.Contains("ready", logs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CONNECTION-SECRET-42", logs, StringComparison.Ordinal);
        Assert.DoesNotContain(GatewayTestHost.SourceSecret, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(GatewayTestHost.AdminSecret, logs, StringComparison.Ordinal);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), "thesqlodatamcp-test-" + Guid.NewGuid().ToString("N"));

        public TemporaryDirectory()
        {
            Directory.CreateDirectory(path);
            DatabasePath = Path.Combine(path, "gateway.db");
        }

        public string DatabasePath { get; }

        public string WriteFile(string name, string content)
        {
            var filePath = Path.Combine(path, name);
            File.WriteAllText(filePath, content);
            return filePath;
        }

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
