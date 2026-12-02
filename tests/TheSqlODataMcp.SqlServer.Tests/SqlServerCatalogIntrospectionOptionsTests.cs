using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.SqlServer.Tests;

public sealed class SqlServerCatalogIntrospectionOptionsTests
{
    [Fact]
    public void RequiresAtLeastOneIncludedSchema()
    {
        var ex = Assert.Throws<ArgumentException>(() => new SqlServerCatalogIntrospectionOptions([]));
        Assert.Contains("IncludedSchemas", ex.ParamName, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsWhitespaceOnlyAndPaddedSchemaNames()
    {
        Assert.Throws<ArgumentException>(() => new SqlServerCatalogIntrospectionOptions(["   "]));
        Assert.Throws<ArgumentException>(() => new SqlServerCatalogIntrospectionOptions([" sales"]));
    }

    [Fact]
    public void RejectsDuplicateSchemasCaseInsensitively()
    {
        Assert.Throws<ArgumentException>(() => new SqlServerCatalogIntrospectionOptions(["sales", "SALES"]));
    }

    [Fact]
    public void RejectsDuplicateExcludedObjectsCaseInsensitively()
    {
        Assert.Throws<ArgumentException>(() => new SqlServerCatalogIntrospectionOptions(
            ["sales"],
            ["sales.Invoices", "SALES.INVOICES"]));
    }

    [Theory]
    [InlineData("Invoices")]
    [InlineData(".Invoices")]
    [InlineData("sales.")]
    [InlineData("sales.Invoices.Archive")]
    public void RejectsMalformedExcludedObjectReferences(string reference)
    {
        Assert.Throws<ArgumentException>(() => new SqlServerCatalogIntrospectionOptions(["sales"], [reference]));
    }

    [Fact]
    public void RequiresAPositiveCommandTimeout()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlServerCatalogIntrospectionOptions(["sales"], commandTimeoutSeconds: 0));
    }
}
