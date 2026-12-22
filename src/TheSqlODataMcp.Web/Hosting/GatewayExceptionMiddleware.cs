using System.Text.Json;
using TheSqlODataMcp.Persistence.CatalogStore;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Last-resort error surface for every route the adapters do not already guard (OAuth, backoffice, anything unexpected).
/// The response never depends on the hosting environment: no stack trace, no exception text, no path, only a stable code.
/// A control-store failure (locked, full, read-only, deleted, corrupt) is a temporary 503 with <c>Retry-After</c>, anything
/// else a 500; both are logged with the exception type only.
/// </summary>
public static class GatewayExceptionMiddleware
{
    public static IApplicationBuilder UseGatewayExceptionHandling(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(static async (context, next) =>
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException && !context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
            {
                var storeFailure = CatalogStartupRunner.IsControlStoreFailure(exception);
                GatewayLog.UnhandledRequestFailure(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("TheSqlODataMcp.Web.Hosting.Errors"), exception.GetType().Name, storeFailure);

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
                    }),
                    context.RequestAborted).ConfigureAwait(false);
            }
        });
    }
}
