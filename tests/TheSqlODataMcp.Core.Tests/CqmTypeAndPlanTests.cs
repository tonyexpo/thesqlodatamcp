using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using Xunit;

namespace TheSqlODataMcp.Core.Tests;

public sealed class CqmTypeAndPlanTests
{
    [Fact]
    public void NormalizationIsIdempotentAndFlattensLogicalOperators()
    {
        var expression = new CqmOperatorExpression(
            CqmOperator.And,
            [
                new CqmOperatorExpression(CqmOperator.And, [Bool("i.InvoiceId", 1), Bool("i.CustomerId", 1)]),
                new CqmOperatorExpression(CqmOperator.Not, [new CqmOperatorExpression(CqmOperator.Not, [Bool("i.NetAmount", 0)])]),
            ]);

        var once = CqmNormalizer.Normalize(expression);
        var twice = CqmNormalizer.Normalize(once);

        Assert.Equal(once.GetType(), twice.GetType());
        var and = Assert.IsType<CqmOperatorExpression>(once);
        Assert.Equal(3, and.Arguments.Count);
        Assert.Equal(CqmOperator.Eq, Assert.IsType<CqmOperatorExpression>(and.Arguments[2]).Operator);
        Assert.Equal(once.ToString(), twice.ToString());
    }

    [Fact]
    public void TypesSelectExpressionsAndNumericPromotion()
    {
        var bound = Bind();
        var result = CqmTypeChecker.Check(bound);

        Assert.True(result.Succeeded, Describe(result.Errors));
        Assert.Equal(CanonicalScalarType.Int32, result.Columns[0].Type.Scalar);
        Assert.Equal(CanonicalScalarType.Decimal, result.Columns[1].Type.Scalar);
        Assert.True(result.Columns[1].Type.IsNullable);
    }

    [Fact]
    public void RejectsIncompatibleComparison()
    {
        var query = Query(
            select: [Item("x", "i.InvoiceId")],
            where: new CqmOperatorExpression(
                CqmOperator.Eq,
                [new CqmFieldExpression("i.InvoiceId"), new CqmLiteralExpression(Json("abc"))]));

        var result = CqmTypeChecker.Check(Bind(query));

        Assert.Contains(result.Errors, error => error.Code == CqmValidationErrorCodes.TypeMismatch);
    }

    [Fact]
    public void AggregateTypesFollowV1Rules()
    {
        var query = Query(
            select:
            [
                Item("count", new CqmAggregateExpression(CqmAggregate.Count)),
                Item("sum", new CqmAggregateExpression(CqmAggregate.Sum, new CqmFieldExpression("i.NetAmount"))),
                Item("avg", new CqmAggregateExpression(CqmAggregate.Average, new CqmFieldExpression("i.InvoiceId"))),
            ],
            groupBy: []);

        var result = CqmTypeChecker.Check(Bind(query));

        Assert.True(result.Succeeded, Describe(result.Errors));
        Assert.Equal(CanonicalScalarType.Int64, result.Columns[0].Type.Scalar);
        Assert.False(result.Columns[0].Type.IsNullable);
        Assert.Equal(CanonicalScalarType.Decimal, result.Columns[1].Type.Scalar);
        Assert.Equal(CanonicalScalarType.Decimal, result.Columns[2].Type.Scalar);
    }

    [Fact]
    public void PlannerRejectsNonGroupedSelectedField()
    {
        var query = Query(
            select: [Item("country", "c.Country"), Item("count", new CqmAggregateExpression(CqmAggregate.Count))],
            joins: [new CqmJoin(CqmJoinType.Inner, new CqmEntitySource("sales.Customers", "c"), relationship: "FK_Invoices_Customer")]);

        var result = CqmQueryPlanner.Plan(Bind(query));

        Assert.Equal(CqmValidationErrorCodes.GroupByIncomplete, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void PlannerAcceptsGroupedAnalyticalQuery()
    {
        var query = Query(
            select: [Item("country", "c.Country"), Item("count", new CqmAggregateExpression(CqmAggregate.Count))],
            groupBy: [new CqmFieldExpression("c.Country")],
            joins: [new CqmJoin(CqmJoinType.Inner, new CqmEntitySource("sales.Customers", "c"), relationship: "FK_Invoices_Customer")]);

        var plan = CqmQueryPlanner.Plan(Bind(query));

        Assert.True(plan.Succeeded, Describe(plan.Errors));
        Assert.True(plan.Plan!.IsAnalytical);
    }

    [Fact]
    public void PlannerRejectsJoinThatDoesNotReferenceTheJoinedSource()
    {
        var on = new CqmOperatorExpression(
            CqmOperator.Eq,
            [new CqmFieldExpression("c.CustomerId"), new CqmFieldExpression("c.CustomerId")]);
        var query = Query(
            select: [Item("x", "c.CustomerId")],
            joins: [new CqmJoin(CqmJoinType.Inner, new CqmEntitySource("sales.Customers", "c"), on)]);

        var result = CqmQueryPlanner.Plan(Bind(query));

        Assert.Equal(CqmValidationErrorCodes.JoinShapeInvalid, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void RejectsDateTruncOnTime()
    {
        var query = Query(
            select: [Item("t", new CqmFunctionExpression(CqmFunction.DateTrunc, [new CqmLiteralExpression(Json("hour")), new CqmFieldExpression("i.TimeValue")]))]);

        var result = CqmTypeChecker.Check(Bind(query));

        Assert.Contains(result.Errors, error => error.Code == CqmValidationErrorCodes.CapabilityUnsupported);
    }

    [Fact]
    public void SumWidensIntegersAndCoalescePromotesNumerics()
    {
        var query = Query(
            select:
            [
                Item("sum", new CqmAggregateExpression(CqmAggregate.Sum, new CqmFieldExpression("i.SmallValue"))),
                Item("coalesce", new CqmFunctionExpression(CqmFunction.Coalesce,
                    [new CqmFieldExpression("i.NetAmount"), new CqmLiteralExpression(Json(1.5))])),
            ]);

        var result = CqmTypeChecker.Check(Bind(query));

        Assert.True(result.Succeeded, Describe(result.Errors));
        Assert.Equal(CanonicalScalarType.Int64, result.Columns[0].Type.Scalar);
        Assert.Equal(CanonicalScalarType.Decimal, result.Columns[1].Type.Scalar);
    }

    [Fact]
    public void LeftJoinFieldsBecomeNullable()
    {
        var query = Query(
            select: [Item("country", "c.Country")],
            joins: [new CqmJoin(CqmJoinType.Left, new CqmEntitySource("sales.Customers", "c"), relationship: "FK_Invoices_Customer")]);

        var result = CqmTypeChecker.Check(Bind(query));

        Assert.True(result.Succeeded, Describe(result.Errors));
        Assert.True(result.Columns[0].Type.IsNullable);
    }

    [Fact]
    public void RejectsHavingFieldThatIsNotGrouped()
    {
        var query = Query(
            select: [Item("count", new CqmAggregateExpression(CqmAggregate.Count))],
            having: new CqmOperatorExpression(CqmOperator.Gt, [new CqmFieldExpression("i.CustomerId"), new CqmLiteralExpression(Json(1))]));

        var result = CqmQueryPlanner.Plan(Bind(query));

        Assert.Contains(result.Errors, error => error.Code == CqmValidationErrorCodes.GroupByIncomplete && error.Path == "$.having.arguments[0].field");
    }

    [Fact]
    public void RejectsLiteralOrderKey()
    {
        var query = new CqmQuery(
            new CqmEntitySource("sales.Invoices", "i"),
            new CqmPage(10, 0),
            select: [Item("id", "i.InvoiceId")],
            orderBy: [new CqmOrderBy(new CqmLiteralExpression(Json(1)), CqmSortDirection.Asc)]);

        var result = CqmQueryPlanner.Plan(Bind(query));

        Assert.Contains(result.Errors, error => error.Code == CqmValidationErrorCodes.CapabilityUnsupported && error.Path == "$.orderBy[0].expression");
    }

    [Fact]
    public void ADistinctQueryOrderedByAnUnselectedExpressionIsAStableValidationError()
    {
        var query = new CqmQuery(
            new CqmEntitySource("sales.Invoices", "i"),
            new CqmPage(10, 0),
            select: [Item("id", "i.InvoiceId")],
            orderBy: [new CqmOrderBy(new CqmFieldExpression("i.NetAmount"), CqmSortDirection.Asc)],
            distinct: true);

        var result = CqmQueryPlanner.Plan(Bind(query));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, error => error.Code == CqmValidationErrorCodes.DistinctOrderNotSelected && error.Path == "$.orderBy[0].expression");
    }

    [Fact]
    public void ADistinctQueryMayBeOrderedBySelectedExpressionsAndAliases()
    {
        var byField = new CqmQuery(
            new CqmEntitySource("sales.Invoices", "i"),
            new CqmPage(10, 0),
            select: [Item("id", "i.InvoiceId")],
            orderBy: [new CqmOrderBy(new CqmFieldExpression("i.InvoiceId"), CqmSortDirection.Asc)],
            distinct: true);
        var byAlias = new CqmQuery(
            new CqmEntitySource("sales.Invoices", "i"),
            new CqmPage(10, 0),
            select: [Item("id", "i.InvoiceId")],
            orderBy: [new CqmOrderBy(new CqmAliasExpression("id"), CqmSortDirection.Desc)],
            distinct: true);

        Assert.True(CqmQueryPlanner.Plan(Bind(byField)).Succeeded);
        Assert.True(CqmQueryPlanner.Plan(Bind(byAlias)).Succeeded);

        // The same unselected key is fine when the query is not distinct.
        var notDistinct = new CqmQuery(
            new CqmEntitySource("sales.Invoices", "i"),
            new CqmPage(10, 0),
            select: [Item("id", "i.InvoiceId")],
            orderBy: [new CqmOrderBy(new CqmFieldExpression("i.NetAmount"), CqmSortDirection.Asc)]);
        Assert.True(CqmQueryPlanner.Plan(Bind(notDistinct)).Succeeded);
    }

    [Fact]
    public void UnknownTypedFieldsAreRejectedInEveryQueryPosition()
    {
        var snapshot = Snapshot();
        var select = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                select: [Item("document", "p.XmlValue")]),
            snapshot);
        Assert.False(select.Succeeded);
        var selectError = Assert.Single(select.Errors);
        Assert.Equal(CqmValidationErrorCodes.TypeUnknown, selectError.Code);
        Assert.Equal("$.select[0].expression.field", selectError.Path);

        var where = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                select: [Item("id", "p.Id")],
                where: new CqmOperatorExpression(
                    CqmOperator.Eq,
                    [new CqmFieldExpression("p.XmlValue"), new CqmLiteralExpression(Json("x"))])),
            snapshot);
        Assert.Equal(CqmValidationErrorCodes.TypeUnknown, Assert.Single(where.Errors).Code);
        Assert.Equal("$.where.arguments[0].field", where.Errors[0].Path);

        var join = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                joins:
                [
                    new CqmJoin(
                        CqmJoinType.Inner,
                        new CqmEntitySource("sales.Payloads", "q"),
                        new CqmOperatorExpression(
                            CqmOperator.Eq,
                            [new CqmFieldExpression("p.XmlValue"), new CqmFieldExpression("q.XmlValue")])),
                ],
                select: [Item("id", "p.Id")]),
            snapshot);
        Assert.False(join.Succeeded);
        Assert.All(join.Errors, error => Assert.Equal(CqmValidationErrorCodes.TypeUnknown, error.Code));
        Assert.Equal(
            ["$.joins[0].on.arguments[0].field", "$.joins[0].on.arguments[1].field"],
            join.Errors.Select(error => error.Path));

        var groupBy = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                select: [Item("n", new CqmAggregateExpression(CqmAggregate.Count))],
                groupBy: [new CqmFieldExpression("p.XmlValue")]),
            snapshot);
        Assert.Equal(CqmValidationErrorCodes.TypeUnknown, Assert.Single(groupBy.Errors).Code);
        Assert.Equal("$.groupBy[0].field", groupBy.Errors[0].Path);

        var having = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                select: [Item("n", new CqmAggregateExpression(CqmAggregate.Count))],
                having: new CqmOperatorExpression(
                    CqmOperator.Gt,
                    [new CqmFieldExpression("p.XmlValue"), new CqmLiteralExpression(Json(1))])),
            snapshot);
        Assert.Equal(CqmValidationErrorCodes.TypeUnknown, Assert.Single(having.Errors).Code);
        Assert.Equal("$.having.arguments[0].field", having.Errors[0].Path);

        var orderBy = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                select: [Item("id", "p.Id")],
                orderBy: [new CqmOrderBy(new CqmFieldExpression("p.XmlValue"), CqmSortDirection.Asc)]),
            snapshot);
        Assert.Equal(CqmValidationErrorCodes.TypeUnknown, Assert.Single(orderBy.Errors).Code);
        Assert.Equal("$.orderBy[0].expression.field", orderBy.Errors[0].Path);

        var nestedFunction = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                select: [Item("value", new CqmFunctionExpression(CqmFunction.Lower, [new CqmFieldExpression("p.XmlValue")]))]),
            snapshot);
        Assert.Equal(CqmValidationErrorCodes.TypeUnknown, Assert.Single(nestedFunction.Errors).Code);
        Assert.Equal("$.select[0].expression.arguments[0].field", nestedFunction.Errors[0].Path);

        var nestedAggregate = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                select:
                [
                    Item("n", new CqmAggregateExpression(CqmAggregate.Count, new CqmFieldExpression("p.XmlValue"))),
                    Item("total", new CqmAggregateExpression(CqmAggregate.Sum, new CqmFieldExpression("p.Id"))),
                ],
                groupBy: []),
            snapshot);
        Assert.Equal(CqmValidationErrorCodes.TypeUnknown, Assert.Single(nestedAggregate.Errors).Code);
        Assert.Equal("$.select[0].expression.expression.field", nestedAggregate.Errors[0].Path);

        // A supported field of the same entity stays usable; an implicit projection selects every field and is rejected.
        var supported = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Payloads", "p"),
                new CqmPage(10, 0),
                select: [Item("id", "p.Id")]),
            snapshot);
        Assert.True(supported.Succeeded, Describe(supported.Errors));

        var implicitProjection = CqmBinder.Bind(
            new CqmQuery(new CqmEntitySource("sales.Payloads", "p"), new CqmPage(10, 0), select: []),
            snapshot);
        Assert.True(implicitProjection.Succeeded, Describe(implicitProjection.Errors));
        var plan = CqmQueryPlanner.Plan(implicitProjection.Query!);
        Assert.False(plan.Succeeded);
        Assert.Contains(plan.Errors, error => error.Code == CqmValidationErrorCodes.TypeUnknown && error.Path == "$.select[1].expression.field");
    }

    [Fact]
    public void CapabilitiesExposeTheV1Vocabulary()
    {
        Assert.Contains(CqmOperator.And, CqmCapabilities.Operators);
        Assert.Contains(CqmFunction.DateTrunc, CqmCapabilities.Functions);
        Assert.Contains(CqmAggregate.Average, CqmCapabilities.Aggregates);
        Assert.Contains("datetimeOffset", CqmCapabilities.ScalarTypes);
    }

    private static CqmOperatorExpression Bool(string field, int value) =>
        new(CqmOperator.Eq, [new CqmFieldExpression(field), new CqmLiteralExpression(Json(value))]);

    private static BoundCqmQuery Bind(CqmQuery? query = null)
    {
        var result = CqmBinder.Bind(query ?? Query(), Snapshot());
        Assert.True(result.Succeeded, Describe(result.Errors));
        return result.Query!;
    }

    private static CqmQuery Query(
        CqmSelectItem[]? select = null,
        CqmJoin[]? joins = null,
        CqmExpression? where = null,
        CqmExpression[]? groupBy = null,
        CqmExpression? having = null) =>
        new(
            new CqmEntitySource("sales.Invoices", "i"),
            new CqmPage(100, 0),
            joins,
            select ?? [Item("id", "i.InvoiceId"), Item("amount", "i.NetAmount")],
            where,
            groupBy,
            having);

    private static CqmSelectItem Item(string alias, string field) => new(new CqmFieldExpression(field), alias);

    private static CqmSelectItem Item(string alias, CqmExpression expression) => new(expression, alias);

    private static CatalogSnapshot Snapshot()
    {
        var invoices = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Invoices"),
            CatalogObjectKind.Table,
            [
                Field("InvoiceId", 1, CanonicalScalarType.Int32, isNullable: false),
                Field("CustomerId", 2, CanonicalScalarType.Int32, isNullable: false),
                Field("NetAmount", 3, CanonicalScalarType.Decimal, isNullable: true),
                Field("SmallValue", 4, CanonicalScalarType.Int16, isNullable: false),
                Field("TimeValue", 5, CanonicalScalarType.Time, isNullable: false),
            ],
            relationships:
            [
                new CatalogRelationship("FK_Invoices_Customer", new PhysicalObjectIdentity("sales", "Customers"),
                    [new RelationshipFieldPair("CustomerId", "CustomerId")]),
            ]);
        var customers = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Customers"),
            CatalogObjectKind.Table,
            [
                Field("CustomerId", 1, CanonicalScalarType.Int32, isNullable: false),
                Field("Country", 2, CanonicalScalarType.String, isNullable: true),
            ]);
        var payloads = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Payloads"),
            CatalogObjectKind.Table,
            [
                Field("Id", 1, CanonicalScalarType.Int32, isNullable: false),
                new TechnicalField(
                    "XmlValue",
                    2,
                    CanonicalScalarType.Unknown,
                    new ProviderTypeDetails("xml", "xml"),
                    isNullable: true),
            ],
            [new CatalogKey("PK_Payloads", ["Id"], isPrimary: true)]);
        var merged = CatalogMerger.Merge(new TechnicalCatalog("1.0", "fixture", [invoices, customers, payloads]), null).MergedCatalog!;
        return new CatalogSnapshot(1, new CatalogReadView(merged));
    }

    private static TechnicalField Field(string name, int ordinal, CanonicalScalarType type, bool isNullable) =>
        new(name, ordinal, type, new ProviderTypeDetails(type == CanonicalScalarType.String ? "nvarchar" : "int", "x", 4, 10, 0), isNullable);

    private static System.Text.Json.JsonElement Json(int value) =>
        System.Text.Json.JsonDocument.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).RootElement.Clone();

    private static System.Text.Json.JsonElement Json(double value) =>
        System.Text.Json.JsonDocument.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).RootElement.Clone();

    private static System.Text.Json.JsonElement Json(string value) =>
        System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(value)).RootElement.Clone();

    private static string Describe(IReadOnlyList<CqmValidationError> errors) =>
        string.Join("; ", errors.Select(error => $"{error.Code} at {error.Path}: {error.Message}"));
}
