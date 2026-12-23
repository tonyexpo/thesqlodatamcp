using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.Protocols.JsonApi;

/// <summary>
/// The v1 JSON/HTTP adapter (handoff §12): catalog and entity routes, <c>POST</c>/<c>QUERY</c> on one handler,
/// and <c>/query/validate</c> sharing the same bind/plan/compile pipeline without touching the source. Every
/// route requires the configured authorization policy (deny by default) and resolves metadata only through
/// the <see cref="ICatalogSnapshot"/> the host supplies (TS-01).
/// </summary>
public static class JsonApiEndpoints
{
    private const string LoggerCategory = "TheSqlODataMcp.Protocols.JsonApi";

    public static IEndpointRouteBuilder MapJsonApi(this IEndpointRouteBuilder endpoints, JsonApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);

        endpoints.MapGet("/api/v1/catalog", (HttpContext context) => HandleAsync(context, options, Catalog))
            .RequireAuthorization(options.AuthorizationPolicy);
        endpoints.MapGet("/api/v1/catalog/entities/{name}", (HttpContext context, string name) =>
                HandleAsync(context, options, (ctx, snapshot) => Entity(ctx, snapshot, name)))
            .RequireAuthorization(options.AuthorizationPolicy);

        string[] queryMethods = options.EnableQueryMethod ? ["POST", "QUERY"] : ["POST"];
        endpoints.MapMethods("/api/v1/query", queryMethods, (HttpContext context) => HandleAsync(context, options, (ctx, snapshot) => Query(ctx, snapshot, options, validateOnly: false)))
            .RequireAuthorization(options.AuthorizationPolicy);
        endpoints.MapPost("/api/v1/query/validate", (HttpContext context) => HandleAsync(context, options, (ctx, snapshot) => Query(ctx, snapshot, options, validateOnly: true)))
            .RequireAuthorization(options.AuthorizationPolicy);

        return endpoints;
    }

    private static async Task HandleAsync(HttpContext context, JsonApiOptions options, Func<HttpContext, ICatalogSnapshot, Task> handler)
    {
        context.Response.Headers.CacheControl = "no-store";
        var path = context.Request.Path.Value ?? string.Empty;
        if (path.StartsWith("/api/v1/query", StringComparison.Ordinal))
        {
            context.Response.Headers["Accept-Query"] = JsonApiMediaTypes.AcceptQuery;
        }

        try
        {
            if (JsonApiMediaTypes.NegotiateResponse(context.Request) is null)
            {
                await Refuse(context, "request.notAcceptable", $"Supported response media types: {JsonApiMediaTypes.Query}, {JsonApiMediaTypes.Json}.").ConfigureAwait(false);
                return;
            }

            var snapshot = context.RequestServices.GetRequiredService<IApiSnapshotProvider>().Current;
            if (snapshot is null)
            {
                await Refuse(context, "gateway.notReady", "The gateway has no active catalog yet; retry shortly.").ConfigureAwait(false);
                return;
            }

            await handler(context, snapshot).ConfigureAwait(false);
        }
        catch (Exception ex) when (context.RequestAborted.IsCancellationRequested
            && ex is OperationCanceledException or System.IO.IOException)
        {
            // The client went away (including a reset while the body was being read); there is nobody to answer.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            JsonApiLog.Unhandled(Logger(context), context.TraceIdentifier, ex.GetType().Name);
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.Headers.CacheControl = "no-store";
                if (path.StartsWith("/api/v1/query", StringComparison.Ordinal))
                {
                    context.Response.Headers["Accept-Query"] = JsonApiMediaTypes.AcceptQuery;
                }

                await JsonApiProblems.WriteAsync(context, "server.error", "The request could not be processed.").ConfigureAwait(false);
            }
        }
    }

    private static async Task Catalog(HttpContext context, ICatalogSnapshot snapshot)
    {
        await WriteJsonAsync(context, StatusCodes.Status200OK, writer => JsonApiWriters.WriteCatalog(writer, snapshot)).ConfigureAwait(false);
    }

    private static async Task Entity(HttpContext context, ICatalogSnapshot snapshot, string name)
    {
        var separator = name.IndexOf('.', StringComparison.Ordinal);
        MergedEntity? entity = null;
        if (separator > 0 && separator < name.Length - 1 && name.Length <= 512
            && !string.IsNullOrWhiteSpace(name[..separator]) && !string.IsNullOrWhiteSpace(name[(separator + 1)..]))
        {
            entity = snapshot.View.FindEntity(new PhysicalObjectIdentity(name[..separator], name[(separator + 1)..]));
        }

        if (entity is null)
        {
            // Hidden and absent entities are indistinguishable on purpose.
            await JsonApiProblems.WriteAsync(context, "catalog.entityNotFound", "The entity does not resolve to an exposed catalog entity.", "$.name").ConfigureAwait(false);
            return;
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, writer => JsonApiWriters.WriteEntity(writer, snapshot, entity)).ConfigureAwait(false);
    }

    private static async Task Query(HttpContext context, ICatalogSnapshot snapshot, JsonApiOptions options, bool validateOnly)
    {
        var logger = Logger(context);
        var method = context.Request.Method;

        if (!JsonApiMediaTypes.IsAcceptableRequestType(context.Request.ContentType))
        {
            JsonApiLog.RequestRefused(logger, context.TraceIdentifier, "request.mediaTypeUnsupported");
            await Refuse(context, "request.mediaTypeUnsupported", $"The request body must be {JsonApiMediaTypes.Query} or {JsonApiMediaTypes.Json} in UTF-8.").ConfigureAwait(false);
            return;
        }

        var body = await ReadBodyAsync(context, options.Limits.MaxBytes).ConfigureAwait(false);
        if (body.Failure is not null)
        {
            JsonApiLog.RequestRefused(logger, context.TraceIdentifier, body.Failure.Value.Code);
            await Refuse(context, body.Failure.Value.Code, body.Failure.Value.Detail).ConfigureAwait(false);
            return;
        }

        var parsed = CqmJson.Deserialize(body.Text!, options.Limits);
        if (!parsed.Succeeded)
        {
            JsonApiLog.QueryRejected(logger, context.TraceIdentifier, method, "unknown", "parse", parsed.Errors[0].Code, parsed.Errors.Count, snapshot.RevisionId);
            await JsonApiProblems.WriteAsync(context, parsed.Errors).ConfigureAwait(false);
            return;
        }

        var query = parsed.Query!;
        var engine = context.RequestServices.GetRequiredService<IQueryEngine>();
        var entityCount = 1 + query.Joins.Count;

        if (validateOnly)
        {
            var validation = engine.Validate(query, snapshot, options.QueryLimits);
            if (!validation.Succeeded)
            {
                JsonApiLog.QueryRejected(logger, context.TraceIdentifier, method, "unknown", "validation", validation.Errors[0].Code, validation.Errors.Count, snapshot.RevisionId);
                await JsonApiProblems.WriteAsync(context, validation.Errors).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(context, StatusCodes.Status200OK, writer =>
            {
                writer.WriteStartObject();
                writer.WriteBoolean("valid", true);
                writer.WriteString("queryClass", ClassName(validation.Class!.Value));
                writer.WriteNumber("catalogRevision", snapshot.RevisionId);
                writer.WriteStartArray("columns");
                foreach (var column in validation.Columns)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", column.Name);
                    writer.WriteString("type", CanonicalScalarTypeNames.ToWireName(column.Type));
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }).ConfigureAwait(false);
            return;
        }

        var result = await engine.ExecuteAsync(query, snapshot, options.QueryLimits, context.RequestAborted).ConfigureAwait(false);
        var queryClass = result.Class is { } known ? ClassName(known) : "unknown";
        if (!result.Succeeded)
        {
            var first = result.Errors[0];
            var category = Categorize(first.Code);
            if (category == "execution")
            {
                JsonApiLog.QueryFailed(logger, context.TraceIdentifier, method, queryClass, category, first.Code, snapshot.RevisionId);
            }
            else
            {
                JsonApiLog.QueryRejected(logger, context.TraceIdentifier, method, queryClass, category, first.Code, result.Errors.Count, snapshot.RevisionId);
            }

            await JsonApiProblems.WriteAsync(context, result.Errors).ConfigureAwait(false);
            return;
        }

        var envelope = result.Result!;
        JsonApiLog.QueryCompleted(logger, context.TraceIdentifier, method, queryClass, entityCount, envelope.Rows.Count, envelope.Metadata.DurationMs, snapshot.RevisionId);
        await WriteJsonAsync(context, StatusCodes.Status200OK, writer => JsonApiWriters.WriteEnvelope(writer, envelope, snapshot.RevisionId)).ConfigureAwait(false);
    }

    /// <summary>
    /// "execution" for source or engine failures (logged as failures), "cancelled" for caller-driven cancellation and
    /// "validation" for everything the caller can fix (logged as rejections).
    /// </summary>
    internal static string Categorize(string code)
    {
        if (string.Equals(code, "execution.cancelled", StringComparison.Ordinal))
        {
            return "cancelled";
        }

        return code.StartsWith("execution.", StringComparison.Ordinal) || JsonApiProblems.StatusFor(code) >= 500
            ? "execution"
            : "validation";
    }

    private static string ClassName(QueryClass queryClass) => queryClass == QueryClass.Analytical ? "analytical" : "entity";

    private static async Task WriteJsonAsync(HttpContext context, int status, Action<Utf8JsonWriter> write)
    {
        // Buffer first so a serialization failure still produces a clean problem response.
        using var buffer = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = JsonApiMediaTypes.NegotiateResponse(context.Request) ?? JsonApiMediaTypes.Json;
        context.Response.ContentLength = buffer.Length;
        buffer.Position = 0;
        await buffer.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task Refuse(HttpContext context, string code, string detail)
    {
        await JsonApiProblems.WriteAsync(context, code, detail).ConfigureAwait(false);
    }

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory);

    private static async Task<BodyResult> ReadBodyAsync(HttpContext context, int maxBytes)
    {
        var request = context.Request;
        if (request.ContentLength is { } declared && declared > maxBytes)
        {
            return BodyResult.Fail("request.tooLarge", $"The request body exceeds the {maxBytes:N0}-byte limit.");
        }

        var limitFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limitFeature is { IsReadOnly: false })
        {
            limitFeature.MaxRequestBodySize = maxBytes;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        try
        {
            int read;
            while ((read = await request.Body.ReadAsync(chunk, context.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    return BodyResult.Fail("request.tooLarge", $"The request body exceeds the {maxBytes:N0}-byte limit.");
                }

                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException exception)
        {
            // 413 is the size cap; any other framing fault (a corrupt chunk, a body timeout) is the caller's, never a 500.
            return exception.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? BodyResult.Fail("request.tooLarge", $"The request body exceeds the {maxBytes:N0}-byte limit.")
                : BodyResult.Fail(CqmValidationErrorCodes.JsonInvalid, "The request body could not be read.");
        }

        if (buffer.Length == 0)
        {
            return BodyResult.Fail(CqmValidationErrorCodes.JsonInvalid, "The request body is empty.");
        }

        try
        {
            return new BodyResult(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length), null);
        }
        catch (DecoderFallbackException)
        {
            return BodyResult.Fail(CqmValidationErrorCodes.JsonInvalid, "The request body is not valid UTF-8.");
        }
    }

    private readonly record struct BodyFailure(string Code, string Detail);

    private readonly record struct BodyResult(string? Text, BodyFailure? Failure)
    {
        public static BodyResult Fail(string code, string detail) => new(null, new BodyFailure(code, detail));
    }
}
