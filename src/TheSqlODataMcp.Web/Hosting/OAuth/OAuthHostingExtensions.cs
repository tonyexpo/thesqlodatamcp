using System.Net.Http.Headers;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation;
using OpenIddict.Validation.AspNetCore;
using TheSqlODataMcp.Protocols.JsonApi;
using TheSqlODataMcp.Web.Hosting.Admin;
using TheSqlODataMcp.Web.Hosting.Security;

namespace TheSqlODataMcp.Web.Hosting.OAuth;

/// <summary>Registers and mounts the standalone OAuth server and token validation (SQL-10, ADR 0024).</summary>
public static class OAuthHostingExtensions
{
    private const int AuthorizePostsPerWindow = 10;
    private const int RegistrationsPerWindow = 20;
    private const int TokenRequestsPerWindow = 60;

    public static IServiceCollection AddGatewayOAuth(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOpenIddict()
            .AddServer(server =>
            {
                server.SetAuthorizationEndpointUris(GatewayOAuth.AuthorizePath)
                    .SetTokenEndpointUris(GatewayOAuth.TokenPath)
                    .SetRevocationEndpointUris(GatewayOAuth.RevocationPath)
                    .SetConfigurationEndpointUris(GatewayOAuth.OpenIdConfigurationPath, GatewayOAuth.AuthorizationServerMetadataPath)
                    .SetJsonWebKeySetEndpointUris(GatewayOAuth.JwksPath);

                server.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow().RequireProofKeyForCodeExchange();
                server.UseReferenceAccessTokens().UseReferenceRefreshTokens();
                server.DisableAccessTokenEncryption();

                server.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough();

                server.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(builder =>
                    builder.UseSingletonHandler<AdvertiseRegistrationEndpoint>().SetOrder(1_000_000_000));
            })
            .AddValidation(validation =>
            {
                validation.UseLocalServer();
                // Bearer tokens are read from the Authorization header only (RFC 9728 metadata advertises "header"). The
                // query-string and form-body forms would put a token into request targets, proxy logs and referrers, and
                // the form form makes the server read an anonymous request body before authentication.
                validation.UseAspNetCore()
                    .DisableAccessTokenExtractionFromQueryString()
                    .DisableAccessTokenExtractionFromBodyForm();
                validation.EnableAuthorizationEntryValidation();
                validation.EnableTokenEntryValidation();
            });

        services.AddSingleton<IConfigureOptions<OpenIddictServerOptions>, OAuthServerSetup>();
        services.AddSingleton<IConfigureOptions<OpenIddictServerAspNetCoreOptions>, OAuthAspNetCoreSetup>();
        services.AddSingleton<IConfigureOptions<OpenIddictValidationOptions>, OAuthValidationSetup>();

        services.AddSingleton<ClientRegistrationState>();
        services.AddScoped<ClientRegistrationService>();
        services.AddScoped<OAuthAdministration>();
        services.AddHostedService<OAuthMaintenanceService>();

        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = "TheSqlODataMcp.Antiforgery";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.FormFieldName = OAuthEndpoints.AntiforgeryFormField;
        });
        // The antiforgery cookie stays SameAsRequest on purpose: ASP.NET Core's antiforgery service throws when its cookie is
        // required to be Secure and the request it sees is http, which is exactly what an app behind a TLS-terminating proxy
        // without trusted forwarded headers sees. The cookie is HttpOnly, SameSite=Strict, carries no session and is only a
        // double-submit token; the session cookie below is the one that is always Secure under an https public URL.

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = static (context, _) =>
            {
                context.HttpContext.Response.Headers.RetryAfter = "60";
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return ValueTask.CompletedTask;
            };
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(static context =>
            {
                var path = context.Request.Path;
                var client = ClientAddress.Key(context.Connection.RemoteIpAddress);
                if (HttpMethods.IsPost(context.Request.Method))
                {
                    if (path.StartsWithSegments(AdminAccess.LoginPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return Window("admin-login:" + client, AdminAccess.LoginAttemptsPerWindow, AdminAccess.LoginWindow);
                    }

                    if (path.StartsWithSegments(GatewayOAuth.AuthorizePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return Window("authorize:" + client, AuthorizePostsPerWindow, TimeSpan.FromMinutes(5));
                    }

                    if (path.StartsWithSegments(GatewayOAuth.RegistrationPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return Window("register:" + client, RegistrationsPerWindow, TimeSpan.FromMinutes(10));
                    }

                    if (path.StartsWithSegments(GatewayOAuth.TokenPath, StringComparison.OrdinalIgnoreCase)
                        || path.StartsWithSegments(GatewayOAuth.RevocationPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return Window("token:" + client, TokenRequestsPerWindow, TimeSpan.FromMinutes(1));
                    }
                }

                return RateLimitPartition.GetNoLimiter("unlimited");
            });
        });

        return services;
    }

    /// <summary>Always when the public URL is https; the request scheme only for the loopback/development http modes.</summary>
    public static CookieSecurePolicy CookieSecurePolicyFor(GatewaySettings settings) =>
        settings.PublicBaseUrl is { Scheme: "https" } ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;

    private static RateLimitPartition<string> Window(string key, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = window,
            QueueLimit = 0,
            AutoReplenishment = true,
        });

    /// <summary>
    /// Mounts the control-store gate and authentication. Until the control store (and with it the key ring) is ready,
    /// everything but the health endpoints answers 503: OpenIddict builds its options from the key ring on the first
    /// authenticated request, so authentication must not run earlier. OAuth routes are 404 when no public URL is set.
    /// A 401 carries the RFC 9728 <c>resource_metadata</c> pointer so MCP clients can discover the authorization server.
    /// </summary>
    public static IApplicationBuilder UseGatewayAuthentication(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var settings = app.ApplicationServices.GetRequiredService<GatewaySettings>();
        var state = app.ApplicationServices.GetRequiredService<GatewayControlStoreState>();

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            if (IsOAuthPath(path) && settings.PublicBaseUrl is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (AdminAccess.IsAdminPath(path) && !settings.AdminEnabled)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (!state.IsReady && !path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
            {
                if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                {
                    await JsonApiProblems.WriteAsync(context, "gateway.notReady", "The gateway is starting; retry shortly.").ConfigureAwait(false);
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "5";
                context.Response.Headers.CacheControl = "no-store";
                return;
            }

            if (settings.PublicBaseUrl is { } baseUrl)
            {
                context.Response.OnStarting(static boxed =>
                {
                    var (response, url) = ((HttpResponse, string))boxed;
                    if (response.StatusCode == StatusCodes.Status401Unauthorized)
                    {
                        AddResourceMetadata(response, url);
                    }

                    return Task.CompletedTask;
                }, (context.Response, GatewayOAuth.ProtectedResourceMetadataUrl(baseUrl, path)));
            }

            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (InvalidDataException) when (!context.Response.HasStarted)
            {
                // Token validation reads the form body of any POST; an oversized or over-long form is a client error,
                // not a server fault, and must never surface as an unhandled exception.
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.Headers.CacheControl = "no-store";
            }
        });

        // The branch has its own property bag, so tell WebApplication that authentication is mounted explicitly;
        // otherwise it would add UseAuthentication again at the very start of the pipeline, ahead of this gate.
        app.Properties["__AuthenticationMiddlewareSet"] = true;
        app.UseWhen(_ => state.IsReady, branch => branch.UseAuthentication());
        return app;
    }

    private static bool IsOAuthPath(PathString path) =>
        path.StartsWithSegments("/connect", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/.well-known", StringComparison.OrdinalIgnoreCase);

    private static void AddResourceMetadata(HttpResponse response, string metadataUrl)
    {
        var existing = response.Headers.WWWAuthenticate;
        var challenge = $"resource_metadata=\"{metadataUrl}\"";
        if (existing.Count == 0)
        {
            response.Headers.WWWAuthenticate = "Bearer " + challenge;
            return;
        }

        var updated = new List<string>(existing.Count);
        foreach (var value in existing)
        {
            if (value is null || value.Contains("resource_metadata=", StringComparison.Ordinal)
                || !value.StartsWith("Bearer", StringComparison.OrdinalIgnoreCase))
            {
                updated.Add(value ?? string.Empty);
                continue;
            }

            updated.Add(value.Length == "Bearer".Length ? "Bearer " + challenge : value + ", " + challenge);
        }

        response.Headers.WWWAuthenticate = new StringValues([.. updated]);
    }

    /// <summary>Adds the RFC 8414 <c>registration_endpoint</c> to the discovery document (OpenIddict has no DCR endpoint).</summary>
    private sealed class AdvertiseRegistrationEndpoint : IOpenIddictServerHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>
    {
        public ValueTask HandleAsync(OpenIddictServerEvents.HandleConfigurationRequestContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if ((context.Issuer ?? context.Transaction.Options.Issuer) is { } issuer)
            {
                context.Metadata["registration_endpoint"] = GatewayOAuth.Canonical(issuer) + GatewayOAuth.RegistrationPath;
            }

            return ValueTask.CompletedTask;
        }
    }
}
