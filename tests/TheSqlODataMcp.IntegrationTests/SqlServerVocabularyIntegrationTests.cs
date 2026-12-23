using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests;

/// <summary>
/// SQL-05 acceptance on a real SQL Server: the v1 operator, function and aggregate vocabulary runs end to
/// end, and every predicate result is compared with an independently written native query.
/// </summary>
[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class SqlServerVocabularyIntegrationTests
{
    private static readonly CqmPage Wide = new(1000, 0);

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task PredicatesMatchIndependentNativeQueries()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxConcurrentQueries = 2 });

            var customerId = Field("c.CustomerId");
            var name = Field("c.DisplayName");
            var email = Field("c.Email");
            var country = Field("c.CountryCode");

            (string Label, CqmExpression Where, string Oracle)[] cases =
            [
                ("eq", Op(CqmOperator.Eq, customerId, Lit(7)), "CustomerId = 7"),
                ("ne", Op(CqmOperator.Ne, customerId, Lit(7)), "CustomerId <> 7"),
                ("gt", Op(CqmOperator.Gt, customerId, Lit(250)), "CustomerId > 250"),
                ("ge", Op(CqmOperator.Ge, customerId, Lit(250)), "CustomerId >= 250"),
                ("lt", Op(CqmOperator.Lt, customerId, Lit(10)), "CustomerId < 10"),
                ("le", Op(CqmOperator.Le, customerId, Lit(10)), "CustomerId <= 10"),
                ("between", Op(CqmOperator.Between, customerId, Lit(10), Lit(20)), "CustomerId BETWEEN 10 AND 20"),
                ("in", Op(CqmOperator.In, customerId, Lit(1), Lit(2), Lit(300)), "CustomerId IN (1, 2, 300)"),
                ("notIn", Op(CqmOperator.NotIn, customerId, Lit(1), Lit(2)), "CustomerId NOT IN (1, 2)"),
                ("isNull", Op(CqmOperator.IsNull, email), "Email IS NULL"),
                ("isNotNull", Op(CqmOperator.IsNotNull, country), "CountryCode IS NOT NULL"),
                ("not", Op(CqmOperator.Not, Op(CqmOperator.Gt, customerId, Lit(100))), "NOT (CustomerId > 100)"),
                (
                    "andOr",
                    Op(
                        CqmOperator.Or,
                        Op(CqmOperator.And, Op(CqmOperator.Gt, customerId, Lit(10)), Op(CqmOperator.Lt, customerId, Lit(20))),
                        Op(CqmOperator.Eq, customerId, Lit(256))),
                    "(CustomerId > 10 AND CustomerId < 20) OR CustomerId = 256"),
                ("contains", Op(CqmOperator.Contains, name, Lit("mer 1")), "DisplayName LIKE '%mer 1%'"),
                ("startsWith", Op(CqmOperator.StartsWith, email, Lit("customer2")), "Email LIKE 'customer2%'"),
                ("endsWith", Op(CqmOperator.EndsWith, email, Lit("7@example.test")), "Email LIKE '%7@example.test'"),
                // Text matching is literal: LIKE metacharacters and trailing spaces must not widen the match.
                ("containsPercentIsLiteral", Op(CqmOperator.Contains, name, Lit("%")), "1 = 0"),
                ("containsUnderscoreIsLiteral", Op(CqmOperator.Contains, name, Lit("_")), "1 = 0"),
                ("containsBracketIsLiteral", Op(CqmOperator.Contains, name, Lit("[C]")), "1 = 0"),
                ("startsWithTrailingSpace", Op(CqmOperator.StartsWith, name, Lit("Customer 1 ")), "1 = 0"),
                ("endsWithLeadingSpaceOnly", Op(CqmOperator.EndsWith, name, Lit(" ")), "1 = 0"),
                // The longest accepted needle (1,900 characters, up to 3,800 after escaping) still executes.
                ("longContainsNeedle", Op(CqmOperator.Contains, name, Lit(new string('%', 1900))), "1 = 0"),
                ("longStartsWithNeedle", Op(CqmOperator.StartsWith, name, Lit(new string('_', 1900))), "1 = 0"),
                ("emptyPatternMatchesEveryNonNull", Op(CqmOperator.StartsWith, name, Lit("")), "DisplayName IS NOT NULL"),
                (
                    "arithmeticInPredicate",
                    Op(CqmOperator.Eq, Op(CqmOperator.Modulo, Op(CqmOperator.Add, customerId, Lit(1)), Lit(5)), Lit(0)),
                    "(CustomerId + 1) % 5 = 0"),
                (
                    "negateAndSubtractAndMultiply",
                    Op(CqmOperator.Lt, Op(CqmOperator.Negate, Op(CqmOperator.Multiply, Op(CqmOperator.Subtract, customerId, Lit(3)), Lit(2))), Lit(-10)),
                    "-((CustomerId - 3) * 2) < -10"),
            ];

            var failures = new List<string>();
            foreach (var (label, where, oracle) in cases)
            {
                var result = await executor.ExecuteAsync(
                    new CqmQuery(
                        new CqmEntitySource("crm.Customers", "c"),
                        Wide,
                        select: [Item("n", new CqmAggregateExpression(CqmAggregate.Count))],
                        where: where),
                    snapshot,
                    cancellationToken: timeout.Token);
                if (!result.Succeeded)
                {
                    failures.Add($"{label}: {Describe(result)}");
                    continue;
                }

                var expected = await Scalar(fixture, $"SELECT COUNT_BIG(*) FROM crm.Customers WHERE {oracle}", timeout.Token);
                var actual = Convert.ToInt64(result.Result!.Rows[0][0], CultureInfo.InvariantCulture);
                if (expected != actual)
                {
                    failures.Add($"{label}: expected {expected}, got {actual}");
                }
            }

            // One character beyond the cap is a stable validation error rather than a source failure.
            var tooLong = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("crm.Customers", "c"),
                    Wide,
                    select: [Item("n", new CqmAggregateExpression(CqmAggregate.Count))],
                    where: Op(CqmOperator.Contains, name, Lit(new string('x', 1901)))),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.False(tooLong.Succeeded);
            Assert.Equal(CqmValidationErrorCodes.LimitExceeded, tooLong.Errors[0].Code);

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ScalarFunctionsAndDateTruncationReturnTheDocumentedValues()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxConcurrentQueries = 2 });

            // Invoice 40 is 2024-02-09T09:00:00 (a Friday).
            var invoiceDate = Field("i.InvoiceDate");
            CqmSelectItem[] select =
            [
                Item("lower", Fn(CqmFunction.Lower, Field("i.InvoiceNumber"))),
                Item("upper", Fn(CqmFunction.Upper, Lit("abc"))),
                Item("trim", Fn(CqmFunction.Trim, Lit("  pad  "))),
                Item("length", Fn(CqmFunction.Length, Field("i.InvoiceNumber"))),
                Item("concat", Fn(CqmFunction.Concat, Lit("a"), Lit("-"), Lit("b"))),
                Item("substring", Fn(CqmFunction.Substring, Field("i.InvoiceNumber"), Lit(5), Lit(6))),
                Item("year", Fn(CqmFunction.Year, invoiceDate)),
                Item("month", Fn(CqmFunction.Month, invoiceDate)),
                Item("day", Fn(CqmFunction.Day, invoiceDate)),
                Item("round", Fn(CqmFunction.Round, Field("i.Subtotal"), Lit(-1))),
                Item("floor", Fn(CqmFunction.Floor, Field("i.Subtotal"))),
                Item("ceiling", Fn(CqmFunction.Ceiling, Field("i.Subtotal"))),
                Item("abs", Fn(CqmFunction.Absolute, Op(CqmOperator.Negate, Field("i.InvoiceId")))),
                Item("coalesce", Fn(CqmFunction.Coalesce, Field("i.CurrencyCode"), Lit("n/a"))),
                Item("tYear", Trunc("year", invoiceDate)),
                Item("tQuarter", Trunc("quarter", invoiceDate)),
                Item("tMonth", Trunc("month", invoiceDate)),
                Item("tWeek", Trunc("week", invoiceDate)),
                Item("tDay", Trunc("day", invoiceDate)),
                Item("tHour", Trunc("hour", invoiceDate)),
                Item("tMinute", Trunc("minute", invoiceDate)),
                Item("tSecond", Trunc("second", invoiceDate)),
            ];

            var result = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("sales.Invoices", "i"),
                    new CqmPage(1, 0),
                    select: select,
                    where: Op(CqmOperator.Eq, Field("i.InvoiceId"), Lit(40))),
                snapshot,
                cancellationToken: timeout.Token);

            Assert.True(result.Succeeded, Describe(result));
            var row = Assert.Single(result.Result!.Rows);
            object? Value(string alias) => row[result.Result.Columns.Select(c => c.Name).ToList().IndexOf(alias)];

            Assert.Equal("inv-000040", Value("lower"));
            Assert.Equal("ABC", Value("upper"));
            Assert.Equal("pad", Value("trim"));
            Assert.Equal(10L, Convert.ToInt64(Value("length"), CultureInfo.InvariantCulture));
            Assert.Equal("a-b", Value("concat"));
            Assert.Equal("000040", Value("substring"));
            Assert.Equal(2024, Convert.ToInt32(Value("year"), CultureInfo.InvariantCulture));
            Assert.Equal(2, Convert.ToInt32(Value("month"), CultureInfo.InvariantCulture));
            Assert.Equal(9, Convert.ToInt32(Value("day"), CultureInfo.InvariantCulture));
            Assert.Equal(40, Convert.ToInt32(Value("abs"), CultureInfo.InvariantCulture));
            Assert.Equal("EUR", Value("coalesce"));
            // Subtotal = 100 + (40 % 50) * 3 = 220.
            Assert.Equal(220m, Convert.ToDecimal(Value("round"), CultureInfo.InvariantCulture));
            Assert.Equal(220m, Convert.ToDecimal(Value("floor"), CultureInfo.InvariantCulture));
            Assert.Equal(220m, Convert.ToDecimal(Value("ceiling"), CultureInfo.InvariantCulture));

            // A Sunday (invoice 7 = 2024-01-07) belongs to the week that started on Monday 2024-01-01.
            var sunday = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("sales.Invoices", "i"),
                    new CqmPage(1, 0),
                    select: [Item("week", Trunc("week", invoiceDate))],
                    where: Op(CqmOperator.Eq, Field("i.InvoiceId"), Lit(7))),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.True(sunday.Succeeded, Describe(sunday));
            Assert.Equal(new DateTime(2024, 1, 1), sunday.Result!.Rows[0][0]);

            // dateTrunc over datetimeoffset keeps the stored wall-clock time and is typed datetime.
            var offset = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("sales.Payments", "p"),
                    new CqmPage(1, 0),
                    select: [Item("day", Trunc("day", Field("p.PaidAt")))],
                    where: Op(CqmOperator.Eq, Field("p.PaymentId"), Lit(1))),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.True(offset.Succeeded, Describe(offset));
            Assert.Equal(CanonicalScalarType.DateTime, offset.Result!.Columns[0].Type);
            Assert.Equal(new DateTime(2024, 1, 3), offset.Result.Rows[0][0]);

            Assert.Equal(new DateTime(2024, 1, 1), Value("tYear"));
            Assert.Equal(new DateTime(2024, 1, 1), Value("tQuarter"));
            Assert.Equal(new DateTime(2024, 2, 1), Value("tMonth"));
            Assert.Equal(new DateTime(2024, 2, 5), Value("tWeek"));
            Assert.Equal(new DateTime(2024, 2, 9), Value("tDay"));
            Assert.Equal(new DateTime(2024, 2, 9, 9, 0, 0), Value("tHour"));
            Assert.Equal(new DateTime(2024, 2, 9, 9, 0, 0), Value("tMinute"));
            Assert.Equal(new DateTime(2024, 2, 9, 9, 0, 0), Value("tSecond"));
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task DateTruncIsExactForMinuteAndSecondAndAtTheRangeBoundaries()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxConcurrentQueries = 2 });

            // Literal inputs prove the arithmetic independently of fixture data (Q4c-04): minutes and seconds are
            // distinguishable from hours, and the earliest and latest datetime2 values neither overflow nor round.
            (string Unit, string Input, DateTime Expected)[] cases =
            [
                ("second", "2024-02-09T09:17:43.1234567", new DateTime(2024, 2, 9, 9, 17, 43)),
                ("minute", "2024-02-09T09:17:43.1234567", new DateTime(2024, 2, 9, 9, 17, 0)),
                ("hour", "2024-02-09T09:17:43.1234567", new DateTime(2024, 2, 9, 9, 0, 0)),
                ("day", "2024-02-09T09:17:43.1234567", new DateTime(2024, 2, 9)),
                ("second", "0001-01-01T00:00:30.5", new DateTime(1, 1, 1, 0, 0, 30)),
                ("minute", "0001-01-01T00:00:30.5", new DateTime(1, 1, 1)),
                ("week", "0001-01-07T12:00:00", new DateTime(1, 1, 1)),
                ("year", "0001-06-15T00:00:00", new DateTime(1, 1, 1)),
                ("second", "9999-12-31T23:59:59.9999999", new DateTime(9999, 12, 31, 23, 59, 59)),
                ("minute", "9999-12-31T23:59:59.9999999", new DateTime(9999, 12, 31, 23, 59, 0)),
                ("hour", "9999-12-31T23:59:59.9999999", new DateTime(9999, 12, 31, 23, 0, 0)),
                ("day", "9999-12-31T23:59:59.9999999", new DateTime(9999, 12, 31)),
                ("week", "9999-12-31T23:59:59.9999999", new DateTime(9999, 12, 27)),
                ("month", "9999-12-31T23:59:59.9999999", new DateTime(9999, 12, 1)),
                ("quarter", "9999-12-31T23:59:59.9999999", new DateTime(9999, 10, 1)),
                ("year", "9999-12-31T23:59:59.9999999", new DateTime(9999, 1, 1)),
                ("week", "2024-12-31T23:59:59.9999999", new DateTime(2024, 12, 30)),
                ("day", "2024-02-29T23:59:59", new DateTime(2024, 2, 29)),
            ];

            var failures = new List<string>();
            foreach (var (unit, input, expected) in cases)
            {
                var literal = new CqmLiteralExpression(JsonDocument.Parse(JsonSerializer.Serialize(input)).RootElement.Clone(), CanonicalScalarType.DateTime);
                var result = await executor.ExecuteAsync(
                    new CqmQuery(
                        new CqmEntitySource("crm.Customers", "c"),
                        new CqmPage(1, 0),
                        select: [Item("t", Trunc(unit, literal))],
                        orderBy: [new CqmOrderBy(Field("c.CustomerId"), CqmSortDirection.Asc)]),
                    snapshot,
                    cancellationToken: timeout.Token);
                if (!result.Succeeded)
                {
                    failures.Add($"{unit} {input}: {Describe(result)}");
                }
                else if (!Equals(result.Result!.Rows[0][0], expected))
                {
                    failures.Add($"{unit} {input}: expected {expected:O}, got {result.Result.Rows[0][0]}");
                }
            }

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task HostileTextLiteralsAreOnlyDataAndTheSourceStaysUnchanged()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxConcurrentQueries = 2 });
            var before = await Scalar(fixture, "SELECT COUNT_BIG(*) FROM crm.Customers", timeout.Token);
            Assert.True(before > 0);

            string[] hostile =
            [
                "x'; DROP TABLE crm.Customers; --",
                "Robert'); DELETE FROM crm.Customers; --",
                "' OR 1=1 --",
                "'; UPDATE crm.Customers SET DisplayName = 'pwned'; --",
                "\"; EXEC xp_cmdshell 'whoami'; --",
            ];

            foreach (var text in hostile)
            {
                foreach (var op in new[] { CqmOperator.Eq, CqmOperator.Contains, CqmOperator.StartsWith })
                {
                    var result = await executor.ExecuteAsync(
                        new CqmQuery(
                            new CqmEntitySource("crm.Customers", "c"),
                            Wide,
                            select: [Item("n", new CqmAggregateExpression(CqmAggregate.Count))],
                            where: Op(op, Field("c.DisplayName"), Lit(text))),
                        snapshot,
                        cancellationToken: timeout.Token);

                    Assert.True(result.Succeeded, op + " " + text + ": " + Describe(result));
                    Assert.Equal(0L, Convert.ToInt64(result.Result!.Rows[0][0], CultureInfo.InvariantCulture));
                }
            }

            Assert.Equal(before, await Scalar(fixture, "SELECT COUNT_BIG(*) FROM crm.Customers", timeout.Token));
            Assert.Equal(0L, await Scalar(fixture, "SELECT COUNT_BIG(*) FROM crm.Customers WHERE DisplayName = 'pwned'", timeout.Token));
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task EscapedTextMatchingFindsMetacharactersLiterallyAndNeverAsWildcards()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxConcurrentQueries = 2 });
            var all = await Scalar(fixture, "SELECT COUNT_BIG(*) FROM crm.Customers", timeout.Token);
            Assert.True(all > 0);

            // Positive controls (Q4c-10): the haystack contains the metacharacters, so an escaped pattern must
            // match; negative controls: the same characters must not act as wildcards against other text.
            const string haystack = "A_B%[x]\\y";
            (string Label, CqmOperator Op, string Hay, string Needle, bool Matches)[] cases =
            [
                ("containsUnderscore", CqmOperator.Contains, haystack, "_", true),
                ("containsPercent", CqmOperator.Contains, haystack, "%", true),
                ("containsBracketGroup", CqmOperator.Contains, haystack, "[x]", true),
                ("containsBackslash", CqmOperator.Contains, haystack, "\\", true),
                ("startsWithEscaped", CqmOperator.StartsWith, haystack, "A_B%", true),
                ("endsWithEscaped", CqmOperator.EndsWith, haystack, "[x]\\y", true),
                ("underscoreIsNotSingleCharWildcard", CqmOperator.Contains, "AXB", "A_B", false),
                ("percentIsNotAnyRunWildcard", CqmOperator.StartsWith, "AB", "A%B", false),
                ("bracketIsNotACharacterClass", CqmOperator.Contains, "x", "[xy]", false),
                ("caseInsensitiveCollationStillApplies", CqmOperator.Contains, "ABC", "b", true),
            ];

            var failures = new List<string>();
            foreach (var (label, op, hay, needle, matches) in cases)
            {
                var result = await executor.ExecuteAsync(
                    new CqmQuery(
                        new CqmEntitySource("crm.Customers", "c"),
                        Wide,
                        select: [Item("n", new CqmAggregateExpression(CqmAggregate.Count))],
                        where: Op2(op, Lit(hay), Lit(needle))),
                    snapshot,
                    cancellationToken: timeout.Token);
                if (!result.Succeeded)
                {
                    failures.Add($"{label}: {Describe(result)}");
                    continue;
                }

                var actual = Convert.ToInt64(result.Result!.Rows[0][0], CultureInfo.InvariantCulture);
                var expected = matches ? all : 0;
                if (actual != expected)
                {
                    failures.Add($"{label}: expected {expected}, got {actual}");
                }
            }

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    private static CqmOperatorExpression Op2(CqmOperator op, CqmExpression haystack, CqmExpression needle) => new(op, [haystack, needle]);

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task GroupedAndOrderedExpressionsWithLiteralsShareOneParameterEverywhere()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);
        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxConcurrentQueries = 2 });

            // SQL-05/N1: the same literal-bearing expression in SELECT, GROUP BY, HAVING and ORDER BY.
            CqmExpression bucket() => Op(CqmOperator.Modulo, Field("c.CustomerId"), Lit(3));
            var grouped = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("crm.Customers", "c"),
                    Wide,
                    select: [Item("bucket", bucket()), Item("n", new CqmAggregateExpression(CqmAggregate.Count))],
                    groupBy: [bucket()],
                    having: Op(CqmOperator.Gt, new CqmAliasExpression("n"), Lit(3)),
                    orderBy: [new CqmOrderBy(new CqmAliasExpression("bucket"), CqmSortDirection.Asc)],
                    includeTotalCount: true),
                snapshot,
                cancellationToken: timeout.Token);

            Assert.True(grouped.Succeeded, Describe(grouped));
            Assert.Equal(3, grouped.Result!.Rows.Count);
            Assert.Equal(3L, grouped.Result.Metadata.TotalCount);
            Assert.Equal([0L, 1L, 2L], grouped.Result.Rows.Select(r => Convert.ToInt64(r[0], CultureInfo.InvariantCulture)));
            Assert.Equal([85L, 86L, 85L], grouped.Result.Rows.Select(r => Convert.ToInt64(r[1], CultureInfo.InvariantCulture)));

            // The same shape with a text literal and a date function.
            var monthly = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("sales.Invoices", "i"),
                    Wide,
                    select:
                    [
                        Item("month", Trunc("month", Field("i.InvoiceDate"))),
                        Item("tagged", Fn(CqmFunction.Concat, Field("i.CurrencyCode"), Lit("!"))),
                        Item("total", new CqmAggregateExpression(CqmAggregate.Sum, Field("i.TotalDue"))),
                    ],
                    groupBy: [Trunc("month", Field("i.InvoiceDate")), Fn(CqmFunction.Concat, Field("i.CurrencyCode"), Lit("!"))],
                    orderBy:
                    [
                        new CqmOrderBy(new CqmAliasExpression("month"), CqmSortDirection.Asc),
                        new CqmOrderBy(new CqmAliasExpression("tagged"), CqmSortDirection.Asc),
                    ]),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.True(monthly.Succeeded, Describe(monthly));
            Assert.NotEmpty(monthly.Result!.Rows);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    private static async Task<long> Scalar(SqlServerReportingCatalogFixture fixture, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(fixture.CatalogConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task<CatalogSnapshot> Snapshot(SqlServerReportingCatalogFixture fixture, CancellationToken cancellationToken)
    {
        var introspector = new SqlServerCatalogIntrospector(
            fixture.CatalogConnectionString,
            new SqlServerCatalogIntrospectionOptions(SqlServerReportingCatalogFixture.AllSchemas));
        var catalog = await introspector.IntrospectAsync(cancellationToken);
        var merged = CatalogMerger.Merge(catalog, null).MergedCatalog!;
        return new CatalogSnapshot(1, new CatalogReadView(merged));
    }

    private static CqmFieldExpression Field(string field) => new(field);

    private static CqmLiteralExpression Lit(int value) =>
        new(JsonDocument.Parse(value.ToString(CultureInfo.InvariantCulture)).RootElement.Clone());

    private static CqmLiteralExpression Lit(string value) =>
        new(JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement.Clone());

    private static CqmOperatorExpression Op(CqmOperator op, params CqmExpression[] arguments) => new(op, arguments);

    private static CqmFunctionExpression Fn(CqmFunction function, params CqmExpression[] arguments) => new(function, arguments);

    private static CqmFunctionExpression Trunc(string unit, CqmExpression argument) =>
        new(CqmFunction.DateTrunc, [Lit(unit), argument]);

    private static CqmSelectItem Item(string alias, CqmExpression expression) => new(expression, alias);

    private static string Describe(QueryExecutionResult result) =>
        string.Join("; ", result.Errors.Select(error => $"{error.Code}: {error.Message}"));
}
