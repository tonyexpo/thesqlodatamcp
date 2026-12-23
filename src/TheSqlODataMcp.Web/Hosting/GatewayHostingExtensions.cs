using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.CatalogStore;
using Microsoft.AspNetCore.Authentication;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.Protocols.JsonApi;
using TheSqlODataMcp.Protocols.Mcp;
using TheSqlODataMcp.Protocols.OData;
using TheSqlODataMcp.SqlServer;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using TheSqlODataMcp.Persistence.Security;
using OpenIddict.Validation.AspNetCore;
using TheSqlODataMcp.Web.Hosting.Admin;
using TheSqlODataMcp.Web.Hosting.OAuth;
using TheSqlODataMcp.Web.Hosting.Security;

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

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<GatewayControlStoreState>();
        services.AddSingleton<GatewayCryptoKeyRing>();
        services.AddSingleton<GatewayKeyMaterialHolder>();
        services.AddSingleton<ControlStoreInstanceLock>();
        services.AddSingleton<ControlStoreHealth>();
        services.AddScoped<ApprovalTokenStore>();
        services.AddScoped<AdminAuditStore>();

        // OpenIddict's entities live in the control store (ADR 0023); the server and validation are added below (ADR 0024).
        services.AddOpenIddict().AddCore(core => core.UseEntityFrameworkCore().UseDbContext<ControlStoreDbContext>());
        services.AddGatewayOAuth();
        services.AddGatewayAdmin();

        // Data Protection keys persist in the control store, encrypted with a key derived from the master secret.
        services.AddSingleton<ControlStoreXmlRepository>();
        services.AddSingleton<ControlStoreXmlEncryptor>();
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>, ControlStoreKeyManagementSetup>();
        services.AddDataProtection().SetApplicationName("TheSqlODataMcp");

        services.AddSingleton<GatewayReadiness>();
        services.AddSingleton<GatewayCatalog>();
        services.AddSingleton<IApiSnapshotProvider, GatewayApiSnapshotProvider>();
        services.AddSingleton<IQueryEngine>(provider =>
        {
            var settings = provider.GetRequiredService<GatewaySettings>();
            return new SqlServerQueryExecutor(settings.SourceConnectionString, settings.ExecutionOptions);
        });

        // Deny by default: data routes require an authenticated principal and the only way to obtain one is a valid
        // OAuth access token (OpenIddict validation). Hosts (and tests) replace the default scheme to prove the
        // success path.
        services.AddAuthentication(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        services.AddAuthorizationBuilder()
            .AddPolicy(GatewayAccess.ApiPolicy, static policy => policy.RequireAuthenticatedUser());
        services.AddSingleton(provider => provider.GetRequiredService<GatewaySettings>().McpOriginPolicy);
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<GatewaySettings>();
            return new McpAdapterOptions
            {
                Limits = settings.QueryLimits.Structural,
                QueryLimits = settings.QueryLimits,
                AuthorizationPolicy = GatewayAccess.ApiPolicy,
                IsOriginAllowed = settings.McpOriginPolicy.IsAllowed,
                ODataEnabled = settings.Features.OData,
            };
        });
        services.AddMcpAdapter();
        services.AddHostedService<ControlStoreInitializer>();
        services.AddHostedService<CatalogStartupService>();

        // Default-deny: when forwarded headers are disabled every trust list is empty, so no proxy is
        // trusted. When enabled, only the explicitly configured proxies/networks are trusted.
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<GatewaySettings>(static (options, settings) => ConfigureForwardedHeaders(options, settings));

        // The framework reads the Data Protection key ring when the host starts, which on a first start is before the control
        // store has its tables: a clean install would log a stack trace for a condition that fixes itself. The ring is read
        // on first use instead, and the control-store gate only lets a caller that needs it through after the migration.
        // Every AddDataProtection call (OpenIddict, antiforgery, cookies) registers the warm-up again, so this runs last.
        foreach (var warmUp in services
            .Where(static descriptor => descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType?.Name == "DataProtectionHostedService")
            .ToArray())
        {
            services.Remove(warmUp);
        }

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

/// <summary>Maps the feature-gated data adapters. Every route requires the <see cref="GatewayAccess.ApiPolicy"/> policy.</summary>
public static class GatewayApiEndpoints
{
    public static IEndpointRouteBuilder MapGatewayApis(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var settings = endpoints.ServiceProvider.GetRequiredService<GatewaySettings>();

        if (settings.Features.JsonApi)
        {
            endpoints.MapJsonApi(new JsonApiOptions
            {
                Limits = settings.QueryLimits.Structural,
                QueryLimits = settings.QueryLimits,
                EnableQueryMethod = settings.Features.HttpQueryMethod,
                AuthorizationPolicy = GatewayAccess.ApiPolicy,
            });
        }

        if (settings.Features.OData)
        {
            endpoints.MapOData(new ODataOptions
            {
                PageSize = settings.ODataPageSize,
                QueryLimits = settings.QueryLimits,
                AuthorizationPolicy = GatewayAccess.ApiPolicy,
                PublicBaseUrl = settings.PublicBaseUrl,
            });
        }

        if (settings.Features.Mcp)
        {
            endpoints.MapMcpAdapter(endpoints.ServiceProvider.GetRequiredService<McpAdapterOptions>());
        }

        return endpoints;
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

        endpoints.MapGet("/health/ready", async (HttpContext context) =>
        {
            var readiness = context.RequestServices.GetRequiredService<GatewayReadiness>();
            var current = readiness.Current;
            context.Response.Headers.CacheControl = "no-store";

            var controlStore = context.RequestServices.GetRequiredService<GatewayControlStoreState>();
            if (!controlStore.IsReady && controlStore.FailureReason is { } blocked)
            {
                // An operator-actionable failure (wrong key, newer database, second instance) is reported whatever the catalog says.
                current = current with { IsReady = false, Status = "not-ready", Reason = blocked };
            }
            else if (current.IsReady && !controlStore.IsReady)
            {
                current = current with { IsReady = false, Status = "not-ready", Reason = GatewayReadinessReasons.SecurityStoreStarting };
            }

            if (current.IsReady && !await context.RequestServices.GetRequiredService<ControlStoreHealth>().IsHealthyAsync(context.RequestAborted).ConfigureAwait(false))
            {
                current = current with { IsReady = false, Status = "not-ready", Reason = GatewayReadinessReasons.ControlStoreUnavailable };
            }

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
