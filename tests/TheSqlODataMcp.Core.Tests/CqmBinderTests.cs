using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using Xunit;

namespace TheSqlODataMcp.Core.Tests;

public sealed class CqmBinderTests
{
    [Fact]
    public void BindsFromFieldsSelectAliasesAndOutputColumns()
    {
        var result = CqmBinder.Bind(Query(select: [Item("InvoiceId", "i.InvoiceId"), Item("Net", "i.NetAmount")]), Snapshot());

        Assert.True(result.Succeeded, Describe(result));
        var bound = result.Query!;
        Assert.Equal(7, bound.RevisionId);
        Assert.Equal(["i"], bound.Sources.Select(source => source.Alias));
        Assert.Equal(["InvoiceId", "Net"], bound.OutputColumns.Select(column => column.Alias));
        Assert.Contains(bound.FindEntity("i")!.Fields, field => field.Physical.Name == "NetAmount");
    }

    [Fact]
    public void EmptySelectProjectsEveryFieldOfTheRootEntity()
    {
        var result = CqmBinder.Bind(Query(select: []), Snapshot());

        Assert.True(result.Succeeded, Describe(result));
        Assert.Equal(
            ["InvoiceId", "CustomerId", "NetAmount"],
            result.Query!.OutputColumns.Select(column => column.Alias));
    }

    [Fact]
    public void HiddenAndUnknownEntitiesProduceTheSameError()
    {
        var hidden = CqmBinder.Bind(Query(from: "sales.Secrets"), Snapshot());
        var unknown = CqmBinder.Bind(Query(from: "sales.Missing"), Snapshot());

        Assert.False(hidden.Succeeded);
        Assert.False(unknown.Succeeded);
        var hiddenError = Assert.Single(hidden.Errors);
        var unknownError = Assert.Single(unknown.Errors);
        Assert.Equal(CqmValidationErrorCodes.EntityNotFound, hiddenError.Code);
        Assert.Equal(hiddenError.Code, unknownError.Code);
        Assert.Equal("$.from.entity", hiddenError.Path);
    }

    [Fact]
    public void EntityAndFieldNamesAreCaseSensitive()
    {
        var entity = CqmBinder.Bind(Query(from: "sales.invoices"), Snapshot());
        var field = CqmBinder.Bind(Query(select: [Item("Id", "i.invoiceid")]), Snapshot());

        Assert.Equal(CqmValidationErrorCodes.EntityNotFound, Assert.Single(entity.Errors).Code);
        Assert.Equal(CqmValidationErrorCodes.FieldNotFound, Assert.Single(field.Errors).Code);
        Assert.Equal("$.select[0].expression.field", Assert.Single(field.Errors).Path);
    }

    [Theory]
    [InlineData("sales.Secrets")]   // hidden
    [InlineData("sales.Missing")]   // absent
    [InlineData("sales.invoices")]  // case-different
    public void NonExactEntityReferencesFailWithTheSameStablePath(string entity)
    {
        var result = CqmBinder.Bind(Query(from: entity), Snapshot());

        var error = Assert.Single(result.Errors);
        Assert.Equal(CqmValidationErrorCodes.EntityNotFound, error.Code);
        Assert.Equal("$.from.entity", error.Path);
    }

    [Fact]
    public void UnknownFieldNamesTheExactPath()
    {
        var result = CqmBinder.Bind(Query(where: new CqmOperatorExpression(
            CqmOperator.Gt,
            [new CqmFieldExpression("i.UnknownAmount"), new CqmLiteralExpression(NewtonsoftLike(1))])), Snapshot());

        Assert.Equal(CqmValidationErrorCodes.FieldNotFound, Assert.Single(result.Errors).Code);
        Assert.Equal("$.where.arguments[0].field", Assert.Single(result.Errors).Path);
    }

    [Fact]
    public void ResolvesAutomaticNamedAndExplicitJoins()
    {
        var automatic = CqmBinder.Bind(
            Query(joins: [Join("c", "sales.Customers")], select: [Item("Country", "c.Country")]),
            Snapshot());
        var named = CqmBinder.Bind(
            Query(joins: [Join("c", "sales.Customers", relationship: "FK_Invoices_Customer")], select: [Item("Country", "c.Country")]),
            Snapshot());
        var explicitOn = CqmBinder.Bind(
            Query(
                joins: [new CqmJoin(CqmJoinType.Inner, new CqmEntitySource("sales.Customers", "c"), On("i.CustomerId", "c.CustomerId"))],
                select: [Item("Country", "c.Country")]),
            Snapshot());

        Assert.True(automatic.Succeeded, Describe(automatic));
        Assert.Equal("FK_Invoices_Customer", automatic.Query!.Sources[1].RelationshipName);
        Assert.True(named.Succeeded, Describe(named));
        Assert.True(explicitOn.Succeeded, Describe(explicitOn));
        Assert.Null(explicitOn.Query!.Sources[1].RelationshipName);
    }

    [Fact]
    public void AmbiguousAutomaticRelationshipFailsAndNamedOneResolves()
    {
        var snapshot = Snapshot(extraRelationship: true);

        var automatic = CqmBinder.Bind(Query(joins: [Join("c", "sales.Customers")]), snapshot);
        var named = CqmBinder.Bind(Query(joins: [Join("c", "sales.Customers", relationship: "FK_Invoices_Customer")]), snapshot);

        Assert.Equal(CqmValidationErrorCodes.RelationshipAmbiguous, Assert.Single(automatic.Errors).Code);
        Assert.Contains("FK_Invoices_Customer", Assert.Single(automatic.Errors).Message, StringComparison.Ordinal);
        Assert.True(named.Succeeded, Describe(named));
    }

    [Fact]
    public void MissingNamedRelationshipFails()
    {
        var result = CqmBinder.Bind(Query(joins: [Join("c", "sales.Customers", relationship: "missing")]), Snapshot());

        Assert.Equal(CqmValidationErrorCodes.RelationshipNotFound, Assert.Single(result.Errors).Code);
        Assert.Equal("$.joins[0].relationship", Assert.Single(result.Errors).Path);
    }

    [Fact]
    public void PageAndWidthLimitsUseTheConfiguredBudgets()
    {
        var page = CqmBinder.Bind(Query(select: [], page: new CqmPage(5_001, 0)), Snapshot());
        var rows = CqmBinder.Bind(Query(select: [], page: new CqmPage(4_000, 7_000)), Snapshot());
        var joins = CqmBinder.Bind(
            Query(joins: Enumerable.Range(0, 9).Select(index => Join($"c{index}", "sales.Customers")).ToArray()),
            Snapshot());

        Assert.Equal("$.page.limit", Assert.Single(page.Errors).Path);
        Assert.Equal("$.page", Assert.Single(rows.Errors).Path);
        Assert.Equal("$.joins", Assert.Single(joins.Errors).Path);
    }

    [Fact]
    public void AggregateCountIsBoundedAcrossSelectHavingAndOrderBy()
    {
        // Q3-05: Query:MaxAggregates reaches the binder, so the cap holds on every adapter.
        var limits = new CqmQueryLimits { Structural = CqmLimits.Default with { MaxAggregates = 2 } };
        CqmSelectItem Count(string alias) => new(new CqmAggregateExpression(CqmAggregate.Count), alias);

        var within = CqmBinder.Bind(Query(select: [Count("a"), Count("b")]), Snapshot(), limits);
        var select = CqmBinder.Bind(Query(select: [Count("a"), Count("b"), Count("c")]), Snapshot(), limits);
        var spread = CqmBinder.Bind(
            Query(
                select: [Count("a"), Count("b")],
                having: new CqmOperatorExpression(CqmOperator.Gt, [new CqmAggregateExpression(CqmAggregate.Count), new CqmLiteralExpression(NewtonsoftLike(1))])),
            Snapshot(),
            limits);

        Assert.True(within.Succeeded, string.Join("; ", within.Errors));
        Assert.Equal(CqmValidationErrorCodes.LimitExceeded, Assert.Single(select.Errors).Code);
        Assert.Contains("aggregates", Assert.Single(select.Errors).Message, StringComparison.Ordinal);
        Assert.Equal(CqmValidationErrorCodes.LimitExceeded, Assert.Single(spread.Errors).Code);
    }

    [Fact]
    public void ExpressionDepthIsBounded()
    {
        CqmExpression expression = new CqmLiteralExpression(NewtonsoftLike(1));
        for (var index = 0; index < 21; index++)
        {
            expression = new CqmOperatorExpression(CqmOperator.Not, [expression]);
        }

        var result = CqmBinder.Bind(Query(where: expression), Snapshot());

        Assert.Equal(CqmValidationErrorCodes.LimitExceeded, Assert.Single(result.Errors).Code);
        Assert.Equal("$.where", Assert.Single(result.Errors).Path);
    }

    [Fact]
    public void BindingKeepsTheSnapshotItStartedWith()
    {
        var first = CqmBinder.Bind(Query(select: [Item("Amount", "i.NetAmount")]), Snapshot(revisionId: 1));
        Assert.True(first.Succeeded, Describe(first));

        var secondSnapshot = Snapshot(revisionId: 2, netAmountFieldName: "RenamedAmount");
        Assert.Equal(2, secondSnapshot.RevisionId);
        Assert.Contains(first.Query!.FindEntity("i")!.Fields, field => field.Physical.Name == "NetAmount");
        Assert.DoesNotContain(first.Query!.FindEntity("i")!.Fields, field => field.Physical.Name == "RenamedAmount");
    }

    private static CqmQuery Query(
        string from = "sales.Invoices",
        CqmSelectItem[]? select = null,
        CqmJoin[]? joins = null,
        CqmExpression? where = null,
        CqmExpression? having = null,
        CqmPage? page = null) =>
        new(
            new CqmEntitySource(from, "i"),
            page ?? new CqmPage(100, 0),
            joins: joins,
            select: select,
            where: where,
            having: having);

    private static CqmSelectItem Item(string alias, string field) =>
        new(new CqmFieldExpression(field), alias);

    private static CqmJoin Join(string alias, string entity, string? relationship = null) =>
        new(CqmJoinType.Inner, new CqmEntitySource(entity, alias), relationship: relationship);

    private static CqmOperatorExpression On(string left, string right) =>
        new(CqmOperator.Eq, [new CqmFieldExpression(left), new CqmFieldExpression(right)]);

    private static CatalogSnapshot Snapshot(
        bool extraRelationship = false,
        long revisionId = 7,
        string netAmountFieldName = "NetAmount")
    {
        var invoices = Entity(
            "Invoices",
            [("InvoiceId", 1), ("CustomerId", 2), (netAmountFieldName, 3)],
            [
                new CatalogRelationship("FK_Invoices_Customer", new PhysicalObjectIdentity("sales", "Customers"),
                    [new RelationshipFieldPair("CustomerId", "CustomerId")]),
                .. (extraRelationship
                    ? new[]
                    {
                        new CatalogRelationship("FK_Invoices_Customer_Alt", new PhysicalObjectIdentity("sales", "Customers"),
                            [new RelationshipFieldPair("CustomerId", "CustomerId")]),
                    }
                    : []),
            ]);
        var customers = Entity("Customers", [("CustomerId", 1), ("Country", 2)], []);
        var secrets = Entity("Secrets", [("SecretId", 1)], []);

        var catalog = new TechnicalCatalog("1.0", "fixture", [invoices, customers, secrets]);
        var overlay = new SemanticOverlay(
            "1.0",
            [new SemanticOverlayEntity(new PhysicalObjectIdentity("sales", "Secrets"), exposed: false)]);
        var merged = CatalogMerger.Merge(catalog, overlay).MergedCatalog!;
        return new CatalogSnapshot(revisionId, new CatalogReadView(merged));
    }

    private static TechnicalEntity Entity(
        string name,
        IEnumerable<(string Name, int Ordinal)> fields,
        IEnumerable<CatalogRelationship> relationships) =>
        new(
            new PhysicalObjectIdentity("sales", name),
            CatalogObjectKind.Table,
            fields.Select(field => new TechnicalField(
                field.Name,
                field.Ordinal,
                field.Name.Contains("Country", StringComparison.Ordinal) ? CanonicalScalarType.String : CanonicalScalarType.Int32,
                new ProviderTypeDetails(field.Name.Contains("Country", StringComparison.Ordinal) ? "nvarchar" : "int", "int32", 4, 10, 0),
                isNullable: false)),
            relationships: relationships);

    private static System.Text.Json.JsonElement NewtonsoftLike(int value) =>
        System.Text.Json.JsonDocument.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).RootElement.Clone();

    private static string Describe(CqmBindResult result) =>
        string.Join("; ", result.Errors.Select(error => $"{error.Code} at {error.Path}: {error.Message}"));
}
