using System.Text.RegularExpressions;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-16: the settings the deployment assets and the install guide tell an operator to use must be settings the
/// gateway accepts. A misspelled environment variable in a Compose file or a guide would otherwise only show up on
/// the operator's first start. Container images cannot be built here; their configuration surface can be checked.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed partial class DeploymentAssetsTests
{
    [GeneratedRegex(@"^\s{6}(?<key>[A-Za-z][A-Za-z0-9_]*):\s*(?<value>.*)$")]
    private static partial Regex EnvironmentLine();

    [GeneratedRegex(@"\$\{(?<name>[A-Z_]+)(?::[?-][^}]*)?\}")]
    private static partial Regex Substitution();

    [Fact]
    public async Task TheComposeGatewayEnvironmentIsAcceptedByTheGateway()
    {
        var compose = File.ReadAllLines(Path.Combine(RepositoryRoot(), "deploy", "docker-compose.yml"));
        var start = Array.FindIndex(compose, static line => line == "  gateway:");
        var environment = Array.FindIndex(compose, start, static line => line == "    environment:");
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = environment + 1; index < compose.Length && compose[index].StartsWith("      ", StringComparison.Ordinal); index++)
        {
            if (compose[index].TrimStart().StartsWith('#'))
            {
                continue;
            }

            var match = EnvironmentLine().Match(compose[index]);
            Assert.True(match.Success, $"Unrecognised environment line: {compose[index]}");
            settings[match.Groups["key"].Value] = Resolve(match.Groups["value"].Value.Trim().Trim('"'));
        }

        Assert.Contains("Features__Mcp", settings.Keys);
        await AssertAcceptedAsync(settings);
    }

    [Fact]
    public async Task TheInstallGuideEnvironmentFileIsAcceptedByTheGateway()
    {
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "guides", "install.md"));
        var block = Regex.Match(guide, "```ini\\r?\\n(?<body>.*?)```", RegexOptions.Singleline).Groups["body"].Value;
        Assert.False(string.IsNullOrWhiteSpace(block), "The install guide must show an environment file.");

        var settings = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var line in block.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf('=', StringComparison.Ordinal);
            settings[line[..separator]] = Resolve(line[(separator + 1)..]);
        }

        await AssertAcceptedAsync(settings);
    }

    [Fact]
    public void EveryVariableTheComposeFileReadsIsDocumentedInTheEnvironmentExample()
    {
        var root = RepositoryRoot();
        var compose = File.ReadAllText(Path.Combine(root, "deploy", "docker-compose.yml"));
        var example = File.ReadAllText(Path.Combine(root, "deploy", ".env.example"));
        var used = Substitution().Matches(compose).Select(static match => match.Groups["name"].Value).Distinct(StringComparer.Ordinal).ToArray();

        Assert.NotEmpty(used);
        foreach (var name in used)
        {
            Assert.Contains(name + "=", example, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheImageShipsTheSampleAndRunsUnprivilegedWithItsDataOnAVolume()
    {
        var dockerfile = File.ReadAllText(Path.Combine(RepositoryRoot(), "Dockerfile"));

        Assert.Contains("COPY deploy/sample/ ./sample/", dockerfile, StringComparison.Ordinal);
        Assert.Contains("USER $APP_UID", dockerfile, StringComparison.Ordinal);
        Assert.Contains("VOLUME /data", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ControlStore__ConnectionString=\"Data Source=/data/gateway.db\"", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ASPNETCORE_ENVIRONMENT=Production", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", dockerfile, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BootstrapToken", dockerfile, StringComparison.Ordinal);
    }

    private static string Resolve(string value) => Substitution().Replace(value, static match => match.Groups["name"].Value switch
    {
        "PUBLIC_BASE_URL" => "https://gateway.example.com",
        "ADMIN_BOOTSTRAP_TOKEN" => "Zk3Qm8Tn4Vb7Xc1Lp6Rd9Sh2Wf5Yg0Aj8Ue3Ki6Ot",
        "SOURCE_CONNECTION_STRING" => "Server=sql.example.internal,1433;Database=Sales;User Id=reader;Password=Reader-Secret-9z;Encrypt=True",
        "TRUSTED_PROXY_NETWORK" => "172.16.0.0/12",
        _ => string.Empty,
    })
        .Replace("<generated secret>", "Zk3Qm8Tn4Vb7Xc1Lp6Rd9Sh2Wf5Yg0Aj8Ue3Ki6Ot", StringComparison.Ordinal);

    private static async Task AssertAcceptedAsync(Dictionary<string, string?> environment)
    {
        using var directory = new TemporaryDirectory();
        var settings = GatewayTestHost.CreateSettings(directory.DatabasePath);
        foreach (var (key, value) in environment)
        {
            settings[key.Replace("__", ":", StringComparison.Ordinal)] = value;
        }

        // The overlay lives at a path that exists only inside the image or on the operator's disk.
        settings["Catalog:BootstrapMarkdownPath"] = Path.Combine(AppContext.BaseDirectory, "deploy", "sample", "catalog-overlay.md");
        settings["ControlStore:ConnectionString"] = $"Data Source={directory.DatabasePath}";

        var failure = await GatewayConfigurationTests.ProbeStartupAsync(settings);

        Assert.Null(failure);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "thesqlodatamcp.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
