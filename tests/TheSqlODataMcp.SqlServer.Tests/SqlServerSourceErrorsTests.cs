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
}
