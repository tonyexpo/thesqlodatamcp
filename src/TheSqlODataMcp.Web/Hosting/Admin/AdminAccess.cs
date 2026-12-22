using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace TheSqlODataMcp.Web.Hosting.Admin;

/// <summary>Names and limits of the backoffice access model (SQL-11, ADR 0025).</summary>
public static class AdminAccess
{
    public const string Scheme = "TheSqlODataMcp.Admin";
    public const string Policy = "GatewayAdmin";
    public const string AdminClaim = "gateway:admin";
    public const string SessionClaim = "gateway:admin-session";
    public const string CookieName = "TheSqlODataMcp.Admin";
    public const string BasePath = "/admin";
    public const string LoginPath = "/admin/login";
    public const int SessionMinutes = 30;
    public const int MaxSessions = 10;
    public const int MaxTokenLength = 512;
    public const int LoginAttemptsPerWindow = 5;
    public static readonly TimeSpan LoginWindow = TimeSpan.FromMinutes(5);
    public const long MaxUploadBytes = 14L * 1024 * 1024;
    public const long MaxFormBytes = 16L * 1024;

    public static bool IsAdminPath(PathString path) => path.StartsWithSegments(BasePath, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Server-side registry of live backoffice sessions. A session cookie is valid only while its identifier is registered
/// and unexpired, so logout, expiry and a process restart end a session immediately even if the cookie is stolen.
/// Sessions are absolute (<see cref="AdminAccess.SessionMinutes"/> minutes) and never extended.
/// </summary>
public sealed class AdminSessionRegistry(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> sessions = new(StringComparer.Ordinal);

    public (string Id, DateTimeOffset ExpiresAt) Create()
    {
        var now = timeProvider.GetUtcNow();
        foreach (var (id, expires) in sessions)
        {
            if (expires <= now)
            {
                sessions.TryRemove(id, out _);
            }
        }

        while (sessions.Count >= AdminAccess.MaxSessions)
        {
            var oldest = sessions.OrderBy(static pair => pair.Value).First().Key;
            sessions.TryRemove(oldest, out _);
        }

        var sessionId = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expiresAt = now.AddMinutes(AdminAccess.SessionMinutes);
        sessions[sessionId] = expiresAt;
        return (sessionId, expiresAt);
    }

    public bool IsValid(string? sessionId) =>
        sessionId is not null && sessions.TryGetValue(sessionId, out var expires) && expires > timeProvider.GetUtcNow();

    public void End(string? sessionId)
    {
        if (sessionId is not null)
        {
            sessions.TryRemove(sessionId, out _);
        }
    }
}

/// <summary>Configures the backoffice cookie: short, absolute, HttpOnly, SameSite=Strict, scoped to <c>/admin</c>.</summary>
internal sealed class AdminCookieSetup(TimeProvider timeProvider, AdminSessionRegistry sessions, GatewaySettings settings) : IConfigureNamedOptions<CookieAuthenticationOptions>
{
    public void Configure(string? name, CookieAuthenticationOptions options)
    {
        if (!string.Equals(name, AdminAccess.Scheme, StringComparison.Ordinal))
        {
            return;
        }

        options.TimeProvider = timeProvider;
        options.Cookie.Name = AdminAccess.CookieName;
        options.Cookie.Path = AdminAccess.BasePath;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = TheSqlODataMcp.Web.Hosting.OAuth.OAuthHostingExtensions.CookieSecurePolicyFor(settings);
        options.ExpireTimeSpan = TimeSpan.FromMinutes(AdminAccess.SessionMinutes);
        options.SlidingExpiration = false;
        options.LoginPath = AdminAccess.LoginPath;
        options.Events.OnRedirectToLogin = static context =>
        {
            if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
            {
                context.Response.Redirect(AdminAccess.LoginPath);
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }

            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = static context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = async context =>
        {
            var sessionId = context.Principal?.FindFirstValue(AdminAccess.SessionClaim);
            if (!sessions.IsValid(sessionId))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(AdminAccess.Scheme).ConfigureAwait(false);
            }
        };
    }

    public void Configure(CookieAuthenticationOptions options) => Configure(AdminAccess.Scheme, options);
}

public static class AdminHostingExtensions
{
    /// <summary>Registers the backoffice cookie scheme, session registry, policy and operation services.</summary>
    public static IServiceCollection AddGatewayAdmin(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<AdminSessionRegistry>();
        services.AddSingleton<AdminOperationGate>();
        services.AddSingleton<AdminLoginFailureAudit>();
        services.AddSingleton<IConfigureOptions<CookieAuthenticationOptions>, AdminCookieSetup>();
        services.AddScoped<AdminOperations>();
        services.AddAuthentication().AddCookie(AdminAccess.Scheme);
        services.AddAuthorizationBuilder().AddPolicy(AdminAccess.Policy, static policy => policy
            .AddAuthenticationSchemes(AdminAccess.Scheme)
            .RequireAuthenticatedUser()
            .RequireClaim(AdminAccess.AdminClaim, "true"));
        services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = AdminAccess.MaxUploadBytes;
            options.ValueLengthLimit = (int)AdminAccess.MaxFormBytes;
            options.MultipartHeadersLengthLimit = 8 * 1024;
            options.ValueCountLimit = 64;
        });
        return services;
    }

    internal static ClaimsPrincipal CreateAdminPrincipal(string sessionId)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "administrator"), new Claim(AdminAccess.AdminClaim, "true"), new Claim(AdminAccess.SessionClaim, sessionId)],
            AdminAccess.Scheme);
        return new ClaimsPrincipal(identity);
    }
}

/// <summary>Serializes the heavy backoffice operations (introspection, activation, pruning) so activations cannot race.</summary>
public sealed class AdminOperationGate : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public void Dispose() => gate.Dispose();

    public async Task<IDisposable?> TryEnterAsync(CancellationToken cancellationToken) =>
        await gate.WaitAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false) ? new Releaser(gate) : null;

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
