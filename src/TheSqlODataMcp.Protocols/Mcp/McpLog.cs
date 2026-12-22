using Microsoft.Extensions.Logging;

namespace TheSqlODataMcp.Protocols.Mcp;

/// <summary>Structured MCP log events. Tool arguments, literal values, returned data and Markdown are never logged.</summary>
internal static partial class McpLog
{
    [LoggerMessage(EventId = 2200, Level = LogLevel.Information,
        Message = "MCP tool ok: protocol=mcp tool={Tool} class={QueryClass} rows={Rows} durationMs={DurationMs} catalogRevision={CatalogRevision}")]
    public static partial void ToolCompleted(ILogger logger, string tool, string queryClass, int rows, long durationMs, long catalogRevision);

    [LoggerMessage(EventId = 2201, Level = LogLevel.Information,
        Message = "MCP tool rejected: protocol=mcp tool={Tool} category={Category} code={Code} errors={ErrorCount} catalogRevision={CatalogRevision}")]
    public static partial void ToolRejected(ILogger logger, string tool, string category, string code, int errorCount, long catalogRevision);

    [LoggerMessage(EventId = 2202, Level = LogLevel.Warning,
        Message = "MCP tool failed: protocol=mcp tool={Tool} category={Category} code={Code} catalogRevision={CatalogRevision}")]
    public static partial void ToolFailed(ILogger logger, string tool, string category, string code, long catalogRevision);

    [LoggerMessage(EventId = 2203, Level = LogLevel.Error,
        Message = "Unhandled error in an MCP tool: protocol=mcp tool={Tool} exceptionType={ExceptionType}")]
    public static partial void Unhandled(ILogger logger, string tool, string exceptionType);

    [LoggerMessage(EventId = 2204, Level = LogLevel.Warning,
        Message = "MCP request refused: protocol=mcp reason={Reason}")]
    public static partial void RequestRefused(ILogger logger, string reason);
}
