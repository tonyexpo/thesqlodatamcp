using System.Text.Json;
using TheSqlODataMcp.Persistence.CatalogStore;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Last-resort error surface for every route the adapters do not already guard (OAuth, backoffice, anything unexpected).
/// The response never depends on the hosting environment: no stack trace, no exception text, no path, only a stable code.
/// A control-store failure (locked, full, read-only, deleted, corrupt) is a temporary 503 with <c>Retry-After</c>, anything
/// else a 500; both are logged with the exception type only and carry the trace identifier so an operator can correlate them. A request fault
/// (<see cref="BadHttpRequestException"/>) is left to Kestrel.
/// </summary>
public static class GatewayExceptionMiddleware
{
    /// <summary>
    /// A malformed or oversized request (<see cref="BadHttpRequestException"/>, an <see cref="IOException"/> subtype) is the
    /// caller's fault: it must keep reaching Kestrel, which answers 400/408/413 itself, instead of turning into a retryable 503.
    /// </summary>
    internal static bool IsRequestFault(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is BadHttpRequestException)
            {
                return true;
            }
        }

        return false;
    }

    public static IApplicationBuilder UseGatewayExceptionHandling(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(static async (context, next) =>
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException
                && !IsRequestFault(exception)
                && !context.RequestAborted.IsCancellationRequested
                && !context.Response.HasStarted)
            {
                var storeFailure = CatalogStartupRunner.IsControlStoreFailure(exception);
                GatewayLog.UnhandledRequestFailure(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("TheSqlODataMcp.Web.Hosting.Errors"), exception.GetType().Name, storeFailure, context.TraceIdentifier);

                context.Response.Clear();
                context.Response.Headers.CacheControl = "no-store";
                if (storeFailure)
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    context.Response.Headers.RetryAfter = "5";
                }
                else
                {
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                }

                context.Response.ContentType = "application/problem+json";
                var code = storeFailure ? "gateway.storeUnavailable" : "gateway.internalError";
                await context.Response.WriteAsync(
                    JsonSerializer.Serialize(new
                    {
                        type = "urn:thesqlodatamcp:problem:" + code,
                        title = storeFailure ? "The gateway state store is temporarily unavailable" : "The gateway could not complete the request",
                        status = context.Response.StatusCode,
                        code,
                        traceId = context.TraceIdentifier,
                    }),
                    context.RequestAborted).ConfigureAwait(false);
            }
        });
    }
}
