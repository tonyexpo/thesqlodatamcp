using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.OData.Edm.Csdl;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-12 real-infrastructure evidence: the OData adapter over the host's real SQL Server executor, with the fixture
/// catalog introspected from the live database. Every exposed entity set answers, the CSDL round-trips through the OData
/// reader, and OData results equal the JSON API's for the same semantics.
/// </summary>
[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class ODataSqlServerIntegrationTests
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ODataServesTheRealFixtureAndMatchesTheJsonApi()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            using var directory = new TemporaryDirectory();
            string[] schemas = ["sales", "crm", "inventory", "operations", "reporting", "archive"];
            var source = new SqlServerTechnicalCatalogSource(fixture.CatalogConnectionString, new SqlServerCatalogIntrospectionOptions(schemas));

            await using var host = GatewayTestHost.Create(
                directory.DatabasePath,
                source,
                settings =>
                {
                    settings["DataSource:ConnectionString"] = fixture.CatalogConnectionString;
                    for (var index = 0; index < schemas.Length; index++)
                    {
                        settings[$"DataSource:IncludedSchemas:{index}"] = schemas[index];
                    }

                    settings["Features:JsonApi"] = "true";
                    settings["Features:OData"] = "true";
                    settings["OData:PageSize"] = "20";
                    settings["Query:TimeoutSeconds"] = "30";
                });
            host.ServiceOverrides = JsonApiTests.ApiFixture.UseTestAuthentication;
            using var client = host.CreateClient();
            client.DefaultRequestHeaders.Add(JsonApiTests.TestAuthHandler.Header, "tester");
            await GatewayTestHttp.WaitForReadyAsync(client, ReadyTimeout);

            // The service document lists keyed tables only; the CSDL round-trips through the OData reader.
            using var serviceResponse = await client.GetAsync("/odata", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, serviceResponse.StatusCode);
            using var service = JsonDocument.Parse(await serviceResponse.Content.ReadAsStringAsync(timeout.Token));
            var sets = service.RootElement.GetProperty("value").EnumerateArray().Select(static item => item.GetProperty("name").GetString()!).ToArray();
            Assert.Contains("sales_Invoices", sets);
            Assert.Contains("inventory_StockBalances", sets);
            Assert.Contains("operations_TypeCoverage", sets);
            Assert.DoesNotContain(sets, static name => name.StartsWith("reporting_", StringComparison.Ordinal));
            Assert.DoesNotContain(sets, static name => name.StartsWith("unsupported_", StringComparison.Ordinal));

            using var metadata = await client.GetAsync("/odata/$metadata", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
            using (var reader = XmlReader.Create(new StringReader(await metadata.Content.ReadAsStringAsync(timeout.Token))))
            {
                var model = CsdlReader.Parse(reader);
                Assert.Equal(sets.Length, model.EntityContainer.Elements.OfType<Microsoft.OData.Edm.IEdmEntitySet>().Count());
            }

            // Every exposed entity set answers a first page against the real database.
            foreach (var set in sets)
            {
                using var page = await client.GetAsync($"/odata/{set}?$top=2", timeout.Token);
                Assert.True(page.StatusCode == HttpStatusCode.OK, $"{set}: {(int)page.StatusCode} {await page.Content.ReadAsStringAsync(timeout.Token)}");
            }

            // Types: the all-types table serializes as typed OData JSON.
            using var types = await client.GetAsync("/odata/operations_TypeCoverage?$top=1", timeout.Token);
            using var typeDocument = JsonDocument.Parse(await types.Content.ReadAsStringAsync(timeout.Token));
            var row = typeDocument.RootElement.GetProperty("value")[0];
            Assert.True(row.GetProperty("Flag").ValueKind is JsonValueKind.True or JsonValueKind.False);
            Assert.Equal(JsonValueKind.Number, row.GetProperty("DecimalValue").ValueKind);
            Assert.True(Guid.TryParse(row.GetProperty("GuidValue").GetString(), out _));
            Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", row.GetProperty("DateValue").GetString());
            Assert.Matches(@"^\d{2}:\d{2}:\d{2}(\.\d+)?$", row.GetProperty("TimeValue").GetString());
            Assert.EndsWith("Z", row.GetProperty("DateTime2Value").GetString(), StringComparison.Ordinal);
            Assert.Matches(@"^[A-Za-z0-9_-]*$", row.GetProperty("BinaryValue").GetString());

            // OData equals the JSON API: same rows, order, paging and total for the same semantics.
            const string odataQuery = "/odata/sales_Invoices?$filter=InvoiceId%20ge%2010%20and%20startswith(InvoiceNumber,'INV-0000')&$select=InvoiceId,InvoiceNumber&$orderby=InvoiceId&$top=5&$skip=2&$count=true";
            using var odata = await client.GetAsync(odataQuery, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, odata.StatusCode);
            using var odataDocument = JsonDocument.Parse(await odata.Content.ReadAsStringAsync(timeout.Token));
            const string jsonQuery = """
                {"version":"1.0","from":{"entity":"sales.Invoices","alias":"i"},
                 "select":[{"expression":{"field":"i.InvoiceId"},"alias":"id"},{"expression":{"field":"i.InvoiceNumber"},"alias":"number"}],
                 "where":{"operator":"and","arguments":[
                    {"operator":"ge","arguments":[{"field":"i.InvoiceId"},{"value":10}]},
                    {"operator":"startsWith","arguments":[{"field":"i.InvoiceNumber"},{"value":"INV-0000"}]}]},
                 "orderBy":[{"expression":{"field":"i.InvoiceId"},"direction":"asc"}],
                 "page":{"limit":5,"offset":2},"includeTotalCount":true}
                """;
            using var json = await client.SendAsync(Post(jsonQuery), timeout.Token);
            using var jsonDocument = JsonDocument.Parse(await json.Content.ReadAsStringAsync(timeout.Token));
            var odataRows = odataDocument.RootElement.GetProperty("value").EnumerateArray()
                .Select(static item => (item.GetProperty("InvoiceId").GetInt32(), item.GetProperty("InvoiceNumber").GetString())).ToArray();
            var jsonRows = jsonDocument.RootElement.GetProperty("rows").EnumerateArray()
                .Select(static item => (item[0].GetInt32(), item[1].GetString())).ToArray();
            Assert.Equal(5, odataRows.Length);
            Assert.Equal(jsonRows, odataRows);
            Assert.Equal(
                jsonDocument.RootElement.GetProperty("metadata").GetProperty("totalCount").GetInt64(),
                odataDocument.RootElement.GetProperty("@odata.count").GetInt64());

            // By key, by composite key and $count.
            using var byKey = await client.GetAsync("/odata/sales_Invoices(12)", timeout.Token);
            using var keyDocument = JsonDocument.Parse(await byKey.Content.ReadAsStringAsync(timeout.Token));
            Assert.Equal("INV-000012", keyDocument.RootElement.GetProperty("InvoiceNumber").GetString());
            using var composite = await client.GetAsync("/odata/inventory_StockBalances(ProductId=1,WarehouseId=1)", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, composite.StatusCode);
            using var absent = await client.GetAsync("/odata/sales_Invoices(999999)", timeout.Token);
            Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
            using var count = await client.GetAsync("/odata/sales_Invoices/$count?$filter=InvoiceId%20le%2010", timeout.Token);
            Assert.Equal("10", await count.Content.ReadAsStringAsync(timeout.Token));

            // Temporal literals reach the source as typed parameters: one hour of invoices by timestamp.
            using var temporal = await client.GetAsync(
                "/odata/sales_Invoices?$select=InvoiceId,InvoiceDate&$filter=InvoiceDate%20ge%202024-01-12T00:00:00Z%20and%20InvoiceDate%20lt%202024-01-13T00:00:00Z&$orderby=InvoiceId",
                timeout.Token);
            Assert.Equal(HttpStatusCode.OK, temporal.StatusCode);
            using var temporalDocument = JsonDocument.Parse(await temporal.Content.ReadAsStringAsync(timeout.Token));
            Assert.NotEqual(0, temporalDocument.RootElement.GetProperty("value").GetArrayLength());
            foreach (var item in temporalDocument.RootElement.GetProperty("value").EnumerateArray())
            {
                Assert.StartsWith("2024-01-12T", item.GetProperty("InvoiceDate").GetString(), StringComparison.Ordinal);
            }

            // Server-driven paging: following @odata.nextLink visits every row exactly once, in key order.
            using var total = await client.GetAsync("/odata/sales_Invoices?$filter=InvoiceId%20le%2090&$count=true&$top=1", timeout.Token);
            using var totalDocument = JsonDocument.Parse(await total.Content.ReadAsStringAsync(timeout.Token));
            var expected = totalDocument.RootElement.GetProperty("@odata.count").GetInt64();
            var ids = new List<int>();
            string? next = "/odata/sales_Invoices?$select=InvoiceId&$filter=InvoiceId%20le%2090";
            var pages = 0;
            while (next is not null)
            {
                using var page = await client.GetAsync(next, timeout.Token);
                var pageText = await page.Content.ReadAsStringAsync(timeout.Token);
                Assert.True(page.StatusCode == HttpStatusCode.OK, $"{next}: {(int)page.StatusCode} {pageText}");
                using var pageDocument = JsonDocument.Parse(pageText);
                ids.AddRange(pageDocument.RootElement.GetProperty("value").EnumerateArray().Select(static item => item.GetProperty("InvoiceId").GetInt32()));
                next = pageDocument.RootElement.TryGetProperty("@odata.nextLink", out var link) ? link.GetString() : null;
                Assert.True(++pages <= 10, "paging did not terminate");
            }

            Assert.Equal(expected, ids.Count);
            Assert.Equal(ids.Order(), ids);
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.Equal(5, pages);

            // A source-side rejection of an unsupported shape is a client error, never a 500.
            using var unsupported = await client.GetAsync("/odata/sales_Invoices?$expand=Customer", timeout.Token);
            Assert.Equal(HttpStatusCode.NotImplemented, unsupported.StatusCode);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    private static HttpRequestMessage Post(string body)
    {
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return new HttpRequestMessage(HttpMethod.Post, "/api/v1/query") { Content = content };
    }
}
