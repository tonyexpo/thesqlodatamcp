using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;

namespace TheSqlODataMcp.Persistence.Security;

/// <summary>The one-time result of creating an approval token. <see cref="Secret"/> is never retrievable again.</summary>
public sealed record CreatedApprovalToken(Guid Id, string Name, string Secret, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt);

/// <summary>An approval token as listed to administrators: no secret and no hash.</summary>
public sealed record ApprovalTokenSummary(
    Guid Id,
    string Name,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? LastUsedAt);

/// <summary>The identity an OAuth authorization is bound to after an approval token was redeemed.</summary>
public sealed record ApprovalTokenGrant(Guid Id, string Name);

/// <summary>
/// Creates, redeems, lists and revokes approval tokens (handoff §14). Secrets are 256-bit random values; only
/// their SHA-256 hash is persisted, so the control store alone cannot reveal a usable secret. Redemption is a
/// hash lookup (the attacker cannot craft a hash prefix) followed by a constant-time comparison.
/// </summary>
public sealed class ApprovalTokenStore(ControlStoreDbContext dbContext)
{
    public const string SecretPrefix = "atk_";
    public const int MaxNameLength = 100;
    public const int MaxActiveTokens = 100;
    public const int MaxPresentedLength = 128;

    public async Task<CreatedApprovalToken> CreateAsync(
        string name,
        DateTimeOffset now,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeName(name);
        if (expiresAt is { } expiry && expiry <= now)
        {
            throw new ArgumentOutOfRangeException(nameof(expiresAt), "An approval token must expire in the future.");
        }

        var active = (await dbContext.ApprovalTokens.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false))
            .Count(token => token.IsUsable(now));
        if (active >= MaxActiveTokens)
        {
            throw new InvalidOperationException($"At most {MaxActiveTokens} approval tokens can be active; revoke one first.");
        }

        var secret = SecretPrefix + Base64Url(RandomNumberGenerator.GetBytes(32));
        var token = new StoredApprovalToken(Guid.NewGuid(), normalized, Hash(secret), now, expiresAt);
        dbContext.ApprovalTokens.Add(token);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CreatedApprovalToken(token.Id, token.Name, secret, token.CreatedAt, token.ExpiresAt);
    }

    /// <summary>
    /// Redeems a presented secret. Returns null for an unknown, malformed, expired or revoked token without
    /// saying which, and records the use time on success.
    /// </summary>
    public async Task<ApprovalTokenGrant?> TryRedeemAsync(string? presented, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(presented) || presented.Length > MaxPresentedLength
            || !presented.StartsWith(SecretPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var hash = Hash(presented);
        var token = await dbContext.ApprovalTokens
            .SingleOrDefaultAsync(candidate => candidate.TokenHash == hash, cancellationToken)
            .ConfigureAwait(false);

        if (token is null
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(token.TokenHash), Encoding.ASCII.GetBytes(hash))
            || !token.IsUsable(now))
        {
            return null;
        }

        token.MarkUsed(now);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // The use time is bookkeeping: a busy store must not turn a valid approval token into a failed authorization.
            dbContext.Entry(token).State = EntityState.Detached;
        }

        return new ApprovalTokenGrant(token.Id, token.Name);
    }

    /// <summary>Whether the approval token still exists and is usable; used to cut off sessions bound to a revoked token.</summary>
    public async Task<bool> IsUsableAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var token = await dbContext.ApprovalTokens.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);
        return token is not null && token.IsUsable(now);
    }

    public async Task<bool> RevokeAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var token = await dbContext.ApprovalTokens.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken)
            .ConfigureAwait(false);
        if (token is null)
        {
            return false;
        }

        token.Revoke(now);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<ApprovalTokenSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var tokens = await dbContext.ApprovalTokens.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return tokens
            .OrderByDescending(token => token.CreatedAt)
            .Select(token => new ApprovalTokenSummary(token.Id, token.Name, token.CreatedAt, token.ExpiresAt, token.RevokedAt, token.LastUsedAt))
            .ToArray();
    }

    internal static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static string NormalizeName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > MaxNameLength || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException($"An approval token name must be 1-{MaxNameLength} characters without control characters.", nameof(name));
        }

        return trimmed;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
