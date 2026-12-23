using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.Protocols.JsonApi;

namespace TheSqlODataMcp.Protocols.OData;

/// <summary>
/// The v1 read-only OData adapter (handoff §13, ADR 0026): service document, XML <c>$metadata</c>, entity sets,
/// key and collection reads, <c>$select/$filter/$orderby/$top/$skip/$count</c> and server-driven paging. Every request
/// is parsed against the runtime EDM, translated into the CQM and executed by the shared <see cref="IQueryEngine"/>;
/// there is no direct query path. Writes and every feature outside the published profile fail explicitly.
/// </summary>
public static class ODataEndpoints
{
    private const string LoggerCategory = "TheSqlODataMcp.Protocols.OData";
    private const string Prefix = "/odata";
    private const string JsonContentType = "application/json;odata.metadata=minimal";

    public static IEndpointRouteBuilder MapOData(this IEndpointRouteBuilder endpoints, ODataOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);
        if (options.PageSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The OData page size must be at least one.");
        }

        var cache = new ODataModelCache();
        endpoints.MapMethods(
                Prefix + "/{**path}",
                ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"],
                (HttpContext context) => HandleAsync(context, options, cache))
            .RequireAuthorization(options.AuthorizationPolicy);
        return endpoints;
    }

    private static async Task HandleAsync(HttpContext context, ODataOptions options, ODataModelCache cache)
    {
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers["OData-Version"] = "4.0";

        try
        {
            if (!HttpMethods.IsGet(context.Request.Method))
            {
                response.Headers.Allow = "GET";
                throw new ODataRequestException(405, ODataErrorCodes.MethodNotAllowed, "The service is read-only; only GET is supported.");
            }

            RequireVersion(context.Request);
            var snapshot = context.RequestServices.GetRequiredService<IApiSnapshotProvider>().Current
                ?? throw new ODataRequestException(503, ODataErrorCodes.NotReady, "The gateway has no active catalog yet; retry shortly.");
            var model = cache.Get(snapshot);

            var target = RawTarget(context);
            var plan = ODataPlanner.Plan(model, target, options);
            var baseUrl = BaseUrl(context, options);

            switch (plan.Kind)
            {
                case ODataRequestKind.ServiceDocument:
                    RequireJson(context.Request);
                    await WriteBufferedAsync(context, 200, JsonContentType, writer => ODataWriters.WriteServiceDocument(writer, model, baseUrl)).ConfigureAwait(false);
                    break;
                case ODataRequestKind.Metadata:
                    RequireXml(context.Request);
                    await WriteMetadataAsync(context, model).ConfigureAwait(false);
                    break;
                case ODataRequestKind.Count:
                    RequireText(context.Request);
                    await ExecuteAsync(context, options, snapshot, model, plan, baseUrl).ConfigureAwait(false);
                    break;
                default:
                    RequireJson(context.Request);
                    await ExecuteAsync(context, options, snapshot, model, plan, baseUrl).ConfigureAwait(false);
                    break;
            }
        }
        catch (ODataRequestException exception)
        {
            await WriteErrorAsync(context, exception.Status, exception.Code, exception.Message, exception.Target, null).ConfigureAwait(false);
        }
        catch (Exception exception) when (context.RequestAborted.IsCancellationRequested && exception is OperationCanceledException or IOException)
        {
            // The client went away; nobody to answer.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ODataLog.Unhandled(Logger(context), context.TraceIdentifier, exception.GetType().Name);
            await WriteErrorAsync(context, 500, ODataErrorCodes.Server, "The request could not be processed.", null, null).ConfigureAwait(false);
        }
    }

    private static async Task ExecuteAsync(HttpContext context, ODataOptions options, ICatalogSnapshot snapshot, ODataModel model, ODataRequestPlan plan, string baseUrl)
    {
        var engine = context.RequestServices.GetRequiredService<IQueryEngine>();
        var logger = Logger(context);
        var result = await engine.ExecuteAsync(plan.Query!, snapshot, options.QueryLimits, context.RequestAborted).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            var first = result.Errors[0];
            var status = StatusFor(first.Code);
            if (status >= 500 || first.Code.StartsWith("execution.", StringComparison.Ordinal))
            {
                ODataLog.QueryFailed(logger, context.TraceIdentifier, first.Code, snapshot.RevisionId);
            }
            else
            {
                ODataLog.QueryRejected(logger, context.TraceIdentifier, first.Code, result.Errors.Count, snapshot.RevisionId);
            }

            await WriteErrorAsync(context, status, first.Code, JsonApiProblems.Sanitize(first), null, result.Errors).ConfigureAwait(false);
            return;
        }

        var envelope = result.Result!;
        var kindName = plan.Kind.ToString();
        ODataLog.QueryCompleted(logger, context.TraceIdentifier, kindName, envelope.Rows.Count, envelope.Metadata.DurationMs, snapshot.RevisionId);
        switch (plan.Kind)
        {
            case ODataRequestKind.Count:
                var total = envelope.Metadata.TotalCount ?? throw new InvalidOperationException("The engine did not report a total count.");
                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/plain;charset=utf-8";
                await context.Response.WriteAsync(total.ToString(CultureInfo.InvariantCulture), context.RequestAborted).ConfigureAwait(false);
                return;

            case ODataRequestKind.Entity:
                if (envelope.Rows.Count == 0)
                {
                    throw new ODataRequestException(404, ODataErrorCodes.NotFound, "The entity does not exist.");
                }

                await WriteBufferedAsync(context, 200, JsonContentType, writer => ODataWriters.WriteEntity(writer, plan, envelope.Rows[0], baseUrl)).ConfigureAwait(false);
                return;

            default:
                var hasMore = envelope.Rows.Count > plan.PageRows || (envelope.Page.Truncated && envelope.Rows.Count > 0);
                var pageRows = Math.Min(envelope.Rows.Count, plan.PageRows);
                var returned = plan.PageRows == 0 ? 0 : pageRows;
                string? nextLink = null;
                var remaining = plan.Top is { } top ? top - returned : (long?)null;
                if (plan.PageRows > 0 && hasMore && (remaining is null || remaining > 0))
                {
                    nextLink = ODataUrls.NextLink(baseUrl, RawPath(context), RawQuery(context), plan.Offset + returned, remaining);
                }

                await WriteBufferedAsync(
                    context,
                    200,
                    JsonContentType,
                    writer => ODataWriters.WriteCollection(writer, plan, envelope, returned, baseUrl, nextLink)).ConfigureAwait(false);
                return;
        }
    }

    private static int StatusFor(string code)
    {
        var status = JsonApiProblems.StatusFor(code);
        return status == 422 ? 400 : status;
    }

    private static async Task WriteMetadataAsync(HttpContext context, ODataModel model)
    {
        using var buffer = new MemoryStream();
        using (var xml = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false }))
        {
            if (!CsdlWriter.TryWriteCsdl(model.Edm, xml, CsdlTarget.OData, out var errors))
            {
                var errorCount = errors.Count();
                ODataLog.MetadataFailed(Logger(context), context.TraceIdentifier, errorCount);
                throw new InvalidOperationException("The EDM could not be written.");
            }
        }

        context.Response.StatusCode = 200;
        context.Response.ContentType = "application/xml;charset=utf-8";
        context.Response.ContentLength = buffer.Length;
        buffer.Position = 0;
        await buffer.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task WriteBufferedAsync(HttpContext context, int status, string contentType, Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;
        context.Response.ContentLength = buffer.Length;
        buffer.Position = 0;
        await buffer.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task WriteErrorAsync(HttpContext context, int status, string code, string message, string? target, IReadOnlyList<CqmValidationError>? details)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        var response = context.Response;
        response.Clear();
        response.Headers.CacheControl = "no-store";
        response.Headers["OData-Version"] = "4.0";
        if (status == 405)
        {
            response.Headers.Allow = "GET";
        }

        if (status == 503)
        {
            response.Headers.RetryAfter = code == "execution.busy" ? "1" : "5";
        }

        response.StatusCode = status;
        response.ContentType = "application/json;odata.metadata=minimal";
        await using var writer = new Utf8JsonWriter(response.Body);
        writer.WriteStartObject();
        writer.WriteStartObject("error");
        writer.WriteString("code", code);
        writer.WriteString("message", message);
        if (target is not null)
        {
            writer.WriteString("target", target);
        }

        if (details is { Count: > 0 })
        {
            writer.WriteStartArray("details");
            foreach (var detail in details.Take(JsonApiProblems.MaxReportedErrors))
            {
                writer.WriteStartObject();
                writer.WriteString("code", detail.Code);
                writer.WriteString("message", JsonApiProblems.Sanitize(detail));
                writer.WriteString("target", detail.Path);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
        await writer.FlushAsync(context.RequestAborted).ConfigureAwait(false);
    }

    private static void RequireVersion(HttpRequest request)
    {
        if (request.Headers.TryGetValue("OData-MaxVersion", out var values)
            && values.Count == 1
            && Version.TryParse(values[0], out var maximum)
            && maximum < new Version(4, 0))
        {
            throw new ODataRequestException(406, ODataErrorCodes.NotAcceptable, "This service requires OData 4.0 or later.");
        }
    }

    private static void RequireJson(HttpRequest request)
    {
        var accept = request.GetTypedHeaders().Accept;
        if (accept.Count == 0)
        {
            return;
        }

        foreach (var candidate in accept)
        {
            if ((candidate.Quality ?? 1.0) <= 0)
            {
                continue;
            }

            var matches = candidate.MatchesAllTypes
                || (candidate.Type.Equals("application", StringComparison.OrdinalIgnoreCase) && (candidate.MatchesAllSubTypes || candidate.SubType.Equals("json", StringComparison.OrdinalIgnoreCase)));
            if (!matches)
            {
                continue;
            }

            var metadata = candidate.Parameters.FirstOrDefault(parameter => parameter.Name.Equals("odata.metadata", StringComparison.OrdinalIgnoreCase));
            if (metadata is null || metadata.Value.Value is null || metadata.Value.Value.Equals("minimal", StringComparison.OrdinalIgnoreCase) || metadata.Value.Value.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        throw new ODataRequestException(406, ODataErrorCodes.NotAcceptable, "Supported response media type: application/json (odata.metadata=minimal).");
    }

    /// <summary><c>/$count</c> answers <c>text/plain</c> (OData 4.01 part 1 §11.2.9); a JSON-only Accept is refused.</summary>
    private static void RequireText(HttpRequest request)
    {
        var accept = request.GetTypedHeaders().Accept;
        if (accept.Count == 0)
        {
            return;
        }

        foreach (var candidate in accept)
        {
            if ((candidate.Quality ?? 1.0) <= 0)
            {
                continue;
            }

            if (candidate.MatchesAllTypes
                || (candidate.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && (candidate.MatchesAllSubTypes || candidate.SubType.Equals("plain", StringComparison.OrdinalIgnoreCase))))
            {
                return;
            }
        }

        throw new ODataRequestException(406, ODataErrorCodes.NotAcceptable, "$count is served as text/plain.");
    }

    private static void RequireXml(HttpRequest request)
    {
        var accept = request.GetTypedHeaders().Accept;
        if (accept.Count == 0)
        {
            return;
        }

        foreach (var candidate in accept)
        {
            if ((candidate.Quality ?? 1.0) <= 0)
            {
                continue;
            }

            if (candidate.MatchesAllTypes
                || (candidate.Type.Equals("application", StringComparison.OrdinalIgnoreCase) && (candidate.MatchesAllSubTypes || candidate.SubType.Equals("xml", StringComparison.OrdinalIgnoreCase)))
                || (candidate.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && (candidate.MatchesAllSubTypes || candidate.SubType.Equals("xml", StringComparison.OrdinalIgnoreCase))))
            {
                return;
            }
        }

        throw new ODataRequestException(406, ODataErrorCodes.NotAcceptable, "$metadata is served as application/xml (CSDL).");
    }

    /// <summary>The path and query below <c>/odata</c> exactly as the client sent them (still percent-encoded).</summary>
    private static string RawTarget(HttpContext context)
    {
        var raw = Raw(context);
        var pathBase = context.Request.PathBase.Value ?? string.Empty;
        var withoutBase = pathBase.Length > 0 && raw.StartsWith(pathBase, StringComparison.OrdinalIgnoreCase) ? raw[pathBase.Length..] : raw;
        if (!withoutBase.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ODataRequestException(404, ODataErrorCodes.NotFound, "The resource does not exist.");
        }

        return withoutBase[Prefix.Length..].TrimStart('/');
    }

    /// <summary>The request target as sent; hosts that do not populate it (in-process test servers) fall back to the encoded path and query.</summary>
    private static string Raw(HttpContext context)
    {
        var raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        return string.IsNullOrEmpty(raw)
            ? context.Request.PathBase.ToUriComponent() + context.Request.Path.ToUriComponent() + context.Request.QueryString.ToUriComponent()
            : raw;
    }

    private static string RawPath(HttpContext context)
    {
        var target = RawTarget(context);
        var query = target.IndexOf('?', StringComparison.Ordinal);
        return Prefix + "/" + (query < 0 ? target : target[..query]);
    }

    private static string RawQuery(HttpContext context)
    {
        var raw = Raw(context);
        var start = raw.IndexOf('?', StringComparison.Ordinal);
        return start < 0 ? string.Empty : raw[(start + 1)..];
    }

    private static string BaseUrl(HttpContext context, ODataOptions options)
    {
        if (options.PublicBaseUrl is { } configured)
        {
            return configured.GetLeftPart(UriPartial.Authority);
        }

        var request = context.Request;
        return $"{request.Scheme}://{request.Host.ToUriComponent()}{request.PathBase.ToUriComponent()}";
    }

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory);
}

/// <summary>Caches the EDM of the latest catalog snapshot; a new revision rebuilds it once.</summary>
internal sealed class ODataModelCache
{
    private readonly object gate = new();
    private Entry? current;

    private sealed record Entry(ICatalogSnapshot Snapshot, ODataModel Model);

    public ODataModel Get(ICatalogSnapshot snapshot)
    {
        var cached = Volatile.Read(ref current);
        if (cached is not null && ReferenceEquals(cached.Snapshot, snapshot))
        {
            return cached.Model;
        }

        lock (gate)
        {
            if (current is { } again && ReferenceEquals(again.Snapshot, snapshot))
            {
                return again.Model;
            }

            var model = ODataModelBuilder.Build(snapshot);
            Volatile.Write(ref current, new Entry(snapshot, model));
            return model;
        }
    }
}
