using System.Globalization;
using System.Text.Json;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.Protocols.JsonApi;

/// <summary>Writes the compact result envelope (handoff §10) and the catalog documents (handoff §12).</summary>
internal static class JsonApiWriters
{
    public static void WriteEnvelope(Utf8JsonWriter writer, QueryResultEnvelope envelope, long catalogRevision)
    {
        writer.WriteStartObject();
        writer.WriteStartArray("columns");
        foreach (var column in envelope.Columns)
        {
            writer.WriteStartObject();
            writer.WriteString("name", column.Name);
            writer.WriteString("type", CanonicalScalarTypeNames.ToWireName(column.Type));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("rows");
        foreach (var row in envelope.Rows)
        {
            writer.WriteStartArray();
            for (var index = 0; index < row.Count; index++)
            {
                WriteValue(writer, row[index], envelope.Columns[index].Type);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteStartObject("page");
        writer.WriteNumber("limit", envelope.Page.Limit);
        writer.WriteNumber("offset", envelope.Page.Offset);
        if (envelope.Page.NextOffset is { } next)
        {
            writer.WriteNumber("nextOffset", next);
        }
        else
        {
            writer.WriteNull("nextOffset");
        }

        writer.WriteBoolean("truncated", envelope.Page.Truncated);
        writer.WriteEndObject();
        writer.WriteStartObject("metadata");
        writer.WriteNumber("durationMs", envelope.Metadata.DurationMs);
        writer.WriteString("catalogVersion", envelope.Metadata.CatalogVersion);
        writer.WriteNumber("catalogRevision", catalogRevision);
        if (envelope.Metadata.TotalCount is { } total)
        {
            writer.WriteNumber("totalCount", total);
        }
        else
        {
            writer.WriteNull("totalCount");
        }

        writer.WriteEndObject();
        writer.WriteStartArray("warnings");
        foreach (var warning in envelope.Warnings)
        {
            writer.WriteStringValue(warning);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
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
                writer.WriteStringValue(dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset offset:
                writer.WriteStringValue(offset.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
                break;
            case TimeSpan time:
                writer.WriteStringValue(time.ToString("c", CultureInfo.InvariantCulture));
                break;
            case Guid guid:
                writer.WriteStringValue(guid.ToString("D", CultureInfo.InvariantCulture));
                break;
            case byte[] bytes:
                writer.WriteStringValue(Convert.ToBase64String(bytes));
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    public static void WriteCatalog(Utf8JsonWriter writer, ICatalogSnapshot snapshot)
    {
        var catalog = snapshot.View.Catalog;
        writer.WriteStartObject();
        writer.WriteString("catalogVersion", catalog.CatalogVersion);
        writer.WriteNumber("catalogRevision", snapshot.RevisionId);
        writer.WriteString("provider", catalog.Provider);
        if (snapshot.View.PublicGuide is { } guide)
        {
            writer.WriteString("publicGuide", guide);
        }
        else
        {
            writer.WriteNull("publicGuide");
        }

        writer.WriteStartArray("entities");
        foreach (var entity in catalog.Entities.OrderBy(entity => entity.Physical.Identity.ToString(), StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("name", entity.Physical.Identity.ToString());
            writer.WriteString("kind", KindName(entity.Physical.Kind));
            writer.WriteString("displayName", entity.DisplayName);
            WriteOptionalString(writer, "description", entity.Description);
            writer.WriteNumber("fieldCount", entity.Fields.Count);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void WriteEntity(Utf8JsonWriter writer, ICatalogSnapshot snapshot, MergedEntity entity)
    {
        var keys = entity.EffectiveKeyFields.ToHashSet(StringComparer.Ordinal);
        writer.WriteStartObject();
        writer.WriteNumber("catalogRevision", snapshot.RevisionId);
        writer.WriteString("name", entity.Physical.Identity.ToString());
        writer.WriteString("kind", KindName(entity.Physical.Kind));
        writer.WriteString("displayName", entity.DisplayName);
        WriteOptionalString(writer, "description", entity.Description);
        WriteStringArray(writer, "aliases", entity.Aliases);
        WriteStringArray(writer, "keyFields", entity.EffectiveKeyFields);
        writer.WriteStartArray("fields");
        foreach (var field in entity.Fields.OrderBy(field => field.Physical.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("name", field.Physical.Name);
            writer.WriteString("type", CanonicalScalarTypeNames.ToWireName(field.Physical.CanonicalType));
            writer.WriteBoolean("nullable", field.Physical.IsNullable);
            writer.WriteBoolean("isKey", keys.Contains(field.Physical.Name));
            WriteOptionalString(writer, "displayName", field.DisplayName);
            WriteOptionalString(writer, "description", field.Description);
            WriteStringArray(writer, "aliases", field.Aliases);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("relationships");
        foreach (var relationship in entity.Relationships)
        {
            writer.WriteStartObject();
            writer.WriteString("name", relationship.Name);
            writer.WriteString("target", relationship.Target.ToString());
            writer.WriteStartArray("fields");
            foreach (var pair in relationship.FieldPairs)
            {
                writer.WriteStartObject();
                writer.WriteString("source", pair.SourceField);
                writer.WriteString("target", pair.TargetField);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            WriteOptionalString(writer, "description", relationship.Description);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static string KindName(CatalogObjectKind kind) => kind == CatalogObjectKind.View ? "view" : "table";

    private static void WriteOptionalString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteStringArray(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }
}
