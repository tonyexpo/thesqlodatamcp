using System.Security.Cryptography;
using TheSqlODataMcp.Web.Hosting.Security;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>ADR 0023: purpose-bound keys derive independently from the master secret and never equal it.</summary>
public sealed class GatewayKeyMaterialTests
{
    [Fact]
    public void EachPurposeDerivesItsOwnStableKeyThatIsNotTheMasterSecret()
    {
        var master = RandomNumberGenerator.GetBytes(GatewayKeyMaterial.MasterKeyBytes);
        var material = GatewayKeyMaterial.FromConfiguredKey(master);
        var purposes = new[] { "openiddict-encryption-v1", "signing-key-encryption-v1", "data-protection-xml-v1" };

        var keys = purposes.Select(purpose => material.Derive(purpose)).ToArray();

        Assert.Equal(purposes.Length, keys.Select(Convert.ToHexString).Distinct().Count());
        Assert.All(keys, key => Assert.NotEqual(master, key));
        Assert.All(purposes.Zip(keys), pair => Assert.Equal(pair.Second, material.Derive(pair.First)));

        var other = GatewayKeyMaterial.FromConfiguredKey(RandomNumberGenerator.GetBytes(GatewayKeyMaterial.MasterKeyBytes));
        Assert.NotEqual(keys[0], other.Derive(purposes[0]));
        Assert.Throws<ArgumentException>(() => material.Derive(" "));
    }
}
