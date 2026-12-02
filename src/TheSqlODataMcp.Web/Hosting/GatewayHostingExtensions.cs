using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.SqlServer;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Wires the gateway's hosting services: validated configuration, the control store, the provider-backed
/// catalog source, readiness state, forwarded-header trust and the startup pipeline.
/// </summary>
public static class GatewayHostingExtensions
{
    public static IServiceCollection AddGatewayHosting(
        this IServiceCollection services,
        IConfiguration configuration,
        string contentRoot)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(contentRoot);

        services.AddOptions<GatewayOptions>()
            .Configure<IConfiguration>(static (options, source) => GatewayOptionsBinder.Bind(source, options))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GatewayOptions>>(new GatewayOptionsValidator(contentRoot));

        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<GatewayOptions>>().Value;
            var validation = new GatewayOptionsValidator(contentRoot).Validate(name: null, options);
            if (validation.Failed)
            {
                throw new GatewayConfigurationException(validation.Failures?.ToArray() ?? ["Unknown configuration failure."]);
            }

            return GatewaySettings.Create(options, contentRoot);
        });

        services.AddDbContext<ControlStoreDbContext>((provider, options) =>
            options.UseSqlite(provider.GetRequiredService<GatewaySettings>().ControlStoreConnectionString));

        services.AddSingleton<ITechnicalCatalogSource>(provider =>
        {
            var settings = provider.GetRequiredService<GatewaySettings>();
            return new SqlServerTechnicalCatalogSource(settings.SourceConnectionString, settings.DataSource);
        });

        services.AddSingleton<GatewayReadiness>();
        services.AddSingleton<GatewayCatalog>();
        services.AddSingleton(provider => provider.GetRequiredService<GatewaySettings>().McpOriginPolicy);
        services.AddHostedService<CatalogStartupService>();

        // Default-deny: when forwarded headers are disabled every trust list is empty, so no proxy is
        // trusted. When enabled, only the explicitly configured proxies/networks are trusted.
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<GatewaySettings>(static (options, settings) => ConfigureForwardedHeaders(options, settings));

        return services;
    }

    private static void ConfigureForwardedHeaders(ForwardedHeadersOptions options, GatewaySettings settings)
    {
        options.ForwardLimit = settings.ForwardedHeaderLimit;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();

        if (!settings.TrustForwardedHeaders)
        {
            // ASP.NET Core treats an empty proxy/network list as "trust every peer". Disabling the header
            // set entirely is the only default-deny configuration (TS-06).
            options.ForwardedHeaders = ForwardedHeaders.None;
            return;
        }

        options.ForwardedHeaders =
            ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;

        foreach (var proxy in settings.TrustedProxies)
        {
            options.KnownProxies.Add(proxy);
        }

        foreach (var network in settings.TrustedNetworks)
        {
            options.KnownIPNetworks.Add(network);
        }
    }
}

/// <summary>Anonymous health surface: liveness and readiness only, no catalog data.</summary>
public static class GatewayHealthEndpoints
{
    public static IEndpointRouteBuilder MapGatewayHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/health/live", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { status = "live" });
        });

        endpoints.MapGet("/health/ready", (HttpContext context) =>
        {
            var readiness = context.RequestServices.GetRequiredService<GatewayReadiness>();
            var current = readiness.Current;
            context.Response.Headers.CacheControl = "no-store";

            return current.IsReady
                ? Results.Json(new
                {
                    status = "ready",
                    catalogRevision = current.CatalogRevision,
                    entities = current.EntityCount,
                    warnings = current.Warnings,
                })
                : Results.Json(
                    new
                    {
                        status = "not-ready",
                        reason = current.Reason,
                    },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        });

        return endpoints;
    }
}
