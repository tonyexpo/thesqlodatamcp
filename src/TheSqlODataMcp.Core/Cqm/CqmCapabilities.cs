namespace TheSqlODataMcp.Core.Cqm;

/// <summary>The v1 provider-neutral vocabulary exposed by <c>get_query_capabilities</c>.</summary>
public static class CqmCapabilities
{
    public static IReadOnlyList<CqmOperator> Operators { get; } = Enum.GetValues<CqmOperator>();

    public static IReadOnlyList<CqmFunction> Functions { get; } = Enum.GetValues<CqmFunction>();

    public static IReadOnlyList<CqmAggregate> Aggregates { get; } = Enum.GetValues<CqmAggregate>();

    public static IReadOnlyList<string> ScalarTypes { get; } =
    [
        "boolean", "int16", "int32", "int64", "decimal", "double", "string", "guid",
        "date", "time", "datetime", "datetimeOffset", "binary", "json", "unknown",
    ];

    public static IReadOnlyList<string> JoinTypes { get; } = ["inner", "left"];

    public static IReadOnlyList<string> PaginationModes { get; } = ["offset"];
}
