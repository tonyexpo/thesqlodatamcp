using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-08 real-infrastructure evidence: the JSON API over the host's real SQL Server executor, with the
/// fixture catalog introspected from the live database.
/// </summary>
[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class JsonApiSqlServerIntegrationTests
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task EntityAnalyticalCatalogAndValidateRoutesWorkEndToEnd()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            using var directory = new TemporaryDirectory();
            var source = new SqlServerTechnicalCatalogSource(
                fixture.CatalogConnectionString,
                new SqlServerCatalogIntrospectionOptions(["sales", "crm"]));

            await using var host = GatewayTestHost.Create(
                directory.DatabasePath,
                source,
                settings =>
                {
                    settings["DataSource:ConnectionString"] = fixture.CatalogConnectionString;
                    settings["DataSource:IncludedSchemas:0"] = "sales";
                    settings["DataSource:IncludedSchemas:1"] = "crm";
                    settings["Features:JsonApi"] = "true";
                    settings["Features:HttpQueryMethod"] = "true";
                    settings["Query:TimeoutSeconds"] = "30";
                });
            host.ServiceOverrides = JsonApiTests.ApiFixture.UseTestAuthentication;
            using var client = host.CreateClient();
            client.DefaultRequestHeaders.Add(JsonApiTests.TestAuthHandler.Header, "tester");
            await GatewayTestHttp.WaitForReadyAsync(client, ReadyTimeout);

            // Catalog: exposed entities, keys, relationships and typed fields.
            using var catalogResponse = await client.GetAsync("/api/v1/catalog", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, catalogResponse.StatusCode);
            using var catalog = JsonDocument.Parse(await catalogResponse.Content.ReadAsStringAsync(timeout.Token));
            var names = catalog.RootElement.GetProperty("entities").EnumerateArray().Select(e => e.GetProperty("name").GetString()).ToArray();
            Assert.Contains("sales.Invoices", names);
            Assert.Contains("sales.InvoiceLines", names);
            Assert.Contains("crm.Customers", names);

            using var lines = await client.GetAsync("/api/v1/catalog/entities/sales.InvoiceLines", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, lines.StatusCode);
            using var linesDocument = JsonDocument.Parse(await lines.Content.ReadAsStringAsync(timeout.Token));
            Assert.Contains(
                linesDocument.RootElement.GetProperty("relationships").EnumerateArray(),
                relationship => relationship.GetProperty("target").GetString() == "sales.Invoices");

            // POST and QUERY return the same rows, typed values and total count.
            const string entityQuery = """
                {"version":"1.0","from":{"entity":"sales.Invoices","alias":"i"},
                 "select":[{"expression":{"field":"i.InvoiceId"},"alias":"id"},{"expression":{"field":"i.InvoiceNumber"},"alias":"number"},
                           {"expression":{"field":"i.InvoiceDate"},"alias":"date"},{"expression":{"field":"i.TotalDue"},"alias":"total"},
                           {"expression":{"field":"i.ExternalReference"},"alias":"ref"}],
                 "where":{"operator":"and","arguments":[
                    {"operator":"ge","arguments":[{"field":"i.InvoiceId"},{"value":10}]},
                    {"operator":"startsWith","arguments":[{"field":"i.InvoiceNumber"},{"value":"INV-0000"}]}]},
                 "orderBy":[{"expression":{"field":"i.InvoiceId"},"direction":"asc"}],
                 "page":{"limit":5,"offset":2},"includeTotalCount":true}
                """;
            using var post = await client.SendAsync(Request(HttpMethod.Post, entityQuery), timeout.Token);
            using var query = await client.SendAsync(Request(new HttpMethod("QUERY"), entityQuery), timeout.Token);
            Assert.Equal(HttpStatusCode.OK, post.StatusCode);
            Assert.Equal(HttpStatusCode.OK, query.StatusCode);
            using var postDocument = JsonDocument.Parse(await post.Content.ReadAsStringAsync(timeout.Token));
            using var queryDocument = JsonDocument.Parse(await query.Content.ReadAsStringAsync(timeout.Token));
            Assert.Equal(postDocument.RootElement.GetProperty("rows").GetRawText(), queryDocument.RootElement.GetProperty("rows").GetRawText());

            var rows = postDocument.RootElement.GetProperty("rows");
            Assert.Equal(5, rows.GetArrayLength());
            Assert.Equal(12, rows[0][0].GetInt32());
            Assert.Equal("INV-000012", rows[0][1].GetString());
            Assert.Equal("2024-01-12T09:00:00", rows[0][2].GetString());
            Assert.Equal(JsonValueKind.Number, rows[0][3].ValueKind);
            Assert.True(Guid.TryParse(rows[0][4].GetString(), out _));
            Assert.Equal(["int32", "string", "datetime", "decimal", "guid"], postDocument.RootElement.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("type").GetString()));
            Assert.Equal(90, postDocument.RootElement.GetProperty("metadata").GetProperty("totalCount").GetInt64());
            Assert.Equal(7, postDocument.RootElement.GetProperty("page").GetProperty("nextOffset").GetInt32());

            // Analytical query whose grouped expression carries a literal (N1) and a having alias.
            const string analytical = """
                {"version":"1.0","from":{"entity":"crm.Customers","alias":"c"},
                 "select":[{"expression":{"operator":"modulo","arguments":[{"field":"c.CustomerId"},{"value":3}]},"alias":"bucket"},
                           {"expression":{"aggregate":"count"},"alias":"n"}],
                 "groupBy":[{"operator":"modulo","arguments":[{"field":"c.CustomerId"},{"value":3}]}],
                 "having":{"operator":"gt","arguments":[{"alias":"n"},{"value":3}]},
                 "orderBy":[{"expression":{"alias":"bucket"},"direction":"asc"}],
                 "page":{"limit":10,"offset":0}}
                """;
            using var grouped = await client.SendAsync(Request(HttpMethod.Post, analytical), timeout.Token);
            Assert.Equal(HttpStatusCode.OK, grouped.StatusCode);
            using var groupedDocument = JsonDocument.Parse(await grouped.Content.ReadAsStringAsync(timeout.Token));
            Assert.Equal(
                [85L, 86L, 85L],
                groupedDocument.RootElement.GetProperty("rows").EnumerateArray().Select(row => row[1].GetInt64()));

            // validate classifies and types the query without running it.
            using var validated = await client.SendAsync(Request(HttpMethod.Post, analytical, "/api/v1/query/validate"), timeout.Token);
            Assert.Equal(HttpStatusCode.OK, validated.StatusCode);
            using var validatedDocument = JsonDocument.Parse(await validated.Content.ReadAsStringAsync(timeout.Token));
            Assert.Equal("analytical", validatedDocument.RootElement.GetProperty("queryClass").GetString());
            Assert.Equal(["int64", "int64"], validatedDocument.RootElement.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("type").GetString()));

            // A compile-time rule (offset without ordering on an analytical query) is a validation error, not a 500.
            var noOrder = analytical.Replace("\"offset\":0", "\"offset\":1", StringComparison.Ordinal)
                .Replace("\"orderBy\":[{\"expression\":{\"alias\":\"bucket\"},\"direction\":\"asc\"}],", string.Empty, StringComparison.Ordinal);
            using var rejected = await client.SendAsync(Request(HttpMethod.Post, noOrder, "/api/v1/query/validate"), timeout.Token);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            using var rejectedDocument = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(timeout.Token));
            Assert.Equal("cqm.orderRequired", rejectedDocument.RootElement.GetProperty("errors")[0].GetProperty("code").GetString());

            // An out-of-range numeric literal cannot be bound: a clean CQM error, never an unhandled exception.
            var huge = entityQuery.Replace("{\"value\":10}", "{\"value\":1e400}", StringComparison.Ordinal);
            using var overflow = await client.SendAsync(Request(HttpMethod.Post, huge), timeout.Token);
            Assert.True(overflow.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, overflow.StatusCode.ToString());
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    private static HttpRequestMessage Request(HttpMethod method, string body, string route = "/api/v1/query")
    {
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return new HttpRequestMessage(method, route) { Content = content };
    }
}
