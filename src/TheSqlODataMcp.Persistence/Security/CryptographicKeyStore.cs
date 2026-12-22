using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;

namespace TheSqlODataMcp.Persistence.Security;

/// <summary>A decrypted signing key. The RSA instance is owned by the caller.</summary>
public sealed record LoadedSigningKey(Guid Id, RSA Rsa, DateTimeOffset CreatedAt, bool Active);

/// <summary>
/// Persists the OpenIddict signing keys (handoff §16 <c>CryptographicKeys</c>) encrypted with a key derived from the
/// gateway master secret. Reference tokens stay verifiable across restarts and restores because the same key pair
/// is reloaded; the encrypted material is useless without the master secret that is never stored in the database.
/// </summary>
public sealed class CryptographicKeyStore(ControlStoreDbContext dbContext)
{
    public const string SigningPurpose = "signing";
    private const int RsaKeySize = 2048;

    /// <summary>Loads every signing key, creating the first active one when none exists.</summary>
    public async Task<IReadOnlyList<LoadedSigningKey>> LoadOrCreateSigningKeysAsync(
        ReadOnlyMemory<byte> keyEncryptionKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var rows = await dbContext.CryptographicKeys
            .Where(key => key.Purpose == SigningPurpose)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (rows.Count == 0)
        {
            using var generated = RSA.Create(RsaKeySize);
            var id = Guid.NewGuid();
            var sealedMaterial = SecretBox.Seal(generated.ExportPkcs8PrivateKey(), keyEncryptionKey.Span, AssociatedData(id));
            dbContext.CryptographicKeys.Add(new StoredCryptographicKey(id, SigningPurpose, sealedMaterial, now, active: true));
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            rows = await dbContext.CryptographicKeys.Where(key => key.Purpose == SigningPurpose).ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        var loaded = new List<LoadedSigningKey>(rows.Count);
        try
        {
            foreach (var row in rows.OrderByDescending(key => key.Active).ThenByDescending(key => key.CreatedAt))
            {
                var pkcs8 = SecretBox.Open(row.EncryptedMaterial, keyEncryptionKey.Span, AssociatedData(row.Id));
                var rsa = RSA.Create();
                try
                {
                    rsa.ImportPkcs8PrivateKey(pkcs8, out _);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(pkcs8);
                }

                loaded.Add(new LoadedSigningKey(row.Id, rsa, row.CreatedAt, row.Active));
            }
        }
        catch
        {
            foreach (var key in loaded)
            {
                key.Rsa.Dispose();
            }

            throw;
        }

        return loaded;
    }

    private static string AssociatedData(Guid id) => $"signing-key:{id:N}";
}
