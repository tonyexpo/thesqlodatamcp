using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;
using Xunit;

namespace TheSqlODataMcp.Persistence.Tests;

public sealed class ControlStoreFailureClassificationTests
{
    [Fact]
    public void ProviderFailuresAreControlStoreFailuresEvenWhenEfWrapsThem()
    {
        var locked = new SqliteException("database is locked", 5);

        Assert.True(CatalogStartupRunner.IsControlStoreFailure(locked));
        Assert.True(CatalogStartupRunner.IsControlStoreFailure(new DbUpdateException("save failed", locked)));
        Assert.True(CatalogStartupRunner.IsControlStoreFailure(new IOException("disk")));
    }

    [Fact]
    public void ACatalogOrProgrammingErrorIsNotRetriedAsAControlStoreFailure()
    {
        Assert.False(CatalogStartupRunner.IsControlStoreFailure(new InvalidOperationException("bug")));
        Assert.False(CatalogStartupRunner.IsControlStoreFailure(new DbUpdateException("save failed", new InvalidOperationException("model"))));
    }
}
