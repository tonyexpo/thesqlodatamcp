using Xunit;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.Persistence.Security;

namespace TheSqlODataMcp.Persistence.Tests;

public sealed class SecurityStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ApprovalTokensStoreOnlyAHashAndAreRedeemableUntilRevokedOrExpired()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var store = new ApprovalTokenStore(fixture.DbContext);

        var created = await store.CreateAsync("  Claude desktop  ", Now, Now.AddDays(1), CancellationToken.None);

        Assert.StartsWith(ApprovalTokenStore.SecretPrefix, created.Secret, StringComparison.Ordinal);
        Assert.Equal("Claude desktop", created.Name);
        Assert.Equal(ApprovalTokenStore.SecretPrefix.Length + 43, created.Secret.Length);

        // The row never contains the secret, only its SHA-256.
        var row = await fixture.DbContext.ApprovalTokens.AsNoTracking().SingleAsync();
        Assert.DoesNotContain(created.Secret, row.TokenHash, StringComparison.Ordinal);
        Assert.Equal(64, row.TokenHash.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(created.Secret))), row.TokenHash);

        var grant = await store.TryRedeemAsync(created.Secret, Now.AddMinutes(5), CancellationToken.None);
        Assert.NotNull(grant);
        Assert.Equal(created.Id, grant.Id);
        Assert.Equal(Now.AddMinutes(5), (await store.ListAsync(CancellationToken.None)).Single().LastUsedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("atk_")]
    [InlineData("not-a-token")]
    [InlineData("atk_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task MalformedOrUnknownSecretsAreRejectedIdentically(string? presented)
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var store = new ApprovalTokenStore(fixture.DbContext);
        await store.CreateAsync("one", Now, null, CancellationToken.None);

        Assert.Null(await store.TryRedeemAsync(presented, Now, CancellationToken.None));
    }

    [Fact]
    public async Task OversizedSecretsAreRejectedBeforeHashing()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var store = new ApprovalTokenStore(fixture.DbContext);

        Assert.Null(await store.TryRedeemAsync("atk_" + new string('a', 100_000), Now, CancellationToken.None));
    }

    [Fact]
    public async Task ExpiredAndRevokedTokensCannotBeRedeemed()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var store = new ApprovalTokenStore(fixture.DbContext);
        var expiring = await store.CreateAsync("expiring", Now, Now.AddMinutes(10), CancellationToken.None);
        var revoked = await store.CreateAsync("revoked", Now, null, CancellationToken.None);

        Assert.Null(await store.TryRedeemAsync(expiring.Secret, Now.AddMinutes(10), CancellationToken.None));
        Assert.True(await store.RevokeAsync(revoked.Id, Now.AddMinutes(1), CancellationToken.None));
        Assert.Null(await store.TryRedeemAsync(revoked.Secret, Now.AddMinutes(2), CancellationToken.None));
        Assert.False(await store.IsUsableAsync(revoked.Id, Now.AddMinutes(2), CancellationToken.None));
        Assert.False(await store.RevokeAsync(Guid.NewGuid(), Now, CancellationToken.None));
    }

    [Fact]
    public async Task NamesAndExpiryAreValidatedAndActiveTokensAreBounded()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var store = new ApprovalTokenStore(fixture.DbContext);

        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateAsync(" ", Now, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateAsync("bad\nname", Now, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateAsync(new string('x', 101), Now, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.CreateAsync("past", Now, Now, CancellationToken.None));

        for (var index = 0; index < ApprovalTokenStore.MaxActiveTokens; index++)
        {
            await store.CreateAsync($"token {index}", Now, null, CancellationToken.None);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync("one too many", Now, null, CancellationToken.None));
    }

    [Fact]
    public async Task AFailedAuditInsertIsDetachedSoTheNextWriteInTheSameContextStillWorks()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var failing = new FailOnceInterceptor();
        var options = new DbContextOptionsBuilder<ControlStoreDbContext>()
            .UseSqlite($"Data Source={fixture.DatabasePath}")
            .AddInterceptors(failing)
            .Options;
        await using var context = new ControlStoreDbContext(options);
        var store = new AdminAuditStore(context);

        await Assert.ThrowsAnyAsync<Exception>(() => store.AppendAsync("first", "failed", null, Now, CancellationToken.None));
        Assert.Empty(context.ChangeTracker.Entries());

        await store.AppendAsync("second", "succeeded", null, Now, CancellationToken.None);
        var entry = Assert.Single(await store.ListRecentAsync(10, CancellationToken.None));
        Assert.Equal("second", entry.Action);
    }

    private sealed class FailOnceInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private int calls;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref calls) == 1
                ? throw new IOException("simulated disk failure")
                : ValueTask.FromResult(result);
    }

    [Fact]
    public async Task AuditEventsAreSanitizedBoundedAndRetained()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var store = new AdminAuditStore(fixture.DbContext, maxRetainedEvents: 5);

        await store.AppendAsync(
            "approval.created",
            "success",
            new Dictionary<string, string?> { ["name"] = "a\nb" + new string('x', 500), ["Bad Key"] = "ignored" },
            Now,
            CancellationToken.None);
        var entry = Assert.Single(await store.ListRecentAsync(10, CancellationToken.None));
        Assert.Equal("approval.created", entry.Action);
        Assert.DoesNotContain('\n', entry.Details["name"]);
        Assert.Equal(AdminAuditStore.MaxDetailValueLength, entry.Details["name"].Length);
        Assert.False(entry.Details.ContainsKey("Bad Key"));

        await Assert.ThrowsAsync<ArgumentException>(() => store.AppendAsync("Bad Action", "success", null, Now, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AppendAsync("login\n", "success", null, Now, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AppendAsync("login", "success\n", null, Now, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => store.AppendAsync("ok", "", null, Now, CancellationToken.None));

        for (var index = 0; index < 20; index++)
        {
            await store.AppendAsync("tick", "success", null, Now.AddSeconds(index), CancellationToken.None);
        }

        var recent = await store.ListRecentAsync(1000, CancellationToken.None);
        Assert.Equal(5, recent.Count);
        Assert.True(recent[0].Id > recent[^1].Id);
    }

    [Fact]
    public void SecretBoxRoundTripsAndRejectsTamperingWrongKeyAndWrongContext()
    {
        var key = RandomNumberGenerator.GetBytes(SecretBox.KeySize);
        var sealedValue = SecretBox.Seal("top secret"u8, key, "ctx");

        Assert.DoesNotContain("top secret", sealedValue, StringComparison.Ordinal);
        Assert.Equal("top secret"u8.ToArray(), SecretBox.Open(sealedValue, key, "ctx"));
        Assert.NotEqual(sealedValue, SecretBox.Seal("top secret"u8, key, "ctx"));

        Assert.ThrowsAny<CryptographicException>(() => SecretBox.Open(sealedValue, RandomNumberGenerator.GetBytes(SecretBox.KeySize), "ctx"));
        Assert.ThrowsAny<CryptographicException>(() => SecretBox.Open(sealedValue, key, "other"));
        Assert.ThrowsAny<CryptographicException>(() => SecretBox.Open("v2:" + sealedValue[3..], key, "ctx"));
        Assert.ThrowsAny<CryptographicException>(() => SecretBox.Open("v1:!!!", key, "ctx"));
        Assert.ThrowsAny<CryptographicException>(() => SecretBox.Open("v1:AAAA", key, "ctx"));

        var bytes = Convert.FromBase64String(sealedValue[3..]);
        bytes[^1] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => SecretBox.Open("v1:" + Convert.ToBase64String(bytes), key, "ctx"));
        Assert.Throws<ArgumentException>(() => SecretBox.Seal("x"u8, new byte[16], "ctx"));
    }

    [Fact]
    public async Task SigningKeyRowsAreBoundToTheirIdentityAndLoadActiveFirstThenNewest()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var kek = RandomNumberGenerator.GetBytes(SecretBox.KeySize);
        var store = new CryptographicKeyStore(fixture.DbContext);
        var first = (await store.LoadOrCreateSigningKeysAsync(kek, Now, CancellationToken.None)).Single();

        // Add an older retired key and a newer retired key sealed for their own row ids.
        async Task<Guid> AddAsync(DateTimeOffset createdAt, bool active)
        {
            using var rsa = RSA.Create(2048);
            var id = Guid.NewGuid();
            var sealedMaterial = SecretBox.Seal(rsa.ExportPkcs8PrivateKey(), kek, $"signing-key:{id:N}");
            fixture.DbContext.CryptographicKeys.Add(new StoredCryptographicKey(id, CryptographicKeyStore.SigningPurpose, sealedMaterial, createdAt, active));
            await fixture.DbContext.SaveChangesAsync();
            return id;
        }

        var older = await AddAsync(Now.AddDays(-30), active: false);
        var newer = await AddAsync(Now.AddDays(-1), active: false);

        var loaded = await store.LoadOrCreateSigningKeysAsync(kek, Now, CancellationToken.None);
        Assert.Equal([first.Id, newer, older], loaded.Select(static key => key.Id).ToArray());
        foreach (var key in loaded)
        {
            key.Rsa.Dispose();
        }

        // Moving one row's envelope to another row must not open: the associated data names the row.
        var rows = await fixture.DbContext.CryptographicKeys.ToListAsync();
        var donor = rows.Single(row => row.Id == older);
        var target = rows.Single(row => row.Id == newer);
        await fixture.DbContext.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE CryptographicKeys SET EncryptedMaterial = {donor.EncryptedMaterial} WHERE Id = {target.Id}");
        fixture.DbContext.ChangeTracker.Clear();
        await Assert.ThrowsAnyAsync<CryptographicException>(() => store.LoadOrCreateSigningKeysAsync(kek, Now, CancellationToken.None));
        first.Rsa.Dispose();
    }

    [Fact]
    public async Task SigningKeysPersistEncryptedAndReloadIdentically()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var kek = RandomNumberGenerator.GetBytes(SecretBox.KeySize);
        var store = new CryptographicKeyStore(fixture.DbContext);

        var first = await store.LoadOrCreateSigningKeysAsync(kek, Now, CancellationToken.None);
        var second = await store.LoadOrCreateSigningKeysAsync(kek, Now.AddHours(1), CancellationToken.None);

        var created = Assert.Single(first);
        Assert.True(created.Active);
        Assert.Equal(created.Id, Assert.Single(second).Id);
        Assert.Equal(created.Rsa.ExportParameters(false).Modulus, second[0].Rsa.ExportParameters(false).Modulus);

        // The stored envelope is not the PKCS#8 key and cannot be opened without the key-encryption key.
        var row = await fixture.DbContext.CryptographicKeys.AsNoTracking().SingleAsync();
        var pkcs8 = Convert.ToBase64String(created.Rsa.ExportPkcs8PrivateKey());
        Assert.DoesNotContain(pkcs8[..40], row.EncryptedMaterial, StringComparison.Ordinal);
        await Assert.ThrowsAnyAsync<CryptographicException>(() =>
            store.LoadOrCreateSigningKeysAsync(RandomNumberGenerator.GetBytes(SecretBox.KeySize), Now, CancellationToken.None));

        foreach (var key in first.Concat(second))
        {
            key.Rsa.Dispose();
        }
    }

    [Fact]
    public async Task TheControlStoreSchemaHoldsNoQueryResultsOrReportData()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var tables = new List<string>();
        var connection = fixture.DbContext.Database.GetDbConnection();
        await fixture.DbContext.Database.OpenConnectionAsync();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '\\_\\_%' ESCAPE '\\' ORDER BY name";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }

        Assert.Equal(
            [
                "AdminAuditEvents",
                "ApprovalTokens",
                "CatalogRevisions",
                "CryptographicKeys",
                "DataProtectionKeys",
                "OpenIddictApplications",
                "OpenIddictAuthorizations",
                "OpenIddictScopes",
                "OpenIddictTokens",
                "OverlaySources",
            ],
            tables);
    }
}
