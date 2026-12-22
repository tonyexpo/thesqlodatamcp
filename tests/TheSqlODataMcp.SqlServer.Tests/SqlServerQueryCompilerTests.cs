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

        Assert.Contains("DATEADD(month, DATEDIFF(month, CAST(N'00010101' AS datetime2), CAST([i].[InvoiceDate] AS datetime2)), CAST(N'00010101' AS datetime2))", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("AVG(CAST([i].[CustomerId] AS decimal(38, 19)))", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void EqualLiteralsShareOneParameterSoGroupedExpressionsCompileToIdenticalText()
    {
        CqmExpression bucket() => new CqmOperatorExpression(
            CqmOperator.Modulo,
            [new CqmFieldExpression("i.CustomerId"), new CqmLiteralExpression(Json(3))]);

        var compiled = Compile(Query(
            select: [Item("bucket", bucket()), Item("n", new CqmAggregateExpression(CqmAggregate.Count))],
            groupBy: [bucket()],
            orderBy: [new CqmOrderBy(new CqmAliasExpression("bucket"), CqmSortDirection.Asc)],
            includeTotalCount: true));

        Assert.Equal(3, System.Text.RegularExpressions.Regex.Count(compiled.Sql, @"\[i\]\.\[CustomerId\] % @p0"));
        Assert.DoesNotContain("@p1 ", compiled.Sql.Replace("OFFSET @p1", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(compiled.Parameters.Count, compiled.Parameters.Select(parameter => parameter.Name).Distinct().Count());
        // The count query reuses the data query's parameters instead of duplicating them.
        Assert.NotNull(compiled.CountSql);
        Assert.Contains("@p0", compiled.CountSql, StringComparison.Ordinal);
        Assert.Equal(3, compiled.Parameters.Count);
    }

    [Fact]
    public void DifferentValuesOrTypesNeverShareAParameter()
    {
        var compiled = Compile(Query(
            select: [Item("a", "i.InvoiceId")],
            where: new CqmOperatorExpression(
                CqmOperator.Or,
                [
                    new CqmOperatorExpression(CqmOperator.Eq, [new CqmFieldExpression("i.InvoiceId"), new CqmLiteralExpression(Json(1))]),
                    new CqmOperatorExpression(CqmOperator.Eq, [new CqmFieldExpression("i.InvoiceNumber"), new CqmLiteralExpression(Json("1"))]),
                    new CqmOperatorExpression(CqmOperator.Eq, [new CqmFieldExpression("i.InvoiceId"), new CqmLiteralExpression(Json(2))]),
                ])));

        Assert.Equal(["@p0", "@p1", "@p2"], compiled.Parameters.Take(3).Select(parameter => parameter.Name));
        Assert.Equal(SqlDbType.Int, compiled.Parameters[0].Type);
        Assert.Equal(SqlDbType.NVarChar, compiled.Parameters[1].Type);
        Assert.Equal(2, compiled.Parameters[2].Value);
    }

    [Fact]
    public void TextMatchingUsesEscapedLikeSoPatternsAreLiteral()
    {
        var compiled = Compile(Query(
            select: [Item("a", "i.InvoiceId")],
            where: new CqmOperatorExpression(
                CqmOperator.Or,
                [
                    new CqmOperatorExpression(CqmOperator.StartsWith, [new CqmFieldExpression("i.InvoiceNumber"), new CqmLiteralExpression(Json("a_b"))]),
                    new CqmOperatorExpression(CqmOperator.EndsWith, [new CqmFieldExpression("i.InvoiceNumber"), new CqmLiteralExpression(Json("%"))]),
                    new CqmOperatorExpression(CqmOperator.Contains, [new CqmFieldExpression("i.InvoiceNumber"), new CqmLiteralExpression(Json("[x]"))]),
                ])));

        Assert.Contains("LIKE REPLACE(REPLACE(REPLACE(REPLACE(CAST(@p0 AS nvarchar(max))", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("+ N'%' ESCAPE N'\\'", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("LIKE N'%' + REPLACE(", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("a_b", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("CHARINDEX", compiled.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("LEN(", compiled.Sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("second")]
    [InlineData("minute")]
    public void SubDayTruncationAnchorsOnTheDateSoDatediffCannotOverflow(string unit)
    {
        var compiled = Compile(Query(
            select: [Item("t", new CqmFunctionExpression(
                CqmFunction.DateTrunc,
                [new CqmLiteralExpression(Json(unit)), new CqmFieldExpression("i.InvoiceDate")]))]));

        Assert.Contains($"DATEDIFF({unit}, CAST(CAST([i].[InvoiceDate] AS date) AS datetime2)", compiled.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void WeekTruncationDoesNotDependOnDatefirst()
    {
        var compiled = Compile(Query(
            select: [Item("t", new CqmFunctionExpression(
                CqmFunction.DateTrunc,
                [new CqmLiteralExpression(Json("week")), new CqmFieldExpression("i.InvoiceDate")]))]));

        Assert.DoesNotContain("DATEDIFF(week", compiled.Sql, StringComparison.Ordinal);
        Assert.Contains("DATEADD(day, (DATEDIFF(day, CAST(N'00010101' AS datetime2), CAST([i].[InvoiceDate] AS datetime2)) / 7) * 7, CAST(N'00010101' AS datetime2))", compiled.Sql, StringComparison.Ordinal);
        // The unit is structure: it never becomes a parameter.
        Assert.DoesNotContain("@p0", compiled.Sql.Replace("OFFSET @p0", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("year")]
    [InlineData("quarter")]
    [InlineData("month")]
    [InlineData("hour")]
    [InlineData("week")]
    [InlineData("day")]
    public void NestedDateTruncReferencesItsArgumentOnceSoSqlGrowsLinearly(string unit)
    {
        CqmExpression nested = new CqmFieldExpression("i.InvoiceDate");
        for (var level = 0; level < 15; level++)
        {
            nested = new CqmFunctionExpression(CqmFunction.DateTrunc, [new CqmLiteralExpression(Json(unit)), nested]);
        }

        var compiled = Compile(Query(select: [Item("t", nested)]));

        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(compiled.Sql, @"\[i\]\.\[InvoiceDate\]"));
        Assert.True(compiled.Sql.Length < 20_000, $"compiled SQL is {compiled.Sql.Length} characters");
    }

    [Fact]
    public void SqlThatWouldExplodeIsRefusedWithAStableErrorBeforeItIsAllocated()
    {
        // minute/second must reference the value three times; fifteen nested levels would otherwise reach tens of MB.
        CqmExpression nested = new CqmFieldExpression("i.InvoiceDate");
        for (var level = 0; level < 19; level++)
        {
            nested = new CqmFunctionExpression(CqmFunction.DateTrunc, [new CqmLiteralExpression(Json("second")), nested]);
        }

        var exception = Assert.Throws<SqlServerCompilationException>(() => Compile(Query(select: [Item("t", nested)])));

        Assert.Equal(CqmValidationErrorCodes.LimitExceeded, exception.Code);
    }

    [Fact]
    public void TheWholeStatementIsBoundedWhileItIsAssembledNotAfter()
    {
        // Each item stays under the per-expression cap (six nested minute truncations), but 300 of them
        // would be tens of MB: the statement budget must stop assembly after a handful of items.
        CqmExpression Nested()
        {
            CqmExpression nested = new CqmFieldExpression("i.InvoiceDate");
            for (var level = 0; level < 6; level++)
            {
                nested = new CqmFunctionExpression(CqmFunction.DateTrunc, [new CqmLiteralExpression(Json("minute")), nested]);
            }

            return nested;
        }

        var items = Enumerable.Range(0, 300).Select(index => Item($"t{index}", Nested())).ToArray();

        var exception = Assert.Throws<SqlServerCompilationException>(() => Compile(Query(select: items)));

        Assert.Equal(CqmValidationErrorCodes.LimitExceeded, exception.Code);
        Assert.Contains("maximum SQL size", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AliasReferencesReuseOneCompiledExpansionSoFanOutCannotMultiplyCost()
    {
        // Q4c-01: every reference to a select alias used to recompile the select expression (and copy its long
        // literal). 1,200 references to an alias holding a 200,000-character literal must cost about one copy.
        var alias = Item("s", new CqmFunctionExpression(
            CqmFunction.Concat,
            [new CqmFieldExpression("i.InvoiceNumber"), new CqmLiteralExpression(Json(new string('x', 200_000)))]));

        CqmOrderBy Order() => new(
            new CqmFunctionExpression(
                CqmFunction.Concat,
                Enumerable.Range(0, 100).Select(_ => (CqmExpression)new CqmAliasExpression("s")).ToArray()),
            CqmSortDirection.Asc);

        var orderBy = Enumerable.Range(0, 12).Select(_ => Order()).ToArray();
        var query = Query(select: [alias], orderBy: orderBy);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var compiled = Compile(query);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Single(compiled.Parameters, parameter => parameter.Value is string text && text.Length == 200_000);
        Assert.True(allocated < 64L * 1024 * 1024, $"Compiling allocated {allocated:N0} bytes; alias expansion is not shared.");
    }

    [Fact]
    public void TheOversizedExpressionBoundIsExactlyTheDocumentedSqlLength()
    {
        // Q4c-03: pin MaxSqlLength (65,536 characters per expression) from both sides without leaning on the
        // 1 MiB statement budget, which is far larger.
        CqmExpression Argument()
        {
            CqmExpression nested = new CqmFieldExpression("i.InvoiceDate");
            for (var level = 0; level < 4; level++)
            {
                nested = new CqmFunctionExpression(CqmFunction.DateTrunc, [new CqmLiteralExpression(Json("minute")), nested]);
            }

            return nested;
        }

        int ArgumentLength()
        {
            var probe = Compile(Query(select: [Item("t", Argument())]));
            var start = probe.Sql.IndexOf("SELECT ", StringComparison.Ordinal) + "SELECT ".Length;
            return probe.Sql.IndexOf(" AS [t]", StringComparison.Ordinal) - start;
        }

        var length = ArgumentLength();
        var fits = (65_536 - 100) / (length + 2);
        var tooMany = (65_536 / length) + 2;
        Assert.InRange(tooMany, 2, 100);

        CqmExpression Coalesce(int count) =>
            new CqmFunctionExpression(CqmFunction.Coalesce, Enumerable.Range(0, count).Select(_ => Argument()).ToArray());

        var accepted = Compile(Query(select: [Item("t", Coalesce(fits))]));
        Assert.True(accepted.Sql.Length > 40_000);

        var exception = Assert.Throws<SqlServerCompilationException>(
            () => Compile(Query(select: [Item("t", Coalesce(tooMany))])));
        Assert.Equal(CqmValidationErrorCodes.LimitExceeded, exception.Code);
    }

    [Fact]
    public void DistinctParametersAreCappedBelowTheSqlServerRpcLimit()
    {
        // 99 distinct values per IN list x 21 lists = 2,079 distinct parameters.
        var lists = Enumerable.Range(0, 21).Select(list =>
            (CqmExpression)new CqmOperatorExpression(
                CqmOperator.In,
                new CqmExpression[] { new CqmFieldExpression("i.InvoiceId") }
                    .Concat(Enumerable.Range(0, 99).Select(value => new CqmLiteralExpression(Json((list * 100) + value))))
                    .ToArray())).ToArray();

        var exception = Assert.Throws<SqlServerCompilationException>(() =>
            Compile(Query(select: [Item("a", "i.InvoiceId")], where: new CqmOperatorExpression(CqmOperator.Or, lists))));

        Assert.Equal(CqmValidationErrorCodes.LimitExceeded, exception.Code);
        Assert.Contains("parameters", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CqmOperator.Contains)]
    [InlineData(CqmOperator.StartsWith)]
    [InlineData(CqmOperator.EndsWith)]
    public void TextPatternsAreCappedAtTheLongestLikePatternSqlServerAccepts(CqmOperator op)
    {
        CqmQuery WithPattern(int length) => Query(
            select: [Item("a", "i.InvoiceId")],
            where: new CqmOperatorExpression(op, [new CqmFieldExpression("i.InvoiceNumber"), new CqmLiteralExpression(Json(new string('x', length)))]));

        var accepted = Compile(WithPattern(1_900));
        var exception = Assert.Throws<SqlServerCompilationException>(() => Compile(WithPattern(1_901)));

        Assert.Contains("LIKE", accepted.Sql, StringComparison.Ordinal);
        Assert.Equal(CqmValidationErrorCodes.LimitExceeded, exception.Code);
    }

    [Fact]
    public void AnUnrepresentableLiteralIsACompilationErrorNotARawException()
    {
        var query = Query(
            select: [Item("a", "i.InvoiceId")],
            where: new CqmOperatorExpression(
                CqmOperator.Eq,
                [new CqmFieldExpression("i.CustomerId"), new CqmLiteralExpression(JsonDocument.Parse("1e400").RootElement.Clone())]));

        var exception = Assert.Throws<SqlServerCompilationException>(() => Compile(query));

        Assert.Equal(CqmValidationErrorCodes.LiteralTypeInvalid, exception.Code);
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
        Assert.Contains("ORDER BY 1 ASC", distinct.Sql, StringComparison.Ordinal);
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
