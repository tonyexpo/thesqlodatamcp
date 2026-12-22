using Microsoft.Data.SqlClient;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests;

/// <summary>
/// Q3-03 against a real SQL Server: a rejected login or an inaccessible database is reported as a permanent,
/// actionable source failure, while an unreachable server stays transient. The provider message never leaves the inner
/// exception, so a password in it cannot reach readiness, logs or the backoffice.
/// </summary>
[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class SqlServerSourceFailureIntegrationTests
{
    private const string ConnectionStringEnvironmentVariable = "THESQLODATAMCP_TEST_SQLSERVER_CONNECTION_STRING";

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task AWrongPasswordIsAPermanentLoginFailureThatDoesNotLeakTheSecret()
    {
        var baseline = RequireConfiguredConnection();
        var wrong = new SqlConnectionStringBuilder(baseline) { Password = "definitely-wrong-Password-42!", ConnectTimeout = 10 };
        var source = Source(wrong.ConnectionString);

        var failure = await Assert.ThrowsAsync<CatalogSourceUnavailableException>(() => source.IntrospectAsync(CancellationToken.None));

        Assert.True(failure.IsPermanent);
        Assert.Equal(CatalogSourceUnavailableException.LoginFailedCode, failure.Code);
        Assert.DoesNotContain("definitely-wrong", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task AMissingDatabaseIsAPermanentFailure()
    {
        var baseline = RequireConfiguredConnection();
        var missing = new SqlConnectionStringBuilder(baseline) { InitialCatalog = "TheSqlODataMcp_DoesNotExist_" + Guid.NewGuid().ToString("N"), ConnectTimeout = 10 };

        var failure = await Assert.ThrowsAsync<CatalogSourceUnavailableException>(() => Source(missing.ConnectionString).IntrospectAsync(CancellationToken.None));

        Assert.True(failure.IsPermanent);
        Assert.Equal(CatalogSourceUnavailableException.LoginFailedCode, failure.Code);
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task AnUnreachableServerStaysTransient()
    {
        var baseline = RequireConfiguredConnection();
        var unreachable = new SqlConnectionStringBuilder(baseline) { DataSource = "127.0.0.1,1", ConnectTimeout = 3 };

        var failure = await Assert.ThrowsAsync<CatalogSourceUnavailableException>(() => Source(unreachable.ConnectionString).IntrospectAsync(CancellationToken.None));

        Assert.False(failure.IsPermanent);
        Assert.Equal(CatalogSourceUnavailableException.UnavailableCode, failure.Code);
    }

    private static SqlServerTechnicalCatalogSource Source(string connectionString) =>
        new(connectionString, new SqlServerCatalogIntrospectionOptions(["dbo"]));

    private static string RequireConfiguredConnection()
    {
        var configured = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);
        Assert.False(string.IsNullOrWhiteSpace(configured), $"{ConnectionStringEnvironmentVariable} must name a real SQL Server for this test.");
        return configured!;
    }
}
