using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.SqlServer.Tests;

/// <summary>Q3-03: which SQL Server error numbers an operator must fix and which stay transient.</summary>
public sealed class SqlServerSourceErrorsTests
{
    [Fact]
    public void AFailedLoginIsPermanent()
    {
        Assert.Equal((CatalogSourceUnavailableException.LoginFailedCode, true), SqlServerSourceErrors.Classify([18456]));
    }

    [Theory]
    [InlineData(229)]
    [InlineData(230)]
    [InlineData(262)]
    [InlineData(297)]
    [InlineData(300)]
    [InlineData(916)]
    public void MissingPermissionsArePermanent(int number)
    {
        Assert.Equal((CatalogSourceUnavailableException.PermissionDeniedCode, true), SqlServerSourceErrors.Classify([number]));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(53)]
    [InlineData(64)]
    [InlineData(258)]
    [InlineData(4060)]
    [InlineData(10054)]
    [InlineData(40613)]
    [InlineData(49918)]
    public void ConnectivityTimeoutsAndOtherErrorsStayTransient(int number)
    {
        Assert.Equal((CatalogSourceUnavailableException.UnavailableCode, false), SqlServerSourceErrors.Classify([number]));
    }

    [Fact]
    public void NoErrorNumbersIsTransientAndALoginFailureWinsOverAPermissionError()
    {
        Assert.Equal((CatalogSourceUnavailableException.UnavailableCode, false), SqlServerSourceErrors.Classify([]));
        Assert.Equal((CatalogSourceUnavailableException.LoginFailedCode, true), SqlServerSourceErrors.Classify([229, 4060, 18456]));
        Assert.Equal((CatalogSourceUnavailableException.LoginFailedCode, true), SqlServerSourceErrors.Classify([18456, 229]));
        Assert.Equal((CatalogSourceUnavailableException.PermissionDeniedCode, true), SqlServerSourceErrors.Classify([4060, 229]));
        Assert.Throws<ArgumentNullException>(() => SqlServerSourceErrors.Classify(null!));
    }

    [Theory]
    [InlineData(206)]
    [InlineData(207)]
    [InlineData(208)]
    [InlineData(4104)]
    [InlineData(4121)]
    public void MissingObjectsAndColumnsAreSchemaDrift(int number)
    {
        Assert.True(SqlServerQueryExecutor.IsSchemaDrift(number));
    }

    [Theory]
    [InlineData(245)] // conversion failed: depends on the data
    [InlineData(248)] // integer overflow in a conversion
    [InlineData(515)] // NULL into a non-null column
    [InlineData(8114)] // error converting a data type
    [InlineData(8115)] // arithmetic overflow
    [InlineData(8134)] // divide by zero
    [InlineData(8152)] // string truncation
    [InlineData(-2)] // timeout
    [InlineData(18456)] // login failed
    public void ValueDrivenAndOtherErrorsAreNeverSchemaDrift(int number)
    {
        Assert.False(SqlServerQueryExecutor.IsSchemaDrift(number));
    }
}
