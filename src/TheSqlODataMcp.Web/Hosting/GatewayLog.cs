using Microsoft.Extensions.Logging;
using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Source-generated log messages. Every message carries category-level facts only: never a connection
/// string, administrator token, literal value, catalog name, result row or full Markdown (handoff §20).
/// </summary>
internal static partial class GatewayLog
{
    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "Gateway startup begun (bootstrap mode {BootstrapMode}); liveness is available, readiness is not.")]
    public static partial void StartupBegun(ILogger logger, CatalogBootstrapMode bootstrapMode);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Information, Message = "Gateway is ready with catalog revision {Revision} ({Entities} exposed entities).")]
    public static partial void Ready(ILogger logger, long revision, int entities);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Warning, Message = "Source introspection failed ({Reason}); readiness stays false and startup will retry in {Seconds} seconds.")]
    public static partial void SourceUnavailable(ILogger logger, string reason, int seconds);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Warning, Message = "Control store is unavailable ({Reason}); readiness stays false and startup will retry in {Seconds} seconds.")]
    public static partial void ControlStoreUnavailable(ILogger logger, string reason, int seconds);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning, Message = "The catalog candidate was rejected with {ErrorCount} validation error(s); the last valid revision is preserved. First code: {FirstCode}.")]
    public static partial void CandidateRejected(ILogger logger, int errorCount, string firstCode);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Warning, Message = "Catalog activation was rejected ({Reason}); the last valid revision is preserved.")]
    public static partial void ActivationRejected(ILogger logger, string reason);

    [LoggerMessage(EventId = 1008, Level = LogLevel.Error, Message = "Gateway startup failed with {ExceptionType}; readiness stays false and no automatic retry is scheduled.")]
    public static partial void PermanentFailure(ILogger logger, string exceptionType);

    [LoggerMessage(EventId = 1009, Level = LogLevel.Warning, Message = "No catalog revision is active and the bootstrap mode is Disabled; readiness stays false.")]
    public static partial void CatalogMissing(ILogger logger);

    [LoggerMessage(EventId = 1010, Level = LogLevel.Information, Message = "Administrator surface is disabled: Admin:BootstrapToken is empty.")]
    public static partial void AdminDisabled(ILogger logger);

    [LoggerMessage(EventId = 1011, Level = LogLevel.Information, Message = "Administrator surface is enabled with a configured bootstrap token.")]
    public static partial void AdminEnabled(ILogger logger);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Information, Message = "Forwarded headers are trusted from {Proxies} explicit proxy address(es) and {Networks} network(s), limit {Limit}.")]
    public static partial void ForwardedHeadersEnabled(ILogger logger, int proxies, int networks, int limit);

    [LoggerMessage(EventId = 1013, Level = LogLevel.Warning, Message = "A bootstrap file exceeds the supported size and was rejected before parsing.")]
    public static partial void BootstrapFileTooLarge(ILogger logger);

    [LoggerMessage(EventId = 1014, Level = LogLevel.Information, Message = "Gateway startup stopped because the host is shutting down.")]
    public static partial void StartupStopped(ILogger logger);

    [LoggerMessage(EventId = 1015, Level = LogLevel.Information, Message = "Control store is migrated and the cryptographic key ring is loaded (master key source: {Source}).")]
    public static partial void ControlStoreReady(ILogger logger, string source);

    [LoggerMessage(EventId = 1016, Level = LogLevel.Warning, Message = "The security store is unavailable ({ExceptionType}); OAuth and the backoffice stay unavailable and initialization retries in {Seconds} seconds.")]
    public static partial void SecurityStoreUnavailable(ILogger logger, string exceptionType, int seconds);

    [LoggerMessage(EventId = 1032, Level = LogLevel.Error, Message = "An unhandled error ended a request ({ExceptionType}); control store failure: {StoreFailure}; trace {TraceId}.")]
    public static partial void UnhandledRequestFailure(ILogger logger, string exceptionType, bool storeFailure, string traceId);

    [LoggerMessage(EventId = 1030, Level = LogLevel.Error, Message = "The control store cannot start: {Reason}. Fix the deployment (see the operations guide); initialization retries in {Seconds} seconds.")]
    public static partial void SecurityStoreBlocked(ILogger logger, string reason, int seconds);

    [LoggerMessage(EventId = 1031, Level = LogLevel.Information, Message = "Using the control store at {Path}.")]
    public static partial void ControlStoreLocation(ILogger logger, string path);

    [LoggerMessage(EventId = 1017, Level = LogLevel.Information, Message = "Dynamic client registered with {RedirectUris} redirect URI(s).")]
    public static partial void ClientRegistered(ILogger logger, int redirectUris);

    [LoggerMessage(EventId = 1018, Level = LogLevel.Warning, Message = "Dynamic client registration refused: the registration limit of {Limit} is reached.")]
    public static partial void RegistrationLimitReached(ILogger logger, int limit);

    [LoggerMessage(EventId = 1019, Level = LogLevel.Information, Message = "OAuth authorization granted to client {ClientId} for approval token {ApprovalTokenId}.")]
    public static partial void AuthorizationGranted(ILogger logger, string clientId, Guid approvalTokenId);

    [LoggerMessage(EventId = 1020, Level = LogLevel.Warning, Message = "OAuth approval refused for client {ClientId}: the approval token was not accepted.")]
    public static partial void ApprovalRefused(ILogger logger, string clientId);

    [LoggerMessage(EventId = 1021, Level = LogLevel.Information, Message = "OAuth maintenance pruned {Tokens} token(s), {Authorizations} authorization(s) and {Clients} unused client(s).")]
    public static partial void OAuthPruned(ILogger logger, int tokens, int authorizations, int clients);

    [LoggerMessage(EventId = 1022, Level = LogLevel.Warning, Message = "The catalog source refused the gateway identity ({Code}), attempt {Attempt} of {Limit}; after the limit startup stops retrying. Fix the source login, permissions or database state, then restart or refresh from the backoffice.")]
    public static partial void SourceRejected(ILogger logger, string code, int attempt, int limit);

    [LoggerMessage(EventId = 1023, Level = LogLevel.Information, Message = "Backoffice action {Action} finished with outcome {Outcome}.")]
    public static partial void AdminAction(ILogger logger, string action, string outcome);

    [LoggerMessage(EventId = 1033, Level = LogLevel.Warning, Message = "A backoffice sign-in failed from {Remote}.")]
    public static partial void AdminLoginFailed(ILogger logger, string remote);

    [LoggerMessage(EventId = 1024, Level = LogLevel.Warning, Message = "The audit event for backoffice action {Action} could not be stored because the control store is busy.")]
    public static partial void AdminAuditFailed(ILogger logger, string action);

    [LoggerMessage(EventId = 1025, Level = LogLevel.Information, Message = "Catalog startup stopped retrying because the backoffice activated a catalog.")]
    public static partial void StartupYielded(ILogger logger);
}
