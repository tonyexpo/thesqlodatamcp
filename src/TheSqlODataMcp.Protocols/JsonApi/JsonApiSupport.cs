using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.Protocols.JsonApi;

/// <summary>Settings the host supplies to the JSON/HTTP adapter (handoff §12, ADR 0022).</summary>
public sealed record JsonApiOptions
{
    /// <summary>Request-boundary limits applied before any parsing. <see cref="CqmLimits.MaxBytes"/> is the body cap.</summary>
    public CqmLimits Limits { get; init; } = CqmLimits.Default;

    /// <summary>Binding limits (rows, aggregates, structural widths).</summary>
    public CqmQueryLimits QueryLimits { get; init; } = CqmQueryLimits.Default;

    /// <summary>Whether the HTTP <c>QUERY</c> method is routed in addition to the mandatory <c>POST</c>.</summary>
    public bool EnableQueryMethod { get; init; }

    /// <summary>The authorization policy every data route requires. The host decides what satisfies it.</summary>
    public string AuthorizationPolicy { get; init; } = "GatewayApi";
}

/// <summary>Supplies the active exposed catalog as one atomic (revision, view) pair; null while the gateway is not ready.</summary>
public interface IApiSnapshotProvider
{
    ICatalogSnapshot? Current { get; }
}

/// <summary>The media types of the JSON API.</summary>
public static class JsonApiMediaTypes
{
    public const string Query = "application/vnd.ai-data-query.v1+json";
    public const string Json = "application/json";
    public const string Problem = "application/problem+json";

    /// <summary>The <c>Accept-Query</c> value advertised on every query route response.</summary>
    public const string AcceptQuery = "application/vnd.ai-data-query.v1+json, application/json";

    /// <summary>
    /// Picks the response media type. A client that explicitly accepts the vendor type gets it; otherwise
    /// <c>application/json</c> (also for <c>*/*</c> and no <c>Accept</c>). Null means 406.
    /// </summary>
    public static string? NegotiateResponse(HttpRequest request)
    {
        var accept = request.GetTypedHeaders().Accept;
        if (accept.Count == 0)
        {
            return Json;
        }

        string? best = null;
        var bestQuality = -1.0;
        var bestSpecific = false;
        foreach (var candidate in accept)
        {
            var quality = candidate.Quality ?? 1.0;
            if (quality <= 0)
            {
                continue;
            }

            string? chosen = null;
            var specific = false;
            if (candidate.MediaType.Equals(Query, StringComparison.OrdinalIgnoreCase))
            {
                chosen = Query;
                specific = true;
            }
            else if (candidate.MediaType.Equals(Json, StringComparison.OrdinalIgnoreCase))
            {
                chosen = Json;
                specific = true;
            }
            else if (candidate.MediaType.Equals("*/*", StringComparison.Ordinal)
                || candidate.MediaType.Equals("application/*", StringComparison.OrdinalIgnoreCase))
            {
                chosen = Json;
            }

            if (chosen is null)
            {
                continue;
            }

            // Highest quality wins; on a tie a listed (specific) type beats a wildcard, and the vendor type beats
            // application/json (ADR 0022).
            if (quality > bestQuality
                || (quality == bestQuality && specific && !bestSpecific)
                || (quality == bestQuality && specific && bestSpecific && chosen == Query && best == Json))
            {
                best = chosen;
                bestQuality = quality;
                bestSpecific = specific;
            }
        }

        return best;
    }

    /// <summary>True when the request body media type is the vendor type or <c>application/json</c> in UTF-8.</summary>
    public static bool IsAcceptableRequestType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType) || !MediaTypeHeaderValue.TryParse(contentType, out var parsed))
        {
            return false;
        }

        var supported = parsed.MediaType.Equals(Query, StringComparison.OrdinalIgnoreCase)
            || parsed.MediaType.Equals(Json, StringComparison.OrdinalIgnoreCase);
        var charset = parsed.Charset;
        var utf8 = !charset.HasValue
            || string.Equals(charset.Value.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase);
        return supported && utf8;
    }
}
