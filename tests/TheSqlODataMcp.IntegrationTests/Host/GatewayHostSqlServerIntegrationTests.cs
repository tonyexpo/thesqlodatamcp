using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-07 real-infrastructure evidence: the host's provider-backed source adapter introspects the live
/// SQL Server fixture, the pipeline persists and activates the revision, and readiness serves the exposed
/// entity count without leaking catalog names.
/// </summary>
[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class GatewayHostSqlServerIntegrationTests
{
    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task HostBootstrapsFromRealSqlServerAndBecomesReady()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);

            var databasePath = GatewayTestHost.CreateDatabasePath();
            var source = new SqlServerTechnicalCatalogSource(
                fixture.CatalogConnectionString,
                new SqlServerCatalogIntrospectionOptions(["sales"]));

            await using var host = GatewayTestHost.Create(
                databasePath,
                source,
                settings =>
                {
                    settings["DataSource:ConnectionString"] = fixture.CatalogConnectionString;
                    settings["DataSource:IncludedSchemas:0"] = "sales";
                    settings["Catalog:BootstrapMode"] = "ImportIfEmpty";
                });

            using var client = host.CreateClient();
            var ready = await GatewayTestHttp.WaitForReadyAsync(client, TimeSpan.FromSeconds(60));

            Assert.Equal("ready", ready.GetProperty("status").GetString());
            Assert.Equal(4, ready.GetProperty("entities").GetInt32());
            Assert.True(ready.GetProperty("catalogRevision").GetInt64() > 0);

            using var live = await client.GetAsync("/health/live");
            Assert.True(live.IsSuccessStatusCode);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }
}
