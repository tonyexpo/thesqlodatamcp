using System.Security.Cryptography;
using System.Text;

namespace TheSqlODataMcp.Persistence.Security;

/// <summary>
/// Authenticated encryption for secrets stored in the control store (AES-256-GCM). The envelope is
/// <c>v1:</c> + base64(nonce || ciphertext || tag); the associated data binds a ciphertext to its row and purpose,
/// so a value copied to another row or purpose fails authentication.
/// </summary>
public static class SecretBox
{
    private const string Version = "v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    public const int KeySize = 32;

    public static string Seal(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, string associatedData)
    {
        RequireKey(key);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, cipher, tag, Encoding.UTF8.GetBytes(associatedData));

        var envelope = new byte[NonceSize + cipher.Length + TagSize];
        nonce.CopyTo(envelope, 0);
        cipher.CopyTo(envelope, NonceSize);
        tag.CopyTo(envelope, NonceSize + cipher.Length);
        return Version + Convert.ToBase64String(envelope);
    }

    /// <summary>Opens an envelope; throws <see cref="CryptographicException"/> for a wrong key, row or tampering.</summary>
    public static byte[] Open(string envelope, ReadOnlySpan<byte> key, string associatedData)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        RequireKey(key);
        if (!envelope.StartsWith(Version, StringComparison.Ordinal))
        {
            throw new CryptographicException("The protected value has an unsupported version.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(envelope[Version.Length..]);
        }
        catch (FormatException exception)
        {
            throw new CryptographicException("The protected value is not valid.", exception);
        }

        if (bytes.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("The protected value is truncated.");
        }

        var cipherLength = bytes.Length - NonceSize - TagSize;
        var plaintext = new byte[cipherLength];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(
            bytes.AsSpan(0, NonceSize),
            bytes.AsSpan(NonceSize, cipherLength),
            bytes.AsSpan(NonceSize + cipherLength, TagSize),
            plaintext,
            Encoding.UTF8.GetBytes(associatedData));
        return plaintext;
    }

    private static void RequireKey(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
        {
            throw new ArgumentException($"The key must be {KeySize} bytes.", nameof(key));
        }
    }
}
