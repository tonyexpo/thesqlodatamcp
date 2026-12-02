using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Core.Cqm;

public sealed record QueryResultColumn(string Name, CanonicalScalarType Type);

public sealed record QueryResultPage(int Limit, int Offset, int? NextOffset, bool Truncated);

public sealed record QueryResultMetadata(long DurationMs, string CatalogVersion, long? TotalCount);

/// <summary>The compact tabular result envelope shared by the JSON/MCP adapters.</summary>
public sealed class QueryResultEnvelope
{
    public QueryResultEnvelope(
        IReadOnlyList<QueryResultColumn> columns,
        IReadOnlyList<IReadOnlyList<object?>> rows,
        QueryResultPage page,
        QueryResultMetadata metadata,
        IReadOnlyList<string>? warnings = null)
    {
        Columns = columns;
        Rows = rows;
        Page = page;
        Metadata = metadata;
        Warnings = warnings ?? [];
    }

    public IReadOnlyList<QueryResultColumn> Columns { get; }

    public IReadOnlyList<IReadOnlyList<object?>> Rows { get; }

    public QueryResultPage Page { get; }

    public QueryResultMetadata Metadata { get; }

    public IReadOnlyList<string> Warnings { get; }
}
