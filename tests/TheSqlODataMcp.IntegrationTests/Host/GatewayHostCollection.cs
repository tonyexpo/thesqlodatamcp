using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// Full-host tests start real <c>WebApplicationFactory</c> hosts and SQLite files; they are serialized so a
/// failure in one startup cannot perturb another test's in-process host.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GatewayHostTestGroup
{
    public const string Name = "Gateway host";
}
