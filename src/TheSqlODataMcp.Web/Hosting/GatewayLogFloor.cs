using Microsoft.Extensions.Logging;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Minimum levels the gateway enforces whatever the configuration says. The gateway's own categories
/// (<c>TheSqlODataMcp.*</c>) stay configurable; third-party categories that can carry request literals, tokens, protocol
/// payloads or SQL text are held at Warning (their Trace/Debug/Information output is documented as unsupported).
/// </summary>
public static class GatewayLogFloor
{
    /// <summary>Categories held at <see cref="LogLevel.Warning"/> or above.</summary>
    public static readonly IReadOnlyList<string> Categories =
    [
        // "Request starting ... {Path}{QueryString}": the full OData target including $filter literals.
        "Microsoft.AspNetCore.Hosting.Diagnostics",
        "Microsoft.AspNetCore.Server.Kestrel",
        "Microsoft.AspNetCore.Routing",
        // SQL text with parameter values when sensitive data logging is on, and every command at Information.
        "Microsoft.EntityFrameworkCore",
        // OpenIddict logs token and request/response parameters at Information and Trace (codes, verifiers, tokens).
        "OpenIddict",
        // The MCP SDK logs message payloads (tool arguments and results) at Trace in its *Sensitive messages.
        "ModelContextProtocol",
    ];

    /// <summary>Registers the floor on <paramref name="logging"/>.</summary>
    public static void Apply(ILoggingBuilder logging)
    {
        ArgumentNullException.ThrowIfNull(logging);
        foreach (var category in Categories)
        {
            logging.AddFilter(category, LogLevel.Warning);
        }
    }
}
