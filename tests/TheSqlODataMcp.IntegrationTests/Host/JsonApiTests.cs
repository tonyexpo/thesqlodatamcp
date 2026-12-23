using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-08 acceptance at the real host boundary: deny by default, content negotiation, method handling,
/// request limits, Problem Details with stable codes and paths, hidden-metadata denial, and the
/// validate/execute split. The query engine is scripted; real SQL evidence lives in
/// <see cref="JsonApiSqlServerIntegrationTests"/>.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class JsonApiTests
{
    private const string ValidQuery = """
        {"version":"1.0","from":{"entity":"sales.Customers","alias":"c"},"select":[{"expression":{"field":"c.CustomerId"},"alias":"id"},{"expression":{"field":"c.Name"},"alias":"name"}],"page":{"limit":10,"offset":0}}
        """;

    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("GET", "/api/v1/catalog")]
    [InlineData("GET", "/api/v1/catalog/entities/sales.Customers")]
    [InlineData("POST", "/api/v1/query")]
    [InlineData("QUERY", "/api/v1/query")]
    [InlineData("POST", "/api/v1/query/validate")]
    public async Task EveryDataRouteDeniesAnonymousCallersAndLeaksNothing(string method, string route)
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: false);

        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        if (method != "GET")
        {
            request.Content = Content(ValidQuery);
        }

        using var response = await fixture.Client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.Select(header => header.Scheme));
        Assert.DoesNotContain("Customers", body, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Engine.Executions);
        Assert.Equal(0, fixture.Engine.Validations);
    }

    [Fact]
    public async Task TheApiIsAbsentWhenTheFeatureIsDisabled()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true, jsonApi: false);

        using var response = await fixture.Client.GetAsync("/api/v1/catalog");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CatalogRoutesServeOnlyExposedMetadataAndHiddenEntitiesLookAbsent()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true, hideSecrets: true);

        using var catalog = await fixture.Client.GetAsync("/api/v1/catalog");
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
        var text = await catalog.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Secrets", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretId", text, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(text);
        var entities = document.RootElement.GetProperty("entities").EnumerateArray().ToArray();
        Assert.Equal(["sales.Customers", "sales.Orders"], entities.Select(entity => entity.GetProperty("name").GetString()));
        Assert.Equal("table", entities[0].GetProperty("kind").GetString());
        Assert.True(document.RootElement.GetProperty("catalogRevision").GetInt64() > 0);

        using var detail = await fixture.Client.GetAsync("/api/v1/catalog/entities/sales.Customers");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailDocument = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var fields = detailDocument.RootElement.GetProperty("fields").EnumerateArray().ToArray();
        Assert.Equal(["CustomerId", "Name"], fields.Select(field => field.GetProperty("name").GetString()));
        Assert.Equal("int32", fields[0].GetProperty("type").GetString());
        Assert.True(fields[0].GetProperty("isKey").GetBoolean());
        Assert.False(fields[1].GetProperty("nullable").GetBoolean());

        using var hidden = await fixture.Client.GetAsync("/api/v1/catalog/entities/sales.Secrets");
        using var absent = await fixture.Client.GetAsync("/api/v1/catalog/entities/sales.DoesNotExist");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        Assert.Equal(JsonApiMediaTypeProblem, hidden.Content.Headers.ContentType?.MediaType);
        // A hidden entity and an absent one are indistinguishable.
        Assert.Equal(await Normalised(hidden), await Normalised(absent));

        using var malformed = await fixture.Client.GetAsync("/api/v1/catalog/entities/no-dot");
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);

        // A relationship to a hidden entity is dropped, and the administrator narrative is not exposed.
        using var orders = await fixture.Client.GetAsync("/api/v1/catalog/entities/sales.Orders");
        var ordersText = await orders.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, orders.StatusCode);
        Assert.DoesNotContain("Secret", ordersText.Replace("SecretId", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        using var ordersDocument = JsonDocument.Parse(ordersText);
        var relationship = Assert.Single(ordersDocument.RootElement.GetProperty("relationships").EnumerateArray());
        Assert.Equal("sales.Customers", relationship.GetProperty("target").GetString());
        Assert.Equal("Ask about customers and orders.", document.RootElement.GetProperty("publicGuide").GetString());
        Assert.DoesNotContain("narrative", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Internal catalog name", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/v1/catalog/entities/%20.x")]
    [InlineData("/api/v1/catalog/entities/sales.%20")]
    public async Task WhitespaceEntityReferencesAreNotFoundNotServerErrors(string route)
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);

        using var response = await fixture.Client.GetAsync(route);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertProblem(response, "catalog.entityNotFound");

        foreach (var entity in new[] { " .x", "sales. ", "\t.\t" })
        {
            var body = ValidQuery.Replace("sales.Customers", entity, StringComparison.Ordinal);
            using var query = await fixture.Client.SendAsync(Query(HttpMethod.Post, body, route: "/api/v1/query/validate"));
            Assert.True((int)query.StatusCode is 400 or 422, $"{entity.Length}:{(int)query.StatusCode}");
        }
    }

    [Fact]
    public async Task ProblemErrorListsAreCappedAtOneHundredEntries()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        var select = string.Join(',', Enumerable.Range(0, 150).Select(i => $"{{\"expression\":{{\"field\":\"c.Missing{i}\"}},\"alias\":\"a{i}\"}}"));
        var body = $"{{\"version\":\"1.0\",\"from\":{{\"entity\":\"sales.Customers\",\"alias\":\"c\"}},\"select\":[{select}],\"page\":{{\"limit\":1,\"offset\":0}}}}";

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, body, route: "/api/v1/query/validate"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(100, document.RootElement.GetProperty("errors").GetArrayLength());
        Assert.Equal(150, document.RootElement.GetProperty("totalErrors").GetInt32());
        Assert.True(document.RootElement.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task ConfiguredQueryLimitsReachTheJsonSurface()
    {
        await using var fixture = await ApiFixture.StartAsync(
            authenticated: true,
            configure: settings =>
            {
                settings["Query:MaxAggregates"] = "1";
                settings["Query:MaxGroupByFields"] = "1";
            });
        const string TwoAggregates = """
            {"version":"1.0","from":{"entity":"sales.Customers","alias":"c"},"select":[{"expression":{"aggregate":"count"},"alias":"n"},{"expression":{"aggregate":"maximum","expression":{"field":"c.CustomerId"}},"alias":"m"}],"page":{"limit":1,"offset":0}}
            """;

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, TwoAggregates, route: "/api/v1/query/validate"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var error = await AssertProblem(response, "cqm.limitExceeded");
        Assert.Contains("aggregates", error.GetProperty("message").GetString(), StringComparison.Ordinal);

        const string OneAggregate = """
            {"version":"1.0","from":{"entity":"sales.Customers","alias":"c"},"select":[{"expression":{"aggregate":"count"},"alias":"n"}],"page":{"limit":1,"offset":0}}
            """;
        using var ok = await fixture.Client.SendAsync(Query(HttpMethod.Post, OneAggregate, route: "/api/v1/query/validate"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task AnUnrepresentableLiteralIsACleanCqmErrorNotAServerError()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        var body = ValidQuery.Replace(
            "\"page\"",
            "\"where\":{\"operator\":\"eq\",\"arguments\":[{\"field\":\"c.CustomerId\"},{\"value\":1e400}]},\"page\"",
            StringComparison.Ordinal);

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, body, route: "/api/v1/query/validate"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await AssertProblem(response, "cqm.literalTypeInvalid");
    }

    [Fact]
    public async Task PostAndQueryShareOneHandlerAndReturnTheCompactEnvelope()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);

        using var post = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery));
        using var query = await fixture.Client.SendAsync(Query(new HttpMethod("QUERY"), ValidQuery));

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        Assert.Equal(HttpStatusCode.OK, query.StatusCode);
        var postText = await post.Content.ReadAsStringAsync();
        var queryText = await query.Content.ReadAsStringAsync();
        Assert.Equal(Strip(postText), Strip(queryText));
        Assert.Equal("application/json", post.Content.Headers.ContentType?.MediaType);
        Assert.Contains("application/vnd.ai-data-query.v1+json", post.Headers.GetValues("Accept-Query").Single(), StringComparison.Ordinal);
        Assert.Equal("no-store", post.Headers.CacheControl?.ToString());

        using var document = JsonDocument.Parse(postText);
        var root = document.RootElement;
        Assert.Equal(["id", "name"], root.GetProperty("columns").EnumerateArray().Select(column => column.GetProperty("name").GetString()));
        Assert.Equal("int32", root.GetProperty("columns")[0].GetProperty("type").GetString());
        Assert.Equal(2, root.GetProperty("rows").GetArrayLength());
        Assert.Equal(1, root.GetProperty("rows")[0][0].GetInt32());
        Assert.Equal("Ada", root.GetProperty("rows")[0][1].GetString());
        Assert.Equal(10, root.GetProperty("page").GetProperty("limit").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("page").GetProperty("nextOffset").ValueKind);
        Assert.False(root.GetProperty("page").GetProperty("truncated").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("metadata").GetProperty("totalCount").ValueKind);
        Assert.True(root.GetProperty("metadata").GetProperty("catalogRevision").GetInt64() > 0);
        Assert.Equal(0, root.GetProperty("warnings").GetArrayLength());
        Assert.Equal(2, fixture.Engine.Executions);
    }

    [Fact]
    public async Task TheVendorMediaTypeIsHonouredAndUnacceptableTypesAreRefused()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);

        var vendor = Query(HttpMethod.Post, ValidQuery, contentType: "application/vnd.ai-data-query.v1+json");
        vendor.Headers.Accept.ParseAdd("application/vnd.ai-data-query.v1+json");
        using var accepted = await fixture.Client.SendAsync(vendor);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal("application/vnd.ai-data-query.v1+json", accepted.Content.Headers.ContentType?.MediaType);

        var wildcard = Query(HttpMethod.Post, ValidQuery);
        wildcard.Headers.Accept.ParseAdd("*/*");
        using var wildcardResponse = await fixture.Client.SendAsync(wildcard);
        Assert.Equal("application/json", wildcardResponse.Content.Headers.ContentType?.MediaType);

        var html = Query(HttpMethod.Post, ValidQuery);
        html.Headers.Accept.ParseAdd("text/html");
        using var notAcceptable = await fixture.Client.SendAsync(html);
        Assert.Equal(HttpStatusCode.NotAcceptable, notAcceptable.StatusCode);
        await AssertProblem(notAcceptable, "request.notAcceptable");

        using var wrongType = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery, contentType: "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongType.StatusCode);
        await AssertProblem(wrongType, "request.mediaTypeUnsupported");
        Assert.True(wrongType.Headers.Contains("Accept-Query"));

        using var wrongCharset = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery, contentType: "application/json; charset=utf-16"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongCharset.StatusCode);

        Assert.Equal(2, fixture.Engine.Executions + fixture.Engine.Validations);
    }

    [Fact]
    public async Task MethodsAreRestrictedAndQueryCanBeSwitchedOff()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true, queryMethod: false);

        using var disabled = await fixture.Client.SendAsync(Query(new HttpMethod("QUERY"), ValidQuery));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, disabled.StatusCode);
        Assert.Contains("POST", disabled.Content.Headers.Allow);

        using var get = await fixture.Client.GetAsync("/api/v1/query");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);

        using var put = await fixture.Client.SendAsync(Query(HttpMethod.Put, ValidQuery));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, put.StatusCode);

        using var post = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery));
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        Assert.Equal(1, fixture.Engine.Executions);
    }

    [Fact]
    public async Task OversizedBodiesAreRejectedBeforeParsing()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);

        var padding = new string(' ', 1_048_576 + 10);
        using var declared = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery + padding));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, declared.StatusCode);
        await AssertProblem(declared, "request.tooLarge");

        // No declared length (chunked): the bounded reader still stops at the limit.
        var chunked = Query(HttpMethod.Post, ValidQuery);
        chunked.Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(ValidQuery + padding)));
        chunked.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        chunked.Headers.TransferEncodingChunked = true;
        using var undeclared = await fixture.Client.SendAsync(chunked);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, undeclared.StatusCode);

        Assert.Equal(0, fixture.Engine.Executions);
    }

    [Theory]
    [InlineData("", "cqm.jsonInvalid", 400)]
    [InlineData("{not json", "cqm.jsonInvalid", 400)]
    [InlineData("{\"version\":\"1.0\",\"unknown\":true}", "cqm.schemaViolation", 400)]
    [InlineData("{\"version\":\"1.0\",\"from\":{\"entity\":\"sales.Customers\",\"alias\":\"c\",\"extra\":1},\"page\":{\"limit\":1,\"offset\":0},\"select\":[{\"expression\":{\"field\":\"c.Name\"},\"alias\":\"a\"}]}", "cqm.schemaViolation", 400)]
    [InlineData("{\"version\":\"1.0\",\"from\":{\"entity\":\"sales.Customers\",\"alias\":\"c\"},\"page\":{\"limit\":1,\"offset\":0},\"select\":[{\"expression\":{\"field\":\"c.Name\",\"extra\":true},\"alias\":\"a\"}]}", "cqm.schemaViolation", 400)]
    [InlineData("{\"version\":\"1.0\",\"from\":{\"entity\":\"sales.Customers\",\"alias\":\"c\"},\"page\":{\"limit\":1,\"offset\":0},\"select\":[{\"expression\":{\"field\":\"c.Name\"},\"alias\":\"a\"},{\"expression\":{\"field\":\"c.Name\"},\"alias\":\"a\"}]}", "cqm.duplicateSelectAlias", 422)]
    public async Task MalformedBodiesGetStableProblemDetailsWithoutEchoingTheBody(string body, string code, int status)
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, body));
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(JsonApiMediaTypeProblem, response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(text);
        Assert.Equal((int)response.StatusCode, document.RootElement.GetProperty("status").GetInt32());
        Assert.StartsWith("urn:thesqlodatamcp:problem:", document.RootElement.GetProperty("type").GetString(), StringComparison.Ordinal);
        Assert.Contains(document.RootElement.GetProperty("errors").EnumerateArray(), error => error.GetProperty("code").GetString() == code);
        Assert.All(document.RootElement.GetProperty("errors").EnumerateArray(), error => Assert.StartsWith("$", error.GetProperty("path").GetString(), StringComparison.Ordinal));
        if (body.Length > 0)
        {
            Assert.DoesNotContain("not json", document.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(0, fixture.Engine.Executions);
    }

    [Fact]
    public async Task InvalidUtf8IsRefused()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);

        var request = Query(HttpMethod.Post, ValidQuery);
        request.Content = new ByteArrayContent([0x7B, 0xFF, 0xFE, 0x7D]);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertProblem(response, "cqm.jsonInvalid");
    }

    [Fact]
    public async Task UnknownAndHiddenEntitiesFailBindingWithPaths()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true, hideSecrets: true);

        foreach (var entity in new[] { "sales.Secrets", "sales.Nope" })
        {
            var body = ValidQuery.Replace("sales.Customers", entity, StringComparison.Ordinal);
            using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, body));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var error = await AssertProblem(response, "cqm.entityNotFound");
            Assert.Equal("$.from.entity", error.GetProperty("path").GetString());
        }
    }

    [Fact]
    public async Task UnknownTypedColumnsAreRefusedByTheJsonApiBeforeExecution()
    {
        var baseCatalog = TestCatalog.Create();
        var payloads = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Payloads"),
            CatalogObjectKind.Table,
            [
                new TechnicalField("Id", 0, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int"), isNullable: false),
                new TechnicalField("XmlValue", 1, CanonicalScalarType.Unknown, new ProviderTypeDetails("xml", "xml"), isNullable: true),
            ],
            [new CatalogKey("PK_Payloads", ["Id"], isPrimary: true)]);
        var catalog = new TechnicalCatalog("1.0", "fixture", [.. baseCatalog.Entities, payloads]);
        await using var fixture = await ApiFixture.StartAsync(authenticated: true, catalogOverride: catalog);

        const string query = """
            {"version":"1.0","from":{"entity":"sales.Payloads","alias":"p"},"select":[{"expression":{"field":"p.XmlValue"},"alias":"document"}],"page":{"limit":1,"offset":0}}
            """;

        using var validate = await fixture.Client.SendAsync(Query(HttpMethod.Post, query, route: "/api/v1/query/validate"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, validate.StatusCode);
        var validateError = await AssertProblem(validate, "cqm.typeUnknown");
        Assert.Equal("$.select[0].expression.field", validateError.GetProperty("path").GetString());

        using var execute = await fixture.Client.SendAsync(Query(HttpMethod.Post, query));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, execute.StatusCode);
        await AssertProblem(execute, "cqm.typeUnknown");
    }

    [Fact]
    public async Task ValidateRunsTheSamePipelineWithoutExecuting()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);

        using var ok = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery, route: "/api/v1/query/validate"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using var document = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.GetProperty("valid").GetBoolean());
        Assert.Equal("entity", document.RootElement.GetProperty("queryClass").GetString());
        Assert.Equal(["id", "name"], document.RootElement.GetProperty("columns").EnumerateArray().Select(column => column.GetProperty("name").GetString()));

        var bad = ValidQuery.Replace("c.Name", "c.Missing", StringComparison.Ordinal);
        using var invalid = await fixture.Client.SendAsync(Query(HttpMethod.Post, bad, route: "/api/v1/query/validate"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var error = await AssertProblem(invalid, "cqm.fieldNotFound");
        Assert.Equal("$.select[1].expression.field", error.GetProperty("path").GetString());

        using var get = await fixture.Client.GetAsync("/api/v1/query/validate");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);

        Assert.Equal(0, fixture.Engine.Executions);
        Assert.Equal(2, fixture.Engine.Validations);
    }

    [Theory]
    [InlineData("execution.timeout", 504)]
    [InlineData("execution.sourceUnavailable", 503)]
    [InlineData("execution.busy", 503)]
    [InlineData("execution.cancelled", 499)]
    [InlineData("execution.resultTooLarge", 422)]
    [InlineData("execution.failed", 422)]
    [InlineData("cqm.orderRequired", 422)]
    public async Task EngineFailuresMapToStableStatusesAndCodes(string code, int status)
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        fixture.Engine.OnExecute = _ => QueryExecutionResult.Failure(code, "engine message");

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery));

        Assert.Equal(status, (int)response.StatusCode);
        await AssertProblem(response, code);
        if (status == 503)
        {
            Assert.True(response.Headers.Contains("Retry-After"));
        }
    }

    [Fact]
    public async Task NonFiniteFloatingPointValuesSerializeAsNullInsteadOfFailing()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        fixture.Engine.OnExecute = query => QueryExecutionResult.Success(new QueryResultEnvelope(
            [new QueryResultColumn("d", CanonicalScalarType.Double), new QueryResultColumn("f", CanonicalScalarType.Double)],
            [[double.NaN, float.PositiveInfinity], [1.5d, 2.5f]],
            new QueryResultPage(query.Page.Limit, query.Page.Offset, null, false),
            new QueryResultMetadata(1, "1.0", null)));

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var rows = document.RootElement.GetProperty("rows");
        Assert.Equal(JsonValueKind.Null, rows[0][0].ValueKind);
        Assert.Equal(JsonValueKind.Null, rows[0][1].ValueKind);
        Assert.Equal(1.5, rows[1][0].GetDouble());
    }

    [Fact]
    public async Task AnUnexpectedEngineExceptionBecomesAGenericServerError()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        fixture.Engine.OnExecute = _ => throw new InvalidOperationException("Server=secret;Password=hunter2 SELECT * FROM x");

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery));
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await AssertProblem(response, "server.error");
        Assert.True(response.Headers.Contains("Accept-Query"));
        Assert.Contains(fixture.Host.Logs.Messages, message => message.StartsWith("Unhandled error in the JSON API:", StringComparison.Ordinal) && message.Contains("InvalidOperationException", StringComparison.Ordinal));
        Assert.DoesNotContain("hunter2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT", text, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Host.Logs.Messages, message => message.Contains("hunter2", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("execution.failed", "Query failed:", "category=execution")]
    [InlineData("execution.sourceUnavailable", "Query failed:", "category=execution")]
    [InlineData("execution.cancelled", "Query rejected:", "category=cancelled")]
    [InlineData("cqm.orderRequired", "Query rejected:", "category=validation")]
    public async Task RejectedAndFailedQueriesAreLoggedWithTheRightEventAndCategory(string code, string prefix, string category)
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        fixture.Engine.OnExecute = _ => QueryExecutionResult.Failure(code, "engine message");

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, ValidQuery));

        var logged = Assert.Single(fixture.Host.Logs.Messages, message => message.StartsWith("Query ", StringComparison.Ordinal));
        Assert.StartsWith(prefix, logged, StringComparison.Ordinal);
        Assert.Contains(category, logged, StringComparison.Ordinal);
        Assert.Contains($"code={code}", logged, StringComparison.Ordinal);
        Assert.NotEmpty(await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("application/json, application/vnd.ai-data-query.v1+json", "application/vnd.ai-data-query.v1+json")]
    [InlineData("application/vnd.ai-data-query.v1+json;q=0.9, application/json", "application/json")]
    [InlineData("application/json;q=0.5, application/vnd.ai-data-query.v1+json;q=0.5", "application/vnd.ai-data-query.v1+json")]
    [InlineData("*/*, application/vnd.ai-data-query.v1+json", "application/vnd.ai-data-query.v1+json")]
    public async Task EqualQualityPrefersTheVendorTypeAndHigherQualityWins(string accept, string expected)
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        var request = Query(HttpMethod.Post, ValidQuery);
        request.Headers.Accept.Clear();
        request.Headers.TryAddWithoutValidation("Accept", accept);

        using var response = await fixture.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("GET", "/api/v1/catalog", null)]
    [InlineData("POST", "/api/v1/query", null)]
    [InlineData("QUERY", "/api/v1/query", "Bearer anything")]
    [InlineData("GET", "/api/v1/catalog/entities/sales.Customers", "Basic YTpi")]
    public async Task TheShippedHostDeniesEveryRequestEvenWithCredentialsOrTestHeaders(string method, string route, string? authorization)
    {
        using var directory = new TemporaryDirectory();
        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            new FakeCatalogSource(TestCatalogWithHidden.Create()),
            settings =>
            {
                settings["Features:JsonApi"] = "true";
                settings["Features:HttpQueryMethod"] = "true";
            });
        using var client = host.CreateClient();
        await GatewayTestHttp.WaitForReadyAsync(client, TimeSpan.FromSeconds(15));

        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        request.Headers.TryAddWithoutValidation("X-Test-User", "alice");
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        if (method != "GET")
        {
            request.Content = new StringContent(ValidQuery, Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.StartsWith("Bearer", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Customers", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Q4c-12: authorization is opt-in per endpoint, so an adapter that forgets it would be anonymous. Every routed
    /// endpoint must carry authorization metadata except this explicit, reviewed allow-list.
    /// </summary>
    private static readonly string[] AnonymousRoutes =
    [
        "/health/live",
        "/health/ready",
        "/connect/authorize",
        "/connect/token",
        "/connect/register",
        "/.well-known/oauth-protected-resource",
        "/.well-known/oauth-protected-resource/{**resource}",
    ];

    [Fact]
    public async Task EveryRoutedEndpointRequiresAuthorizationExceptTheReviewedAnonymousList()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        var endpoints = fixture.Host.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .ToArray();

        Assert.NotEmpty(endpoints);
        var unprotected = endpoints
            .Where(endpoint => !endpoint.Metadata.OfType<Microsoft.AspNetCore.Authorization.IAuthorizeData>().Any())
            .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(AnonymousRoutes.Order(StringComparer.Ordinal), unprotected);
    }

    [Fact]
    public async Task QueryLogsCarryCorrelationAndCategoryButNeverLiteralsOrData()
    {
        await using var fixture = await ApiFixture.StartAsync(authenticated: true);
        var body = """
            {"version":"1.0","from":{"entity":"sales.Customers","alias":"c"},"select":[{"expression":{"field":"c.CustomerId"},"alias":"id"}],"where":{"operator":"eq","arguments":[{"field":"c.Name"},{"value":"LITERAL-MARKER-91"}]},"page":{"limit":10,"offset":0}}
            """;

        using var response = await fixture.Client.SendAsync(Query(HttpMethod.Post, body));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var messages = fixture.Host.Logs.Messages;
        var completed = Assert.Single(messages, message => message.StartsWith("Query ok:", StringComparison.Ordinal));
        Assert.Contains("protocol=json", completed, StringComparison.Ordinal);
        Assert.Contains("class=entity", completed, StringComparison.Ordinal);
        Assert.Contains("correlation=", completed, StringComparison.Ordinal);
        Assert.DoesNotContain(messages, message => message.Contains("LITERAL-MARKER-91", StringComparison.Ordinal));
        Assert.DoesNotContain(messages, message => message.Contains("Ada", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QueriesAreRefusedWhileTheGatewayIsNotReady()
    {
        using var directory = new TemporaryDirectory();
        var source = new BlockingCatalogSource();
        await using var host = GatewayTestHost.Create(
            directory.DatabasePath,
            source,
            settings =>
            {
                settings["Features:JsonApi"] = "true";
                settings["Features:HttpQueryMethod"] = "true";
            });
        host.ServiceOverrides = ApiFixture.UseTestAuthentication;
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.Header, "tester");

        using var catalog = await client.GetAsync("/api/v1/catalog");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, catalog.StatusCode);
        await AssertProblem(catalog, "gateway.notReady");
        Assert.True(catalog.Headers.Contains("Retry-After"));

        using var query = await client.SendAsync(Query(HttpMethod.Post, ValidQuery));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, query.StatusCode);

        source.Gate.SetResult(TestCatalog.Create());
        await GatewayTestHttp.WaitForReadyAsync(client, ReadyTimeout);
        using var ready = await client.GetAsync("/api/v1/catalog");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
    }

    private const string JsonApiMediaTypeProblem = "application/problem+json";

    private static string Strip(string envelope)
    {
        // durationMs legitimately differs between two executions of the same query.
        using var document = JsonDocument.Parse(envelope);
        var root = document.RootElement;
        return root.GetProperty("columns").GetRawText() + root.GetProperty("rows").GetRawText() + root.GetProperty("page").GetRawText();
    }

    private static async Task<string> Normalised(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        return string.Join("|", root.GetProperty("status").GetInt32(), root.GetProperty("type").GetString(), root.GetProperty("detail").GetString(), root.GetProperty("errors").GetRawText());
    }

    private static async Task<JsonElement> AssertProblem(HttpResponseMessage response, string code)
    {
        Assert.Equal(JsonApiMediaTypeProblem, response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = document.RootElement.GetProperty("errors").EnumerateArray().Select(error => error.Clone()).ToArray();
        Assert.Contains(errors, error => error.GetProperty("code").GetString() == code);
        Assert.Equal(JsonValueKind.String, document.RootElement.GetProperty("traceId").ValueKind);
        return errors.First(error => error.GetProperty("code").GetString() == code);
    }

    private static StringContent Content(string body, string contentType = "application/json")
    {
        var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return content;
    }

    private static HttpRequestMessage Query(HttpMethod method, string body, string contentType = "application/json", string route = "/api/v1/query") =>
        new(method, route) { Content = Content(body, contentType) };

    /// <summary>Starts a ready host with a scripted engine and a test-only authentication scheme.</summary>
    internal sealed class ApiFixture : IAsyncDisposable
    {
        private readonly TemporaryDirectory directory;

        private ApiFixture(TemporaryDirectory directory, GatewayTestHost host, HttpClient client, ScriptedQueryEngine engine)
        {
            this.directory = directory;
            Host = host;
            Client = client;
            Engine = engine;
        }

        public GatewayTestHost Host { get; }

        public HttpClient Client { get; }

        public ScriptedQueryEngine Engine { get; }

        public static async Task<ApiFixture> StartAsync(
            bool authenticated,
            bool jsonApi = true,
            bool queryMethod = true,
            bool hideSecrets = false,
            Action<Dictionary<string, string?>>? configure = null,
            TechnicalCatalog? catalogOverride = null,
            string? overlayText = null)
        {
            var directory = new TemporaryDirectory();
            var engine = new ScriptedQueryEngine();
            var catalog = catalogOverride ?? (hideSecrets ? TestCatalogWithHidden.Create() : TestCatalog.Create());
            var overlay = overlayText is not null
                ? directory.WriteFile("catalog.md", overlayText)
                : hideSecrets ? directory.WriteFile("catalog.md", TestCatalogWithHidden.HideSecretsOverlay) : null;
            var host = GatewayTestHost.Create(
                directory.DatabasePath,
                new FakeCatalogSource(catalog),
                settings =>
                {
                    settings["Features:JsonApi"] = jsonApi ? "true" : "false";
                    settings["Features:HttpQueryMethod"] = queryMethod ? "true" : "false";
                    if (overlay is not null)
                    {
                        settings["Catalog:BootstrapMarkdownPath"] = overlay;
                    }

                    configure?.Invoke(settings);
                });
            host.ServiceOverrides = services =>
            {
                UseTestAuthentication(services);
                services.RemoveAll<IQueryEngine>();
                services.AddSingleton<IQueryEngine>(engine);
            };

            var client = host.CreateClient();
            if (authenticated)
            {
                client.DefaultRequestHeaders.Add(TestAuthHandler.Header, "tester");
            }

            await GatewayTestHttp.WaitForReadyAsync(client, ReadyTimeout);
            return new ApiFixture(directory, host, client, engine);
        }

        public static void UseTestAuthentication(IServiceCollection services)
        {
            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, static _ => { });
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
            });
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Host.DisposeAsync();
            directory.Dispose();
        }
    }

    /// <summary>Authenticates a request that carries the test header; stands in for the SQL-10 token validation.</summary>
    internal sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestAuth";
        public const string Header = "X-Test-User";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(Header, out var user) || string.IsNullOrEmpty(user))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, user.ToString())], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = (int)HttpStatusCode.Unauthorized;
            Response.Headers.WWWAuthenticate = "Bearer";
            return Task.CompletedTask;
        }
    }

    /// <summary>Scripts execution results while delegating validation to the real SQL Server pipeline (no connection needed).</summary>
    internal sealed class ScriptedQueryEngine : IQueryEngine, IDisposable
    {
        private readonly SqlServerQueryExecutor real = new("Server=127.0.0.1,1;Database=none;User Id=x;Password=x;Encrypt=False", new SqlServerExecutionOptions());
        private int executions;
        private int validations;

        public void Dispose() => real.Dispose();

        public int Executions => Volatile.Read(ref executions);

        public int Validations => Volatile.Read(ref validations);

        public Func<CqmQuery, QueryExecutionResult>? OnExecute { get; set; }

        public Task<QueryExecutionResult> ExecuteAsync(CqmQuery query, ICatalogSnapshot snapshot, CqmQueryLimits? queryLimits = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref executions);
            if (OnExecute is { } script)
            {
                return Task.FromResult(script(query));
            }

            var prepared = real.Validate(query, snapshot, queryLimits);
            if (!prepared.Succeeded)
            {
                return Task.FromResult(QueryExecutionResult.Failure(prepared.Errors));
            }

            var envelope = new QueryResultEnvelope(
                [new QueryResultColumn("id", CanonicalScalarType.Int32), new QueryResultColumn("name", CanonicalScalarType.String)],
                [[1, "Ada"], [2, "Bob"]],
                new QueryResultPage(query.Page.Limit, query.Page.Offset, null, false),
                new QueryResultMetadata(3, snapshot.View.Catalog.CatalogVersion, null));
            return Task.FromResult(QueryExecutionResult.Success(envelope, prepared.Class!.Value));
        }

        public QueryValidationResult Validate(CqmQuery query, ICatalogSnapshot snapshot, CqmQueryLimits? queryLimits = null)
        {
            Interlocked.Increment(ref validations);
            return real.Validate(query, snapshot, queryLimits);
        }
    }
}
