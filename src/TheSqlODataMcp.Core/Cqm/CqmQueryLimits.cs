namespace TheSqlODataMcp.Core.Cqm;

/// <summary>
/// Query-execution limits. <see cref="Structural"/> reuses the request-boundary widths; the extra fields
/// cover the page and row budgets that a direct object graph can bypass when it does not pass through
/// <see cref="CqmJson.Deserialize"/>.
/// </summary>
public sealed record CqmQueryLimits
{
    public static CqmQueryLimits Default { get; } = new();

    public CqmLimits Structural { get; init; } = CqmLimits.Default;

    public int DefaultPageSize { get; init; } = 100;

    public int MaxRows { get; init; } = 10_000;
}
