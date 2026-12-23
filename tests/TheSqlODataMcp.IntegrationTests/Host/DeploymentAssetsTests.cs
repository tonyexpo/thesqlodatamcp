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

    [GeneratedRegex("""^Environment=(?<rest>.*)$""")]
    private static partial Regex SystemdEnvironmentLine();

    [GeneratedRegex("""\s*(?:"(?<quoted>(?:[^"\\]|\\.)*)"|(?<bare>\S+))""")]
    private static partial Regex SystemdWord();

    [Fact]
    public void TheSystemdUnitSetsEachEnvironmentVariableAsOneWellFormedAssignment()
    {
        // systemd splits Environment= on whitespace: a value with a space (a SQLite "Data Source=...") must be quoted as a whole,
        // otherwise the variable is cut at the space and a stray one is created.
        var unit = File.ReadAllLines(Path.Combine(RepositoryRoot(), "deploy", "systemd", "thesqlodatamcp.service"));
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in unit)
        {
            var match = SystemdEnvironmentLine().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var words = SystemdWord().Matches(match.Groups["rest"].Value).Select(static word => word.Groups["quoted"].Success ? word.Groups["quoted"].Value : word.Groups["bare"].Value).ToArray();
            var word = Assert.Single(words);
            var separator = word.IndexOf('=', StringComparison.Ordinal);
            Assert.True(separator > 0, $"Not an assignment: {line}");
            variables[word[..separator]] = word[(separator + 1)..];
        }

        Assert.Equal("Data Source=/var/lib/thesqlodatamcp/gateway.db", variables["ControlStore__ConnectionString"]);
        Assert.Equal("Production", variables["ASPNETCORE_ENVIRONMENT"]);
        Assert.DoesNotContain(variables.Keys, static key => key.Contains(' ', StringComparison.Ordinal) || key.StartsWith("Source", StringComparison.Ordinal));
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
