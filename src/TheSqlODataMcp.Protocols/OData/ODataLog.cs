using Microsoft.Extensions.Logging;

namespace TheSqlODataMcp.Protocols.OData;

/// <summary>Structured OData log events (handoff §20). Literal values, returned data and Markdown are never logged.</summary>
internal static partial class ODataLog
{
    [LoggerMessage(EventId = 2100, Level = LogLevel.Information,
        Message = "Query ok: correlation={CorrelationId} protocol=odata kind={Kind} rows={Rows} durationMs={DurationMs} catalogRevision={CatalogRevision}")]
    public static partial void QueryCompleted(ILogger logger, string correlationId, string kind, int rows, long durationMs, long catalogRevision);

    [LoggerMessage(EventId = 2101, Level = LogLevel.Information,
        Message = "Query rejected: correlation={CorrelationId} protocol=odata code={Code} errors={ErrorCount} catalogRevision={CatalogRevision}")]
    public static partial void QueryRejected(ILogger logger, string correlationId, string code, int errorCount, long catalogRevision);

    [LoggerMessage(EventId = 2102, Level = LogLevel.Warning,
        Message = "Query failed: correlation={CorrelationId} protocol=odata code={Code} catalogRevision={CatalogRevision}")]
    public static partial void QueryFailed(ILogger logger, string correlationId, string code, long catalogRevision);

    [LoggerMessage(EventId = 2103, Level = LogLevel.Error,
        Message = "Unhandled error in the OData API: correlation={CorrelationId} exceptionType={ExceptionType}")]
    public static partial void Unhandled(ILogger logger, string correlationId, string exceptionType);

    [LoggerMessage(EventId = 2104, Level = LogLevel.Error,
        Message = "The OData metadata document could not be written: correlation={CorrelationId} errors={ErrorCount}")]
    public static partial void MetadataFailed(ILogger logger, string correlationId, int errorCount);
}
