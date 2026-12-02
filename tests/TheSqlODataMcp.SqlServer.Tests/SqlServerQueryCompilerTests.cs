using System.Data;
using System.Text.Json;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.SqlServer.Tests;

public sealed class SqlServerQueryCompilerTests
{
    [Fact]
    public void CompilesOneParameterizedSelectWithCatalogIdentifiers()
    {
        var compiled = Compile(Query(
            select: [Item("invoiceId", "i.InvoiceId"), Item("amount", "i.NetAmount")],
            where: new CqmOperatorExpression(
                CqmOperator.Ge,
                [new CqmFieldExpression("i.NetAmount"), new CqmLiteralExpression(Json(10))]),
            orderBy: [new CqmOrderBy(new CqmFieldExpression("i.InvoiceId"), CqmSortDirection.Asc)]));

        Assert.StartsWith("SELECT ", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[sales].[Invoices] AS [i]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("[i].[InvoiceId] AS [invoiceId]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("@p0", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("OFFSET @p1 ROWS FETCH NEXT @p2 ROWS ONLY", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("10", compiled.Sql, StringComparison.Ordinal);
        Assert.Equal(10, compiled.Parameters[0].Value);
        Assert.Equal(SqlDbType.Int, compiled.Parameters[0].Type);
    }

    [Fact]
    public void CompilesAnalyticalGroupingAndAControlledCountQuery()
    {
        var compiled = Compile(Query(
            select: [Item("country", "c.Country"), Item("total", new CqmAggregateExpression(CqmAggregate.Sum, new CqmFieldExpression("i.NetAmount")))],
            joins: [new CqmJoin(CqmJoinType.Left, new CqmEntitySource("sales.Customers", "c"), relationship: "FK_Invoices_Customer")],
            groupBy: [new CqmFieldExpression("c.Country")],
            having: new CqmOperatorExpression(CqmOperator.Gt, [new CqmAliasExpression("total"), new CqmLiteralExpression(Json(100))]),
            orderBy: [new CqmOrderBy(new CqmAliasExpression("total"), CqmSortDirection.Desc)],
            includeTotalCount: true));

        Assert.Contains("LEFT JOIN [sales].[Customers] AS [c] ON ([i].[CustomerId] = [c].[CustomerId])", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("GROUP BY [c].[Country]", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("HAVING (SUM([i].[NetAmount]) > @p0)", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY SUM([i].[NetAmount]) DESC", compiled.Sql, StringComparison.Ordinal);
        Assert.NotNull(compiled.CountSql);
        Assert.StartsWith("SELECT COUNT_BIG(*) FROM (SELECT ", compiled.CountSql, StringComparison.Ordinal);
        Assert.DoesNotContain("OFFSET", compiled.CountSql, StringComparison.Ordinal);
    }

    [Fact]
    public void CastsIntegerAverageToDecimalAndCompilesPortableDateTrunc()
    {
        var compiled = Compile(Query(
            select:
            [
                Item("month", new CqmFunctionExpression(
                    CqmFunction.DateTrunc,
                    [new CqmLiteralExpression(Json("month")), new CqmFieldExpression("i.InvoiceDate")])),
                Item("avg", new CqmAggregateExpression(CqmAggregate.Average, new CqmFieldExpression("i.CustomerId"))),
            ],
            groupBy:
            [
                new CqmFunctionExpression(
                    CqmFunction.DateTrunc,
                    [new CqmLiteralExpression(Json("month")), new CqmFieldExpression("i.InvoiceDate")]),
            ]));

        Assert.Contains("DATEADD(month, DATEDIFF(month, 0, [i].[InvoiceDate]), 0)", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("AVG(CAST([i].[CustomerId] AS decimal(38, 19)))", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void AnalyticalAndDistinctQueriesWithoutExplicitOrderingUseAStablePlaceholderOrder()
    {
        var analytical = Compile(Query(
            select: [Item("count", new CqmAggregateExpression(CqmAggregate.Count))]));
        var distinct = Compile(Query(
            select: [Item("country", "c.Country")],
            joins: [new CqmJoin(CqmJoinType.Inner, new CqmEntitySource("sales.Customers", "c"), relationship: "FK_Invoices_Customer")],
            distinct: true));

        Assert.Contains("ORDER BY (SELECT NULL)", analytical.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("[i].[InvoiceId] ASC", analytical.Sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY (SELECT NULL)", distinct.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void WidensIntegerSumAndCastsIntegerDivisionAverage()
    {
        var sum = Compile(Query(
            select: [Item("total", new CqmAggregateExpression(CqmAggregate.Sum, new CqmFieldExpression("i.CustomerId")))]));
        var average = Compile(Query(
            select: [Item("avg", new CqmAggregateExpression(
                CqmAggregate.Average,
                new CqmOperatorExpression(CqmOperator.Divide, [new CqmFieldExpression("i.CustomerId"), new CqmLiteralExpression(Json(3))])))]));

        Assert.Contains("SUM(CAST([i].[CustomerId] AS bigint))", sum.Sql, StringComparison.Ordinal);
        Assert.Contains("AVG(CAST(([i].[CustomerId] / @p0) AS decimal(38, 19)))", average.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void AdversarialLiteralTextNeverReachesTheSql()
    {
        const string attack = "x' OR 1=1; DROP TABLE sales.Invoices; --";
        var compiled = Compile(Query(
            select: [Item("invoiceId", "i.InvoiceId")],
            where: new CqmOperatorExpression(
                CqmOperator.Eq,
                [new CqmFieldExpression("i.InvoiceNumber"), new CqmLiteralExpression(Json(attack))])));

        Assert.DoesNotContain("DROP TABLE", compiled.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(attack, compiled.Sql, StringComparison.Ordinal);
        Assert.Equal(attack, compiled.Parameters[0].Value);
    }

    [Fact]
    public void BracketsInCatalogIdentifiersAreEscaped()
    {
        var snapshot = Snapshot(oddIdentifier: true);
        var bound = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Odd]Invoices", "i"),
                new CqmPage(10, 0),
                select: [new CqmSelectItem(new CqmFieldExpression("i.InvoiceId"), "id")]),
            snapshot);
        Assert.True(bound.Succeeded, Describe(bound.Errors));
        var plan = CqmQueryPlanner.Plan(bound.Query!);
        Assert.True(plan.Succeeded, Describe(plan.Errors));

        var compiled = SqlServerQueryCompiler.Compile(plan.Plan!);

        Assert.Contains("[sales].[Odd]]Invoices] AS [i]", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void KeylessSourceWithNonzeroOffsetRequiresOrdering()
    {
        var snapshot = Snapshot(keyless: true);
        var bound = CqmBinder.Bind(
            new CqmQuery(
                new CqmEntitySource("sales.Keyless", "k"),
                new CqmPage(10, 5),
                select: [new CqmSelectItem(new CqmFieldExpression("k.Value"), "value")]),
            snapshot);
        var plan = CqmQueryPlanner.Plan(bound.Query!);
        Assert.True(plan.Succeeded, Describe(plan.Errors));

        var ex = Assert.Throws<SqlServerCompilationException>(() => SqlServerQueryCompiler.Compile(plan.Plan!));
        Assert.Equal("cqm.orderRequired", ex.Code);
    }

    private static CompiledQuery Compile(CqmQuery query)
    {
        var bound = CqmBinder.Bind(query, Snapshot());
        Assert.True(bound.Succeeded, Describe(bound.Errors));
        var plan = CqmQueryPlanner.Plan(bound.Query!);
        Assert.True(plan.Succeeded, Describe(plan.Errors));
        return SqlServerQueryCompiler.Compile(plan.Plan!);
    }

    private static CqmQuery Query(
        CqmSelectItem[] select,
        CqmJoin[]? joins = null,
        CqmExpression? where = null,
        CqmExpression[]? groupBy = null,
        CqmExpression? having = null,
        CqmOrderBy[]? orderBy = null,
        bool includeTotalCount = false,
        bool distinct = false) =>
        new(
            new CqmEntitySource("sales.Invoices", "i"),
            new CqmPage(25, 0),
            joins,
            select,
            where,
            groupBy,
            having,
            orderBy,
            distinct,
            includeTotalCount);

    private static CqmSelectItem Item(string alias, string field) => new(new CqmFieldExpression(field), alias);

    private static CqmSelectItem Item(string alias, CqmExpression expression) => new(expression, alias);

    private static JsonElement Json(int value) =>
        JsonDocument.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).RootElement.Clone();

    private static JsonElement Json(string value) =>
        JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement.Clone();

    private static CatalogSnapshot Snapshot(bool oddIdentifier = false, bool keyless = false)
    {
        var invoiceName = oddIdentifier ? "Odd]Invoices" : "Invoices";
        var invoices = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", invoiceName),
            CatalogObjectKind.Table,
            [
                Field("InvoiceId", 1, CanonicalScalarType.Int32),
                Field("CustomerId", 2, CanonicalScalarType.Int32),
                Field("InvoiceNumber", 3, CanonicalScalarType.String),
                Field("NetAmount", 4, CanonicalScalarType.Decimal, nullable: true),
                Field("InvoiceDate", 5, CanonicalScalarType.DateTime),
            ],
            keys: [new CatalogKey("PK_Invoices", ["InvoiceId"], isPrimary: true)],
            relationships:
            [
                new CatalogRelationship("FK_Invoices_Customer", new PhysicalObjectIdentity("sales", "Customers"),
                    [new RelationshipFieldPair("CustomerId", "CustomerId")]),
            ]);
        var customers = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Customers"),
            CatalogObjectKind.Table,
            [Field("CustomerId", 1, CanonicalScalarType.Int32), Field("Country", 2, CanonicalScalarType.String, nullable: true)],
            keys: [new CatalogKey("PK_Customers", ["CustomerId"], isPrimary: true)]);
        var keylessEntity = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Keyless"),
            CatalogObjectKind.View,
            [Field("Value", 1, CanonicalScalarType.Int32)]);
        var merged = CatalogMerger.Merge(
            new TechnicalCatalog("1.0", "fixture", [invoices, customers, keylessEntity]),
            null).MergedCatalog!;
        return new CatalogSnapshot(3, new CatalogReadView(merged));
    }

    private static TechnicalField Field(string name, int ordinal, CanonicalScalarType type, bool nullable = false) =>
        new(name, ordinal, type,
            new ProviderTypeDetails(type == CanonicalScalarType.String ? "nvarchar" : "int", "x", 4, 10, 0), nullable);

    private static string Describe(IReadOnlyList<CqmValidationError> errors) =>
        string.Join("; ", errors.Select(error => $"{error.Code} at {error.Path}: {error.Message}"));
}
