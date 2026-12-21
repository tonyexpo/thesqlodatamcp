namespace TheSqlODataMcp.Persistence.Security;

/// <summary>An asymmetric OpenIddict signing key. The private material is stored only as a <see cref="SecretBox"/> envelope.</summary>
public sealed class StoredCryptographicKey
{
    private StoredCryptographicKey()
    {
        Purpose = null!;
        EncryptedMaterial = null!;
    }

    public StoredCryptographicKey(Guid id, string purpose, string encryptedMaterial, DateTimeOffset createdAt, bool active)
    {
        Id = id;
        Purpose = purpose;
        EncryptedMaterial = encryptedMaterial;
        CreatedAt = createdAt;
        Active = active;
    }

    public Guid Id { get; private set; }

    public string Purpose { get; private set; }

    public string EncryptedMaterial { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public bool Active { get; private set; }
}
