using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.Security;
using TheSqlODataMcp.Web.Hosting.Security;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-09 acceptance: OpenIddict state, signing keys, Data Protection keys and hashed approval tokens persist in the
/// control store, survive a restart and a backup/restore rehearsal, and the database holds no plaintext secret.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class SecurityStoreHostTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static GatewayTestHost NewHost(string databasePath, Action<Dictionary<string, string?>>? configure = null) =>
        GatewayTestHost.Create(databasePath, new FakeCatalogSource(TestCatalog.Create()), configure);

    [Fact]
    public async Task TheKeyFileIsCreatedOwnerOnlyAndReusedAcrossRestarts()
    {
        using var directory = new TemporaryDirectory();
        string firstKeyId;
        string masterFingerprint;

        await using (var first = NewHost(directory.DatabasePath))
        {
            await WaitForControlStoreAsync(first);
            firstKeyId = SigningKeyId(first);
            Assert.True(File.Exists(directory.DatabasePath + ".keys"));
            masterFingerprint = Fingerprint(directory.DatabasePath + ".keys");

            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(directory.DatabasePath + ".keys"));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(directory.DatabasePath));
            }
        }

        await using var second = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(second);
        Assert.Equal(firstKeyId, SigningKeyId(second));
        Assert.Equal(masterFingerprint, Fingerprint(directory.DatabasePath + ".keys"));
    }

    [Fact]
    public async Task LooseDatabasePermissionsAreTightenedAtStartup()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var directory = new TemporaryDirectory();
        await File.WriteAllBytesAsync(directory.DatabasePath, []);
        File.SetUnixFileMode(directory.DatabasePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        await using var host = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(host);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(directory.DatabasePath));
    }

    [Fact]
    public async Task StateSurvivesARestartWithoutPlaintextSecretsInTheDatabase()
    {
        using var directory = new TemporaryDirectory();
        string approvalSecret;
        string protectedPayload;
        string keyId;
        byte[] signingPrivateKey;

        await using (var first = NewHost(directory.DatabasePath))
        {
            await WaitForControlStoreAsync(first);
            keyId = SigningKeyId(first);
            (approvalSecret, protectedPayload) = await CreateStateAsync(first);
            signingPrivateKey = ((Microsoft.IdentityModel.Tokens.RsaSecurityKey)first.Services.GetRequiredService<GatewayCryptoKeyRing>().SigningKeys[0]).Rsa.ExportPkcs8PrivateKey();
        }

        await using (var second = NewHost(directory.DatabasePath))
        {
            await WaitForControlStoreAsync(second);
            await AssertStateAsync(second, approvalSecret, protectedPayload, keyId);
        }

        var raw = Latin1(await File.ReadAllBytesAsync(directory.DatabasePath));
        Assert.DoesNotContain(approvalSecret, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(MasterKeyBase64(directory.DatabasePath + ".keys"), raw, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", raw, StringComparison.Ordinal);

        // The Data Protection key ring is stored encrypted: its plaintext XML carries <masterKey> with a <value>.
        Assert.Contains("DataProtectionKeys", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("<masterKey", raw, StringComparison.Ordinal);
        Assert.Contains("<encryptedKey", raw, StringComparison.Ordinal);
        Assert.DoesNotMatch("<value>(?!v1:)", raw);

        // The RSA signing key is not stored as raw PKCS#8 (DER) nor as its base64 form.
        var pkcs8 = signingPrivateKey;
        Assert.DoesNotContain(Latin1(pkcs8[33..99]), raw, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(pkcs8[33..99]), raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BackupAndRestoreWithTheKeyFileKeepsEverythingUsable()
    {
        using var source = new TemporaryDirectory();
        using var restored = new TemporaryDirectory();
        string approvalSecret;
        string protectedPayload;
        string keyId;

        await using (var first = NewHost(source.DatabasePath))
        {
            await WaitForControlStoreAsync(first);
            keyId = SigningKeyId(first);
            (approvalSecret, protectedPayload) = await CreateStateAsync(first);
        }

        File.Copy(source.DatabasePath, restored.DatabasePath);
        File.Copy(source.DatabasePath + ".keys", restored.DatabasePath + ".keys");

        await using var host = NewHost(restored.DatabasePath);
        await WaitForControlStoreAsync(host);
        await AssertStateAsync(host, approvalSecret, protectedPayload, keyId);
    }

    [Fact]
    public async Task RestoringTheDatabaseWithoutItsKeyMaterialFailsSafeInsteadOfCreatingNewKeys()
    {
        using var source = new TemporaryDirectory();
        using var restored = new TemporaryDirectory();

        await using (var first = NewHost(source.DatabasePath))
        {
            await WaitForControlStoreAsync(first);
            await CreateStateAsync(first);
        }

        File.Copy(source.DatabasePath, restored.DatabasePath);

        await using var host = NewHost(restored.DatabasePath);
        using var client = host.CreateClient();
        using var live = await client.GetAsync("/health/live");
        Assert.True(live.IsSuccessStatusCode);

        await Task.Delay(TimeSpan.FromSeconds(3));
        var state = host.Services.GetRequiredService<GatewayControlStoreState>();
        Assert.False(state.IsReady);
        Assert.False(host.Services.GetRequiredService<GatewayCryptoKeyRing>().IsLoaded);
        Assert.Contains(host.Logs.Messages, message => message.Contains("security-key-mismatch", StringComparison.Ordinal));
        Assert.False(File.Exists(restored.DatabasePath + ".keys"), "A new key file must never be created over existing encrypted state.");
        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Contains("security-key-mismatch", await ready.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await using var scope = host.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<TheSqlODataMcp.Persistence.CatalogStore.ControlStoreDbContext>();
        Assert.Equal(1, dbContext.CryptographicKeys.Count());
    }

    [Fact]
    public async Task AConfiguredMasterKeyNeedsNoKeyFileAndAnotherKeyFailsSafe()
    {
        using var directory = new TemporaryDirectory();
        var configured = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var other = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        await using (var first = NewHost(directory.DatabasePath, settings => settings["Security:MasterKey"] = configured))
        {
            await WaitForControlStoreAsync(first);
            Assert.False(File.Exists(directory.DatabasePath + ".keys"));
        }

        await using (var again = NewHost(directory.DatabasePath, settings => settings["Security:MasterKey"] = configured))
        {
            await WaitForControlStoreAsync(again);
        }

        await using var wrong = NewHost(directory.DatabasePath, settings => settings["Security:MasterKey"] = other);
        using var client = wrong.CreateClient();
        await ControlStoreRecoveryTests.WaitForLogAsync(wrong, "security-key-mismatch");
        using var readiness = await client.GetAsync("/health/ready");
        Assert.Contains("security-key-mismatch", await readiness.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.False(wrong.Services.GetRequiredService<GatewayControlStoreState>().IsReady);
        Assert.DoesNotContain(wrong.Logs.Messages, message => message.Contains(configured, StringComparison.Ordinal) || message.Contains(other, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("not base64!!")]
    [InlineData("AAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    public async Task AnInvalidMasterKeyFailsStartupWithoutEchoingIt(string masterKey)
    {
        using var directory = new TemporaryDirectory();
        var settings = GatewayTestHost.CreateSettings(directory.DatabasePath);
        settings["Security:MasterKey"] = masterKey;

        var failure = await GatewayConfigurationTests.ProbeStartupAsync(settings);

        Assert.NotNull(failure);
        Assert.Contains("Security:MasterKey", failure, StringComparison.Ordinal);
        Assert.DoesNotContain(masterKey, failure.Replace("Security:MasterKey", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATamperedKeyFileIsNeverReplacedSilently()
    {
        using var directory = new TemporaryDirectory();
        await File.WriteAllTextAsync(directory.DatabasePath + ".keys", "{\"Version\":\"1\",\"MasterKey\":\"AAAA\"}");

        await using var host = NewHost(directory.DatabasePath);
        using var client = host.CreateClient();
        await ControlStoreRecoveryTests.WaitForLogAsync(host, "control store");

        Assert.False(host.Services.GetRequiredService<GatewayControlStoreState>().IsReady);
        Assert.Equal("{\"Version\":\"1\",\"MasterKey\":\"AAAA\"}", await File.ReadAllTextAsync(directory.DatabasePath + ".keys"));
    }

    private static async Task<(string ApprovalSecret, string ProtectedPayload)> CreateStateAsync(GatewayTestHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var tokens = scope.ServiceProvider.GetRequiredService<ApprovalTokenStore>();
        var created = await tokens.CreateAsync("restart rehearsal", DateTimeOffset.UtcNow, null, CancellationToken.None);

        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        await applications.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = "restart-client",
            ClientType = OpenIddictConstants.ClientTypes.Public,
            DisplayName = "Restart client",
            RedirectUris = { new Uri("https://client.example/callback") },
            Permissions = { OpenIddictConstants.Permissions.Endpoints.Authorization, OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode },
        });

        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("restart-rehearsal");
        return (created.Secret, protector.Protect("state that must survive"));
    }

    private static async Task AssertStateAsync(GatewayTestHost host, string approvalSecret, string protectedPayload, string expectedKeyId)
    {
        Assert.Equal(expectedKeyId, SigningKeyId(host));

        await using var scope = host.Services.CreateAsyncScope();
        var tokens = scope.ServiceProvider.GetRequiredService<ApprovalTokenStore>();
        Assert.NotNull(await tokens.TryRedeemAsync(approvalSecret, DateTimeOffset.UtcNow, CancellationToken.None));

        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        Assert.NotNull(await applications.FindByClientIdAsync("restart-client"));

        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("restart-rehearsal");
        Assert.Equal("state that must survive", protector.Unprotect(protectedPayload));
    }

    private static async Task WaitForControlStoreAsync(GatewayTestHost host)
    {
        using var client = host.CreateClient();
        var state = host.Services.GetRequiredService<GatewayControlStoreState>();
        var deadline = DateTime.UtcNow + Timeout;
        while (!state.IsReady)
        {
            Assert.True(
                DateTime.UtcNow < deadline,
                "The control store did not become ready in time. Last log lines: " + string.Join(" | ", host.Logs.Messages.TakeLast(8)));
            await Task.Delay(50);
        }
    }

    private static string SigningKeyId(GatewayTestHost host) =>
        host.Services.GetRequiredService<GatewayCryptoKeyRing>().SigningKeys[0].KeyId;

    private static string MasterKeyBase64(string keyFile) =>
        System.Text.Json.JsonDocument.Parse(File.ReadAllText(keyFile)).RootElement.GetProperty("MasterKey").GetString()!;

    private static string Fingerprint(string keyFile) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(keyFile)));

    private static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);
}
