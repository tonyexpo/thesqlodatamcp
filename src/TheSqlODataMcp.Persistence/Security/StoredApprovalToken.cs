namespace TheSqlODataMcp.Persistence.Security;

/// <summary>
/// The durable row of one approval token (handoff §14/§16). Only the SHA-256 hash of the secret is stored; the
/// secret itself is shown once at creation and can never be read back. An approval token never grants data
/// access: it only lets a person complete an OAuth authorization.
/// </summary>
public sealed class StoredApprovalToken
{
    private StoredApprovalToken()
    {
        Name = null!;
        TokenHash = null!;
    }

    public StoredApprovalToken(Guid id, string name, string tokenHash, DateTimeOffset createdAt, DateTimeOffset? expiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        Id = id;
        Name = name;
        TokenHash = tokenHash;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; }

    /// <summary>Uppercase hexadecimal SHA-256 of the secret.</summary>
    public string TokenHash { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ExpiresAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public DateTimeOffset? LastUsedAt { get; private set; }

    public void Revoke(DateTimeOffset revokedAt) => RevokedAt ??= revokedAt;

    public void MarkUsed(DateTimeOffset usedAt) => LastUsedAt = usedAt;

    public bool IsUsable(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);
}
