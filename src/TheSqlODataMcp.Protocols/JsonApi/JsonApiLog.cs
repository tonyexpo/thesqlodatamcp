using Microsoft.Extensions.Logging;

namespace TheSqlODataMcp.Protocols.JsonApi;

/// <summary>
/// Structured query log events (handoff §20): correlation id, protocol, query class, entity count, duration,
/// rows and an error category. Literal values, returned data and Markdown are never logged.
/// </summary>
internal static partial class JsonApiLog
{
    [LoggerMessage(EventId = 2000, Level = LogLevel.Information,
        Message = "Query ok: correlation={CorrelationId} protocol=json method={Method} class={QueryClass} entities={Entities} rows={Rows} durationMs={DurationMs} catalogRevision={CatalogRevision}")]
    public static partial void QueryCompleted(ILogger logger, string correlationId, string method, string queryClass, int entities, int rows, long durationMs, long catalogRevision);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information,
        Message = "Query rejected: correlation={CorrelationId} protocol=json method={Method} class={QueryClass} category={Category} code={Code} errors={ErrorCount} catalogRevision={CatalogRevision}")]
    public static partial void QueryRejected(ILogger logger, string correlationId, string method, string queryClass, string category, string code, int errorCount, long catalogRevision);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning,
        Message = "Query failed: correlation={CorrelationId} protocol=json method={Method} class={QueryClass} category={Category} code={Code} catalogRevision={CatalogRevision}")]
    public static partial void QueryFailed(ILogger logger, string correlationId, string method, string queryClass, string category, string code, long catalogRevision);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Error,
        Message = "Unhandled error in the JSON API: correlation={CorrelationId} exceptionType={ExceptionType}")]
    public static partial void Unhandled(ILogger logger, string correlationId, string exceptionType);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Information,
        Message = "Request refused: correlation={CorrelationId} protocol=json code={Code}")]
    public static partial void RequestRefused(ILogger logger, string correlationId, string code);
}
