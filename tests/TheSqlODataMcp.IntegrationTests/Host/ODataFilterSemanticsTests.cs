using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.Protocols.JsonApi;
using TheSqlODataMcp.Protocols.OData;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-12 QA round 1: the exact CQM each OData filter construct becomes (so a wrong mapping fails a test, not only a
/// compile check), condition-position Booleans, flattened and/or chains, $count content negotiation, keyed views, EDM naming
/// rules and the paging boundary.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class ODataFilterSemanticsTests
{
    [Theory]
    [InlineData("Name eq 'x'", "eq(t.Name,\"x\":String)")]
    [InlineData("Active", "eq(t.Active,true:Boolean)")]
    [InlineData("not Active", "not(eq(t.Active,true:Boolean))")]
    [InlineData("Active and Balance gt 1.5", "and(eq(t.Active,true:Boolean),gt(t.Balance,1.5:Decimal))")]
    [InlineData("Active or not Active or Name eq 'a'", "or(eq(t.Active,true:Boolean),not(eq(t.Active,true:Boolean)),eq(t.Name,\"a\":String))")]
    [InlineData("(Active and Name eq 'a') or Balance lt 2", "or(and(eq(t.Active,true:Boolean),eq(t.Name,\"a\":String)),lt(t.Balance,2:Decimal))")]
    [InlineData("substring(Name,1) eq 'x'", "eq(substring(t.Name,2:Int64,length(t.Name)),\"x\":String)")]
    [InlineData("substring(Name,1,3) eq 'abc'", "eq(substring(t.Name,2:Int64,3:Int32),\"abc\":String)")]
    [InlineData("substring(Name,CustomerId) eq 'x'", "eq(substring(t.Name,add(t.CustomerId,1:Int32),length(t.Name)),\"x\":String)")]
    [InlineData("length(Name) gt 3", "gt(length(t.Name),3:Int32)")]
    [InlineData("tolower(Name) eq 'a'", "eq(lower(t.Name),\"a\":String)")]
    [InlineData("toupper(Name) eq 'A'", "eq(upper(t.Name),\"A\":String)")]
    [InlineData("trim(Name) eq 'a'", "eq(trim(t.Name),\"a\":String)")]
    [InlineData("concat(Name,'x') eq 'ax'", "eq(concat(t.Name,\"x\":String),\"ax\":String)")]
    [InlineData("contains(Name,'a')", "contains(t.Name,\"a\":String)")]
    [InlineData("startswith(Name,'a')", "startsWith(t.Name,\"a\":String)")]
    [InlineData("endswith(Name,'a')", "endsWith(t.Name,\"a\":String)")]
    [InlineData("year(CreatedAt) eq 2024", "eq(year(t.CreatedAt),2024:Int32)")]
    [InlineData("month(CreatedAt) eq 5", "eq(month(t.CreatedAt),5:Int32)")]
    [InlineData("day(Joined) eq 7", "eq(day(t.Joined),7:Int32)")]
    [InlineData("round(Balance) eq 1", "eq(round(t.Balance),1:Decimal)")]
    [InlineData("floor(Balance) eq 1", "eq(floor(t.Balance),1:Decimal)")]
    [InlineData("ceiling(Balance) gt 1", "gt(ceiling(t.Balance),1:Decimal)")]
    [InlineData("Name ne null", "isNotNull(t.Name)")]
    [InlineData("null eq Balance", "isNull(t.Balance)")]
    [InlineData("CustomerId in (1,2)", "in(t.CustomerId,1:Int32,2:Int32)")]
    [InlineData("CustomerId ne 4", "ne(t.CustomerId,4:Int32)")]
    [InlineData("CustomerId ge 4 and CustomerId le 9", "and(ge(t.CustomerId,4:Int32),le(t.CustomerId,9:Int32))")]
    [InlineData("CustomerId mod 2 eq 0", "eq(modulo(t.CustomerId,2:Int32),0:Int32)")]
    [InlineData("CustomerId add 1 gt 2", "gt(add(t.CustomerId,1:Int32),2:Int32)")]
    [InlineData("CustomerId sub 1 gt 2", "gt(subtract(t.CustomerId,1:Int32),2:Int32)")]
    [InlineData("CustomerId mul 2 gt 2", "gt(multiply(t.CustomerId,2:Int32),2:Int32)")]
    [InlineData("-CustomerId lt 0", "lt(negate(t.CustomerId),0:Int32)")]
    [InlineData("CreatedAt ge 2024-03-01T00:00:00Z", "ge(t.CreatedAt,\"2024-03-01T00:00:00\":DateTime)")]
    [InlineData("Joined eq 2024-03-01", "eq(t.Joined,\"2024-03-01\":Date)")]
    public async Task EachFilterConstructBecomesExactlyThisCqm(string filter, string expected)
    {
        await using var fixture = await ODataTests.ODataFixture.StartAsync();
        fixture.Respond(1);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers?$select=Name&$filter=" + Uri.EscapeDataString(filter));

        Assert.True(response.StatusCode == HttpStatusCode.OK, filter + ": " + await response.Content.ReadAsStringAsync());
        var query = Assert.Single(fixture.Captured);
        Assert.Equal(expected, Render(query.Where!));
        fixture.AssertCompilable();
    }

    [Fact]
    public async Task AChainOfManyTermsCostsOneExpressionLevelAndAnOverlongOneIsRefusedByTheEngineBounds()
    {
        await using var fixture = await ODataFixture();
        fixture.Respond(1);
        var terms = string.Join(" and ", Enumerable.Range(1, 40).Select(static index => $"CustomerId ne {index}"));

        using var many = await fixture.Client.GetAsync("/odata/sales_Customers?$filter=" + Uri.EscapeDataString(terms));

        Assert.Equal(HttpStatusCode.OK, many.StatusCode);
        var where = Assert.IsType<CqmOperatorExpression>(Assert.Single(fixture.Captured).Where);
        Assert.Equal(CqmOperator.And, where.Operator);
        Assert.Equal(40, where.Arguments.Count);
        fixture.AssertCompilable();

        // More terms than CqmLimits.MaxArguments (100): the same budget the JSON contract applies, a clean 400 and no query run.
        var tooMany = string.Join(" or ", Enumerable.Range(1, 150).Select(static index => $"CustomerId eq {index}"));
        fixture.Captured.Clear();
        using var refused = await fixture.Client.GetAsync("/odata/sales_Customers?$filter=" + Uri.EscapeDataString(tooMany));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Empty(fixture.Captured);

        // More than CqmLimits.MaxOrderByFields (12) ordering keys is refused the same way.
        var tooManyKeys = string.Join(',', Enumerable.Repeat("Name", 13));
        using var orderRefused = await fixture.Client.GetAsync("/odata/sales_Customers?$orderby=" + tooManyKeys);
        Assert.Equal(HttpStatusCode.BadRequest, orderRefused.StatusCode);
    }

    [Fact]
    public async Task TheCountPathHonoursTextPlainAndRefusesAJsonOnlyAccept()
    {
        await using var fixture = await ODataFixture();
        fixture.Respond(1, total: 5);

        foreach (var accept in new[] { "text/plain", "*/*", "text/*" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/odata/sales_Customers/$count");
            request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse(accept));
            using var response = await fixture.Client.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.OK, accept);
            Assert.Equal("5", await response.Content.ReadAsStringAsync());
        }

        using var json = new HttpRequestMessage(HttpMethod.Get, "/odata/sales_Customers/$count");
        json.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
        using var refused = await fixture.Client.SendAsync(json);
        Assert.Equal(HttpStatusCode.NotAcceptable, refused.StatusCode);
    }

    [Fact]
    public async Task AViewWithAnOverlayKeyIsAnEntitySetAndAKeylessOneIsNot()
    {
        const string overlay = "---\ncatalogVersion: \"1.0\"\nentities:\n  - source: \"sales.Totals\"\n    odata:\n      key: [\"Total\"]\n---\n# Catalog\n";
        await using var keyed = await ODataTests.ODataFixture.StartAsync(overlay: overlay);
        keyed.Respond(1);

        using var service = await keyed.Client.GetAsync("/odata");
        using var document = JsonDocument.Parse(await service.Content.ReadAsStringAsync());
        Assert.Contains("sales_Totals", document.RootElement.GetProperty("value").EnumerateArray().Select(static item => item.GetProperty("name").GetString()));

        using var collection = await keyed.Client.GetAsync("/odata/sales_Totals?$select=Total");
        Assert.Equal(HttpStatusCode.OK, collection.StatusCode);
        using var byKey = await keyed.Client.GetAsync("/odata/sales_Totals(12.5)");
        Assert.Equal(HttpStatusCode.OK, byKey.StatusCode);
        Assert.Equal("sales.Totals", keyed.Captured[^1].From.Entity);
        Assert.Equal(CqmOperator.Eq, Assert.IsType<CqmOperatorExpression>(keyed.Captured[^1].Where).Operator);
        keyed.AssertCompilable();

        await using var keyless = await ODataTests.ODataFixture.StartAsync();
        using var absent = await keyless.Client.GetAsync("/odata/sales_Totals");
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
    }

    [Fact]
    public async Task ConfiguredEntitySetNamesAreHonouredAndBadOnesAreExcludedWithAReason()
    {
        const string overlay = "---\ncatalogVersion: \"1.0\"\nentities:\n"
            + "  - source: \"sales.Customers\"\n    odata:\n      entitySetName: \"Clients\"\n"
            + "  - source: \"sales.OrderLines\"\n    odata:\n      entitySetName: \"Clients\"\n"
            + "  - source: \"sales.Order Details\"\n    odata:\n      entitySetName: \"bad name\"\n"
            + "  - source: \"sales.Totals\"\n    odata:\n      key: [\"Total\"]\n"
            + "  - source: \"sales.Audit\"\n    odata:\n      key: [\"AuditId\"]\n---\n# Catalog\n";
        await using var fixture = await ODataTests.ODataFixture.StartAsync(overlay: overlay);
        var snapshot = fixture.Host.Services.GetRequiredService<IApiSnapshotProvider>().Current!;

        var model = ODataModelBuilder.Build(snapshot);

        Assert.Equal(["Clients", "sales_Audit", "sales_Secrets", "sales_Totals"], model.Sets.Select(static set => set.Name).Order(StringComparer.Ordinal));
        Assert.Equal("ClientsType", model.Find("Clients")!.TypeName);
        var skipped = model.Skipped.Where(static item => item.Field is null).ToDictionary(static item => item.Entity, static item => item.Reason);
        Assert.Equal(ODataSkipReasons.NameDuplicate, skipped["sales.OrderLines"]);
        Assert.Equal(ODataSkipReasons.NameInvalid, skipped["sales.Order Details"]);
    }

    [Fact]
    public async Task AKeyThatCannotBeAnEdmKeyExcludesTheEntity()
    {
        const string overlay = "---\ncatalogVersion: \"1.0\"\nentities:\n"
            + "  - source: \"sales.Customers\"\n    odata:\n      key: [\"Balance\"]\n"
            + "  - source: \"sales.OrderLines\"\n    odata:\n      key: [\"ShippedAt\"]\n"
            + "---\n# Catalog\n";
        await using var fixture = await ODataTests.ODataFixture.StartAsync(overlay: overlay);
        var model = ODataModelBuilder.Build(fixture.Host.Services.GetRequiredService<IApiSnapshotProvider>().Current!);

        var skipped = model.Skipped.Where(static item => item.Field is null).ToDictionary(static item => item.Entity, static item => item.Reason);
        Assert.Equal(ODataSkipReasons.KeyNullable, skipped["sales.Customers"]);
        Assert.Equal(ODataSkipReasons.KeyNullable, skipped["sales.OrderLines"]);
    }

    [Fact]
    public async Task ThePagingBoundaryDistinguishesAFullPageFromAPageWithMore()
    {
        await using var fixture = await ODataTests.ODataFixture.StartAsync(configure: static settings => settings["OData:PageSize"] = "3");

        // Exactly one page of rows (the probe row is absent): no link.
        fixture.Respond(3);
        using var exact = await fixture.Client.GetAsync("/odata/sales_Customers");
        using var exactDocument = JsonDocument.Parse(await exact.Content.ReadAsStringAsync());
        Assert.Equal(3, exactDocument.RootElement.GetProperty("value").GetArrayLength());
        Assert.False(exactDocument.RootElement.TryGetProperty("@odata.nextLink", out _));
        Assert.Equal(4, fixture.Captured[0].Page.Limit);

        // One more row than a page: a link, and the extra row is not shown.
        fixture.Respond(4);
        using var more = await fixture.Client.GetAsync("/odata/sales_Customers");
        using var moreDocument = JsonDocument.Parse(await more.Content.ReadAsStringAsync());
        Assert.Equal(3, moreDocument.RootElement.GetProperty("value").GetArrayLength());
        Assert.Contains("$skip=3", moreDocument.RootElement.GetProperty("@odata.nextLink").GetString(), StringComparison.Ordinal);

        // The engine cut the result at its byte budget: fewer rows than asked, flagged truncated, so the client is told to continue.
        fixture.Script = query => QueryExecutionResult.Success(new QueryResultEnvelope(
            query.Select.Select(static item => new QueryResultColumn(item.Alias, TheSqlODataMcp.Core.Catalog.CanonicalScalarType.String)).ToArray(),
            [["a", "b", "c", "d", "e", "f", "g", "h", "i"], ["a", "b", "c", "d", "e", "f", "g", "h", "i"]],
            new QueryResultPage(query.Page.Limit, query.Page.Offset, 2, true),
            new QueryResultMetadata(1, "1.0", null)));
        using var truncated = await fixture.Client.GetAsync("/odata/sales_Customers?$skip=10");
        using var truncatedDocument = JsonDocument.Parse(await truncated.Content.ReadAsStringAsync());
        Assert.Equal(2, truncatedDocument.RootElement.GetProperty("value").GetArrayLength());
        Assert.Contains("$skip=12", truncatedDocument.RootElement.GetProperty("@odata.nextLink").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TimeOfDayLiteralsKeepTheirFullFractionalPrecision()
    {
        await using var fixture = await ODataTests.ODataFixture.StartAsync();
        fixture.Respond(1);

        using var response = await fixture.Client.GetAsync("/odata/sales_OrderLines?$select=Sku&$filter=Slot eq 12:30:15.1234567");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("eq(t.Slot,\"12:30:15.1234567\":Time)", Render(Assert.Single(fixture.Captured).Where!));
    }

    private static Task<ODataTests.ODataFixture> ODataFixture() => ODataTests.ODataFixture.StartAsync();

    private static string Render(CqmExpression expression) => expression switch
    {
        CqmFieldExpression field => field.Field,
        CqmLiteralExpression literal => literal.Value.GetRawText() + ":" + literal.Type,
        CqmOperatorExpression op => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(op.Operator.ToString()) + "(" + string.Join(',', op.Arguments.Select(Render)) + ")",
        CqmFunctionExpression function => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(function.Function.ToString()) + "(" + string.Join(',', function.Arguments.Select(Render)) + ")",
        _ => expression.GetType().Name,
    };
}
