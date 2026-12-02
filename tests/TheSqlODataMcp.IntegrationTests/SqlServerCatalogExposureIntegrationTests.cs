using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests;

[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class SqlServerCatalogExposureIntegrationTests
{
    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task IncludedSchemasFilterDiscoveryInSqlAndDropCrossBoundaryForeignKeysWithWarnings()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var introspector = new SqlServerCatalogIntrospector(
                fixture.CatalogConnectionString,
                new SqlServerCatalogIntrospectionOptions(["sales"]));

            var catalog = await introspector.IntrospectAsync(timeout.Token);

            Assert.Equal(
                ["sales.InvoiceLines", "sales.InvoiceStatuses", "sales.Invoices", "sales.Payments"],
                catalog.Entities.Select(entity => entity.Identity.ToString()));
            Assert.DoesNotContain(catalog.Entities, entity => entity.Identity.Schema == "crm");
            Assert.DoesNotContain(catalog.Entities, entity => entity.Identity.Schema == "inventory");
            Assert.Contains(
                catalog.Warnings,
                warning => warning.Code == "catalog.foreignKeyTargetExcluded"
                    && warning.Subject == "sales.Invoices");
            Assert.Contains(
                catalog.Warnings,
                warning => warning.Code == "catalog.foreignKeyTargetExcluded"
                    && warning.Subject == "sales.InvoiceLines");

            // Checkpoint B: no hidden object name may reach any serializer. Warnings are persisted with the
            // technical catalog, so their text must not repeat the excluded target.
            var json = TechnicalCatalogCanonicalJson.Serialize(catalog);
            Assert.DoesNotContain("crm.", json, StringComparison.Ordinal);
            Assert.DoesNotContain("inventory.", json, StringComparison.Ordinal);
            Assert.DoesNotContain("CustomerAddresses", json, StringComparison.Ordinal);
            Assert.DoesNotContain("Products", json, StringComparison.Ordinal);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ExcludedObjectsNeverReachTheCatalog()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var introspector = new SqlServerCatalogIntrospector(
                fixture.CatalogConnectionString,
                new SqlServerCatalogIntrospectionOptions(["sales"], ["sales.Payments"]));

            var catalog = await introspector.IntrospectAsync(timeout.Token);

            Assert.DoesNotContain(catalog.Entities, entity => entity.Identity.ToString() == "sales.Payments");
            Assert.Equal(3, catalog.Entities.Count);
            Assert.DoesNotContain("sales.Payments", TechnicalCatalogCanonicalJson.Serialize(catalog), StringComparison.Ordinal);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }
}
