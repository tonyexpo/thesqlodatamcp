using System.Text.Json;
using System.Xml.Linq;
using TheSqlODataMcp.Web;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests;

public sealed class ScaffoldConfigurationTests
{
    [Fact]
    public void WebComposesEachProductionBoundaryOnce()
    {
        Assert.Equal(
            ["Core", "SqlServer", "Persistence", "Protocols"],
            WebAssemblyMarker.ComposedBoundaryNames);
    }

    [Fact]
    public void ConfigurationUsesTheHandoffSectionShapesWithBlankSensitiveValues()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "appsettings.json")));
        var configuration = document.RootElement;

        foreach (var section in new[] { "DataSource", "ControlStore", "Catalog", "Query", "OAuth", "Admin", "Hosting", "Mcp", "OData", "Features" })
        {
            Assert.True(configuration.TryGetProperty(section, out _), $"Missing {section} configuration section.");
        }

        Assert.Equal("SqlServer", configuration.GetProperty("DataSource").GetProperty("Provider").GetString());
        Assert.Equal(string.Empty, configuration.GetProperty("DataSource").GetProperty("ConnectionString").GetString());
        Assert.Equal("Sqlite", configuration.GetProperty("ControlStore").GetProperty("Provider").GetString());
        Assert.Equal(string.Empty, configuration.GetProperty("ControlStore").GetProperty("ConnectionString").GetString());
        Assert.Equal("ImportIfChanged", configuration.GetProperty("Catalog").GetProperty("BootstrapMode").GetString());
        Assert.Equal("Strict", configuration.GetProperty("Catalog").GetProperty("ValidationMode").GetString());
        Assert.Equal(10000, configuration.GetProperty("Query").GetProperty("MaxRows").GetInt32());
        Assert.Equal(64, configuration.GetProperty("Query").GetProperty("MaxQueuedQueries").GetInt32());
        Assert.Equal(100, configuration.GetProperty("OAuth").GetProperty("DynamicRegistrationLimit").GetInt32());
        Assert.Equal(string.Empty, configuration.GetProperty("Admin").GetProperty("BootstrapToken").GetString());
        Assert.Equal(string.Empty, configuration.GetProperty("Hosting").GetProperty("PublicBaseUrl").GetString());
        Assert.False(configuration.GetProperty("Hosting").GetProperty("TrustForwardedHeaders").GetBoolean());
        Assert.Empty(configuration.GetProperty("Hosting").GetProperty("TrustedProxies").EnumerateArray());
        Assert.Empty(configuration.GetProperty("Hosting").GetProperty("TrustedNetworks").EnumerateArray());
        Assert.Equal(30, configuration.GetProperty("Catalog").GetProperty("RetrySeconds").GetInt32());
        Assert.Empty(configuration.GetProperty("Mcp").GetProperty("AllowedOrigins").EnumerateArray());
        Assert.False(configuration.GetProperty("Features").GetProperty("Mcp").GetBoolean());
    }

    [Fact]
    public void PackageVersionsAndPlacementsMatchTheAcceptedBaselines()
    {
        var packageVersions = ReadPackageVersions("Directory.Packages.props");

        Assert.Equal("7.4.0", packageVersions["JsonSchema.Net"]);
        Assert.Equal("0.45.0", packageVersions["Markdig"]);
        Assert.Equal("9.7.1", packageVersions["Microsoft.AspNetCore.OData"]);
        Assert.Equal("10.0.16", packageVersions["Microsoft.AspNetCore.Mvc.Testing"]);
        // Transitive pin (GHSA-jhxf-6qff-p2jg): Microsoft.IdentityModel.Tokens only asks for 10.0.2.
        Assert.Equal("10.0.16", packageVersions["Microsoft.Bcl.Cryptography"]);
        Assert.Equal("6.1.8", packageVersions["Microsoft.Data.SqlClient"]);
        Assert.Equal("10.0.16", packageVersions["Microsoft.EntityFrameworkCore.Design"]);
        Assert.Equal("10.0.16", packageVersions["Microsoft.EntityFrameworkCore.Sqlite"]);
        Assert.Equal("1.4.2", packageVersions["ModelContextProtocol.AspNetCore"]);
        Assert.Equal("7.10.1", packageVersions["OpenIddict.EntityFrameworkCore"]);
        Assert.Equal("7.10.1", packageVersions["OpenIddict.Server.AspNetCore"]);
        Assert.Equal("7.10.1", packageVersions["OpenIddict.Validation.AspNetCore"]);
        Assert.Equal("7.10.1", packageVersions["OpenIddict.Validation.ServerIntegration"]);
        // Security floor (GHSA-r5w3-c3gf-w53h affects < 18.1.2): a newer patched version is fine, an older one is not.
        Assert.True(Version.Parse(packageVersions["YamlDotNet"]) >= new Version(18, 1, 2), packageVersions["YamlDotNet"]);
        Assert.Equal("17.14.2", packageVersions["Microsoft.NET.Test.Sdk"]);
        Assert.Equal("2.9.3", packageVersions["xunit"]);
        Assert.Equal("3.1.5", packageVersions["xunit.runner.visualstudio"]);

        Assert.Equal(["JsonSchema.Net", "Markdig", "YamlDotNet"], ReadPackageReferenceNames("TheSqlODataMcp.Core.csproj").Order());
        Assert.Equal(
            ["Microsoft.EntityFrameworkCore.Design", "Microsoft.EntityFrameworkCore.Sqlite", "OpenIddict.EntityFrameworkCore"],
            ReadPackageReferenceNames("TheSqlODataMcp.Persistence.csproj").Order());
        Assert.Equal(
            ["Microsoft.AspNetCore.OData", "ModelContextProtocol.AspNetCore"],
            ReadPackageReferenceNames("TheSqlODataMcp.Protocols.csproj").Order());
        Assert.Equal(["Microsoft.Data.SqlClient"], ReadPackageReferenceNames("TheSqlODataMcp.SqlServer.csproj").Order());
        Assert.Equal(
            ["OpenIddict.Server.AspNetCore", "OpenIddict.Validation.AspNetCore", "OpenIddict.Validation.ServerIntegration"],
            ReadPackageReferenceNames("TheSqlODataMcp.Web.csproj").Order());
    }

    private static Dictionary<string, string> ReadPackageVersions(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "scaffold", fileName);
        var document = XDocument.Load(path);

        return document
            .Descendants()
            .Where(element => element.Name.LocalName == "PackageVersion")
            .ToDictionary(
                element => element.Attribute("Include")?.Value ?? throw new InvalidOperationException("Package name is required."),
                element => element.Attribute("Version")?.Value ?? throw new InvalidOperationException("Package version is required."),
                StringComparer.Ordinal);
    }

    private static IEnumerable<string> ReadPackageReferenceNames(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "scaffold", fileName);
        var document = XDocument.Load(path);

        return document
            .Descendants()
            .Where(element => element.Name.LocalName == "PackageReference")
            .Select(
                element =>
                {
                    Assert.Null(element.Attribute("Version"));
                    return element.Attribute("Include")?.Value ?? throw new InvalidOperationException("Package name is required.");
                });
    }
}
