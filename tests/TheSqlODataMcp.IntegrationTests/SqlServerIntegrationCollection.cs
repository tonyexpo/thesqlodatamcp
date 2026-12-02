using Xunit;

namespace TheSqlODataMcp.IntegrationTests;

/// <summary>
/// QA8-01: the real-SQL tests share one fixed database in external-server mode. Keeping them in one
/// non-parallel collection prevents one test's bootstrap/teardown from destroying the other's fixture.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SqlServerIntegrationTestGroup
{
    public const string Name = "SqlServerIntegration";
}
