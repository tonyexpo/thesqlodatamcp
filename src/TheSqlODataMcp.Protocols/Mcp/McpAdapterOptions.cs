using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.Protocols.Mcp;

/// <summary>Settings the host supplies to the MCP adapter (handoff §11, ADR 0027).</summary>
public sealed record McpAdapterOptions
{
    /// <summary>Route of the Streamable HTTP endpoint.</summary>
    public string Path { get; init; } = "/mcp";

    /// <summary>Request-boundary limits applied before any parsing. <see cref="CqmLimits.MaxBytes"/> caps the CQM document.</summary>
    public CqmLimits Limits { get; init; } = CqmLimits.Default;

    /// <summary>Binding limits (rows, aggregates, structural widths).</summary>
    public CqmQueryLimits QueryLimits { get; init; } = CqmQueryLimits.Default;

    /// <summary>The authorization policy the endpoint requires. The host decides what satisfies it.</summary>
    public string AuthorizationPolicy { get; init; } = "GatewayApi";

    /// <summary>
    /// Decides whether a browser <c>Origin</c> header may use the endpoint. A request with no <c>Origin</c> is a non-browser
    /// client; the host's policy owns that rule. The default denies every browser origin.
    /// </summary>
    public Func<string?, bool> IsOriginAllowed { get; init; } = static origin => string.IsNullOrEmpty(origin);

    /// <summary>Whether the OData adapter is mounted, so <c>describe_entities</c> reports OData availability truthfully.</summary>
    public bool ODataEnabled { get; init; }

    /// <summary>The most matches <c>search_catalog</c> returns.</summary>
    public int MaxSearchResults { get; init; } = 50;
}
