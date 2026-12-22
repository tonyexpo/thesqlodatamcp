using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.Protocols.JsonApi;
using TheSqlODataMcp.Protocols.OData;

namespace TheSqlODataMcp.Protocols.Mcp;

/// <summary>
/// Executes the MCP tools (ADR 0027). Every tool resolves metadata through the <see cref="ICatalogSnapshot"/> the host
/// supplies and every query runs through the shared <see cref="IQueryEngine"/>; there is no other path to the source.
/// Failures the caller can act on are tool errors (<c>isError</c>) so the model sees them; only an unknown tool is a
/// protocol error. Results carry structured content that conforms to the tool's output schema plus the same JSON as text.
/// </summary>
internal static class McpToolHandlers
{
    private const string LoggerCategory = "TheSqlODataMcp.Protocols.Mcp";
    private const int MaxReportedErrors = JsonApiProblems.MaxReportedErrors;

    private static readonly ODataModelCache ODataModels = new();

    public static ValueTask<ListToolsResult> ListAsync(RequestContext<ListToolsRequestParams> context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ListToolsResult { Tools = [.. McpToolCatalog.Tools] });

    public static async ValueTask<CallToolResult> CallAsync(RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken)
    {
        var name = context.Params?.Name ?? string.Empty;
        if (!McpToolCatalog.Names.Contains(name, StringComparer.Ordinal))
        {
            throw new McpProtocolException($"Unknown tool: '{Truncate(name)}'.", McpErrorCode.InvalidParams);
        }

        var services = context.Services ?? throw new InvalidOperationException("The MCP request has no service provider.");
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory);

        try
        {
            var options = services.GetRequiredService<McpAdapterOptions>();
            var snapshot = services.GetRequiredService<IApiSnapshotProvider>().Current;
            if (snapshot is null)
            {
                return Error("gateway.notReady", "The gateway has no active catalog yet; retry shortly.", retryable: true);
            }

            var arguments = context.Params?.Arguments;
            return name switch
            {
                McpToolCatalog.GetReportingGuide => Guide(arguments, snapshot, services),
                McpToolCatalog.SearchCatalog => Search(arguments, snapshot, options),
                McpToolCatalog.DescribeEntities => Describe(arguments, snapshot, options),
                McpToolCatalog.GetQueryCapabilities => Capabilities(arguments, snapshot, options),
                _ => await QueryAsync(name, arguments, snapshot, services, options, logger, cancellationToken).ConfigureAwait(false),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not McpProtocolException)
        {
            McpLog.Unhandled(logger, name, ex.GetType().Name);
            return Error("server.error", "The request could not be processed.", retryable: false);
        }
    }

    // ---------- catalog tools ----------

    private static CallToolResult Guide(IDictionary<string, JsonElement>? arguments, ICatalogSnapshot snapshot, IServiceProvider services)
    {
        if (RejectUnknown(arguments, []) is { } refusal)
        {
            return refusal;
        }

        // Closures capture strings, never the merged catalog: adapters see the catalog only through the read view.
        var catalogVersion = snapshot.View.Catalog.CatalogVersion;
        var provider = snapshot.View.Catalog.Provider;
        var guide = snapshot.View.PublicGuide;
        var now = services.GetService<TimeProvider>()?.GetUtcNow() ?? DateTimeOffset.UtcNow;
        return Structured(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("configured", guide is not null);
            writer.WriteString("format", "markdown");
            WriteNullable(writer, "guide", guide);
            writer.WriteString("catalogVersion", catalogVersion);
            writer.WriteNumber("catalogRevision", snapshot.RevisionId);
            writer.WriteString("provider", provider);
            writer.WriteString("generatedAt", now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        });
    }

    private static CallToolResult Search(IDictionary<string, JsonElement>? arguments, ICatalogSnapshot snapshot, McpAdapterOptions options)
    {
        if (RejectUnknown(arguments, ["query", "limit"]) is { } refusal)
        {
            return refusal;
        }

        if (!TryString(arguments, "query", required: true, minLength: 1, maxLength: 200, out var query, out var queryError))
        {
            return queryError!;
        }

        var limit = 20;
        if (arguments is not null && arguments.TryGetValue("limit", out var limitElement))
        {
            if (limitElement.ValueKind != JsonValueKind.Number || !limitElement.TryGetInt32(out limit) || limit < 1 || limit > options.MaxSearchResults)
            {
                return Invalid("$.limit", $"limit must be an integer from 1 to {options.MaxSearchResults}.");
            }
        }

        // One extra match tells whether the list was cut, without a second pass over the catalog.
        var matches = snapshot.View.Search(query!, limit + 1);
        var truncated = matches.Count > limit;
        return Structured(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("catalogRevision", snapshot.RevisionId);
            writer.WriteString("query", query);
            writer.WriteStartArray("matches");
            foreach (var match in matches.Take(limit).Where(static match => match.Entity is not null))
            {
                writer.WriteStartObject();
                writer.WriteString("kind", JsonNamingPolicy.CamelCase.ConvertName(match.Kind.ToString()));
                writer.WriteString("entity", match.Entity!.Physical.Identity.ToString());
                WriteNullable(writer, "field", match.Field?.Physical.Name);
                WriteNullable(writer, "relationship", match.Relationship?.Name);
                writer.WriteString("text", match.MatchedText);
                writer.WriteNumber("score", match.Score);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("truncated", truncated);
            writer.WriteEndObject();
        });
    }

    private static CallToolResult Describe(IDictionary<string, JsonElement>? arguments, ICatalogSnapshot snapshot, McpAdapterOptions options)
    {
        if (RejectUnknown(arguments, ["entities"]) is { } refusal)
        {
            return refusal;
        }

        if (arguments is null || !arguments.TryGetValue("entities", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return Invalid("$.entities", "entities must be an array of 1 to 20 entity names.");
        }

        var requested = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: >= 3 and <= 512 } text)
            {
                return Invalid("$.entities", "Every entity name must be a string such as sales.Invoices.");
            }

            requested.Add(text);
        }

        if (requested.Count is < 1 or > 20)
        {
            return Invalid("$.entities", "entities must contain 1 to 20 names.");
        }

        if (requested.Distinct(StringComparer.Ordinal).Count() != requested.Count)
        {
            return Invalid("$.entities", "entities must not repeat a name.");
        }

        var odata = options.ODataEnabled ? ODataModels.Get(snapshot) : null;
        var found = new List<(string Name, MergedEntity Entity)>();
        var missing = new List<string>();
        foreach (var name in requested)
        {
            var entity = Resolve(snapshot, name);
            if (entity is null)
            {
                missing.Add(name);
            }
            else
            {
                found.Add((name, entity));
            }
        }

        return Structured(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("catalogRevision", snapshot.RevisionId);
            writer.WriteStartArray("entities");
            foreach (var (_, entity) in found)
            {
                WriteEntity(writer, entity, odata);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("notFound");
            foreach (var name in missing)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    private static MergedEntity? Resolve(ICatalogSnapshot snapshot, string name)
    {
        var separator = name.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator >= name.Length - 1 || string.IsNullOrWhiteSpace(name[..separator]) || string.IsNullOrWhiteSpace(name[(separator + 1)..]))
        {
            return null;
        }

        // Hidden and absent entities are indistinguishable on purpose.
        return snapshot.View.FindEntity(new PhysicalObjectIdentity(name[..separator], name[(separator + 1)..]));
    }

    private static void WriteEntity(Utf8JsonWriter writer, MergedEntity entity, ODataModel? odata)
    {
        var keys = entity.EffectiveKeyFields.ToHashSet(StringComparer.Ordinal);
        writer.WriteStartObject();
        writer.WriteString("name", entity.Physical.Identity.ToString());
        writer.WriteString("kind", entity.Physical.Kind == CatalogObjectKind.View ? "view" : "table");
        writer.WriteString("displayName", entity.DisplayName);
        WriteNullable(writer, "description", entity.Description);
        WriteStrings(writer, "aliases", entity.Aliases);
        WriteStrings(writer, "keyFields", entity.EffectiveKeyFields);

        string? entitySet = null;
        string? reason = null;
        if (odata is null)
        {
            reason = "odata.featureDisabled";
        }
        else if (odata.Sets.FirstOrDefault(set => string.Equals(set.Identity, entity.Physical.Identity.ToString(), StringComparison.Ordinal)) is { } set)
        {
            entitySet = set.Name;
        }
        else
        {
            reason = odata.Skipped.FirstOrDefault(skipped => skipped.Field is null && string.Equals(skipped.Entity, entity.Physical.Identity.ToString(), StringComparison.Ordinal))?.Reason ?? "odata.unavailable";
        }

        writer.WriteStartObject("odata");
        writer.WriteBoolean("available", entitySet is not null);
        WriteNullable(writer, "entitySet", entitySet);
        WriteNullable(writer, "reason", reason);
        writer.WriteEndObject();

        writer.WriteStartArray("fields");
        foreach (var field in entity.Fields.OrderBy(static field => field.Physical.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("name", field.Physical.Name);
            writer.WriteString("type", CanonicalScalarTypeNames.ToWireName(field.Physical.CanonicalType));
            writer.WriteStartObject("providerType");
            writer.WriteString("name", field.Physical.ProviderType.Name);
            WriteNullable(writer, "length", field.Physical.ProviderType.Length);
            WriteNullable(writer, "precision", field.Physical.ProviderType.Precision);
            WriteNullable(writer, "scale", field.Physical.ProviderType.Scale);
            writer.WriteEndObject();
            writer.WriteBoolean("nullable", field.Physical.IsNullable);
            writer.WriteBoolean("isKey", keys.Contains(field.Physical.Name));
            WriteNullable(writer, "displayName", field.DisplayName);
            WriteNullable(writer, "description", field.Description);
            WriteStrings(writer, "aliases", field.Aliases);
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
            WriteNullable(writer, "description", relationship.Description);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static CallToolResult Capabilities(IDictionary<string, JsonElement>? arguments, ICatalogSnapshot snapshot, McpAdapterOptions options)
    {
        if (RejectUnknown(arguments, []) is { } refusal)
        {
            return refusal;
        }

        var limits = options.Limits;
        var providerName = snapshot.View.Catalog.Provider;
        return Structured(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("provider", providerName);
            writer.WriteString("cqmVersion", CqmVersions.V1);
            writer.WriteNumber("catalogRevision", snapshot.RevisionId);
            WriteStrings(writer, "operators", CqmCapabilities.Operators.Select(static value => JsonNamingPolicy.CamelCase.ConvertName(value.ToString())));
            WriteStrings(writer, "functions", CqmCapabilities.Functions.Select(static value => JsonNamingPolicy.CamelCase.ConvertName(value.ToString())));
            WriteStrings(writer, "aggregates", CqmCapabilities.Aggregates.Select(static value => JsonNamingPolicy.CamelCase.ConvertName(value.ToString())));
            WriteStrings(writer, "scalarTypes", CqmCapabilities.ScalarTypes);
            WriteStrings(writer, "joinTypes", CqmCapabilities.JoinTypes);
            WriteStrings(writer, "paginationModes", CqmCapabilities.PaginationModes);
            writer.WriteStartObject("limits");
            writer.WriteNumber("maxRows", options.QueryLimits.MaxRows);
            writer.WriteNumber("maxPageSize", limits.MaxPageSize);
            writer.WriteNumber("maxSelectItems", limits.MaxSelectItems);
            writer.WriteNumber("maxJoins", limits.MaxJoins);
            writer.WriteNumber("maxGroupByFields", limits.MaxGroupByFields);
            writer.WriteNumber("maxAggregates", limits.MaxAggregates);
            writer.WriteNumber("maxOrderByFields", limits.MaxOrderByFields);
            writer.WriteNumber("maxArguments", limits.MaxArguments);
            writer.WriteNumber("maxExpressionDepth", limits.MaxExpressionDepth);
            writer.WriteNumber("maxRequestBytes", limits.MaxBytes);
            writer.WriteEndObject();
            writer.WriteStartObject("tools");
            writer.WriteString("queryData", "Entity queries: select, where, joins, calculated columns, orderBy, page. No aggregates, groupBy or having.");
            writer.WriteString("aggregateData", "Analytical queries: aggregates, groupBy, having, joins, where, orderBy, page.");
            writer.WriteEndObject();
            writer.WriteEndObject();
        });
    }

    // ---------- query tools ----------

    private static async Task<CallToolResult> QueryAsync(
        string tool,
        IDictionary<string, JsonElement>? arguments,
        ICatalogSnapshot snapshot,
        IServiceProvider services,
        McpAdapterOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var text = JsonSerializer.Serialize(arguments ?? new Dictionary<string, JsonElement>());
        var parsed = CqmJson.Deserialize(text, options.Limits);
        if (!parsed.Succeeded)
        {
            McpLog.ToolRejected(logger, tool, "parse", parsed.Errors[0].Code, parsed.Errors.Count, snapshot.RevisionId);
            if (tool == McpToolCatalog.ValidateQuery)
            {
                return ValidationResult(snapshot, null, null, [], [], parsed.Errors);
            }

            return Rejected(parsed.Errors);
        }

        var query = parsed.Query!;
        var engine = services.GetRequiredService<IQueryEngine>();
        var validation = engine.Validate(query, snapshot, options.QueryLimits);
        var entities = Entities(query);

        if (tool == McpToolCatalog.ValidateQuery)
        {
            if (!validation.Succeeded)
            {
                McpLog.ToolRejected(logger, tool, "validation", validation.Errors[0].Code, validation.Errors.Count, snapshot.RevisionId);
            }

            return ValidationResult(snapshot, validation.Class, entities, validation.Columns, validation.Errors, parsed.Errors);
        }

        if (!validation.Succeeded)
        {
            McpLog.ToolRejected(logger, tool, "validation", validation.Errors[0].Code, validation.Errors.Count, snapshot.RevisionId);
            return Rejected(validation.Errors);
        }

        var queryClass = validation.Class!.Value;
        var expected = tool == McpToolCatalog.AggregateData ? QueryClass.Analytical : QueryClass.Entity;
        if (queryClass != expected)
        {
            McpLog.ToolRejected(logger, tool, "validation", "mcp.wrongTool", 1, snapshot.RevisionId);
            return Error(
                "mcp.wrongTool",
                queryClass == QueryClass.Analytical
                    ? "This query groups or aggregates; run it with aggregate_data."
                    : "This query has no grouping or aggregates; run it with query_data.",
                retryable: false);
        }

        var stopwatch = Stopwatch.StartNew();
        var result = await engine.ExecuteAsync(query, snapshot, options.QueryLimits, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();
        var className = queryClass == QueryClass.Analytical ? "analytical" : "entity";
        if (!result.Succeeded)
        {
            var first = result.Errors[0];
            var category = JsonApiEndpoints.Categorize(first.Code);
            if (category == "execution")
            {
                McpLog.ToolFailed(logger, tool, category, first.Code, snapshot.RevisionId);
            }
            else
            {
                McpLog.ToolRejected(logger, tool, category, first.Code, result.Errors.Count, snapshot.RevisionId);
            }

            return Rejected(result.Errors);
        }

        var envelope = result.Result!;
        McpLog.ToolCompleted(logger, tool, className, envelope.Rows.Count, envelope.Metadata.DurationMs, snapshot.RevisionId);
        return Structured(writer => JsonApiWriters.WriteEnvelope(writer, envelope, snapshot.RevisionId));
    }

    private static string[] Entities(CqmQuery query) =>
        [query.From.Entity, .. query.Joins.Select(static join => join.Source.Entity)];

    private static CallToolResult ValidationResult(
        ICatalogSnapshot snapshot,
        QueryClass? queryClass,
        IReadOnlyList<string>? entities,
        IReadOnlyList<QueryResultColumn> columns,
        IReadOnlyList<CqmValidationError> errors,
        IReadOnlyList<CqmValidationError> parseErrors)
    {
        var all = parseErrors.Count > 0 ? parseErrors : errors;
        var valid = all.Count == 0 && queryClass is not null;
        return Structured(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("valid", valid);
            if (valid)
            {
                writer.WriteString("queryClass", queryClass == QueryClass.Analytical ? "analytical" : "entity");
            }
            else
            {
                writer.WriteNull("queryClass");
            }

            writer.WriteNumber("catalogRevision", snapshot.RevisionId);
            WriteStrings(writer, "entities", entities ?? []);
            writer.WriteStartArray("columns");
            if (valid)
            {
                foreach (var column in columns)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", column.Name);
                    writer.WriteString("type", CanonicalScalarTypeNames.ToWireName(column.Type));
                    writer.WriteEndObject();
                }
            }

            writer.WriteEndArray();
            writer.WriteStartArray("errors");
            foreach (var error in all.Take(MaxReportedErrors))
            {
                writer.WriteStartObject();
                writer.WriteString("path", error.Path);
                writer.WriteString("code", error.Code);
                writer.WriteString("message", JsonApiProblems.Sanitize(error));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("warnings");
            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    // ---------- arguments ----------

    private static CallToolResult? RejectUnknown(IDictionary<string, JsonElement>? arguments, string[] allowed)
    {
        if (arguments is null)
        {
            return null;
        }

        foreach (var key in arguments.Keys)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                return Invalid("$." + Truncate(key), "Unknown argument.");
            }
        }

        return null;
    }

    private static bool TryString(
        IDictionary<string, JsonElement>? arguments,
        string name,
        bool required,
        int minLength,
        int maxLength,
        out string? value,
        out CallToolResult? error)
    {
        value = null;
        error = null;
        if (arguments is null || !arguments.TryGetValue(name, out var element))
        {
            if (required)
            {
                error = Invalid("$." + name, $"{name} is required.");
                return false;
            }

            return true;
        }

        if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } text || text.Trim().Length < minLength || text.Length > maxLength)
        {
            error = Invalid("$." + name, $"{name} must be a string of {minLength} to {maxLength} characters.");
            return false;
        }

        value = text;
        return true;
    }

    // ---------- results ----------

    private static CallToolResult Structured(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        var json = System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        using var document = JsonDocument.Parse(json);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = json }],
            StructuredContent = document.RootElement.Clone(),
            IsError = false,
        };
    }

    private static CallToolResult Rejected(IReadOnlyList<CqmValidationError> errors)
    {
        var first = errors[0];
        // Schema drift needs an administrator to refresh the catalog: retrying the same call cannot help.
        var retryable = JsonApiProblems.StatusFor(first.Code) is 503 or 504 && first.Code != "execution.sourceSchemaChanged";
        return Error(first.Code, JsonApiProblems.Sanitize(first), retryable, errors);
    }

    private static CallToolResult Invalid(string path, string message) =>
        Error("mcp.invalidArguments", message, retryable: false, [new CqmValidationError("mcp.invalidArguments", path, message)]);

    private static CallToolResult Error(string code, string message, bool retryable, IReadOnlyList<CqmValidationError>? errors = null)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("error");
            writer.WriteString("code", code);
            writer.WriteString("message", message);
            writer.WriteBoolean("retryable", retryable);
            writer.WriteStartArray("errors");
            foreach (var error in (errors ?? []).Take(MaxReportedErrors))
            {
                writer.WriteStartObject();
                writer.WriteString("path", error.Path);
                writer.WriteString("code", error.Code);
                writer.WriteString("message", JsonApiProblems.Sanitize(error));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteNumber("totalErrors", errors?.Count ?? 0);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length) }],
            IsError = true,
        };
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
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

    private static void WriteNullable(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteStrings(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    private static string Truncate(string text)
    {
        // Caller-controlled text that reaches an exception message (and so a log line): bounded, and with control
        // characters (CR/LF/escape) replaced so it cannot forge log entries.
        var bounded = text.Length <= 64 ? text : text[..64];
        return string.Create(bounded.Length, bounded, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                var current = source[index];
                if (char.IsHighSurrogate(current) && index + 1 < source.Length && char.IsLowSurrogate(source[index + 1]))
                {
                    // A whole pair stays; a pair cut by the bound, or any lone surrogate, would make the JSON writer throw.
                    span[index] = current;
                    span[index + 1] = source[index + 1];
                    index++;
                    continue;
                }

                span[index] = char.IsControl(current) ? ' ' : char.IsSurrogate(current) ? '\uFFFD' : current;
            }
        });
    }
}
