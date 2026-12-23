using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests;

[Collection(SqlServerIntegrationTestGroup.Name)]
public sealed class SqlServerQueryExecutionIntegrationTests
{
    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ExecutesEntityAnalyticalAndJoinQueriesWithTheCompactEnvelope()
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

            var entity = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("crm.Customers", "c"),
                    new CqmPage(3, 0),
                    select: [Item("id", "c.CustomerId"), Item("country", "c.CountryCode")],
                    orderBy: [new CqmOrderBy(new CqmFieldExpression("c.CustomerId"), CqmSortDirection.Asc)],
                    includeTotalCount: true),
                snapshot,
                cancellationToken: timeout.Token);

            Assert.True(entity.Succeeded, Describe(entity));
            Assert.Equal(3, entity.Result!.Rows.Count);
            Assert.Equal(3, entity.Result.Page.NextOffset);
            Assert.NotNull(entity.Result.Metadata.TotalCount);
            Assert.True(entity.Result.Metadata.TotalCount > 0);
            Assert.Equal(["id", "country"], entity.Result.Columns.Select(column => column.Name));

            var analytical = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("sales.Invoices", "i"),
                    new CqmPage(10, 0),
                    select:
                    [
                        Item("currency", "i.CurrencyCode"),
                        Item("count", new CqmAggregateExpression(CqmAggregate.Count)),
                        Item("total", new CqmAggregateExpression(CqmAggregate.Sum, new CqmFieldExpression("i.TotalDue"))),
                    ],
                    groupBy: [new CqmFieldExpression("i.CurrencyCode")],
                    having: new CqmOperatorExpression(CqmOperator.Gt, [new CqmAliasExpression("count"), new CqmLiteralExpression(Json(0))]),
                    orderBy: [new CqmOrderBy(new CqmAliasExpression("total"), CqmSortDirection.Desc)]),
                snapshot,
                cancellationToken: timeout.Token);

            Assert.True(analytical.Succeeded, Describe(analytical));
            Assert.NotEmpty(analytical.Result!.Rows);
            Assert.Equal(3, analytical.Result.Columns.Count);

            var join = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("sales.InvoiceLines", "l"),
                    new CqmPage(2, 0),
                    joins:
                    [
                        new CqmJoin(
                            CqmJoinType.Inner,
                            new CqmEntitySource("sales.Invoices", "i"),
                            relationship: "FK_InvoiceLines_Invoice"),
                    ],
                    select: [Item("line", "l.InvoiceLineId"), Item("number", "i.InvoiceNumber")],
                    orderBy: [new CqmOrderBy(new CqmFieldExpression("l.InvoiceLineId"), CqmSortDirection.Asc)]),
                snapshot,
                cancellationToken: timeout.Token);

            Assert.True(join.Succeeded, Describe(join));
            Assert.Equal(2, join.Result!.Rows.Count);

            var distinct = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("crm.Customers", "c"),
                    new CqmPage(10, 0),
                    select: [Item("country", "c.CountryCode")],
                    distinct: true),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.True(distinct.Succeeded, Describe(distinct));

            var unOrderedAnalytical = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("crm.Customers", "c"),
                    new CqmPage(10, 0),
                    select: [Item("count", new CqmAggregateExpression(CqmAggregate.Count))]),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.True(unOrderedAnalytical.Succeeded, Describe(unOrderedAnalytical));

            var typed = await executor.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("sales.Invoices", "i"),
                    new CqmPage(10, 0),
                    select:
                    [
                        Item("sum", new CqmAggregateExpression(CqmAggregate.Sum, new CqmFieldExpression("i.BillToCustomerId"))),
                        Item("avg", new CqmAggregateExpression(CqmAggregate.Average, new CqmFieldExpression("i.BillToCustomerId"))),
                    ]),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.True(typed.Succeeded, Describe(typed));
            var typedRow = Assert.Single(typed.Result!.Rows);
            Assert.Equal(CanonicalScalarType.Int64, typed.Result.Columns[0].Type);
            Assert.IsType<long>(typedRow[0]);
            Assert.Equal(CanonicalScalarType.Decimal, typed.Result.Columns[1].Type);
            Assert.IsType<decimal>(typedRow[1]);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task EnforcesByteAndPageBudgetsAndMapsSourceFailures()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);

            await using var tiny = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxResultBytes = 1 });
            var truncated = await tiny.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("crm.Customers", "c"),
                    new CqmPage(10, 0),
                    select: [Item("name", "c.DisplayName")],
                    orderBy: [new CqmOrderBy(new CqmFieldExpression("c.CustomerId"), CqmSortDirection.Asc)]),
                snapshot,
                cancellationToken: timeout.Token);

            Assert.False(truncated.Succeeded);
            Assert.Equal("execution.resultTooLarge", Assert.Single(truncated.Errors).Code);

            await using var maxRows = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { MaxRows = 1 });
            var rowBudget = await maxRows.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("crm.Customers", "c"),
                    new CqmPage(10, 0),
                    select: [Item("id", "c.CustomerId")],
                    orderBy: [new CqmOrderBy(new CqmFieldExpression("c.CustomerId"), CqmSortDirection.Asc)]),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.True(rowBudget.Succeeded, Describe(rowBudget));
            Assert.Single(rowBudget.Result!.Rows);
            Assert.True(rowBudget.Result.Page.Truncated);
            Assert.Equal(1, rowBudget.Result.Page.NextOffset);

            await using var one = new SqlServerQueryExecutor(fixture.CatalogConnectionString, new SqlServerExecutionOptions());
            var page = await one.ExecuteAsync(
                new CqmQuery(
                    new CqmEntitySource("crm.Customers", "c"),
                    new CqmPage(1, 0),
                    select: [Item("id", "c.CustomerId")],
                    orderBy: [new CqmOrderBy(new CqmFieldExpression("c.CustomerId"), CqmSortDirection.Asc)]),
                snapshot,
                cancellationToken: timeout.Token);
            Assert.True(page.Succeeded, Describe(page));
            Assert.Single(page.Result!.Rows);
            Assert.Equal(1, page.Result.Page.NextOffset);

            await using var cancelled = new SqlServerQueryExecutor(fixture.CatalogConnectionString, new SqlServerExecutionOptions());
            using var alreadyCancelled = new CancellationTokenSource();
            await alreadyCancelled.CancelAsync();
            var cancelledResult = await cancelled.ExecuteAsync(
                new CqmQuery(new CqmEntitySource("crm.Customers", "c"), new CqmPage(1, 0)),
                snapshot,
                cancellationToken: alreadyCancelled.Token);
            Assert.False(cancelledResult.Succeeded);
            Assert.Equal("execution.cancelled", Assert.Single(cancelledResult.Errors).Code);

            await using var unavailable = new SqlServerQueryExecutor(
                "Server=127.0.0.1,1;Database=master;User Id=test;Password=test;Encrypt=False;TrustServerCertificate=True;Connect Timeout=1",
                new SqlServerExecutionOptions { TimeoutSeconds = 1 });
            var failure = await unavailable.ExecuteAsync(
                new CqmQuery(new CqmEntitySource("crm.Customers", "c"), new CqmPage(1, 0)),
                snapshot,
                cancellationToken: CancellationToken.None);
            Assert.False(failure.Succeeded);
            Assert.Contains(failure.Errors, error => error.Code is "execution.sourceUnavailable" or "execution.timeout");
            Assert.DoesNotContain("Server=127.0.0.1", failure.Errors[0].Message, StringComparison.Ordinal);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task UnknownTypedColumnsAreRejectedBeforeAnyValueIsRead()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxResultBytes = 1 });

            foreach (var field in new[] { "t.XmlValue", "t.VariantValue", "t.HierarchyValue" })
            {
                var query = new CqmQuery(
                    new CqmEntitySource("operations.TypeCoverage", "t"),
                    new CqmPage(1, 0),
                    select: [Item("value", field)]);
                var executed = await executor.ExecuteAsync(query, snapshot, cancellationToken: timeout.Token);
                Assert.False(executed.Succeeded);
                var error = Assert.Single(executed.Errors);
                Assert.Equal(CqmValidationErrorCodes.TypeUnknown, error.Code);
                Assert.Equal("$.select[0].expression.field", error.Path);

                var validated = executor.Validate(query, snapshot);
                Assert.False(validated.Succeeded);
                Assert.Equal(CqmValidationErrorCodes.TypeUnknown, Assert.Single(validated.Errors).Code);
            }
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ABurstBeyondTheAdmissionBoundIsShedAsBusyAndEveryPermitComesBack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(
                fixture.CatalogConnectionString,
                new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxConcurrentQueries = 2, MaxQueuedQueries = 2, AdmissionWaitSeconds = 20 });

            var query = new CqmQuery(
                new CqmEntitySource("crm.Customers", "c"),
                new CqmPage(5, 0),
                select: [Item("id", "c.CustomerId")],
                orderBy: [new CqmOrderBy(new CqmFieldExpression("c.CustomerId"), CqmSortDirection.Asc)]);

            var results = await Task.WhenAll(Enumerable.Range(0, 48).Select(_ => Task.Run(() => executor.ExecuteAsync(query, snapshot, cancellationToken: timeout.Token), timeout.Token)));

            // Shedding itself is proven deterministically in QueryAdmissionTests; here the real executor must only ever answer
            // success or busy under a burst, never an unrelated failure, and must keep every permit.
            Assert.All(results, result => Assert.True(result.Succeeded || result.Errors[0].Code == "execution.busy", Describe(result)));
            Assert.Contains(results, result => result.Succeeded);

            // Cancelled callers, a faulting source and a busy burst must not leak permits: two fresh queries still run together.
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            _ = await executor.ExecuteAsync(query, snapshot, cancellationToken: cancelled.Token);
            var after = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => executor.ExecuteAsync(query, snapshot, cancellationToken: timeout.Token)));
            Assert.All(after, result => Assert.True(result.Succeeded, Describe(result)));
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ASourceThatNoLongerMatchesTheCatalogIsAStableCodeWithoutObjectNames()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(fixture.CatalogConnectionString, new SqlServerExecutionOptions { TimeoutSeconds = 30 });

            await fixture.ExecuteInCatalogAsync("EXEC sp_rename 'crm.Customers.DisplayName', 'DisplayNameMoved', 'COLUMN';", timeout.Token);
            var result = await executor.ExecuteAsync(
                new CqmQuery(new CqmEntitySource("crm.Customers", "c"), new CqmPage(2, 0), select: [Item("name", "c.DisplayName")]),
                snapshot,
                cancellationToken: timeout.Token);

            Assert.False(result.Succeeded);
            var error = Assert.Single(result.Errors);
            Assert.Equal("execution.sourceSchemaChanged", error.Code);
            Assert.DoesNotContain("DisplayName", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Customers", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task EveryColumnCountsAgainstTheResultByteBudgetNotOnlyTextAndBinaries()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            var wide = Enumerable.Range(0, 10).Select(index => Item("c" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), "c.CustomerId")).ToArray();
            var query = new CqmQuery(
                new CqmEntitySource("crm.Customers", "c"),
                new CqmPage(5, 0),
                select: wide,
                orderBy: [new CqmOrderBy(new CqmFieldExpression("c.CustomerId"), CqmSortDirection.Asc)]);

            // Ten numeric columns cost 160 estimated bytes a row: a 400-byte budget keeps two rows and then truncates.
            await using var small = new SqlServerQueryExecutor(fixture.CatalogConnectionString, new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxResultBytes = 400 });
            var truncated = await small.ExecuteAsync(query, snapshot, cancellationToken: timeout.Token);
            Assert.True(truncated.Succeeded, Describe(truncated));
            Assert.Equal(2, truncated.Result!.Rows.Count);
            Assert.True(truncated.Result.Page.Truncated);
            Assert.Equal(2, truncated.Result.Page.NextOffset);

            // A budget below one numeric row refuses the query with the stable code instead of materialising it.
            await using var tiny = new SqlServerQueryExecutor(fixture.CatalogConnectionString, new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxResultBytes = 100 });
            var tooLarge = await tiny.ExecuteAsync(query, snapshot, cancellationToken: timeout.Token);
            Assert.False(tooLarge.Succeeded);
            Assert.Equal("execution.resultTooLarge", Assert.Single(tooLarge.Errors).Code);
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task AResultCutShortMidStreamStaysASuccessAndTheConnectionIsReusable()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            await fixture.ExecuteInCatalogAsync(
                "CREATE TABLE crm.BulkRows (BulkId int NOT NULL PRIMARY KEY, Payload nvarchar(100) NOT NULL);"
                + " INSERT INTO crm.BulkRows (BulkId, Payload) SELECT TOP (200000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)), REPLICATE(N'x', 100) FROM sys.all_objects a CROSS JOIN sys.all_objects b;",
                timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            await using var executor = new SqlServerQueryExecutor(fixture.CatalogConnectionString, new SqlServerExecutionOptions { TimeoutSeconds = 30, MaxConcurrentQueries = 1, MaxRows = 3, MaxResultBytes = 1024 * 1024 });
            var query = new CqmQuery(
                new CqmEntitySource("crm.BulkRows", "b"),
                new CqmPage(1000, 0),
                select: [Item("id", "b.BulkId"), Item("payload", "b.Payload")],
                orderBy: [new CqmOrderBy(new CqmFieldExpression("b.BulkId"), CqmSortDirection.Asc)]);

            // Repeat on the one permit and the pooled connection: a cancelled, half-read result set must not poison the next query.
            for (var round = 0; round < 5; round++)
            {
                var result = await executor.ExecuteAsync(query, snapshot, cancellationToken: timeout.Token);
                Assert.True(result.Succeeded, Describe(result));
                Assert.Equal(3, result.Result!.Rows.Count);
                Assert.True(result.Result.Page.Truncated);
                Assert.Contains("result.truncated", result.Result.Warnings);
            }
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
    }

    [Fact]
    [Trait("Category", "SqlServerIntegration")]
    public async Task ABlockedQueryEndsAtTheDeadlineAsATimeoutAndGivesItsPermitBack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await using var fixture = await SqlServerReportingCatalogFixture.CreateAsync(timeout.Token);

        try
        {
            await fixture.BootstrapAsync(timeout.Token);
            var snapshot = await Snapshot(fixture, timeout.Token);
            var query = new CqmQuery(
                new CqmEntitySource("crm.Customers", "c"),
                new CqmPage(2, 0),
                select: [Item("id", "c.CustomerId")],
                orderBy: [new CqmOrderBy(new CqmFieldExpression("c.CustomerId"), CqmSortDirection.Asc)]);

            await using var blocker = new Microsoft.Data.SqlClient.SqlConnection(fixture.CatalogConnectionString);
            await blocker.OpenAsync(timeout.Token);
            await using var transaction = (Microsoft.Data.SqlClient.SqlTransaction)await blocker.BeginTransactionAsync(timeout.Token);
            await using (var hold = blocker.CreateCommand())
            {
                hold.Transaction = transaction;
                hold.CommandText = "SELECT TOP (1) CustomerId FROM crm.Customers WITH (TABLOCKX, HOLDLOCK);";
                await hold.ExecuteScalarAsync(timeout.Token);
            }

            await using var executor = new SqlServerQueryExecutor(fixture.CatalogConnectionString, new SqlServerExecutionOptions { TimeoutSeconds = 2, MaxConcurrentQueries = 1, MaxQueuedQueries = 0 });
            var started = System.Diagnostics.Stopwatch.StartNew();
            var blocked = await executor.ExecuteAsync(query, snapshot, cancellationToken: timeout.Token);
            started.Stop();

            Assert.False(blocked.Succeeded);
            Assert.Equal("execution.timeout", Assert.Single(blocked.Errors).Code);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(20), $"The blocked query took {started.Elapsed}.");

            await transaction.RollbackAsync(timeout.Token);
            var after = await executor.ExecuteAsync(query, snapshot, cancellationToken: timeout.Token);
            Assert.True(after.Succeeded, Describe(after));
        }
        finally
        {
            await fixture.TeardownAsync(CancellationToken.None);
        }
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

    private static CqmSelectItem Item(string alias, string field) => new(new CqmFieldExpression(field), alias);

    private static CqmSelectItem Item(string alias, CqmExpression expression) => new(expression, alias);

    private static System.Text.Json.JsonElement Json(int value) =>
        System.Text.Json.JsonDocument.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).RootElement.Clone();

    private static string Describe(QueryExecutionResult result) =>
        string.Join("; ", result.Errors.Select(error => $"{error.Code}: {error.Message}"));
}
