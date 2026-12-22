using System.Globalization;
using System.Text.Json;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.Protocols.OData;

/// <summary>Writes OData JSON (minimal metadata) documents from CQM results.</summary>
internal static class ODataWriters
{
    public static void WriteServiceDocument(Utf8JsonWriter writer, ODataModel model, string baseUrl)
    {
        writer.WriteStartObject();
        writer.WriteString("@odata.context", $"{baseUrl}/odata/$metadata");
        writer.WriteStartArray("value");
        foreach (var set in model.Sets)
        {
            writer.WriteStartObject();
            writer.WriteString("name", set.Name);
            writer.WriteString("kind", "EntitySet");
            writer.WriteString("url", set.Name);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void WriteCollection(Utf8JsonWriter writer, ODataRequestPlan plan, QueryResultEnvelope envelope, int rowCount, string baseUrl, string? nextLink)
    {
        writer.WriteStartObject();
        writer.WriteString("@odata.context", Context(plan, baseUrl, entity: false));
        if (plan.IncludeCount && envelope.Metadata.TotalCount is { } total)
        {
            writer.WriteNumber("@odata.count", total);
        }

        writer.WriteStartArray("value");
        for (var index = 0; index < rowCount; index++)
        {
            WriteRow(writer, plan, envelope.Rows[index]);
        }

        writer.WriteEndArray();
        if (nextLink is not null)
        {
            writer.WriteString("@odata.nextLink", nextLink);
        }

        writer.WriteEndObject();
    }

    public static void WriteEntity(Utf8JsonWriter writer, ODataRequestPlan plan, IReadOnlyList<object?> row, string baseUrl)
    {
        writer.WriteStartObject();
        writer.WriteString("@odata.context", Context(plan, baseUrl, entity: true));
        WriteProperties(writer, plan, row);
        writer.WriteEndObject();
    }

    private static void WriteRow(Utf8JsonWriter writer, ODataRequestPlan plan, IReadOnlyList<object?> row)
    {
        writer.WriteStartObject();
        WriteProperties(writer, plan, row);
        writer.WriteEndObject();
    }

    private static void WriteProperties(Utf8JsonWriter writer, ODataRequestPlan plan, IReadOnlyList<object?> row)
    {
        for (var index = 0; index < plan.Selected.Count; index++)
        {
            writer.WritePropertyName(plan.Selected[index].Name);
            WriteValue(writer, row[index], plan.Selected[index].Type);
        }
    }

    private static string Context(ODataRequestPlan plan, string baseUrl, bool entity)
    {
        var select = plan.IsProjection ? "(" + string.Join(',', plan.Selected.Select(static property => property.Name)) + ")" : string.Empty;
        return $"{baseUrl}/odata/$metadata#{plan.Set!.Name}{select}{(entity ? "/$entity" : string.Empty)}";
    }

    public static void WriteValue(Utf8JsonWriter writer, object? value, CanonicalScalarType type)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                break;
            case short or int or long or byte:
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case double number when double.IsFinite(number):
                writer.WriteNumberValue(number);
                break;
            case float number when float.IsFinite(number):
                writer.WriteNumberValue(number);
                break;
            case double or float:
                writer.WriteNullValue();
                break;
            case DateTime dateTime when type == CanonicalScalarType.Date:
                writer.WriteStringValue(dateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                break;
            case DateTime dateTime:
                // OData has no zone-less timestamp: a CQM datetime is published as Edm.DateTimeOffset in UTC (ADR 0026).
                writer.WriteStringValue(dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset offset:
                writer.WriteStringValue(offset.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
                break;
            case TimeSpan time:
                writer.WriteStringValue(new TimeOnly(time.Ticks).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
                break;
            case Guid guid:
                writer.WriteStringValue(guid.ToString("D", CultureInfo.InvariantCulture));
                break;
            case byte[] bytes:
                writer.WriteStringValue(Base64Url(bytes));
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Builds absolute links that stay on the configured public origin.</summary>
internal static class ODataUrls
{
    /// <summary>
    /// The URL of the next page: the original path and query with <c>$skip</c> advanced, <c>$top</c> reduced to what is
    /// left and every other option preserved byte for byte.
    /// </summary>
    public static string NextLink(string baseUrl, string rawPath, string rawQuery, int nextSkip, long? remainingTop)
    {
        var parts = new List<string>();
        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var name = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
            if (name is "$skip" or "$top")
            {
                continue;
            }

            parts.Add(pair);
        }

        parts.Add("$skip=" + nextSkip.ToString(CultureInfo.InvariantCulture));
        if (remainingTop is { } top)
        {
            parts.Add("$top=" + top.ToString(CultureInfo.InvariantCulture));
        }

        return $"{baseUrl}{rawPath}?{string.Join('&', parts)}";
    }
}
