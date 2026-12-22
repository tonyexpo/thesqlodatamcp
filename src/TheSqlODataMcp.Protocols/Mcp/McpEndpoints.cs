using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace TheSqlODataMcp.Protocols.Mcp;

/// <summary>
/// The MCP adapter: Streamable HTTP in stateless mode at <see cref="McpAdapterOptions.Path"/> (ADR 0027). Stateless means
/// no server-held session, so a reconnect or a restart needs nothing but a new <c>initialize</c>. The endpoint requires the
/// authorization policy and checks the browser <c>Origin</c> before any MCP processing.
/// </summary>
public static class McpEndpoints
{
    private const string LoggerCategory = "TheSqlODataMcp.Protocols.Mcp";

    /// <summary>Registers the MCP server (tools are handled by this assembly; there are no attribute-discovered tools).</summary>
    public static IServiceCollection AddMcpAdapter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddMcpServer(server =>
            {
                server.ServerInfo = new Implementation
                {
                    Name = McpToolCatalog.ServerName,
                    Version = typeof(McpEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0",
                };
                server.ServerInstructions = McpToolCatalog.Instructions;
            })
            .WithHttpTransport(transport => transport.Stateless = true)
            .WithListToolsHandler(McpToolHandlers.ListAsync)
            .WithCallToolHandler(McpToolHandlers.CallAsync);
        return services;
    }

    public static IEndpointRouteBuilder MapMcpAdapter(this IEndpointRouteBuilder endpoints, McpAdapterOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);

        var group = endpoints.MapGroup(string.Empty);
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var origin = context.Request.Headers.Origin.ToString();
            if (!options.IsOriginAllowed(string.IsNullOrEmpty(origin) ? null : origin))
            {
                McpLog.RequestRefused(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory), "origin");
                context.Response.Headers.CacheControl = "no-store";
                return Results.Json(
                    new { jsonrpc = "2.0", id = (object?)null, error = new { code = -32600, message = "The request origin is not allowed." } },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            // Input limits are enforced before parsing: the request body, JSON-RPC envelope included, is capped here. A declared
            // length is refused outright; the server's body-size feature covers chunked bodies that declare none.
            var maxBody = (long)options.Limits.MaxBytes + 16_384;
            if (context.Request.ContentLength is { } declared && declared > maxBody)
            {
                McpLog.RequestRefused(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory), "tooLarge");
                return Results.Json(
                    new { jsonrpc = "2.0", id = (object?)null, error = new { code = -32600, message = "The request is too large." } },
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false })
            {
                limit.MaxRequestBodySize = maxBody;
            }

            context.Response.Headers.CacheControl = "no-store";
            return await next(invocation).ConfigureAwait(false);
        });

        group.MapMcp(options.Path).RequireAuthorization(options.AuthorizationPolicy);
        return endpoints;
    }
}
