using System.Globalization;
using Microsoft.OData;
using Microsoft.OData.UriParser;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.Protocols.JsonApi;

namespace TheSqlODataMcp.Protocols.OData;

/// <summary>Settings the host supplies to the OData adapter (ADR 0026).</summary>
public sealed record ODataOptions
{
    /// <summary>Rows per server-driven page. The adapter reads one extra row to know whether a next page exists.</summary>
    public int PageSize { get; init; } = 1000;

    /// <summary>The longest raw request target (path plus query) the adapter parses.</summary>
    public int MaxTargetLength { get; init; } = 8192;

    /// <summary>Binding limits (rows, aggregates, structural widths).</summary>
    public CqmQueryLimits QueryLimits { get; init; } = CqmQueryLimits.Default;

    /// <summary>The authorization policy every OData route requires.</summary>
    public string AuthorizationPolicy { get; init; } = "GatewayApi";

    /// <summary>The public base URL used for absolute context and next links; null falls back to the request's own scheme and host.</summary>
    public Uri? PublicBaseUrl { get; init; }
}

internal enum ODataRequestKind
{
    ServiceDocument,
    Metadata,
    Collection,
    Entity,
    Count,
}

/// <summary>A fully validated OData read request, ready for execution.</summary>
internal sealed class ODataRequestPlan
{
    public ODataRequestKind Kind { get; init; }

    public ODataEntitySet? Set { get; init; }

    public CqmQuery? Query { get; init; }

    /// <summary>The properties returned, in entity-type order.</summary>
    public IReadOnlyList<ODataModelProperty> Selected { get; init; } = [];

    public bool IsProjection { get; init; }

    public bool IncludeCount { get; init; }

    /// <summary>Rows the page may return (the query asks for one more to detect the next page).</summary>
    public int PageRows { get; init; }

    public int Offset { get; init; }

    /// <summary>The remaining <c>$top</c> allowance beyond this page, or null when <c>$top</c> was not given.</summary>
    public long? Top { get; init; }
}

/// <summary>Parses a raw request target against the runtime EDM and translates it to a CQM query.</summary>
internal static class ODataPlanner
{
    private const string SyntheticRoot = "http://odata.invalid/odata/";
    private const string KeyAlias = "t";

    private static readonly HashSet<string> NoOptions = new(StringComparer.Ordinal);

    private static readonly HashSet<string> SupportedOptions = new(StringComparer.Ordinal)
    {
        "$select", "$filter", "$orderby", "$top", "$skip", "$count", "$format",
    };

    /// <summary>Supported options that must carry a non-blank value; an empty or absent value is an error, never "no option".</summary>
    private static readonly HashSet<string> ValueRequiredOptions = new(StringComparer.Ordinal)
    {
        "$select", "$filter", "$orderby", "$top", "$skip", "$count",
    };

    private static readonly HashSet<string> KnownUnsupportedOptions = new(StringComparer.Ordinal)
    {
        "$expand", "$search", "$apply", "$compute", "$levels", "$id", "$deltatoken", "$skiptoken", "$schemaversion", "$index", "$entity",
    };

    public static ODataRequestPlan Plan(ODataModel model, string rawRelativeTarget, ODataOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(rawRelativeTarget);

        if (rawRelativeTarget.Length > options.MaxTargetLength)
        {
            throw new ODataRequestException(414, ODataErrorCodes.UriTooLong, "The request target is too long.");
        }

        var queryStart = rawRelativeTarget.IndexOf('?', StringComparison.Ordinal);
        var rawPath = queryStart < 0 ? rawRelativeTarget : rawRelativeTarget[..queryStart];
        var rawQuery = queryStart < 0 ? string.Empty : rawRelativeTarget[(queryStart + 1)..];

        var trimmedPath = rawPath.Trim('/');
        if (trimmedPath.Length == 0)
        {
            RejectOptions(rawQuery, allowed: NoOptions, pathName: "service document");
            return new ODataRequestPlan { Kind = ODataRequestKind.ServiceDocument };
        }

        if (string.Equals(trimmedPath, "$metadata", StringComparison.Ordinal))
        {
            RejectOptions(rawQuery, allowed: NoOptions, pathName: "$metadata");
            return new ODataRequestPlan { Kind = ODataRequestKind.Metadata };
        }

        var query = ParseQuery(rawQuery);
        var parser = CreateParser(model, trimmedPath, rawQuery);
        var segments = ParsePath(parser);

        ODataEntitySet set;
        var kind = ODataRequestKind.Collection;
        KeySegment? key = null;
        switch (segments.Count)
        {
            case 1 when segments[0] is EntitySetSegment single:
                set = ResolveSet(model, single);
                break;
            case 2 when segments[0] is EntitySetSegment first && segments[1] is KeySegment keySegment:
                set = ResolveSet(model, first);
                key = keySegment;
                kind = ODataRequestKind.Entity;
                break;
            case 2 when segments[0] is EntitySetSegment counted && segments[1] is CountSegment:
                set = ResolveSet(model, counted);
                kind = ODataRequestKind.Count;
                break;
            default:
                throw new ODataRequestException(501, ODataErrorCodes.NotImplemented, "The resource path is outside the v1 profile (entity sets, entity keys and $count).");
        }

        var allowed = kind switch
        {
            ODataRequestKind.Collection => SupportedOptions,
            ODataRequestKind.Entity => new HashSet<string>(["$select", "$format"], StringComparer.Ordinal),
            _ => new HashSet<string>(["$filter", "$format"], StringComparer.Ordinal),
        };
        RejectOptions(rawQuery, allowed, kind.ToString());

        var translator = new ODataExpressionTranslator(set, KeyAlias);
        var selected = kind == ODataRequestKind.Count ? [] : Selection(parser, set, query);

        CqmExpression? where = null;
        if (key is not null)
        {
            where = KeyFilter(set, key);
        }
        else if (query.ContainsKey("$filter"))
        {
            where = Translate(() => parser.ParseFilter() is { } filter ? translator.TranslateFilter(filter.Expression) : throw Invalid("$filter"), "$filter");
        }

        var orderBy = new List<CqmOrderBy>();
        if (kind == ODataRequestKind.Collection && query.ContainsKey("$orderby"))
        {
            var clause = Translate(() => parser.ParseOrderBy() ?? throw Invalid("$orderby"), "$orderby");
            for (var current = clause; current is not null; current = current.ThenBy)
            {
                var expression = Translate(() => translator.Translate(current.Expression), "$orderby");
                orderBy.Add(new CqmOrderBy(expression, current.Direction == OrderByDirection.Descending ? CqmSortDirection.Desc : CqmSortDirection.Asc));
            }
        }

        // The key is the stable tie-breaker so every page of a server-driven read is deterministic.
        var ordered = orderBy
            .Select(static item => (item.Expression as CqmFieldExpression)?.Field)
            .Where(static field => field is not null)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var property in set.Key)
        {
            var field = translator.Field(property);
            if (!ordered.Contains(field.Field))
            {
                orderBy.Add(new CqmOrderBy(field, CqmSortDirection.Asc));
            }
        }

        long? top = null;
        var skip = 0;
        var includeCount = false;
        if (kind == ODataRequestKind.Collection)
        {
            if (query.ContainsKey("$top"))
            {
                top = Translate(() => parser.ParseTop(), "$top") ?? throw Invalid("$top");
            }

            if (query.ContainsKey("$skip"))
            {
                var parsedSkip = Translate(() => parser.ParseSkip(), "$skip") ?? throw Invalid("$skip");
                if (parsedSkip > int.MaxValue - options.PageSize - 1)
                {
                    throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, "The $skip value is too large.", "$skip");
                }

                skip = (int)parsedSkip;
            }

            if (query.ContainsKey("$count"))
            {
                includeCount = Translate(() => parser.ParseCount() ?? throw Invalid("$count"), "$count");
            }
        }

        var pageSize = Math.Min(options.PageSize, options.QueryLimits.MaxRows - 1);
        if (pageSize < 1)
        {
            throw new ODataRequestException(500, ODataErrorCodes.Server, "The configured row budget leaves no room for a page.");
        }

        var pageRows = kind switch
        {
            ODataRequestKind.Entity => 1,
            ODataRequestKind.Count => 1,
            _ => top is { } requested ? (int)Math.Min(requested, pageSize) : pageSize,
        };

        var select = (kind == ODataRequestKind.Count ? set.Key.Take(1) : selected)
            .Select((property, index) => new CqmSelectItem(translator.Field(property), "c" + index.ToString(CultureInfo.InvariantCulture)))
            .ToArray();

        var cqm = new CqmQuery(
            new CqmEntitySource(set.Identity, KeyAlias),
            new CqmPage(pageRows == 0 ? 1 : pageRows + (kind == ODataRequestKind.Collection ? 1 : 0), skip),
            select: select,
            where: where,
            orderBy: orderBy,
            includeTotalCount: includeCount || kind == ODataRequestKind.Count);

        return new ODataRequestPlan
        {
            Kind = kind,
            Set = set,
            Query = Canonicalize(cqm, options),
            Selected = selected,
            IsProjection = selected.Count != set.Properties.Count,
            IncludeCount = includeCount,
            PageRows = pageRows,
            Offset = skip,
            Top = top,
        };
    }

    private static IReadOnlyList<ODataModelProperty> Selection(ODataUriParser parser, ODataEntitySet set, Dictionary<string, string> query)
    {
        if (!query.ContainsKey("$select"))
        {
            return set.Properties;
        }

        var clause = Translate(() => parser.ParseSelectAndExpand() ?? throw Invalid("$select"), "$select");
        if (clause.AllSelected)
        {
            return set.Properties;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in clause.SelectedItems)
        {
            switch (item)
            {
                case PathSelectItem { SelectedPath: { } path } when path.Count == 1 && path.FirstSegment is PropertySegment property:
                    names.Add(property.Property.Name);
                    break;
                case WildcardSelectItem:
                    return set.Properties;
                default:
                    throw new ODataRequestException(501, ODataErrorCodes.UnsupportedQueryOption, "Only structural properties may be selected.", "$select");
            }
        }

        var selected = set.Properties.Where(property => names.Contains(property.Name)).ToArray();
        return selected.Length == 0 ? throw Invalid("$select") : selected;
    }

    /// <summary>
    /// The adapter builds its query as an object graph, which skips the structural budgets the JSON adapter gets from
    /// <see cref="CqmJson.Deserialize(string, CqmLimits)"/> (arguments, widths, depth). Round-tripping through the same
    /// serializer and strict parser makes OData run exactly what the JSON contract would accept, and nothing else.
    /// </summary>
    private static CqmQuery Canonicalize(CqmQuery query, ODataOptions options)
    {
        string json;
        try
        {
            json = CqmJson.Serialize(query, options.QueryLimits.Structural);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, "The query exceeds the configured limits.");
        }

        var parsed = CqmJson.Deserialize(json, options.QueryLimits.Structural);
        if (!parsed.Succeeded)
        {
            var first = parsed.Errors[0];
            throw new ODataRequestException(400, first.Code, JsonApiProblems.Sanitize(first));
        }

        return parsed.Query!;
    }

    private static CqmExpression KeyFilter(ODataEntitySet set, KeySegment key)
    {
        var translator = new ODataExpressionTranslator(set, KeyAlias);
        var terms = new List<CqmExpression>();
        foreach (var pair in key.Keys)
        {
            var property = set.Properties.FirstOrDefault(candidate => candidate.IsKey && string.Equals(candidate.Name, pair.Key, StringComparison.Ordinal))
                ?? throw new ODataRequestException(404, ODataErrorCodes.NotFound, "The entity key does not match the entity type.");
            if (pair.Value is null)
            {
                throw new ODataRequestException(400, ODataErrorCodes.BadRequest, "A key value cannot be null.");
            }

            terms.Add(new CqmOperatorExpression(CqmOperator.Eq, [translator.Field(property), ODataLiterals.FromClr(pair.Value, property.Type)]));
        }

        return terms.Count == 1 ? terms[0] : new CqmOperatorExpression(CqmOperator.And, terms);
    }

    private static ODataEntitySet ResolveSet(ODataModel model, EntitySetSegment segment) =>
        model.Find(segment.EntitySet.Name) ?? throw new ODataRequestException(404, ODataErrorCodes.NotFound, "The resource does not exist.");

    private static List<ODataPathSegment> ParsePath(ODataUriParser parser)
    {
        try
        {
            return parser.ParsePath().ToList();
        }
        catch (ODataUnrecognizedPathException)
        {
            throw new ODataRequestException(404, ODataErrorCodes.NotFound, "The resource does not exist.");
        }
        catch (ODataException)
        {
            throw new ODataRequestException(400, ODataErrorCodes.BadRequest, "The resource path is not valid.");
        }
    }

    private static ODataUriParser CreateParser(ODataModel model, string trimmedPath, string rawQuery)
    {
        Uri full;
        try
        {
            var target = rawQuery.Length == 0 ? trimmedPath : trimmedPath + "?" + rawQuery;
            full = new Uri(new Uri(SyntheticRoot, UriKind.Absolute), new Uri(target, UriKind.Relative));
        }
        catch (UriFormatException)
        {
            throw new ODataRequestException(400, ODataErrorCodes.BadRequest, "The request target is not a valid URI.");
        }

        var parser = new ODataUriParser(model.Edm, new Uri(SyntheticRoot, UriKind.Absolute), full)
        {
            UrlKeyDelimiter = ODataUrlKeyDelimiter.Parentheses,
        };
        return parser;
    }

    private static Dictionary<string, string> ParseQuery(string rawQuery)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var name = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
            if (!name.StartsWith('$'))
            {
                continue;
            }

            var rawValue = equals < 0 ? string.Empty : pair[(equals + 1)..];
            if (ValueRequiredOptions.Contains(name) && (equals < 0 || IsBlankQueryValue(rawValue)))
            {
                throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, $"The {name} query option requires a value.", name);
            }

            if (!result.TryAdd(name, rawValue))
            {
                throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, "A system query option may appear only once.", name.Length <= 20 ? name : null);
            }
        }

        return result;
    }

    /// <summary>
    /// OData's parser treats a plus sign as a space in query option values, so a value made only of plus
    /// signs, percent-encoded spaces or decoded plus signs is blank too ($select=+ must not select every field).
    /// </summary>
    private static bool IsBlankQueryValue(string rawValue)
    {
        var decoded = Uri.UnescapeDataString(rawValue).Replace('+', ' ');
        return string.IsNullOrWhiteSpace(decoded);
    }

    private static void RejectOptions(string rawQuery, HashSet<string> allowed, string pathName)
    {
        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var name = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
            if (!name.StartsWith('$'))
            {
                continue;
            }

            if (allowed.Contains(name))
            {
                if (string.Equals(name, "$format", StringComparison.Ordinal))
                {
                    var value = Uri.UnescapeDataString(equals < 0 ? string.Empty : pair[(equals + 1)..]);
                    if (!string.Equals(value, "json", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ODataRequestException(406, ODataErrorCodes.NotAcceptable, "Only the JSON format is supported.", "$format");
                    }
                }

                continue;
            }

            if (KnownUnsupportedOptions.Contains(name))
            {
                throw new ODataRequestException(501, ODataErrorCodes.UnsupportedQueryOption, $"The query option '{name}' is not part of the v1 profile.", name);
            }

            if (SupportedOptions.Contains(name))
            {
                throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, $"The query option '{name}' is not valid for this resource ({pathName}).", name);
            }

            throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, "The system query option is not recognized.", name.Length <= 40 && name.All(static character => char.IsAsciiLetterOrDigit(character) || character == '$') ? name : null);
        }
    }

    private static T Translate<T>(Func<T> parse, string option)
    {
        try
        {
            return parse();
        }
        catch (ODataRequestException)
        {
            throw;
        }
        catch (ODataException)
        {
            throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, $"The {option} query option is not valid.", option);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, $"The {option} query option is not valid.", option);
        }
    }

    private static ODataRequestException Invalid(string option) =>
        new(400, ODataErrorCodes.InvalidQueryOption, $"The {option} query option is not valid.", option);
}
