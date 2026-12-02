using System.Text.Json;
using TheSqlODataMcp.Core.Cqm;
using Xunit;

namespace TheSqlODataMcp.Core.Tests;

public sealed class CqmSerializerDepthTests
{
    [Fact]
    public void SerializeHonoursTheConfiguredDepthAfterAValidParse()
    {
        var limits = CqmLimits.Default with { MaxJsonDepth = 70 };
        // A deep literal payload is caller data, not expression structure: it exercises the JSON writer's
        // depth ceiling without violating the server's 20-level expression-depth limit.
        var deepJson = JsonDocument.Parse(new string('[', 65) + "1" + new string(']', 65), new JsonDocumentOptions { MaxDepth = 100 }).RootElement;
        CqmExpression expression = new CqmLiteralExpression(deepJson);

        var query = new CqmQuery(
            new CqmEntitySource("sales.Invoices", "i"),
            new CqmPage(10, 0),
            where: expression);

        var parsed = CqmJson.Deserialize(CqmJson.Serialize(query, limits), limits);

        Assert.True(parsed.Succeeded, string.Join("; ", parsed.Errors.Select(error => $"{error.Code} {error.Path} {error.Message}")));
        var serialized = CqmJson.Serialize(parsed.Query!, limits);
        Assert.True(CqmJson.Deserialize(serialized, limits).Succeeded, serialized);
    }
}
