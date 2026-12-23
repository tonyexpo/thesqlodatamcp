using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests;

/// <summary>SQL-15 supply-chain and secrets hygiene over the tracked files.</summary>
public sealed partial class RepositoryHygieneTests
{
    // Sandbox and test credentials are written in tests with these exact, obviously fake shapes only.
    private static readonly string[] AdapterFeatures = ["Mcp", "OData", "JsonApi", "HttpQueryMethod"];

    private static readonly string[] IgnoredEntries = ["*.db", "*.keys", "*.db.lock", "*.db-wal", "*.sqlite", "*.pem", "*.pfx", "appsettings.Production.json", ".env"];

    private static readonly string[] AllowedPathPrefixes = ["tests/", "spikes/", "docs/"];

    [GeneratedRegex(@"-----BEGIN (RSA |EC |OPENSSH |ENCRYPTED |)PRIVATE KEY-----")]
    private static partial Regex PrivateKeyBlock();

    [GeneratedRegex(@"(?i)(password|pwd)[ \t]*=[ \t]*(?!(\{|\$|<|test|\*{3}|\.\.\.|xxx|change-?me|placeholder|your))[^;""'\s]{8,}")]
    private static partial Regex ConnectionStringPassword();

    [GeneratedRegex(@"(AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|xox[abpr]-[A-Za-z0-9-]{20,}|sk-[A-Za-z0-9]{32,})")]
    private static partial Regex ProviderToken();

    [Fact]
    public void NoTrackedShippedFileContainsASecretShape()
    {
        var root = RepositoryRoot();
        var findings = new List<string>();
        foreach (var file in TrackedFiles(root))
        {
            if (!IsScannable(file))
            {
                continue;
            }

            var text = File.ReadAllText(Path.Combine(root, file));
            if (PrivateKeyBlock().IsMatch(text))
            {
                findings.Add(file + ": private key block");
            }

            if (ProviderToken().IsMatch(text))
            {
                findings.Add(file + ": provider token shape");
            }

            // Real-looking connection-string passwords are only tolerated in tests/spikes/docs, where they are documented fakes.
            if (!AllowedPathPrefixes.Any(prefix => file.StartsWith(prefix, StringComparison.Ordinal)) && ConnectionStringPassword().IsMatch(text))
            {
                findings.Add(file + ": password in a shipped file");
            }
        }

        Assert.Empty(findings);
    }

    [Fact]
    public void ShippedConfigurationCarriesNoSecretAndNoImplicitSchema()
    {
        var root = RepositoryRoot();
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src/TheSqlODataMcp.Web/appsettings.json")));
        var configuration = document.RootElement;

        Assert.Equal(string.Empty, configuration.GetProperty("DataSource").GetProperty("ConnectionString").GetString());
        Assert.Equal(string.Empty, configuration.GetProperty("ControlStore").GetProperty("ConnectionString").GetString());
        Assert.Equal(string.Empty, configuration.GetProperty("Admin").GetProperty("BootstrapToken").GetString());
        Assert.False(configuration.GetProperty("Hosting").GetProperty("TrustForwardedHeaders").GetBoolean());
        Assert.False(configuration.GetProperty("Hosting").GetProperty("AllowInsecureHttp").GetBoolean());
        Assert.All(AdapterFeatures, feature => Assert.False(configuration.GetProperty("Features").GetProperty(feature).GetBoolean(), feature));
        // .NET list binding merges by index, so a shipped default would survive an operator's shorter list: ship none and make the choice explicit.
        Assert.Equal(0, configuration.GetProperty("DataSource").GetProperty("IncludedSchemas").GetArrayLength());
    }

    [Fact]
    public void TheIgnoreFileKeepsLocalStateAndKeyMaterialOutOfGit()
    {
        var ignore = File.ReadAllLines(Path.Combine(RepositoryRoot(), ".gitignore")).Select(static line => line.Trim()).ToHashSet(StringComparer.Ordinal);

        Assert.All(IgnoredEntries, entry => Assert.Contains(entry, ignore));
    }

    [Fact]
    public void ThePackageAuditPolicyIsExplicitAndTheSupplyChainFilesExist()
    {
        var root = RepositoryRoot();
        var props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));

        Assert.Contains("<NuGetAudit>true</NuGetAudit>", props, StringComparison.Ordinal);
        Assert.Contains("<NuGetAuditMode>all</NuGetAuditMode>", props, StringComparison.Ordinal);
        Assert.Contains("<NuGetAuditLevel>low</NuGetAuditLevel>", props, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(root, "NuGet.config")));
        Assert.True(File.Exists(Path.Combine(root, ".github/dependabot.yml")));
        Assert.True(File.Exists(Path.Combine(root, "eng/verify-supply-chain.sh")));
        Assert.Contains("nuget.org", File.ReadAllText(Path.Combine(root, "NuGet.config")), StringComparison.Ordinal);
    }

    private static bool IsScannable(string file) =>
        !file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        && !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
        && !file.StartsWith("artifacts/", StringComparison.Ordinal)
        && file.Length > 0;

    private static IEnumerable<string> TrackedFiles(string root)
    {
        using var git = Process.Start(new ProcessStartInfo("git", "ls-files")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(file => File.Exists(Path.Combine(root, file)));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "thesqlodatamcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
