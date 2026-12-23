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

    /// <summary>
    /// Registers the floor on <paramref name="logging"/>. A category rule alone is not enough: the logging framework prefers a
    /// rule scoped to a provider (<c>Logging:Console:LogLevel:Default=Debug</c>) or a longer category over a provider-less
    /// shorter one. After the configuration is bound, every rule that would let a floor category below Warning is raised, and a
    /// floor rule is added for every provider the configuration mentions.
    /// </summary>
    public static void Apply(ILoggingBuilder logging)
    {
        ArgumentNullException.ThrowIfNull(logging);
        foreach (var category in Categories)
        {
            logging.AddFilter(category, LogLevel.Warning);
        }

        logging.Services.PostConfigure<LoggerFilterOptions>(Enforce);
    }

    internal static void Enforce(LoggerFilterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var rules = options.Rules;
        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            if (rule.Filter is null && rule.CategoryName is { } name && IsFloorCategory(name) && (rule.LogLevel is null || rule.LogLevel < LogLevel.Warning))
            {
                rules[index] = new LoggerFilterRule(rule.ProviderName, rule.CategoryName, LogLevel.Warning, null);
            }
            else if (rule.Filter is not null && rule.CategoryName is { } filtered && IsFloorCategory(filtered))
            {
                rules[index] = new LoggerFilterRule(rule.ProviderName, rule.CategoryName, LogLevel.Warning, null);
            }
        }

        var providers = rules.Select(static rule => rule.ProviderName).Where(static name => name is not null).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var provider in providers)
        {
            foreach (var category in Categories)
            {
                rules.Add(new LoggerFilterRule(provider, category, LogLevel.Warning, null));
            }
        }
    }

    private static bool IsFloorCategory(string name) =>
        Categories.Any(category => name.Equals(category, StringComparison.Ordinal) || name.StartsWith(category + ".", StringComparison.Ordinal));
}
