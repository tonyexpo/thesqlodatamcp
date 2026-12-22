using System.Security.Cryptography;
using TheSqlODataMcp.Web.Hosting.Security;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>ADR 0023: purpose-bound keys derive independently from the master secret and never equal it.</summary>
public sealed class GatewayKeyMaterialTests
{
    [Fact]
    public void DerivationIsPinnedToHkdfSha256WithTheDocumentedSaltAndPurposeInfo()
    {
        var master = Enumerable.Range(1, GatewayKeyMaterial.MasterKeyBytes).Select(static value => (byte)value).ToArray();
        var material = GatewayKeyMaterial.FromConfiguredKey(master);

        foreach (var purpose in new[] { "openiddict-encryption-v1", "signing-key-encryption-v1", "data-protection-xml-v1" })
        {
            var expected = HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, "TheSqlODataMcp/master-key/v1"u8.ToArray(), System.Text.Encoding.UTF8.GetBytes(purpose));
            Assert.Equal(expected, material.Derive(purpose));
        }
    }

    [Fact]
    public void TheKeyRingUsesTheDerivedOpenIddictEncryptionKey()
    {
        var master = RandomNumberGenerator.GetBytes(GatewayKeyMaterial.MasterKeyBytes);
        var material = GatewayKeyMaterial.FromConfiguredKey(master);
        using var rsa = RSA.Create(2048);
        var ring = new GatewayCryptoKeyRing();

        ring.Load(material, [new TheSqlODataMcp.Persistence.Security.LoadedSigningKey(Guid.NewGuid(), rsa, DateTimeOffset.UtcNow, true)]);

        Assert.Equal(material.Derive("openiddict-encryption-v1"), ((Microsoft.IdentityModel.Tokens.SymmetricSecurityKey)ring.EncryptionKey).Key);
    }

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

    [Fact]
    public void AStaleTemporaryKeyFileLeftByAKilledCreatorIsRemovedAndARecentOneIsKept()
    {
        // REC-10: a creator killed between writing and moving leaves <key>.<guid>.tmp with key material in it.
        using var directory = new TemporaryDirectory();
        var keyPath = directory.DatabasePath + ".keys";
        var stale = keyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var recent = keyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var unrelated = keyPath + ".backup.tmp";
        foreach (var file in new[] { stale, recent, unrelated })
        {
            File.WriteAllText(file, "leftover");
        }

        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-1));
        File.SetLastWriteTimeUtc(unrelated, DateTime.UtcNow.AddHours(-1));

        _ = GatewayKeyMaterial.FromKeyFile(keyPath);

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent), "a file a live creator may still own is left alone");
        Assert.True(File.Exists(unrelated), "only files named like this creator's temporary files are touched");
        Assert.True(File.Exists(keyPath));
    }
}
