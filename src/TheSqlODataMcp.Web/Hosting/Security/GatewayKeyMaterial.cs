using System.Security.Cryptography;
using System.Text.Json;

namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>
/// The gateway master secret and the purpose-bound keys derived from it (ADR 0023). The master secret never enters
/// the control store: it comes from <c>Security:MasterKey</c> (environment or secret store) or, when that is not
/// configured, from a key file created once next to the SQLite file with owner-only permissions. A backup of the
/// database alone therefore reveals no usable secret.
/// </summary>
public sealed class GatewayKeyMaterial
{
    public const int MasterKeyBytes = 32;
    public const int MaximumConfiguredMasterKeyBytes = 128;
    private const string KeyFileVersion = "1";
    private static readonly byte[] Salt = "TheSqlODataMcp/master-key/v1"u8.ToArray();

    private readonly byte[] master;

    private GatewayKeyMaterial(byte[] master, string source)
    {
        this.master = master;
        Source = source;
    }

    /// <summary>"configuration" or "key-file"; safe to log.</summary>
    public string Source { get; }

    /// <summary>Derives an independent key for one purpose (HKDF-SHA256).</summary>
    public byte[] Derive(string purpose, int length = SecretLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, master, length, Salt, System.Text.Encoding.UTF8.GetBytes(purpose));
    }

    private const int SecretLength = 32;

    public static GatewayKeyMaterial FromConfiguredKey(byte[] configured)
    {
        ArgumentNullException.ThrowIfNull(configured);
        if (configured.Length is < MasterKeyBytes or > MaximumConfiguredMasterKeyBytes)
        {
            throw new ArgumentException($"The master key must be {MasterKeyBytes}-{MaximumConfiguredMasterKeyBytes} bytes.", nameof(configured));
        }

        return new GatewayKeyMaterial((byte[])configured.Clone(), "configuration");
    }

    private static readonly TimeSpan StrayTemporaryAge = TimeSpan.FromMinutes(5);

    /// <summary>Loads the key file, creating it atomically with owner-only permissions on first use.</summary>
    public static GatewayKeyMaterial FromKeyFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException("The key file directory does not exist.");
        }

        if (!File.Exists(path))
        {
            Create(path);
        }

        FilePermissions.RestrictToOwner(path);
        RemoveStrayTemporaryFiles(path);
        return new GatewayKeyMaterial(Read(path), "key-file");
    }

    /// <summary>
    /// A creator that was killed between writing and moving its temporary key file leaves <c>&lt;key&gt;.&lt;guid&gt;.tmp</c> behind,
    /// holding key material. Files old enough that no live creator can still own them are removed.
    /// </summary>
    private static void RemoveStrayTemporaryFiles(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        try
        {
            foreach (var candidate in Directory.EnumerateFiles(directory, Path.GetFileName(fullPath) + ".*.tmp"))
            {
                var suffix = Path.GetFileName(candidate)[(Path.GetFileName(fullPath).Length + 1)..^4];
                if (suffix.Length == 32 && suffix.All(char.IsAsciiHexDigitLower)
                    && DateTime.UtcNow - File.GetLastWriteTimeUtc(candidate) > StrayTemporaryAge)
                {
                    File.Delete(candidate);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Housekeeping only: a file that cannot be removed now is retried at the next start.
        }
    }

    private static void Create(string path)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var content = JsonSerializer.Serialize(new KeyFile(KeyFileVersion, Convert.ToBase64String(RandomNumberGenerator.GetBytes(MasterKeyBytes))));
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(content));
                stream.Flush(flushToDisk: true);
            }

            // A concurrent creator wins; its file is read instead of overwritten so both processes agree.
            try
            {
                File.Move(temporary, path, overwrite: false);
            }
            catch (IOException) when (File.Exists(path))
            {
            }
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static byte[] Read(string path)
    {
        KeyFile? file;
        try
        {
            file = JsonSerializer.Deserialize<KeyFile>(File.ReadAllText(path));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The key file is not valid.", exception);
        }

        if (file is null || file.Version != KeyFileVersion || string.IsNullOrEmpty(file.MasterKey))
        {
            throw new InvalidDataException("The key file is not valid.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(file.MasterKey);
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("The key file is not valid.", exception);
        }

        if (bytes.Length < MasterKeyBytes)
        {
            throw new InvalidDataException("The key file is not valid.");
        }

        return bytes;
    }

    private sealed record KeyFile(string Version, string MasterKey);
}

/// <summary>Best-effort owner-only permissions for secret-bearing files (Unix modes; Windows inherits the folder ACL).</summary>
public static class FilePermissions
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Creates the file empty with owner-only permissions when missing, otherwise restricts it.</summary>
    public static void EnsureOwnerOnly(string path)
    {
        if (!File.Exists(path))
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.ReadWrite };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = OwnerOnly;
            }

            try
            {
                using var created = new FileStream(path, options);
            }
            catch (IOException) when (File.Exists(path))
            {
            }
        }

        RestrictToOwner(path);
    }

    public static void RestrictToOwner(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return;
        }

        if (File.GetUnixFileMode(path) != OwnerOnly)
        {
            File.SetUnixFileMode(path, OwnerOnly);
        }
    }
}
