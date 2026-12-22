using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using TheSqlODataMcp.Persistence.Security;

namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>
/// The OpenIddict key ring: one symmetric encryption key derived from the master secret and the persisted RSA
/// signing keys. It is loaded once the control store is ready; until then <see cref="IsLoaded"/> is false and the
/// OAuth surface answers 503 instead of building server options without keys (ADR 0023).
/// </summary>
public sealed class GatewayCryptoKeyRing
{
    private volatile Loaded? current;

    public bool IsLoaded => current is not null;

    public SecurityKey EncryptionKey => (current ?? throw NotLoaded()).Encryption;

    /// <summary>The active signing key first, then retired keys that still verify older tokens.</summary>
    public IReadOnlyList<SecurityKey> SigningKeys => (current ?? throw NotLoaded()).Signing;

    public void Load(GatewayKeyMaterial material, IReadOnlyList<LoadedSigningKey> signingKeys)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(signingKeys);
        if (signingKeys.Count == 0)
        {
            throw new InvalidOperationException("At least one signing key is required.");
        }

        var encryption = new SymmetricSecurityKey(material.Derive("openiddict-encryption-v1")) { KeyId = "enc-1" };
        var signing = signingKeys
            .Select(static key => (SecurityKey)new RsaSecurityKey(key.Rsa) { KeyId = key.Id.ToString("N") })
            .ToArray();
        current = new Loaded(encryption, signing);
    }

    private static InvalidOperationException NotLoaded() => new("The cryptographic key ring is not loaded.");

    private sealed record Loaded(SymmetricSecurityKey Encryption, IReadOnlyList<SecurityKey> Signing);
}

/// <summary>Whether the control store is migrated and the key ring is loaded; gates OAuth, admin and token validation.</summary>
public sealed class GatewayControlStoreState
{
    private volatile bool ready;
    private volatile string? failureReason;

    public bool IsReady => ready;

    /// <summary>A stable readiness reason when initialization failed for a reason an operator must fix; null otherwise.</summary>
    public string? FailureReason => failureReason;

    public void MarkReady()
    {
        failureReason = null;
        ready = true;
    }

    public void MarkFailed(string reason) => failureReason = reason;

    /// <summary>A later attempt failed for a transient reason: an earlier blocking reason no longer describes the state.</summary>
    public void ClearFailure() => failureReason = null;
}
