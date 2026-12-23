using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.OData;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;
using Microsoft.Extensions.DependencyInjection;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.Protocols.JsonApi;
using TheSqlODataMcp.Protocols.OData;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-12 acceptance at the real host boundary: deny by default, the runtime EDM (hidden, keyless and disabled objects
/// absent), request translation into the CQM, server-driven paging, explicit failure of everything outside the v1
/// profile, and wire formats. The engine is scripted; real SQL evidence is in the real-SQL OData tests.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class ODataTests
{
    internal const string Overlay = "---\ncatalogVersion: \"1.0\"\nentities:\n  - source: \"sales.Secrets\"\n    exposed: false\n  - source: \"sales.Audit\"\n    odata:\n      enabled: false\n---\n# Catalog\n";

    [Theory]
    [InlineData("/odata")]
    [InlineData("/odata/")]
    [InlineData("/odata/$metadata")]
    [InlineData("/odata/sales_Customers")]
    [InlineData("/odata/sales_Customers(1)")]
    [InlineData("/odata/sales_Customers/$count")]
    public async Task EveryODataRouteDeniesAnonymousCallersAndLeaksNothing(string route)
    {
        await using var fixture = await ODataFixture.StartAsync(authenticated: false);

        using var response = await fixture.Client.GetAsync(route);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("Customers", body, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Engine.Executions);
    }

    [Fact]
    public async Task TheAdapterIsAbsentWhenTheFeatureIsDisabled()
    {
        await using var fixture = await ODataFixture.StartAsync(authenticated: true, odata: false);

        using var response = await fixture.Client.GetAsync("/odata");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TheServiceDocumentListsOnlyKeyedExposedEntitySets()
    {
        await using var fixture = await ODataFixture.StartAsync();

        using var response = await fixture.Client.GetAsync("/odata");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json; odata.metadata=minimal", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("4.0", response.Headers.GetValues("OData-Version").Single());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        using var document = JsonDocument.Parse(text);
        Assert.EndsWith("/odata/$metadata", document.RootElement.GetProperty("@odata.context").GetString(), StringComparison.Ordinal);
        var names = document.RootElement.GetProperty("value").EnumerateArray().Select(static item => item.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(["sales_Customers", "sales_Order_Details", "sales_OrderLines"], names);
        foreach (var hidden in new[] { "Secrets", "Audit", "Totals" })
        {
            Assert.DoesNotContain(hidden, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task MetadataIsValidCsdlWithKeysTypesAndNoHiddenObjects()
    {
        await using var fixture = await ODataFixture.StartAsync();

        using var response = await fixture.Client.GetAsync("/odata/$metadata");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("application/xml", response.Content.Headers.ContentType?.ToString(), StringComparison.Ordinal);
        var document = XDocument.Parse(text);
        XNamespace edm = "http://docs.oasis-open.org/odata/ns/edm";
        var types = document.Descendants(edm + "EntityType").ToDictionary(static type => (string)type.Attribute("Name")!);
        Assert.Equal(["sales_CustomersType", "sales_OrderLinesType", "sales_Order_DetailsType"], types.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["OrderId", "LineNo"], types["sales_OrderLinesType"].Element(edm + "Key")!.Elements(edm + "PropertyRef").Select(static key => (string)key.Attribute("Name")!));

        var customer = types["sales_CustomersType"].Elements(edm + "Property").ToDictionary(static property => (string)property.Attribute("Name")!);
        Assert.Equal("Edm.Int32", (string)customer["CustomerId"].Attribute("Type")!);
        Assert.Equal("false", (string?)customer["CustomerId"].Attribute("Nullable"));
        Assert.Equal("Edm.Decimal", (string)customer["Balance"].Attribute("Type")!);
        Assert.Equal("18", (string)customer["Balance"].Attribute("Precision")!);
        Assert.Equal("2", (string)customer["Balance"].Attribute("Scale")!);
        Assert.Equal("Edm.Boolean", (string)customer["Active"].Attribute("Type")!);
        Assert.Equal("Edm.Date", (string)customer["Joined"].Attribute("Type")!);
        Assert.Equal("Edm.DateTimeOffset", (string)customer["CreatedAt"].Attribute("Type")!);
        Assert.Equal("Edm.Guid", (string)customer["Token"].Attribute("Type")!);
        Assert.Equal("Edm.Binary", (string)customer["Blob"].Attribute("Type")!);
        Assert.Equal("Edm.String", (string)customer["Meta"].Attribute("Type")!);

        // Names that are not valid identifiers are rewritten deterministically; the originals never appear.
        var details = types["sales_Order_DetailsType"].Elements(edm + "Property").Select(static property => (string)property.Attribute("Name")!).ToArray();
        Assert.Equal(["Detail_Id", "Unit_Price", "_1st"], details);

        foreach (var forbidden in new[] { "Secrets", "SecretId", "Audit", "Totals", "Order Details", "Unit Price" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ACollectionRequestBecomesOneBoundedCqmQueryWithAStableKeyOrder()
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(0);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var query = Assert.Single(fixture.Captured);
        Assert.Equal("sales.Customers", query.From.Entity);
        Assert.Equal(1001, query.Page.Limit);
        Assert.Equal(0, query.Page.Offset);
        Assert.Equal(9, query.Select.Count);
        Assert.Null(query.Where);
        Assert.False(query.IncludeTotalCount);
        var order = Assert.Single(query.OrderBy);
        Assert.Equal("t.CustomerId", ((CqmFieldExpression)order.Expression).Field);
        Assert.Equal(CqmSortDirection.Asc, order.Direction);
        fixture.AssertCompilable();
    }

    [Fact]
    public async Task SelectFilterOrderbyTopSkipAndCountTranslateToTheCqm()
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(3, total: 42);

        using var response = await fixture.Client.GetAsync(
            "/odata/sales_Customers?$select=Name,Balance&$filter=Active%20eq%20true%20and%20(Balance%20gt%2010.5%20or%20contains(Name,'a'))&$orderby=Name%20desc&$top=2&$skip=4&$count=true");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var query = Assert.Single(fixture.Captured);
        Assert.Equal(["t.Name", "t.Balance"], query.Select.Select(static item => ((CqmFieldExpression)item.Expression).Field).Order(StringComparer.Ordinal).Reverse());
        Assert.Equal(3, query.Page.Limit);
        Assert.Equal(4, query.Page.Offset);
        Assert.True(query.IncludeTotalCount);
        Assert.Equal(["t.Name", "t.CustomerId"], query.OrderBy.Select(static item => ((CqmFieldExpression)item.Expression).Field));
        Assert.Equal([CqmSortDirection.Desc, CqmSortDirection.Asc], query.OrderBy.Select(static item => item.Direction));
        var where = Assert.IsType<CqmOperatorExpression>(query.Where);
        Assert.Equal(CqmOperator.And, where.Operator);
        var or = Assert.IsType<CqmOperatorExpression>(where.Arguments[1]);
        Assert.Equal(CqmOperator.Or, or.Operator);
        Assert.Equal(CqmOperator.Gt, ((CqmOperatorExpression)or.Arguments[0]).Operator);
        Assert.Equal(CqmOperator.Contains, ((CqmOperatorExpression)or.Arguments[1]).Operator);
        fixture.AssertCompilable();

        using var document = JsonDocument.Parse(text);
        Assert.Equal(42, document.RootElement.GetProperty("@odata.count").GetInt64());
        Assert.Contains("$metadata#sales_Customers(Name,Balance)", document.RootElement.GetProperty("@odata.context").GetString(), StringComparison.Ordinal);
        Assert.Equal(2, document.RootElement.GetProperty("value").GetArrayLength());
        Assert.False(document.RootElement.TryGetProperty("@odata.nextLink", out _));
    }

    [Fact]
    public async Task ServerDrivenPagingEmitsAFollowableNextLink()
    {
        await using var fixture = await ODataFixture.StartAsync(configure: static settings => settings["OData:PageSize"] = "2");
        fixture.Respond(3);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers?$filter=Active%20eq%20true&$skip=2&$count=true");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(2, document.RootElement.GetProperty("value").GetArrayLength());
        var next = document.RootElement.GetProperty("@odata.nextLink").GetString()!;
        Assert.StartsWith("https://gateway.test/odata/sales_Customers?", next, StringComparison.Ordinal);
        Assert.Contains("$filter=Active%20eq%20true", next, StringComparison.Ordinal);
        Assert.Contains("$skip=4", next, StringComparison.Ordinal);
        Assert.DoesNotContain("$skip=2", next, StringComparison.Ordinal);
        Assert.Equal(3, Assert.Single(fixture.Captured).Page.Limit);

        // The link is followable as is.
        fixture.Respond(1);
        using var second = await fixture.Client.GetAsync(next);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var secondDocument = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.False(secondDocument.RootElement.TryGetProperty("@odata.nextLink", out _));
        Assert.Equal(4, fixture.Captured[1].Page.Offset);
    }

    [Fact]
    public async Task TopLargerThanThePageContinuesWithTheRemainingAllowance()
    {
        await using var fixture = await ODataFixture.StartAsync(configure: static settings => settings["OData:PageSize"] = "2");
        fixture.Respond(3);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers?$top=5");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var next = document.RootElement.GetProperty("@odata.nextLink").GetString()!;
        Assert.Contains("$skip=2", next, StringComparison.Ordinal);
        Assert.Contains("$top=3", next, StringComparison.Ordinal);

        // A $top that fits inside the page never produces a link, even when more rows exist.
        fixture.Respond(3);
        using var bounded = await fixture.Client.GetAsync("/odata/sales_Customers?$top=2");
        using var boundedDocument = JsonDocument.Parse(await bounded.Content.ReadAsStringAsync());
        Assert.False(boundedDocument.RootElement.TryGetProperty("@odata.nextLink", out _));
    }

    [Fact]
    public async Task EntityByKeySupportsSimpleCompositeStringAndGuidKeys()
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(1);

        using var simple = await fixture.Client.GetAsync("/odata/sales_Customers(7)");
        Assert.Equal(HttpStatusCode.OK, simple.StatusCode);
        var where = Assert.IsType<CqmOperatorExpression>(fixture.Captured[0].Where);
        Assert.Equal(CqmOperator.Eq, where.Operator);
        Assert.Equal(1, fixture.Captured[0].Page.Limit);
        using var document = JsonDocument.Parse(await simple.Content.ReadAsStringAsync());
        Assert.EndsWith("$metadata#sales_Customers/$entity", document.RootElement.GetProperty("@odata.context").GetString(), StringComparison.Ordinal);
        Assert.Equal(9, document.RootElement.EnumerateObject().Count(static property => !property.Name.StartsWith('@')));

        fixture.Respond(1);
        using var composite = await fixture.Client.GetAsync("/odata/sales_OrderLines(OrderId=3,LineNo=2)");
        Assert.Equal(HttpStatusCode.OK, composite.StatusCode);
        var and = Assert.IsType<CqmOperatorExpression>(fixture.Captured[1].Where);
        Assert.Equal(CqmOperator.And, and.Operator);
        Assert.Equal(2, and.Arguments.Count);
        fixture.AssertCompilable();

        fixture.Respond(0);
        using var missing = await fixture.Client.GetAsync("/odata/sales_Customers(99)");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await AssertError(missing, ODataErrorCodes.NotFound);

        using var wrongType = await fixture.Client.GetAsync("/odata/sales_Customers('abc')");
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
        using var wrongKey = await fixture.Client.GetAsync("/odata/sales_OrderLines(OrderId=3)");
        Assert.Equal(HttpStatusCode.BadRequest, wrongKey.StatusCode);
    }

    [Theory]
    [InlineData("sales_Customers", "CreatedAt gt 2024-01-01T02:00:00+02:00", "2024-01-01T00:00:00", CanonicalScalarType.DateTime)]
    [InlineData("sales_Customers", "CreatedAt gt 2024-01-01T00:30:00-05:00", "2024-01-01T05:30:00", CanonicalScalarType.DateTime)]
    [InlineData("sales_Customers", "CreatedAt gt 2024-01-01T00:00:00Z", "2024-01-01T00:00:00", CanonicalScalarType.DateTime)]
    [InlineData("sales_OrderLines", "ShippedAt ge 2024-01-01T00:30:00+02:00", "2024-01-01T00:30:00+02:00", CanonicalScalarType.DateTimeOffset)]
    [InlineData("sales_OrderLines", "ShippedAt ge 2024-01-01T00:00:00Z", "2024-01-01T00:00:00+00:00", CanonicalScalarType.DateTimeOffset)]
    public async Task TemporalFilterLiteralsAreConvertedToUtcForDateTimeAndKeepTheirOffsetForDateTimeOffset(string set, string filter, string expected, CanonicalScalarType type)
    {
        // T2-06: the value reaching the compiler is pinned, whatever time zone the host runs in.
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(1);

        using var response = await fixture.Client.GetAsync($"/odata/{set}?$filter={Uri.EscapeDataString(filter)}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var comparison = Assert.IsType<CqmOperatorExpression>(Assert.Single(fixture.Captured).Where);
        var literal = Assert.IsType<CqmLiteralExpression>(comparison.Arguments[1]);
        Assert.Equal(expected, literal.Value.GetString());
        Assert.Equal(type, literal.Type);
        fixture.AssertCompilable();
    }

    [Fact]
    public async Task TheCountPathReturnsPlainTextAndHonoursFilter()
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(1, total: 17);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers/$count?$filter=Active%20eq%20false");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("17", await response.Content.ReadAsStringAsync());
        Assert.StartsWith("text/plain", response.Content.Headers.ContentType?.ToString(), StringComparison.Ordinal);
        Assert.True(Assert.Single(fixture.Captured).IncludeTotalCount);

        using var invalid = await fixture.Client.GetAsync("/odata/sales_Customers/$count?$top=1");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Theory]
    [InlineData("/odata/sales_Customers?$expand=Orders", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/sales_Customers?$apply=groupby((Name))", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/sales_Customers?$search=ada", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/sales_Customers?$compute=Balance%20mul%202%20as%20X", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/sales_Customers?$skiptoken=abc", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/sales_Customers?$levels=2", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/sales_Customers?$id=x", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/sales_Customers?$deltatoken=x", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/sales_Customers?$filter=Name%20eq%20@p&@p='a'", 501, "odata.unsupportedFilter")]
    [InlineData("/odata/sales_Customers?$filter=Active%20has%20Nope", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers(1)/Name/$value", 501, "odata.notImplemented")]
    [InlineData("/odata/sales_Customers?$entity=x", 501, "odata.unsupportedQueryOption")]
    [InlineData("/odata/$entity?$id=x", 404, "odata.notFound")]
    [InlineData("/odata/sales_Customers?$frobnicate=1", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$top=1&$top=2", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$top=-1", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$top=abc", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$skip=99999999999", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$filter=Nope%20eq%201", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$filter=Name%20eq", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$filter=", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$filter", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$filter=%20", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$filter=+", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$filter=%2B", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$select=", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$select", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$select=%20", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$select=+", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$select=%2B", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$select=%20+", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$orderby=", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$orderby", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$orderby=%20", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$orderby=+", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$count", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$count=", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$count=%20", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$count=+", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$top=", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$skip=", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$select=Nope", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$orderby=Nope", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers?$filter=indexof(Name,'a')%20eq%201", 501, "odata.unsupportedFilter")]
    [InlineData("/odata/sales_Customers?$filter=hour(CreatedAt)%20eq%201", 501, "odata.unsupportedFilter")]
    [InlineData("/odata/sales_Customers?$filter=Name%20eq%20null%20and%20null%20eq%20null", 501, "odata.unsupportedFilter")]
    [InlineData("/odata/sales_Customers?$format=xml", 406, "odata.notAcceptable")]
    [InlineData("/odata/sales_Customers(1)?$filter=Active", 400, "odata.invalidQueryOption")]
    [InlineData("/odata/sales_Customers(1)/Name", 501, "odata.notImplemented")]
    [InlineData("/odata/sales_Customers/$ref", 501, "odata.notImplemented")]
    [InlineData("/odata/$batch", 501, "odata.notImplemented")]
    [InlineData("/odata/sales_Unknown", 404, "odata.notFound")]
    [InlineData("/odata/sales_Secrets", 404, "odata.notFound")]
    [InlineData("/odata/sales_Audit", 404, "odata.notFound")]
    [InlineData("/odata/sales_Totals", 404, "odata.notFound")]
    [InlineData("/odata/$metadata?$top=1", 400, "odata.invalidQueryOption")]
    public async Task EverythingOutsideTheV1ProfileFailsExplicitlyWithAStatusAndCode(string route, int status, string code)
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(1);

        using var response = await fixture.Client.GetAsync(route);

        Assert.Equal(status, (int)response.StatusCode);
        await AssertError(response, code);
        Assert.Empty(fixture.Captured);
    }

    [Fact]
    public async Task ExplicitSelectAllAndCountFalseRemainValidOptions()
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(0);

        using var all = await fixture.Client.GetAsync("/odata/sales_Customers?$select=*");
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Equal(9, Assert.Single(fixture.Captured).Select.Count);
        fixture.Captured.Clear();

        using var noCount = await fixture.Client.GetAsync("/odata/sales_Customers?$count=false");
        Assert.Equal(HttpStatusCode.OK, noCount.StatusCode);
        Assert.False(Assert.Single(fixture.Captured).IncludeTotalCount);
    }

    [Fact]
    public async Task APlusSignIsNotTreatedAsAnEmptySelectValue()
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(1);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers?$select=+Name");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["t.Name"], Assert.Single(fixture.Captured).Select.Select(static item => ((CqmFieldExpression)item.Expression).Field));
    }

    [Theory]
    [InlineData("sales_Customers", "CustomerId eq 1")]
    [InlineData("sales_Customers", "CustomerId in (1,2,3)")]
    [InlineData("sales_Customers", "Name ne null")]
    [InlineData("sales_Customers", "Balance eq null or Balance gt 10.5")]
    [InlineData("sales_Customers", "not Active")]
    [InlineData("sales_Customers", "Active")]
    [InlineData("sales_Customers", "Balance mul 2 gt 10 and Balance add 1 lt 100 and Balance sub 1 ge 0")]
    [InlineData("sales_Customers", "CustomerId mod 2 eq 0 and CustomerId div 2 gt 1")]
    [InlineData("sales_Customers", "-CustomerId lt 0")]
    [InlineData("sales_Customers", "Name eq 'O''Brien'")]
    [InlineData("sales_Customers", "startswith(Name,'A') and endswith(Name,'z') and contains(Name,'%_[')")]
    [InlineData("sales_Customers", "length(Name) gt 3 and tolower(Name) eq 'ada' and toupper(Name) eq 'ADA' and trim(Name) eq 'Ada'")]
    [InlineData("sales_Customers", "concat(Name,'x') eq 'Adax' and substring(Name,1) eq 'da' and substring(Name,0,2) eq 'Ad'")]
    [InlineData("sales_Customers", "year(Joined) eq 2024 and month(Joined) eq 1 and day(Joined) eq 2")]
    [InlineData("sales_Customers", "round(Balance) eq 11 and floor(Balance) eq 10 and ceiling(Balance) eq 11")]
    [InlineData("sales_Customers", "Joined eq 2024-01-02")]
    [InlineData("sales_Customers", "CreatedAt gt 2024-01-01T00:00:00Z")]
    [InlineData("sales_Customers", "CreatedAt gt 2024-01-01T02:00:00+02:00 and CreatedAt lt 2025-01-01T00:00:00.1234567Z")]
    [InlineData("sales_Customers", "Token eq 11111111-2222-3333-4444-555555555555")]
    [InlineData("sales_OrderLines", "ShippedAt ge 2024-01-01T00:00:00+02:00")]
    [InlineData("sales_OrderLines", "Slot eq 12:30:00 or Slot gt 01:02:03.5")]
    [InlineData("sales_OrderLines", "OrderId eq 3 and LineNo ge 1")]
    [InlineData("sales_Customers", "$it/Name eq 'x'")]
    public async Task SupportedFilterFormsTranslateToCompilableCqm(string set, string filter)
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(0);

        using var response = await fixture.Client.GetAsync($"/odata/{set}?$filter=" + Uri.EscapeDataString(filter));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(Assert.Single(fixture.Captured).Where);
        fixture.AssertCompilable();
    }

    [Theory]
    [InlineData("CreatedAt eq 2024-01-01")]
    [InlineData("Joined eq 2024-01-01T00:00:00Z")]
    public async Task OperandsThatODataPromotesButTheCqmDoesNotMixAreRejectedByTheTypeChecker(string filter)
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(0);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers?$filter=" + Uri.EscapeDataString(filter));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var snapshot = fixture.Host.Services.GetRequiredService<IApiSnapshotProvider>().Current!;
        Assert.False(fixture.Engine.Validate(Assert.Single(fixture.Captured), snapshot).Succeeded);
    }

    [Theory]
    [InlineData("Name eq 5")]
    [InlineData("CustomerId eq 'x'")]
    [InlineData("Balance eq 1 and")]
    [InlineData("length(CustomerId) eq 1")]
    public async Task IllTypedOrMalformedFiltersAreClientErrors(string filter)
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(0);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers?$filter=" + Uri.EscapeDataString(filter));

        Assert.True((int)response.StatusCode is 400 or 501, filter + " -> " + (int)response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task EveryRoutedEndpointRequiresAuthorizationExceptTheReviewedAnonymousListWithODataEnabled()
    {
        await using var fixture = await ODataFixture.StartAsync();
        var unprotected = fixture.Host.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(endpoint => !endpoint.Metadata.OfType<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Any())
            .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(unprotected, static route => route.StartsWith("/odata", StringComparison.Ordinal));
        Assert.All(unprotected, static route => Assert.True(
            route.StartsWith("/health", StringComparison.Ordinal) || route.StartsWith("/connect", StringComparison.Ordinal) || route.StartsWith("/.well-known", StringComparison.Ordinal),
            route));
    }

    [Fact]
    public async Task AnODataClientLibraryReadsTheMetadataTheCollectionAndTheEntityAsPublished()
    {
        await using var fixture = await ODataFixture.StartAsync(configure: static settings => settings["OData:PageSize"] = "2");
        fixture.Script = query => ODataFixture.Success(
            query,
            Enumerable.Range(1, 3).Select(index => (IReadOnlyList<object?>)new object?[]
            {
                index, "Ada" + index, 12.5m, true, new DateTime(2024, 1, 2), new DateTime(2024, 5, 6, 7, 8, 9),
                Guid.Parse("11111111-2222-3333-4444-555555555555"), new byte[] { 1, 2, 3 }, "{}",
            }).ToArray(),
            total: 3);

        // A client first reads $metadata, then follows the model.
        using var metadataResponse = await fixture.Client.GetAsync("/odata/$metadata");
        using var reader = XmlReader.Create(new StringReader(await metadataResponse.Content.ReadAsStringAsync()));
        var model = CsdlReader.Parse(reader);
        var set = model.EntityContainer.FindEntitySet("sales_Customers");
        Assert.NotNull(set);
        var type = set.EntityType;
        Assert.Equal(["CustomerId"], type.Key().Select(static key => key.Name));

        using var collection = await fixture.Client.GetAsync("/odata/sales_Customers?$count=true");
        var message = await InMemoryResponse.FromAsync(collection);
        using var messageReader = new ODataMessageReader(message, new ODataMessageReaderSettings { BaseUri = new Uri("https://gateway.test/odata/") }, model);
        var resourceSetReader = messageReader.CreateODataResourceSetReader(set, type);
        var resources = new List<ODataResource>();
        ODataResourceSet? resourceSet = null;
        while (resourceSetReader.Read())
        {
            if (resourceSetReader.State == ODataReaderState.ResourceSetEnd)
            {
                resourceSet = (ODataResourceSet)resourceSetReader.Item;
            }
            else if (resourceSetReader.State == ODataReaderState.ResourceEnd)
            {
                resources.Add((ODataResource)resourceSetReader.Item);
            }
        }

        Assert.Equal(2, resources.Count);
        Assert.Equal(3, resourceSet!.Count);
        Assert.NotNull(resourceSet.NextPageLink);
        var first = resources[0].Properties.OfType<Microsoft.OData.ODataProperty>().ToDictionary(static property => property.Name, static property => property.Value);
        Assert.Equal(1, first["CustomerId"]);
        Assert.Equal(12.5m, first["Balance"]);
#pragma warning disable CS0618 // OData 8.x reader returns Edm.Date; migrate with ODL 9 (DateOnly).
        Assert.Equal(new Date(2024, 1, 2), first["Joined"]);
#pragma warning restore CS0618
        Assert.Equal(new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero), first["CreatedAt"]);
        Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), first["Token"]);
        Assert.Equal(new byte[] { 1, 2, 3 }, first["Blob"]);

        fixture.Script = query => ODataFixture.Success(query, [[1, "Ada", 12.5m, true, null, new DateTime(2024, 5, 6), null, null, null]]);
        using var entity = await fixture.Client.GetAsync("/odata/sales_Customers(1)");
        var entityMessage = await InMemoryResponse.FromAsync(entity);
        using var entityReader = new ODataMessageReader(entityMessage, new ODataMessageReaderSettings { BaseUri = new Uri("https://gateway.test/odata/") }, model);
        var resourceReader = entityReader.CreateODataResourceReader(set, type);
        ODataResource? single = null;
        while (resourceReader.Read())
        {
            if (resourceReader.State == ODataReaderState.ResourceEnd)
            {
                single = (ODataResource)resourceReader.Item;
            }
        }

        Assert.Equal(1, single!.Properties.OfType<Microsoft.OData.ODataProperty>().Single(static property => property.Name == "CustomerId").Value);

        // Errors parse as OData errors.
        fixture.Script = _ => QueryExecutionResult.Failure("execution.sourceUnavailable", "down");
        using var failed = await fixture.Client.GetAsync("/odata/sales_Customers");
        var errorMessage = await InMemoryResponse.FromAsync(failed);
        using var errorReader = new ODataMessageReader(errorMessage, new ODataMessageReaderSettings(), model);
        var error = errorReader.ReadError();
        Assert.Equal("execution.sourceUnavailable", error.Code);

        // The service document is a valid OData service document.
        using var serviceResponse = await fixture.Client.GetAsync("/odata");
        var serviceMessage = await InMemoryResponse.FromAsync(serviceResponse);
        using var serviceReader = new ODataMessageReader(serviceMessage, new ODataMessageReaderSettings { BaseUri = new Uri("https://gateway.test/odata/") }, model);
        var service = serviceReader.ReadServiceDocument();
        Assert.Equal(["sales_Customers", "sales_Order_Details", "sales_OrderLines"], service.EntitySets.Select(static item => item.Name));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public async Task EveryWriteOrOtherMethodIsRefusedAsReadOnly(string method)
    {
        await using var fixture = await ODataFixture.StartAsync();

        using var request = new HttpRequestMessage(new HttpMethod(method), "/odata/sales_Customers(1)")
        {
            Content = method is "POST" or "PUT" or "PATCH" ? new StringContent("{\"Name\":\"x\"}", System.Text.Encoding.UTF8, "application/json") : null,
        };
        using var response = await fixture.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal("GET", string.Join(',', response.Content.Headers.Allow));
        Assert.Empty(fixture.Captured);
        Assert.Equal(0, fixture.Engine.Executions);
    }

    [Fact]
    public async Task ContentNegotiationRefusesWhatTheAdapterCannotProduce()
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(1);

        using var xml = await Send(fixture, "/odata/sales_Customers", "application/xml");
        using var full = await Send(fixture, "/odata/sales_Customers", "application/json;odata.metadata=full");
        using var jsonMetadata = await Send(fixture, "/odata/$metadata", "application/json");
        using var wildcard = await Send(fixture, "/odata/sales_Customers", "*/*");
        using var minimal = await Send(fixture, "/odata/sales_Customers", "application/json;odata.metadata=minimal");
        using var none = await Send(fixture, "/odata/sales_Customers", "application/json;odata.metadata=none");

        Assert.Equal(HttpStatusCode.NotAcceptable, xml.StatusCode);
        Assert.Equal(HttpStatusCode.NotAcceptable, full.StatusCode);
        Assert.Equal(HttpStatusCode.NotAcceptable, jsonMetadata.StatusCode);
        Assert.Equal(HttpStatusCode.OK, wildcard.StatusCode);
        Assert.Equal(HttpStatusCode.OK, minimal.StatusCode);
        Assert.Equal(HttpStatusCode.OK, none.StatusCode);

        using var oldVersion = new HttpRequestMessage(HttpMethod.Get, "/odata/sales_Customers");
        oldVersion.Headers.Add("OData-MaxVersion", "3.0");
        using var refused = await fixture.Client.SendAsync(oldVersion);
        Assert.Equal(HttpStatusCode.NotAcceptable, refused.StatusCode);
    }

    [Fact]
    public async Task ValuesAreWrittenInODataJsonForEveryScalarType()
    {
        await using var fixture = await ODataFixture.StartAsync();
        var created = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Unspecified).AddTicks(1234567);
        fixture.Script = query => ODataFixture.Success(
            query,
            [
                [
                    1, "Ada", 12.50m, true, new DateTime(2024, 1, 2), created,
                    Guid.Parse("11111111-2222-3333-4444-555555555555"), new byte[] { 0xFB, 0xFF, 0x00 }, "{\"a\":1}",
                ],
                [2L, "Bob", null, false, null, created, null, null, null],
            ]);

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var first = document.RootElement.GetProperty("value")[0];
        Assert.Equal(1, first.GetProperty("CustomerId").GetInt32());
        Assert.Equal(12.50m, first.GetProperty("Balance").GetDecimal());
        Assert.True(first.GetProperty("Active").GetBoolean());
        Assert.Equal("2024-01-02", first.GetProperty("Joined").GetString());
        Assert.Equal("2024-05-06T07:08:09.1234567Z", first.GetProperty("CreatedAt").GetString());
        Assert.Equal("11111111-2222-3333-4444-555555555555", first.GetProperty("Token").GetString());
        Assert.Equal("-_8A", first.GetProperty("Blob").GetString());
        Assert.Equal("{\"a\":1}", first.GetProperty("Meta").GetString());
        var second = document.RootElement.GetProperty("value")[1];
        Assert.Equal(JsonValueKind.Null, second.GetProperty("Balance").ValueKind);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("Joined").ValueKind);
    }

    [Theory]
    [InlineData("execution.sourceUnavailable", 503)]
    [InlineData("execution.busy", 503)]
    [InlineData("execution.timeout", 504)]
    [InlineData("cqm.limitExceeded", 400)]
    [InlineData("execution.failed", 400)]
    public async Task EngineFailuresMapToODataErrorsWithoutLeakingProviderText(string code, int status)
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Script = _ => QueryExecutionResult.Failure(code, "Provider said: Server=secret;Password=hunter2");

        using var response = await fixture.Client.GetAsync("/odata/sales_Customers");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(status, (int)response.StatusCode);
        using var document = JsonDocument.Parse(text);
        Assert.Equal(code, document.RootElement.GetProperty("error").GetProperty("code").GetString());
        if (code.StartsWith("execution.", StringComparison.Ordinal))
        {
            Assert.DoesNotContain("hunter2", text, StringComparison.Ordinal);
        }

        // An execution failure is an operational event (Warning), a validation rejection is routine traffic (Information).
        var failed = fixture.Host.Logs.Everything.Any(static line => line.Contains("Query failed", StringComparison.Ordinal));
        Assert.Equal(code.StartsWith("execution.", StringComparison.Ordinal), failed);
    }

    [Fact]
    public async Task ADeepFilterAndAHugeTargetAreBoundedBeforeAnyWork()
    {
        await using var fixture = await ODataFixture.StartAsync();
        fixture.Respond(1);

        var deep = string.Concat(Enumerable.Repeat("(", 3000)) + "Active" + string.Concat(Enumerable.Repeat(")", 3000));
        using var nested = await fixture.Client.GetAsync("/odata/sales_Customers?$filter=" + Uri.EscapeDataString(deep));
        Assert.True((int)nested.StatusCode is 400 or 414, ((int)nested.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));

        using var huge = await fixture.Client.GetAsync("/odata/sales_Customers?$filter=" + new string('a', 20_000));
        Assert.Equal(HttpStatusCode.RequestUriTooLong, huge.StatusCode);
        Assert.Empty(fixture.Captured);
    }

    [Fact]
    public async Task TheModelNamesAreDeterministicAndSkippedObjectsReportAReason()
    {
        await using var fixture = await ODataFixture.StartAsync();
        var snapshot = fixture.Host.Services.GetRequiredService<IApiSnapshotProvider>().Current!;

        var model = ODataModelBuilder.Build(snapshot);

        Assert.Equal(["sales_Customers", "sales_Order_Details", "sales_OrderLines"], model.Sets.Select(static set => set.Name));
        var skipped = model.Skipped.ToDictionary(static item => item.Entity + "|" + item.Field, static item => item.Reason);
        Assert.Equal(ODataSkipReasons.NoKey, skipped["sales.Totals|"]);
        Assert.Equal(ODataSkipReasons.Disabled, skipped["sales.Audit|"]);
        Assert.DoesNotContain(model.Skipped, static item => item.Entity == "sales.Secrets");
        var details = model.Find("sales_Order_Details")!;
        Assert.Equal(["Detail Id", "Unit Price", "1st"], details.Properties.Select(static property => property.Field));
        Assert.Equal(["Detail_Id"], details.Key.Select(static property => property.Name));
    }

    [Theory]
    [InlineData("Orders", true)]
    [InlineData("_x1", true)]
    [InlineData("1x", false)]
    [InlineData("a b", false)]
    [InlineData("a.b", false)]
    [InlineData("", false)]
    public void IdentifierRulesMatchEdmSimpleIdentifiers(string value, bool valid)
    {
        Assert.Equal(valid, ODataNaming.IsValidIdentifier(value));
        Assert.True(ODataNaming.IsValidIdentifier(ODataNaming.Sanitize(value)));
    }

    private static async Task<HttpResponseMessage> Send(ODataFixture fixture, string route, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse(accept));
        try
        {
            return await fixture.Client.SendAsync(request);
        }
        finally
        {
            request.Dispose();
        }
    }

    private static async Task AssertError(HttpResponseMessage response, string code)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    internal static TechnicalCatalog Catalog()
    {
        static TechnicalField Field(string name, int ordinal, CanonicalScalarType type, bool nullable, ProviderTypeDetails? details = null) =>
            new(name, ordinal, type, details ?? new ProviderTypeDetails(type.ToString().ToLowerInvariant(), type.ToString().ToLowerInvariant()), nullable);

        var customers = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Customers"),
            CatalogObjectKind.Table,
            [
                Field("CustomerId", 0, CanonicalScalarType.Int32, false),
                Field("Name", 1, CanonicalScalarType.String, false),
                Field("Balance", 2, CanonicalScalarType.Decimal, true, new ProviderTypeDetails("decimal", "decimal(18,2)", precision: 18, scale: 2)),
                Field("Active", 3, CanonicalScalarType.Boolean, false),
                Field("Joined", 4, CanonicalScalarType.Date, true),
                Field("CreatedAt", 5, CanonicalScalarType.DateTime, false),
                Field("Token", 6, CanonicalScalarType.Guid, true),
                Field("Blob", 7, CanonicalScalarType.Binary, true),
                Field("Meta", 8, CanonicalScalarType.Json, true),
            ],
            [new CatalogKey("PK_Customers", ["CustomerId"], isPrimary: true)]);
        var lines = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "OrderLines"),
            CatalogObjectKind.Table,
            [
                Field("OrderId", 0, CanonicalScalarType.Int32, false),
                Field("LineNo", 1, CanonicalScalarType.Int32, false),
                Field("Sku", 2, CanonicalScalarType.String, false),
                Field("ShippedAt", 3, CanonicalScalarType.DateTimeOffset, true),
                Field("Slot", 4, CanonicalScalarType.Time, true),
            ],
            [new CatalogKey("PK_OrderLines", ["OrderId", "LineNo"], isPrimary: true)]);
        var details = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Order Details"),
            CatalogObjectKind.Table,
            [
                Field("Detail Id", 0, CanonicalScalarType.Int32, false),
                Field("Unit Price", 1, CanonicalScalarType.Decimal, false),
                Field("1st", 2, CanonicalScalarType.Int32, true),
            ],
            [new CatalogKey("PK_Details", ["Detail Id"], isPrimary: true)]);
        var totals = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Totals"),
            CatalogObjectKind.View,
            [Field("Total", 0, CanonicalScalarType.Decimal, false)]);
        var audit = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Audit"),
            CatalogObjectKind.Table,
            [Field("AuditId", 0, CanonicalScalarType.Int32, false)],
            [new CatalogKey("PK_Audit", ["AuditId"], isPrimary: true)],
            relationships:
            [
                new CatalogRelationship("FK_Audit_Customers", new PhysicalObjectIdentity("sales", "Customers"), [new RelationshipFieldPair("AuditId", "CustomerId")], "Which customer an audit row concerns."),
                new CatalogRelationship("FK_Audit_Secrets", new PhysicalObjectIdentity("sales", "Secrets"), [new RelationshipFieldPair("AuditId", "SecretId")]),
            ]);
        var secrets = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Secrets"),
            CatalogObjectKind.Table,
            [Field("SecretId", 0, CanonicalScalarType.Int32, false)],
            [new CatalogKey("PK_Secrets", ["SecretId"], isPrimary: true)]);
        return new TechnicalCatalog("1.0", "fixture", [customers, lines, details, totals, audit, secrets]);
    }


    private sealed class InMemoryResponse : IODataResponseMessage, IDisposable
    {
        private readonly Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        private readonly MemoryStream body = new();

        public IEnumerable<KeyValuePair<string, string>> Headers => headers;

        public int StatusCode { get; set; }

        public static async Task<InMemoryResponse> FromAsync(HttpResponseMessage response)
        {
            var result = new InMemoryResponse { StatusCode = (int)response.StatusCode };
            foreach (var header in response.Content.Headers.Where(static pair => pair.Key == "Content-Type"))
            {
                result.headers[header.Key] = string.Join(',', header.Value);
            }

            foreach (var header in response.Headers.Where(static pair => pair.Key == "OData-Version"))
            {
                result.headers[header.Key] = string.Join(',', header.Value);
            }

            var bytes = await response.Content.ReadAsByteArrayAsync();
            result.body.Write(bytes);
            result.body.Position = 0;
            return result;
        }

        public void Dispose() => body.Dispose();

        public string GetHeader(string headerName) => headers.GetValueOrDefault(headerName)!;

        public void SetHeader(string headerName, string headerValue) => headers[headerName] = headerValue;

        public Stream GetStream() => body;
    }

    internal sealed class ODataFixture : IAsyncDisposable
    {
        private readonly JsonApiTests.ApiFixture inner;

        private ODataFixture(JsonApiTests.ApiFixture inner)
        {
            this.inner = inner;
            inner.Engine.OnExecute = query =>
            {
                Captured.Add(query);
                return Script is { } script ? script(query) : Success(query, Enumerable.Range(0, defaultRows).Select(index => DefaultRow(query, index)).ToArray(), total);
            };
        }

        private int defaultRows;
        private long? total;

        public HttpClient Client => inner.Client;

        public GatewayTestHost Host => inner.Host;

        public JsonApiTests.ScriptedQueryEngine Engine => inner.Engine;

        public List<CqmQuery> Captured { get; } = [];

        public Func<CqmQuery, QueryExecutionResult>? Script { get; set; }

        public static async Task<ODataFixture> StartAsync(
            bool authenticated = true,
            bool odata = true,
            Action<Dictionary<string, string?>>? configure = null,
            string? overlay = null)
        {
            var fixture = await JsonApiTests.ApiFixture.StartAsync(
                authenticated,
                jsonApi: false,
                catalogOverride: Catalog(),
                overlayText: overlay ?? Overlay,
                configure: settings =>
                {
                    settings["Features:OData"] = odata ? "true" : "false";
                    configure?.Invoke(settings);
                });
            return new ODataFixture(fixture);
        }

        /// <summary>Answers every query with <paramref name="rows"/> default rows (and an optional total count).</summary>
        public void Respond(int rows, long? total = null)
        {
            defaultRows = rows;
            this.total = total;
            Script = null;
        }

        /// <summary>Runs every captured query through the real binder, planner and SQL compiler (no connection needed).</summary>
        public void AssertCompilable()
        {
            var snapshot = Host.Services.GetRequiredService<IApiSnapshotProvider>().Current!;
            foreach (var query in Captured)
            {
                var validation = Engine.Validate(query, snapshot);
                Assert.True(validation.Succeeded, string.Join("; ", validation.Errors.Select(static error => error.Code + " " + error.Path)));
            }
        }

        public static QueryExecutionResult Success(CqmQuery query, IReadOnlyList<IReadOnlyList<object?>> rows, long? total = null)
        {
            var columns = query.Select.Select(static item => new QueryResultColumn(item.Alias, CanonicalScalarType.String)).ToArray();
            var envelope = new QueryResultEnvelope(
                columns,
                rows,
                new QueryResultPage(query.Page.Limit, query.Page.Offset, null, false),
                new QueryResultMetadata(1, "1.0", total));
            return QueryExecutionResult.Success(envelope);
        }

        public async ValueTask DisposeAsync() => await inner.DisposeAsync();

        private static object?[] DefaultRow(CqmQuery query, int index) =>
            query.Select.Select(item => DefaultValue(((CqmFieldExpression)item.Expression).Field, index)).ToArray();

        private static object? DefaultValue(string field, int index) => field.Split('.', 2)[1] switch
        {
            "CustomerId" or "OrderId" or "LineNo" => index + 1,
            "Active" => true,
            "Balance" => 10.5m,
            "CreatedAt" => new DateTime(2024, 1, 1),
            "Joined" or "Token" or "Blob" or "Meta" => null,
            _ => "value" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }
}
