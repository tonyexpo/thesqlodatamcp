using TheSqlODataMcp.Core.Catalog;
using Xunit;

namespace TheSqlODataMcp.Core.Tests;

/// <summary>SQL-15: administrator-authored overlay input that must end as a structured failure, never an exception or a bomb.</summary>
public sealed class OverlayHardeningTests
{
    [Fact]
    public void AnAliasBombIsRefusedBeforeItExpands()
    {
        // Nine levels of ten aliases each would expand a 4 KiB document into a multi-gigabyte tree.
        var lines = new List<string> { "catalogVersion: \"1.0\"", "x0: &a0 [\"" + new string('a', 3000) + "\"]" };
        for (var level = 1; level <= 9; level++)
        {
            lines.Add($"x{level}: &a{level} [" + string.Join(", ", Enumerable.Repeat($"*a{level - 1}", 10)) + "]");
        }

        var result = SemanticOverlayImporter.ImportYamlAndMarkdown(string.Join('\n', lines), string.Empty, EmptyCatalog());

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, static error => error.Code == SemanticOverlayValidationErrorCodes.YamlSyntaxInvalid);
    }

    [Theory]
    [InlineData("a: &x [*x]")]
    [InlineData("&k a: 1\n*k : 2")]
    [InlineData("a: &x\n  b: *x")]
    [InlineData("base: &b {k: v}\nmerged:\n  <<: *b")]
    public void SelfReferencingAndMergeAliasesAreStructuredFailures(string body)
    {
        var result = SemanticOverlayImporter.ImportYamlAndMarkdown("catalogVersion: \"1.0\"\n" + body, string.Empty, EmptyCatalog());

        // Refused as a YAML syntax failure by the alias guard itself, not by an incidental schema error further down.
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, static error => error.Code == SemanticOverlayValidationErrorCodes.YamlSyntaxInvalid);
    }

    [Theory]
    [InlineData("name: \"   \"")]
    [InlineData("title: \"\"")]
    [InlineData("description: \" \\t \"")]
    [InlineData("publicGuide: \"  \"")]
    [InlineData("warnings:\n  - title: \" \"\n    content: \"x\"")]
    [InlineData("warnings:\n  - title: \"t\"\n    content: \"\"")]
    public void BlankTopLevelValuesAreAValidationResultNotAnException(string body)
    {
        var result = Record.Exception(() => SemanticOverlayImporter.ImportYamlAndMarkdown("catalogVersion: \"1.0\"\n" + body, string.Empty, EmptyCatalog()));

        Assert.Null(result);
    }

    [Fact]
    public void BlankEntityAndFieldValuesAreAValidationResultNotAnException()
    {
        const string yaml = """
            catalogVersion: "1.0"
            entities:
              - source: "sales.InvoiceHeader"
                name: " "
                displayName: ""
                aliases: ["  "]
                fields:
                  InvoiceId:
                    name: " "
                    aliases: [""]
            """;

        var exception = Record.Exception(() => SemanticOverlayImporter.ImportYamlAndMarkdown(yaml, string.Empty, EmptyCatalog()));

        Assert.Null(exception);
    }

    private static TechnicalCatalog EmptyCatalog() => new("1.0", "sqlserver", Array.Empty<TechnicalEntity>());
}
