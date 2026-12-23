using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace TheSqlODataMcp.Web.Hosting.OAuth;

/// <summary>The outcome of one RFC 7591 registration request.</summary>
public sealed record ClientRegistrationResult(int StatusCode, string? Error, string? Description, IReadOnlyDictionary<string, object?>? Response)
{
    public bool Succeeded => Error is null;

    public static ClientRegistrationResult Failure(int status, string error, string description) => new(status, error, description, null);
}

/// <summary>Per-host state of dynamic registration: the registration gate and the prune throttle (shared by all requests).</summary>
public sealed class ClientRegistrationState : IDisposable
{
    internal readonly SemaphoreSlim Gate = new(1, 1);
    internal long LastPruneTicks = long.MinValue;

    public void Dispose() => Gate.Dispose();
}

/// <summary>
/// Bounded dynamic registration of public clients (RFC 7591, handoff §14). OpenIddict has no registration endpoint, so
/// this application-owned service validates the metadata strictly, stores the client through OpenIddict's manager and
/// enforces <c>OAuth:DynamicRegistrationLimit</c>. Only public, PKCE-protected authorization-code clients are created:
/// no secret is ever issued, and no management (RFC 7592) credentials exist.
/// </summary>
public sealed class ClientRegistrationService(
    IOpenIddictApplicationManager applications,
    IOpenIddictTokenManager tokens,
    GatewaySettings settings,
    TimeProvider timeProvider,
    ClientRegistrationState state,
    ILogger<ClientRegistrationService> logger)
{
    public const int MaxBodyBytes = 8 * 1024;
    public const int MaxRedirectUris = 5;
    public const int MaxRedirectUriLength = 2048;
    public const int MaxClientNameLength = 100;
    public const string CreatedAtProperty = "gateway.createdAt";
    public const string SourceProperty = "gateway.source";
    public const string SourceDynamic = "dcr";

    /// <summary>
    /// How long a registration may sit without ever being used to obtain a token. Long enough for a person to finish the
    /// consent page, short enough that an anonymous caller cannot hold the registration slots for long.
    /// </summary>
    internal static readonly TimeSpan UnusedClientAge = TimeSpan.FromMinutes(15);

    /// <summary>Exposed so tests advance a clock by exactly the policy, not a copy of it.</summary>
    public static TimeSpan UnusedClientAgeForTests => UnusedClientAge;

    private static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(30);

    // v1 is one process (SQLite control store), so a per-host gate makes count-prune-count-create atomic.
    private SemaphoreSlim RegistrationGate => state.Gate;

    public async Task<ClientRegistrationResult> RegisterAsync(JsonElement body, CancellationToken cancellationToken)
    {
        try
        {
            return await RegisterCoreAsync(body, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (!cancellationToken.IsCancellationRequested)
        {
            // JsonElement.GetString throws on an escaped lone surrogate (\ud800) that parsing accepted: caller input, not a fault.
            return Invalid("invalid_client_metadata", "The registration request contains text that is not valid Unicode.");
        }
    }

    private async Task<ClientRegistrationResult> RegisterCoreAsync(JsonElement body, CancellationToken cancellationToken)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return Invalid("invalid_client_metadata", "The registration request must be a JSON object.");
        }

        if (settings.PublicBaseUrl is not { } baseUrl)
        {
            return ClientRegistrationResult.Failure(StatusCodes.Status503ServiceUnavailable, "temporarily_unavailable", "OAuth is not configured.");
        }

        var name = ReadName(body, out var nameError);
        if (nameError is not null)
        {
            return Invalid("invalid_client_metadata", nameError);
        }

        var redirects = ReadRedirectUris(body, out var redirectError);
        if (redirectError is not null)
        {
            return Invalid("invalid_redirect_uri", redirectError);
        }

        var method = ReadString(body, "token_endpoint_auth_method") ?? ClientAuthenticationMethods.None;
        if (method != "none")
        {
            return Invalid("invalid_client_metadata", "Only public clients are supported: token_endpoint_auth_method must be 'none'.");
        }

        var grants = ReadStringArray(body, "grant_types", [GrantTypes.AuthorizationCode], out var grantError);
        if (grantError is not null || grants.Any(grant => grant is not (GrantTypes.AuthorizationCode or GrantTypes.RefreshToken)) || !grants.Contains(GrantTypes.AuthorizationCode))
        {
            return Invalid("invalid_client_metadata", "grant_types must include authorization_code and may add refresh_token; no other grant is supported.");
        }

        var responses = ReadStringArray(body, "response_types", [ResponseTypes.Code], out var responseError);
        if (responseError is not null || responses.Count != 1 || responses[0] != ResponseTypes.Code)
        {
            return Invalid("invalid_client_metadata", "response_types must be [\"code\"].");
        }

        var scopes = ReadScopes(body, out var scopeError);
        if (scopeError is not null)
        {
            return Invalid("invalid_client_metadata", scopeError);
        }

        var now = timeProvider.GetUtcNow();
        await RegistrationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RegisterCoreAsync(now, baseUrl, name, redirects, grants, responses, scopes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            RegistrationGate.Release();
        }
    }

    private async Task<ClientRegistrationResult> RegisterCoreAsync(
        DateTimeOffset now,
        Uri baseUrl,
        string name,
        List<string> redirects,
        IReadOnlyList<string> grants,
        IReadOnlyList<string> responses,
        IReadOnlyList<string> scopes,
        CancellationToken cancellationToken)
    {
        if (await applications.CountAsync(cancellationToken).ConfigureAwait(false) >= settings.OAuth.DynamicRegistrationLimit)
        {
            // The scan is linear in the number of clients and an anonymous caller can trigger it, so it runs at most
            // once per interval; between runs a full table simply answers 429.
            var nowTicks = now.UtcTicks;
            var last = Interlocked.Read(ref state.LastPruneTicks);
            if (last == long.MinValue || nowTicks - last >= PruneInterval.Ticks)
            {
                await PruneUnusedAsync(now, cancellationToken).ConfigureAwait(false);
                Interlocked.Exchange(ref state.LastPruneTicks, nowTicks);
            }

            if (await applications.CountAsync(cancellationToken).ConfigureAwait(false) >= settings.OAuth.DynamicRegistrationLimit)
            {
                GatewayLog.RegistrationLimitReached(logger, settings.OAuth.DynamicRegistrationLimit);
                return ClientRegistrationResult.Failure(StatusCodes.Status429TooManyRequests, "registration_limit_reached", "The registration limit has been reached; try again later.");
            }
        }

        var clientId = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientType = ClientTypes.Public,
            ConsentType = ConsentTypes.Explicit,
            ApplicationType = ApplicationTypes.Native,
            DisplayName = name,
        };

        foreach (var redirect in redirects)
        {
            descriptor.RedirectUris.Add(new Uri(redirect, UriKind.Absolute));
        }

        descriptor.Permissions.UnionWith(
        [
            Permissions.Endpoints.Authorization,
            Permissions.Endpoints.Token,
            Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.AuthorizationCode,
            Permissions.ResponseTypes.Code,
        ]);

        if (grants.Contains(GrantTypes.RefreshToken))
        {
            descriptor.Permissions.Add(Permissions.GrantTypes.RefreshToken);
        }

        foreach (var scope in scopes)
        {
            descriptor.Permissions.Add(Permissions.Prefixes.Scope + scope);
        }

        foreach (var resource in GatewayOAuth.Resources(baseUrl))
        {
            descriptor.Permissions.Add(Permissions.Prefixes.Resource + resource);
        }

        descriptor.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        descriptor.Properties[CreatedAtProperty] = JsonSerializer.SerializeToElement(now.ToString("O", CultureInfo.InvariantCulture));
        descriptor.Properties[SourceProperty] = JsonSerializer.SerializeToElement(SourceDynamic);

        await applications.CreateAsync(descriptor, cancellationToken).ConfigureAwait(false);
        GatewayLog.ClientRegistered(logger, redirects.Count);

        return new ClientRegistrationResult(
            StatusCodes.Status201Created,
            null,
            null,
            new Dictionary<string, object?>
            {
                ["client_id"] = clientId,
                ["client_id_issued_at"] = now.ToUnixTimeSeconds(),
                ["client_name"] = name,
                ["redirect_uris"] = redirects,
                ["grant_types"] = grants,
                ["response_types"] = responses,
                ["token_endpoint_auth_method"] = "none",
                ["scope"] = string.Join(' ', scopes),
            });
    }

    /// <summary>
    /// Deletes dynamically registered clients that never obtained any token row (an authorization code is one) and are older
    /// than <see cref="UnusedClientAge"/>. A client an administrator approved keeps its slot until its token rows are
    /// pruned by maintenance; only clients nobody approved are reclaimed here.
    /// </summary>
    public async Task<int> PruneUnusedAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var removed = 0;
        var candidates = new List<object>();
        await foreach (var application in applications.ListAsync(count: 10_000, offset: 0, cancellationToken).ConfigureAwait(false))
        {
            var properties = await applications.GetPropertiesAsync(application, cancellationToken).ConfigureAwait(false);
            if (!properties.TryGetValue(SourceProperty, out var source) || source.GetString() != SourceDynamic
                || !properties.TryGetValue(CreatedAtProperty, out var created)
                || !DateTimeOffset.TryParse(created.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var createdAt)
                || now - createdAt < UnusedClientAge)
            {
                continue;
            }

            candidates.Add(application);
        }

        foreach (var application in candidates)
        {
            var id = await applications.GetIdAsync(application, cancellationToken).ConfigureAwait(false);
            var hasToken = false;
            await foreach (var token in tokens.FindByApplicationIdAsync(id!, cancellationToken).ConfigureAwait(false))
            {
                _ = token;
                hasToken = true;
                break;
            }

            if (!hasToken)
            {
                try
                {
                    await applications.DeleteAsync(application, cancellationToken).ConfigureAwait(false);
                    removed++;
                }
                catch (OpenIddictExceptions.ConcurrencyException)
                {
                    // The maintenance tick or another registration removed it first.
                }
            }
        }

        return removed;
    }

    private static ClientRegistrationResult Invalid(string error, string description) =>
        ClientRegistrationResult.Failure(StatusCodes.Status400BadRequest, error, description);

    private static string ReadName(JsonElement body, out string? error)
    {
        error = null;
        if (!body.TryGetProperty("client_name", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return "Unnamed client";
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            error = "client_name must be a string.";
            return string.Empty;
        }

        var value = SanitizeName(element.GetString()!);
        if (value.Length is 0 or > MaxClientNameLength)
        {
            error = $"client_name must be 1-{MaxClientNameLength} characters.";
        }

        return value;
    }

    /// <summary>
    /// The name is shown on the consent page, so it may not carry control, format (bidi override, zero width), separator
    /// or unassigned characters, and runs of white space collapse to one space.
    /// </summary>
    internal static string SanitizeName(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        var previousSpace = false;
        foreach (var character in value)
        {
            var category = char.GetUnicodeCategory(character);
            if (IsInvisiblePlaceholder(character) || category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.Surrogate)
            {
                continue;
            }

            var isSpace = char.IsWhiteSpace(character);
            if (isSpace && previousSpace)
            {
                continue;
            }

            builder.Append(isSpace ? ' ' : character);
            previousSpace = isSpace;
        }

        var result = builder.ToString().Trim();
        // A name made only of punctuation or look-alike blanks would render as an empty heading on the consent page.
        return result.Any(char.IsLetterOrDigit) ? result : string.Empty;
    }

    /// <summary>Code points that render as blank but are letters or symbols to Unicode (Hangul fillers, braille blank).</summary>
    private static bool IsInvisiblePlaceholder(char character) =>
        character is '\u115F' or '\u1160' or '\u3164' or '\uFFA0' or '\u2800' or '\u180E';

    private static List<string> ReadRedirectUris(JsonElement body, out string? error)
    {
        error = null;
        var result = new List<string>();
        if (!body.TryGetProperty("redirect_uris", out var element) || element.ValueKind != JsonValueKind.Array
            || element.GetArrayLength() is 0 or > MaxRedirectUris)
        {
            error = $"redirect_uris must be an array of 1-{MaxRedirectUris} URIs.";
            return result;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !RedirectUriRules.TryNormalize(item.GetString()!, out var normalized))
            {
                error = "Every redirect URI must be an absolute ASCII https URI, or an http URI on localhost, 127.0.0.1 or [::1], without credentials, fragment or wildcard; use punycode for an internationalized host.";
                return result;
            }

            if (!result.Contains(normalized, StringComparer.Ordinal))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    private static string? ReadString(JsonElement body, string name) =>
        body.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private static List<string> ReadStringArray(JsonElement body, string name, string[] fallback, out string? error)
    {
        error = null;
        if (!body.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return [.. fallback];
        }

        var values = new List<string>();
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > 8)
        {
            error = $"{name} must be an array of strings.";
            return values;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = $"{name} must be an array of strings.";
                return values;
            }

            if (!values.Contains(item.GetString()!, StringComparer.Ordinal))
            {
                values.Add(item.GetString()!);
            }
        }

        return values;
    }

    private static List<string> ReadScopes(JsonElement body, out string? error)
    {
        error = null;
        var requested = ReadString(body, "scope");
        if (string.IsNullOrWhiteSpace(requested))
        {
            return [.. GatewayOAuth.SupportedScopes];
        }

        var scopes = requested.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
        if (scopes.Count == 0 || scopes.Any(scope => !GatewayOAuth.SupportedScopes.Contains(scope, StringComparer.Ordinal)))
        {
            error = $"scope may only contain: {string.Join(", ", GatewayOAuth.SupportedScopes)}.";
        }

        return scopes;
    }
}

/// <summary>Redirect URI policy shared by registration and tests (RFC 8252 loopback and https only).</summary>
public static class RedirectUriRules
{
    public static bool TryNormalize(string value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value) || value.Length > ClientRegistrationService.MaxRedirectUriLength
            || !System.Text.Ascii.IsValid(value)
            || value.Contains('*', StringComparison.Ordinal) || value.Any(char.IsControl)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) || value.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        var loopback = uri.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1";
        var acceptable = uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && loopback);
        if (!acceptable)
        {
            return false;
        }

        normalized = uri.AbsoluteUri;
        return System.Text.Ascii.IsValid(normalized);
    }
}
