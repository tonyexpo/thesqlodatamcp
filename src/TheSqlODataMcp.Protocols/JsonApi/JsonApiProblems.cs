using System.Text.Json;
using Microsoft.AspNetCore.Http;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.Protocols.JsonApi;

/// <summary>
/// RFC 9457 Problem Details with the engine's stable codes and JSON paths (handoff §12, ADR 0022). Messages
/// come from the library and never contain SQL, connection strings or literal values.
/// </summary>
public static class JsonApiProblems
{
    public const string TypePrefix = "urn:thesqlodatamcp:problem:";

    /// <summary>The most error entries one response lists; <c>totalErrors</c> reports the real count.</summary>
    public const int MaxReportedErrors = 100;

    public static int StatusFor(string code) => code switch
    {
        CqmValidationErrorCodes.JsonInvalid or CqmValidationErrorCodes.SchemaViolation or CqmValidationErrorCodes.DeserializationFailed => StatusCodes.Status400BadRequest,
        "execution.cancelled" => 499,
        "execution.timeout" => StatusCodes.Status504GatewayTimeout,
        "execution.sourceUnavailable" or "execution.sourceSchemaChanged" or "execution.busy" or "gateway.notReady" => StatusCodes.Status503ServiceUnavailable,
        "catalog.entityNotFound" => StatusCodes.Status404NotFound,
        "request.mediaTypeUnsupported" => StatusCodes.Status415UnsupportedMediaType,
        "request.notAcceptable" => StatusCodes.Status406NotAcceptable,
        "request.tooLarge" => StatusCodes.Status413PayloadTooLarge,
        "server.error" => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status422UnprocessableEntity,
    };

    public static string TitleFor(int status) => status switch
    {
        400 => "Invalid request",
        404 => "Not found",
        406 => "Not acceptable",
        413 => "Request too large",
        415 => "Unsupported media type",
        499 => "Request cancelled",
        500 => "Server error",
        503 => "Service unavailable",
        504 => "Query timed out",
        _ => "Query cannot be processed",
    };

    public static Task WriteAsync(HttpContext context, string code, string detail, string path = "$") =>
        WriteAsync(context, [new CqmValidationError(code, path, detail)]);

    public static async Task WriteAsync(HttpContext context, IReadOnlyList<CqmValidationError> errors)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(errors);

        var first = errors[0];
        var status = StatusFor(first.Code);
        var response = context.Response;
        response.StatusCode = status;
        response.ContentType = JsonApiMediaTypes.Problem;
        response.Headers.CacheControl = "no-store";
        if (status == StatusCodes.Status503ServiceUnavailable)
        {
            response.Headers.RetryAfter = first.Code == "execution.busy" ? "1" : "5";
        }

        await using var writer = new Utf8JsonWriter(response.Body);
        writer.WriteStartObject();
        writer.WriteString("type", TypePrefix + first.Code);
        writer.WriteString("title", TitleFor(status));
        writer.WriteNumber("status", status);
        writer.WriteString("detail", Sanitize(first));
        writer.WriteString("traceId", context.TraceIdentifier);
        writer.WriteNumber("totalErrors", errors.Count);
        writer.WriteBoolean("truncated", errors.Count > MaxReportedErrors);
        writer.WriteStartArray("errors");
        foreach (var error in errors.Take(MaxReportedErrors))
        {
            writer.WriteStartObject();
            writer.WriteString("path", error.Path);
            writer.WriteString("code", error.Code);
            writer.WriteString("message", Sanitize(error));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        await writer.FlushAsync(context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>JSON parser messages can quote a fragment of the request; the public message never does.</summary>
    internal static string Sanitize(CqmValidationError error) => error.Code switch
    {
        CqmValidationErrorCodes.JsonInvalid when error.Message.Contains("malformed", StringComparison.OrdinalIgnoreCase) =>
            "The request body is not valid JSON.",
        CqmValidationErrorCodes.DeserializationFailed => "The request body does not match the CQM contract.",
        // Execution failures come from the data provider: only a fixed sentence per code ever reaches a caller.
        "execution.cancelled" => "The query was cancelled.",
        "execution.timeout" => "The query timed out.",
        "execution.busy" => "The gateway is at its concurrent query limit; retry shortly.",
        "execution.sourceUnavailable" => "The reporting source is unavailable.",
        "execution.sourceSchemaChanged" => "The reporting source no longer matches the active catalog; an administrator must refresh it.",
        "execution.resultTooLarge" => "A single result row exceeds the configured result size budget.",
        var code when code.StartsWith("execution.", StringComparison.Ordinal) => "The query could not be executed.",
        _ => error.Message,
    };
}
