using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using ModelContextProtocol.Client;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-14: one corpus, four front doors. The same questions asked through JSON <c>POST</c>, HTTP <c>QUERY</c>, MCP and OData
/// against the real SQL Server fixture must return the same rows in the same order with the same total. The gateway runs
/// as a database principal that is only a <c>db_datareader</c>, and the same test proves that principal cannot write, so the
/// equivalence is established for the account the product recommends and a write is impossible even if a query were forged.
/// </summary>
[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class CrossAdapterEquivalenceSqlServerIntegrationTests
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(60);

    private static readonly string[] Schemas = ["sales", "crm", "inventory"];

    private sealed record Case(string Name, string Cqm, string OData, long? ExpectedTotalAtLeast = null);

    private static readonly Case[] Corpus =
    [
        new(
            "filter, order, page and total",
            """
            {"version":"1.0","from":{"entity":"crm.Customers","alias":"c"},
             "select":[{"expression":{"field":"c.CustomerId"},"alias":"CustomerId"},{"expression":{"field":"c.DisplayName"},"alias":"DisplayName"},{"expression":{"field":"c.CountryCode"},"alias":"CountryCode"}],
             "where":{"operator":"and","arguments":[
               {"operator":"eq","arguments":[{"field":"c.CountryCode"},{"value":"IT"}]},
               {"operator":"eq","arguments":[{"field":"c.IsActive"},{"value":true}]}]},
             "orderBy":[{"expression":{"field":"c.CustomerId"},"direction":"asc"}],
             "page":{"limit":7,"offset":3},"includeTotalCount":true}
            """,
            "/odata/crm_Customers?$select=CustomerId,DisplayName,CountryCode&$filter=CountryCode eq 'IT' and IsActive eq true&$orderby=CustomerId&$top=7&$skip=3&$count=true",
            ExpectedTotalAtLeast: 10),
        new(
            "null test",
            """
            {"version":"1.0","from":{"entity":"crm.Customers","alias":"c"},
             "select":[{"expression":{"field":"c.CustomerId"},"alias":"CustomerId"},{"expression":{"field":"c.Email"},"alias":"Email"}],
             "where":{"operator":"isNull","arguments":[{"field":"c.Email"}]},
             "orderBy":[{"expression":{"field":"c.CustomerId"},"direction":"asc"}],
             "page":{"limit":6,"offset":0},"includeTotalCount":true}
            """,
            "/odata/crm_Customers?$select=CustomerId,Email&$filter=Email eq null&$orderby=CustomerId&$top=6&$count=true",
            ExpectedTotalAtLeast: 50),
        new(
            "text functions",
            """
            {"version":"1.0","from":{"entity":"crm.Customers","alias":"c"},
             "select":[{"expression":{"field":"c.CustomerId"},"alias":"CustomerId"},{"expression":{"field":"c.CustomerCode"},"alias":"CustomerCode"}],
             "where":{"operator":"and","arguments":[
               {"operator":"startsWith","arguments":[{"field":"c.CustomerCode"},{"value":"C00"}]},
               {"operator":"contains","arguments":[{"field":"c.DisplayName"},{"value":"Customer 1"}]},
               {"operator":"gt","arguments":[{"function":"length","arguments":[{"field":"c.DisplayName"}]},{"value":10}]}]},
             "orderBy":[{"expression":{"field":"c.CustomerId"},"direction":"asc"}],
             "page":{"limit":20,"offset":0},"includeTotalCount":true}
            """,
            "/odata/crm_Customers?$select=CustomerId,CustomerCode&$filter=startswith(CustomerCode,'C00') and contains(DisplayName,'Customer 1') and length(DisplayName) gt 10&$orderby=CustomerId&$top=20&$count=true",
            ExpectedTotalAtLeast: 1),
        new(
            "condition-position booleans",
            """
            {"version":"1.0","from":{"entity":"crm.Customers","alias":"c"},
             "select":[{"expression":{"field":"c.CustomerId"},"alias":"CustomerId"},{"expression":{"field":"c.IsActive"},"alias":"IsActive"}],
             "where":{"operator":"and","arguments":[
               {"operator":"eq","arguments":[{"field":"c.IsActive"},{"value":true}]},
               {"operator":"not","arguments":[{"operator":"eq","arguments":[{"field":"c.IsActive"},{"value":false}]}]},
               {"operator":"or","arguments":[
                 {"operator":"eq","arguments":[{"field":"c.IsActive"},{"value":true}]},
                 {"operator":"eq","arguments":[{"field":"c.CountryCode"},{"value":"US"}]},
                 {"operator":"eq","arguments":[{"field":"c.CountryCode"},{"value":"GB"}]}]}]},
             "orderBy":[{"expression":{"field":"c.CustomerId"},"direction":"asc"}],
             "page":{"limit":15,"offset":5},"includeTotalCount":true}
            """,
            "/odata/crm_Customers?$select=CustomerId,IsActive&$filter=IsActive and not (IsActive eq false) and (IsActive or CountryCode eq 'US' or CountryCode eq 'GB')&$orderby=CustomerId&$top=15&$skip=5&$count=true",
            ExpectedTotalAtLeast: 100),
        new(
            "bare boolean and negated boolean",
            """
            {"version":"1.0","from":{"entity":"crm.Customers","alias":"c"},
             "select":[{"expression":{"field":"c.CustomerId"},"alias":"CustomerId"},{"expression":{"field":"c.IsActive"},"alias":"IsActive"}],
             "where":{"operator":"not","arguments":[{"operator":"eq","arguments":[{"field":"c.IsActive"},{"value":true}]}]},
             "orderBy":[{"expression":{"field":"c.CustomerId"},"direction":"asc"}],
             "page":{"limit":50,"offset":0},"includeTotalCount":true}
            """,
            "/odata/crm_Customers?$select=CustomerId,IsActive&$filter=not IsActive&$orderby=CustomerId&$top=50&$count=true",
            ExpectedTotalAtLeast: 10),
        new(
            "set membership and disjunction",
            """
            {"version":"1.0","from":{"entity":"crm.Customers","alias":"c"},
             "select":[{"expression":{"field":"c.CustomerId"},"alias":"CustomerId"},{"expression":{"field":"c.IsActive"},"alias":"IsActive"}],
             "where":{"operator":"or","arguments":[
               {"operator":"in","arguments":[{"field":"c.CustomerId"},{"value":3},{"value":5},{"value":8},{"value":13}]},
               {"operator":"not","arguments":[{"operator":"eq","arguments":[{"field":"c.IsActive"},{"value":true}]}]}]},
             "orderBy":[{"expression":{"field":"c.CustomerId"},"direction":"desc"}],
             "page":{"limit":50,"offset":0},"includeTotalCount":true}
            """,
            "/odata/crm_Customers?$select=CustomerId,IsActive&$filter=CustomerId in (3,5,8,13) or not (IsActive eq true)&$orderby=CustomerId desc&$top=50&$count=true",
            ExpectedTotalAtLeast: 4),
        new(
            "decimals and arithmetic",
            """
            {"version":"1.0","from":{"entity":"sales.Invoices","alias":"i"},
             "select":[{"expression":{"field":"i.InvoiceId"},"alias":"InvoiceId"},{"expression":{"field":"i.Subtotal"},"alias":"Subtotal"},{"expression":{"field":"i.DiscountAmount"},"alias":"DiscountAmount"},{"expression":{"field":"i.TotalDue"},"alias":"TotalDue"}],
             "where":{"operator":"and","arguments":[
               {"operator":"gt","arguments":[{"operator":"subtract","arguments":[{"field":"i.Subtotal"},{"field":"i.DiscountAmount"}]},{"value":200}]},
               {"operator":"eq","arguments":[{"field":"i.DiscountAmount"},{"value":0}]}]},
             "orderBy":[{"expression":{"field":"i.InvoiceId"},"direction":"asc"}],
             "page":{"limit":10,"offset":0},"includeTotalCount":true}
            """,
            "/odata/sales_Invoices?$select=InvoiceId,Subtotal,DiscountAmount,TotalDue&$filter=(Subtotal sub DiscountAmount) gt 200 and DiscountAmount eq 0&$orderby=InvoiceId&$top=10&$count=true",
            ExpectedTotalAtLeast: 10),
        new(
            "timestamp range",
            """
            {"version":"1.0","from":{"entity":"sales.Invoices","alias":"i"},
             "select":[{"expression":{"field":"i.InvoiceId"},"alias":"InvoiceId"},{"expression":{"field":"i.InvoiceDate"},"alias":"InvoiceDate"}],
             "where":{"operator":"and","arguments":[
               {"operator":"ge","arguments":[{"field":"i.InvoiceDate"},{"value":"2024-03-01T00:00:00","type":"datetime"}]},
               {"operator":"lt","arguments":[{"field":"i.InvoiceDate"},{"value":"2024-03-05T00:00:00","type":"datetime"}]}]},
             "orderBy":[{"expression":{"field":"i.InvoiceId"},"direction":"asc"}],
             "page":{"limit":100,"offset":0},"includeTotalCount":true}
            """,
            "/odata/sales_Invoices?$select=InvoiceId,InvoiceDate&$filter=InvoiceDate ge 2024-03-01T00:00:00Z and InvoiceDate lt 2024-03-05T00:00:00Z&$orderby=InvoiceId&$top=100&$count=true",
            ExpectedTotalAtLeast: 4),
        new(
            "composite key table",
            """
            {"version":"1.0","from":{"entity":"inventory.StockBalances","alias":"s"},
             "select":[{"expression":{"field":"s.ProductId"},"alias":"ProductId"},{"expression":{"field":"s.WarehouseId"},"alias":"WarehouseId"},{"expression":{"field":"s.Quantity"},"alias":"Quantity"}],
             "where":{"operator":"le","arguments":[{"field":"s.ProductId"},{"value":3}]},
             "orderBy":[{"expression":{"field":"s.ProductId"},"direction":"asc"},{"expression":{"field":"s.WarehouseId"},"direction":"asc"}],
             "page":{"limit":50,"offset":0},"includeTotalCount":true}
            """,
            "/odata/inventory_StockBalances?$select=ProductId,WarehouseId,Quantity&$filter=ProductId le 3&$orderby=ProductId,WarehouseId&$top=50&$count=true",
            ExpectedTotalAtLeast: 1),
    ];

    private const string Aggregate = """
        {"version":"1.0","from":{"entity":"sales.Invoices","alias":"i"},
         "select":[{"expression":{"field":"i.CurrencyCode"},"alias":"currency"},{"expression":{"aggregate":"count","expression":{"field":"i.InvoiceId"}},"alias":"invoices"},{"expression":{"aggregate":"sum","expression":{"field":"i.TotalDue"}},"alias":"total"}],
         "groupBy":[{"field":"i.CurrencyCode"}],
         "orderBy":[{"expression":{"field":"i.CurrencyCode"},"direction":"asc"}],
         "page":{"limit":10,"offset":0}}
        """;

    private static readonly string[] WriteStatements =
    [
        "INSERT crm.Customers (CustomerCode, DisplayName, IsActive, CreatedDate) VALUES ('X9999', N'x', 1, '2024-01-01')",
        "UPDATE crm.Customers SET DisplayName = N'changed' WHERE CustomerId = 1",
        "DELETE crm.CustomerAddresses WHERE CustomerAddressId = 1",
        "TRUNCATE TABLE archive.Invoices",
        "CREATE TABLE sales.GatewayWriteProbe (Id int)",
        "ALTER TABLE crm.Customers ADD Probe int NULL",
        "DROP TABLE sales.Payments",
        "EXEC unsupported.RebuildFixtureCache",
        "CREATE VIEW sales.GatewayWriteProbeView AS SELECT 1 AS One",
        "GRANT SELECT ON crm.Customers TO public",
        "CREATE LOGIN gw_probe WITH PASSWORD = 'Probe_Pass_1234!'",
    ];

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task EveryAdapterAnswersTheCorpusIdenticallyAndTheGatewayAccountCannotWrite()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        var login = "gw_ro_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        var password = "Gw!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)) + "aZ9";
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var admin = fixture.CatalogConnectionString;
            await CreateReadOnlyPrincipalAsync(admin, login, password, timeout.Token);
            var readOnly = new SqlConnectionStringBuilder(admin) { UserID = login, Password = password }.ConnectionString;
            var before = await FingerprintAsync(admin, timeout.Token);

            using var directory = new TemporaryDirectory();
            var source = new SqlServerTechnicalCatalogSource(readOnly, new SqlServerCatalogIntrospectionOptions(Schemas));
            await using var host = GatewayTestHost.Create(
                directory.DatabasePath,
                source,
                settings =>
                {
                    settings["DataSource:ConnectionString"] = readOnly;
                    for (var index = 0; index < Schemas.Length; index++)
                    {
                        settings[$"DataSource:IncludedSchemas:{index}"] = Schemas[index];
                    }

                    settings["Features:JsonApi"] = "true";
                    settings["Features:HttpQueryMethod"] = "true";
                    settings["Features:OData"] = "true";
                    settings["Features:Mcp"] = "true";
                    settings["OData:PageSize"] = "100";
                    settings["Query:TimeoutSeconds"] = "30";
                });
            host.ServiceOverrides = JsonApiTests.ApiFixture.UseTestAuthentication;
            using var http = host.CreateClient();
            http.DefaultRequestHeaders.Add(JsonApiTests.TestAuthHandler.Header, "tester");
            await GatewayTestHttp.WaitForReadyAsync(http, ReadyTimeout);

            var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp },
                http,
                loggerFactory: null,
                ownsHttpClient: false);
            await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: timeout.Token);

            foreach (var item in Corpus)
            {
                var post = await RunJsonAsync(http, HttpMethod.Post, item.Cqm, timeout.Token);
                var query = await RunJsonAsync(http, new HttpMethod("QUERY"), item.Cqm, timeout.Token);
                var tool = await mcp.CallToolAsync("query_data", JsonSerializer.Deserialize<Dictionary<string, object?>>(item.Cqm)!, cancellationToken: timeout.Token);
                Assert.True(tool.IsError != true, item.Name + ": " + ((ModelContextProtocol.Protocol.TextContentBlock)tool.Content[0]).Text);
                using var mcpDocument = JsonDocument.Parse(tool.StructuredContent!.Value.GetRawText());

                // JSON POST, QUERY and MCP share one envelope: identical but for the elapsed time.
                var reference = Strip(post.RootElement);
                Assert.Equal(reference, Strip(query.RootElement));
                Assert.Equal(reference, Strip(mcpDocument.RootElement));

                var rows = post.RootElement.GetProperty("rows").EnumerateArray().Select(static row => row.EnumerateArray().Select(Normalize).ToArray()).ToArray();
                Assert.True(rows.Length > 0, item.Name + ": no rows");
                var total = post.RootElement.GetProperty("metadata").GetProperty("totalCount").GetInt64();
                Assert.True(total >= (item.ExpectedTotalAtLeast ?? 1), $"{item.Name}: total {total}");
                var columns = post.RootElement.GetProperty("columns").EnumerateArray().Select(static column => column.GetProperty("name").GetString()!).ToArray();

                // OData answers the same question with the same rows, order and count.
                using var odataResponse = await http.GetAsync(item.OData, timeout.Token);
                var odataText = await odataResponse.Content.ReadAsStringAsync(timeout.Token);
                Assert.True(odataResponse.StatusCode == HttpStatusCode.OK, item.Name + ": " + odataText);
                using var odata = JsonDocument.Parse(odataText);
                var odataRows = odata.RootElement.GetProperty("value").EnumerateArray()
                    .Select(row => columns.Select(column => Normalize(row.GetProperty(column))).ToArray()).ToArray();
                Assert.True(rows.Length == odataRows.Length, $"{item.Name}: {rows.Length} rows over JSON, {odataRows.Length} over OData");
                for (var index = 0; index < rows.Length; index++)
                {
                    Assert.True(rows[index].SequenceEqual(odataRows[index]), $"{item.Name} row {index}: [{string.Join('|', rows[index])}] != [{string.Join('|', odataRows[index])}]");
                }

                Assert.Equal(total, odata.RootElement.GetProperty("@odata.count").GetInt64());
            }

            // Analytical queries have no OData form (no $apply in v1) but are identical over JSON POST, QUERY and MCP.
            var aggregatePost = await RunJsonAsync(http, HttpMethod.Post, Aggregate, timeout.Token);
            var aggregateQuery = await RunJsonAsync(http, new HttpMethod("QUERY"), Aggregate, timeout.Token);
            var aggregateTool = await mcp.CallToolAsync("aggregate_data", JsonSerializer.Deserialize<Dictionary<string, object?>>(Aggregate)!, cancellationToken: timeout.Token);
            Assert.True(aggregateTool.IsError != true);
            using var aggregateMcp = JsonDocument.Parse(aggregateTool.StructuredContent!.Value.GetRawText());
            Assert.Equal(Strip(aggregatePost.RootElement), Strip(aggregateQuery.RootElement));
            Assert.Equal(Strip(aggregatePost.RootElement), Strip(aggregateMcp.RootElement));
            Assert.True(aggregatePost.RootElement.GetProperty("rows").GetArrayLength() >= 3);
            using var apply = await http.GetAsync("/odata/sales_Invoices?$apply=groupby((CurrencyCode))", timeout.Token);
            Assert.Equal(HttpStatusCode.NotImplemented, apply.StatusCode);

            // Every adapter refuses the same malformed question, naming the same stable code.
            const string Unknown = """{"version":"1.0","from":{"entity":"crm.Missing","alias":"m"},"select":[{"expression":{"field":"m.Id"},"alias":"Id"}],"page":{"limit":1,"offset":0}}""";
            using var postMissing = await http.SendAsync(Request(HttpMethod.Post, Unknown), timeout.Token);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, postMissing.StatusCode);
            using var postMissingDocument = JsonDocument.Parse(await postMissing.Content.ReadAsStringAsync(timeout.Token));
            var mcpMissing = await mcp.CallToolAsync("query_data", JsonSerializer.Deserialize<Dictionary<string, object?>>(Unknown)!, cancellationToken: timeout.Token);
            Assert.True(mcpMissing.IsError);
            using var mcpMissingDocument = JsonDocument.Parse(((ModelContextProtocol.Protocol.TextContentBlock)mcpMissing.Content[0]).Text);
            Assert.Equal(
                postMissingDocument.RootElement.GetProperty("errors")[0].GetProperty("code").GetString(),
                mcpMissingDocument.RootElement.GetProperty("error").GetProperty("code").GetString());
            using var odataMissing = await http.GetAsync("/odata/crm_Missing", timeout.Token);
            Assert.Equal(HttpStatusCode.NotFound, odataMissing.StatusCode);

            // No adapter offers a write.
            foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
            {
                using var oDataWrite = await http.SendAsync(new HttpRequestMessage(method, "/odata/crm_Customers(1)"), timeout.Token);
                Assert.Equal(HttpStatusCode.MethodNotAllowed, oDataWrite.StatusCode);
            }

            using var oDataPost = await http.PostAsync("/odata/crm_Customers", new StringContent("{}", Encoding.UTF8, "application/json"), timeout.Token);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, oDataPost.StatusCode);
            Assert.DoesNotContain(
                (await mcp.ListToolsAsync(cancellationToken: timeout.Token)).Select(static tool => tool.Name),
                static name => name.Contains("write", StringComparison.OrdinalIgnoreCase) || name.Contains("sql", StringComparison.OrdinalIgnoreCase) || name.Contains("insert", StringComparison.OrdinalIgnoreCase));

            // Least privilege: the account the gateway ran as is a reader and nothing else.
            await AssertReadOnlyPrincipalAsync(readOnly, timeout.Token);

            // And the whole run, every adapter included, left the data exactly as it was.
            Assert.Equal(before, await FingerprintAsync(admin, timeout.Token));
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
            await DropLoginAsync(fixture.CatalogConnectionString, login);
        }
    }

    private static async Task AssertReadOnlyPrincipalAsync(string readOnly, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(readOnly);
        await connection.OpenAsync(cancellationToken);

        Assert.Equal(0, await ScalarAsync(connection, "SELECT CONVERT(int, ISNULL(IS_SRVROLEMEMBER('sysadmin'), 0))", cancellationToken));
        Assert.Equal(0, await ScalarAsync(connection, "SELECT CONVERT(int, ISNULL(IS_MEMBER('db_owner'), 0))", cancellationToken));
        Assert.Equal(0, await ScalarAsync(connection, "SELECT CONVERT(int, ISNULL(IS_MEMBER('db_datawriter'), 0))", cancellationToken));
        Assert.Equal(1, await ScalarAsync(connection, "SELECT CONVERT(int, ISNULL(IS_MEMBER('db_datareader'), 0))", cancellationToken));

        var effective = new List<string>();
        await using (var permissions = new SqlCommand("SELECT permission_name FROM fn_my_permissions(NULL, 'DATABASE') ORDER BY permission_name", connection))
        await using (var reader = await permissions.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                effective.Add(reader.GetString(0));
            }
        }

        foreach (var forbidden in new[] { "INSERT", "UPDATE", "DELETE", "ALTER", "CONTROL", "EXECUTE", "CREATE TABLE", "CREATE VIEW", "CREATE PROCEDURE", "REFERENCES", "TAKE OWNERSHIP" })
        {
            Assert.DoesNotContain(forbidden, effective);
        }

        Assert.Contains("SELECT", effective);

        foreach (var statement in WriteStatements)
        {
            var failure = await Assert.ThrowsAnyAsync<SqlException>(async () =>
            {
                await using var command = new SqlCommand(statement, connection);
                await command.ExecuteNonQueryAsync(cancellationToken);
            });
            Assert.True(failure.Number is 229 or 262 or 297 or 300 or 1088 or 3701 or 15151 or 15247 or 2760, $"{statement}: error {failure.Number}: {failure.Message}");
        }
    }

    private static async Task CreateReadOnlyPrincipalAsync(string admin, string login, string password, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(admin);
        await connection.OpenAsync(cancellationToken);
        var database = connection.Database;
        foreach (var statement in new[]
        {
            $"USE [master]; CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF, DEFAULT_DATABASE = [{database}]",
            $"USE [{database}]; CREATE USER [{login}] FOR LOGIN [{login}]",
            $"USE [{database}]; ALTER ROLE db_datareader ADD MEMBER [{login}]",
        })
        {
            await using var command = new SqlCommand(statement, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task DropLoginAsync(string admin, string login)
    {
        try
        {
            var master = new SqlConnectionStringBuilder(admin) { InitialCatalog = "master" }.ConnectionString;
            await using var connection = new SqlConnection(master);
            await connection.OpenAsync(CancellationToken.None);
            await using var command = new SqlCommand($"IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'{login}') DROP LOGIN [{login}]", connection);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
        catch (SqlException)
        {
            // The disposable test server is rebuilt for each run; a leftover random login is harmless.
        }
    }

    private static async Task<string> FingerprintAsync(string admin, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(admin);
        await connection.OpenAsync(cancellationToken);
        var parts = new List<string>();
        foreach (var table in new[] { "crm.Customers", "crm.CustomerAddresses", "sales.Invoices", "sales.InvoiceLines", "sales.Payments", "inventory.StockBalances", "archive.Invoices" })
        {
            await using var command = new SqlCommand($"SELECT CONCAT(COUNT_BIG(*), ':', ISNULL(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0)) FROM {table}", connection);
            parts.Add(table + "=" + Convert.ToString(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture));
        }

        await using var objects = new SqlCommand("SELECT COUNT(*) FROM sys.objects WHERE is_ms_shipped = 0", connection);
        parts.Add("objects=" + Convert.ToString(await objects.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture));
        return string.Join(';', parts);
    }

    private static async Task<int> ScalarAsync(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task<JsonDocument> RunJsonAsync(HttpClient client, HttpMethod method, string body, CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(Request(method, body), cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{method} {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text);
    }

    private static HttpRequestMessage Request(HttpMethod method, string body)
    {
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return new HttpRequestMessage(method, "/api/v1/query") { Content = content };
    }

    /// <summary>The envelope without the one field that legitimately differs between two runs.</summary>
    private static string Strip(JsonElement envelope)
    {
        var node = JsonNode.Parse(envelope.GetRawText())!.AsObject();
        node["metadata"]!.AsObject().Remove("durationMs");
        return node.ToJsonString();
    }

    /// <summary>One comparable spelling per value: numbers by value, timestamps without zone, everything else as text.</summary>
    private static string Normalize(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => "∅",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => decimal.Parse(value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture).ToString("0.####################", CultureInfo.InvariantCulture),
        JsonValueKind.String => NormalizeText(value.GetString()!),
        _ => value.GetRawText(),
    };

    private static string NormalizeText(string text)
    {
        if (text.Length >= 19 && text[4] == '-' && text[7] == '-' && text[10] == 'T'
            && DateTime.TryParse(text.TrimEnd('Z'), CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp))
        {
            return timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }

        return text;
    }
}
