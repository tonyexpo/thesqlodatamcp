using TheSqlODataMcp.Core.Catalog;
using Xunit;

namespace TheSqlODataMcp.Core.Tests;

public sealed class PublicGuideTests
{
    [Fact]
    public void ImporterAcceptsAndPreservesThePublicGuide()
    {
        const string yaml = """
            catalogVersion: "1.0"
            publicGuide: |
              # Reporting guide
              Use sales.Invoices for invoice headers.
            """;

        var result = SemanticOverlayImporter.ImportYamlAndMarkdown(yaml, "internal narrative", Catalog());

        Assert.True(result.Succeeded);
        Assert.Contains("Reporting guide", result.Overlay!.PublicGuide, StringComparison.Ordinal);
        Assert.Equal("internal narrative", result.Overlay.Markdown);
    }

    [Fact]
    public void MergeCarriesThePublicGuideAndTheHashChanges()
    {
        var baseline = CatalogMerger.Merge(Catalog(), null).MergedCatalog!;
        var overlay = new SemanticOverlay("1.0", [], publicGuide: "public guide");
        var withGuide = CatalogMerger.Merge(Catalog(), overlay).MergedCatalog!;

        Assert.Null(baseline.PublicGuide);
        Assert.Equal("public guide", withGuide.PublicGuide);
        Assert.NotEqual(
            MergedCatalogCanonicalJson.ComputeStructuralHash(baseline),
            MergedCatalogCanonicalJson.ComputeStructuralHash(withGuide));
    }

    [Fact]
    public void CanonicalRoundTripPreservesThePublicGuide()
    {
        var overlay = new SemanticOverlay("1.0", [], publicGuide: "guide text");
        var catalog = CatalogMerger.Merge(Catalog(), overlay).MergedCatalog!;

        var roundTripped = MergedCatalogCanonicalJson.Deserialize(
            MergedCatalogCanonicalJson.Serialize(catalog),
            Catalog());

        Assert.Equal("guide text", roundTripped.PublicGuide);
        Assert.Equal(
            MergedCatalogCanonicalJson.ComputeStructuralHash(catalog),
            MergedCatalogCanonicalJson.ComputeStructuralHash(roundTripped));
    }

    [Fact]
    public void ReadViewExposesThePublicGuideButNotInternalNarrativeOrWarnings()
    {
        var overlay = new SemanticOverlay(
            "1.0",
            [],
            warnings: [new SemanticOverlayWarning("Internal", "Names sales.Secrets")],
            markdown: "internal narrative about sales.Secrets",
            publicGuide: "public guide");
        var catalog = CatalogMerger.Merge(Catalog(), overlay).MergedCatalog!;

        var view = new CatalogReadView(catalog);

        Assert.Equal("public guide", view.PublicGuide);
        Assert.Null(view.Catalog.Markdown);
        Assert.Empty(view.Catalog.Warnings);
    }

    private static TechnicalCatalog Catalog() =>
        new("1.0", "fixture",
        [
            new TechnicalEntity(
                new PhysicalObjectIdentity("sales", "Invoices"),
                CatalogObjectKind.Table,
                [new TechnicalField("InvoiceId", 1, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int32", 4, 10, 0), isNullable: false)]),
        ]);
}
