using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-16: the sample deployment assets (database script, catalog overlay, configuration) work together. The sample
/// database is created from <c>deploy/sample/sample-database.sql</c> exactly as an operator would run it, the gateway is
/// started with <c>appsettings.sample.json</c> and the sample overlay under the read-only login the script creates, and
/// the result is checked against the database itself.
/// </summary>
[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class SampleDeploymentSqlServerIntegrationTests
{
    private const string Database = "TheSqlODataMcp_SampleTest";
    private const string ReaderLogin = "tsm_sample_reader_test";

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task TheSampleDatabaseOverlayAndConfigurationWorkTogetherUnderTheReadOnlyLogin()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        // Include an apostrophe: sqlcmd substitutes -v values textually and the script must keep the password literal.
        var password = $"Tsql!aA1_'{Convert.ToHexString(RandomNumberGenerator.GetBytes(12))}";
        await DropAsync(fixture.MasterConnectionString, timeout.Token);
        try
        {
            await RunSampleScriptAsync(fixture.MasterConnectionString, password, timeout.Token);

            var readerConnection = new SqlConnectionStringBuilder(fixture.MasterConnectionString)
            {
                InitialCatalog = Database,
                UserID = ReaderLogin,
                Password = password,
                IntegratedSecurity = false,
            }.ConnectionString;

            await AssertReaderIsLeastPrivilegedAsync(readerConnection, timeout.Token);

            var sample = LoadSampleSettings(readerConnection);
            using var directory = new TemporaryDirectory();
            var source = new SqlServerTechnicalCatalogSource(
                readerConnection,
                new SqlServerCatalogIntrospectionOptions(["sales"], ["sales.AuditLog"]));
            await using var host = GatewayTestHost.Create(
                directory.DatabasePath,
                source,
                settings =>
                {
                    foreach (var (key, value) in sample)
                    {
                        settings[key] = value;
                    }

                    settings["ControlStore:ConnectionString"] = $"Data Source={directory.DatabasePath}";
                    settings["Catalog:BootstrapMarkdownPath"] = Path.Combine(AppContext.BaseDirectory, "deploy", "sample", "catalog-overlay.md");
                });
            host.ServiceOverrides = JsonApiTests.ApiFixture.UseTestAuthentication;
            using var client = host.CreateClient();
            client.DefaultRequestHeaders.Add(JsonApiTests.TestAuthHandler.Header, "tester");
            var ready = await GatewayTestHttp.WaitForReadyAsync(client, TimeSpan.FromSeconds(60));
            Assert.Equal(5, ready.GetProperty("entities").GetInt32());

            // Exposure: the four tables and the view; the excluded table and the other schema never appear.
            using var catalogResponse = await client.GetAsync("/api/v1/catalog", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, catalogResponse.StatusCode);
            var catalogText = await catalogResponse.Content.ReadAsStringAsync(timeout.Token);
            using var catalog = JsonDocument.Parse(catalogText);
            var names = catalog.RootElement.GetProperty("entities").EnumerateArray().Select(e => e.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(
                ["sales.Customers", "sales.OrderLines", "sales.OrderSummary", "sales.Orders", "sales.Products"],
                names);
            Assert.DoesNotContain("AuditLog", catalogText, StringComparison.Ordinal);
            Assert.DoesNotContain("Salaries", catalogText, StringComparison.Ordinal);
            Assert.Contains("Use `OrderSummary` for totals per order", catalog.RootElement.GetProperty("publicGuide").GetString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Internal notes for administrators", catalogText, StringComparison.Ordinal);

            // The overlay's relationships and descriptions arrive through the foreign keys and the YAML.
            using var orders = await client.GetAsync("/api/v1/catalog/entities/sales.Orders", timeout.Token);
            var ordersText = await orders.Content.ReadAsStringAsync(timeout.Token);
            Assert.Equal(HttpStatusCode.OK, orders.StatusCode);
            Assert.Contains("sales.Customers", ordersText, StringComparison.Ordinal);
            Assert.Contains("One row per customer order.", ordersText, StringComparison.Ordinal);

            // The gateway's answer equals the database's own answer for the same question.
            var expected = await ReadOrdersByStatusAsync(fixture.MasterConnectionString, timeout.Token);
            const string query = """
                {"version":"1.0","from":{"entity":"sales.Orders","alias":"o"},
                 "select":[{"expression":{"field":"o.Status"},"alias":"status"},{"expression":{"aggregate":"count"},"alias":"n"}],
                 "groupBy":[{"field":"o.Status"}],
                 "orderBy":[{"expression":{"field":"o.Status"},"direction":"asc"}],
                 "page":{"limit":10,"offset":0}}
                """;
            using var content = new StringContent(query, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var answer = await client.PostAsync("/api/v1/query", content, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(timeout.Token));
            var actual = document.RootElement.GetProperty("rows").EnumerateArray()
                .Select(row => (row[0].GetString()!, row[1].GetInt64()))
                .ToArray();
            Assert.Equal(expected, actual);
            Assert.Equal(60, actual.Sum(static pair => pair.Item2));

            // The view is keyed by the overlay, so OData can serve it.
            using var metadata = await client.GetAsync("/odata/$metadata", timeout.Token);
            Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
            var metadataText = await metadata.Content.ReadAsStringAsync(timeout.Token);
            Assert.Contains("OrderSummary", metadataText, StringComparison.Ordinal);
            Assert.DoesNotContain("AuditLog", metadataText, StringComparison.Ordinal);
        }
        finally
        {
            await DropAsync(fixture.MasterConnectionString, CancellationToken.None);
        }
    }

    private static Dictionary<string, string?> LoadSampleSettings(string readerConnection)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "deploy", "sample", "appsettings.sample.json");
        var configuration = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build();
        var settings = configuration.AsEnumerable().Where(static pair => pair.Value is not null).ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal);

        // The sample must name its placeholders so a copy cannot start with a made-up secret.
        Assert.Contains("<reader password>", settings["DataSource:ConnectionString"], StringComparison.Ordinal);
        Assert.StartsWith("<", settings["Admin:BootstrapToken"], StringComparison.Ordinal);

        settings["DataSource:ConnectionString"] = readerConnection;
        settings["Admin:BootstrapToken"] = string.Empty;
        return settings;
    }

    private static async Task AssertReaderIsLeastPrivilegedAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        Assert.Equal(60, await ScalarAsync(connection, "SELECT COUNT(*) FROM sales.Orders", cancellationToken));
        foreach (var forbidden in new[]
        {
            "SELECT COUNT(*) FROM hr.Salaries",
            "SELECT COUNT(*) FROM sales.AuditLog",
            "INSERT INTO sales.Customers (CustomerId, Name, CountryCode, Segment, CreatedOn) VALUES (999, N'x', 'IT', N'Retail', '2024-01-01')",
            "UPDATE sales.Orders SET Status = N'Cancelled'",
            "DELETE FROM sales.OrderLines",
            "CREATE TABLE sales.Evil (Id int)",
            "DROP TABLE sales.AuditLog",
        })
        {
            var exception = await Assert.ThrowsAsync<SqlException>(() => ScalarAsync(connection, forbidden, cancellationToken));
            // 229: object permission denied; 262: statement permission denied; 3701: cannot drop an object the principal may not alter.
            Assert.True(exception.Number is 229 or 262 or 3701, $"{forbidden} failed with error {exception.Number}");
        }
    }

    private static async Task<int> ScalarAsync(SqlConnection connection, string statement, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = statement;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? 0 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<(string, long)[]> ReadOrdersByStatusAsync(string masterConnection, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(masterConnection) { InitialCatalog = Database }.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status, COUNT_BIG(*) FROM sales.Orders GROUP BY Status ORDER BY Status";
        var rows = new List<(string, long)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add((reader.GetString(0), reader.GetInt64(1)));
        }

        return [.. rows];
    }

    private static async Task RunSampleScriptAsync(string masterConnection, string password, CancellationToken cancellationToken)
    {
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "deploy", "sample", "sample-database.sql"), cancellationToken);
        script = script
            .Replace("$(SampleDatabase)", Database, StringComparison.Ordinal)
            .Replace("$(ReaderLogin)", ReaderLogin, StringComparison.Ordinal)
            .Replace("$(ReaderPassword)", password.Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal);
        await using var connection = new SqlConnection(masterConnection);
        await connection.OpenAsync(cancellationToken);
        foreach (var batch in SqlServerFixtureGoSplitter.Split(script))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = batch.Sql;
            command.CommandTimeout = 120;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task DropAsync(string masterConnection, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(masterConnection);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            IF DB_ID(N'{Database}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{Database}];
            END;
            IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'{ReaderLogin}') DROP LOGIN [{ReaderLogin}];
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
