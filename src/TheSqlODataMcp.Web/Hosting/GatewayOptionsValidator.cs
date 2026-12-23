using TheSqlODataMcp.Web.Hosting.Security;
using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Options;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Binds the handoff's configuration sections one at a time with unknown-key rejection, so a typo in a
/// trusted-proxy list or an admin token cannot be silently ignored.
/// </summary>
internal static class GatewayOptionsBinder
{
    public static void Bind(IConfiguration configuration, GatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(options);

        options.DataSource = BindSection<DataSourceSection>(configuration, "DataSource");
        options.ControlStore = BindSection<ControlStoreSection>(configuration, "ControlStore");
        options.Catalog = BindSection<CatalogSection>(configuration, "Catalog");
        options.Query = BindSection<QuerySection>(configuration, "Query");
        options.OAuth = BindSection<OAuthSection>(configuration, "OAuth");
        options.Admin = BindSection<AdminSection>(configuration, "Admin");
        options.Security = BindSection<SecuritySection>(configuration, "Security");
        options.Hosting = BindSection<HostingSection>(configuration, "Hosting");
        options.Mcp = BindSection<McpSection>(configuration, "Mcp");
        options.OData = BindSection<ODataSection>(configuration, "OData");
        options.Features = BindSection<FeaturesSection>(configuration, "Features");
        RejectUnknownSections(configuration);
    }

    /// <summary>
    /// Top-level configuration sections the gateway or the ASP.NET host reads. Anything else that has children
    /// (a JSON object, or an environment variable with a double underscore) is a typo such as <c>Hostng</c>
    /// that would otherwise be silently ignored while the intended setting keeps its default.
    /// </summary>
    internal static readonly string[] GatewaySections =
        ["DataSource", "ControlStore", "Catalog", "Query", "OAuth", "Admin", "Security", "Hosting", "Mcp", "OData", "Features"];

    private static readonly string[] HostSections = ["Logging", "Kestrel", "Certificates", "HostFiltering", "Metrics"];

    private static void RejectUnknownSections(IConfiguration configuration)
    {
        // Environment variables are shared with every other program on the machine: names such as
        // __ETC_PROFILE_NIX_SOURCED split into an unnamed section, so for them only a near miss of a gateway
        // section ("Hostng__PublicBaseUrl") is reported. Files, the command line and other providers are the
        // operator's own settings, so every unknown section there is an error.
        var strictKeys = configuration is IConfigurationRoot root
            ? root.Providers
                .Where(static provider => provider is not EnvironmentVariablesConfigurationProvider)
                .SelectMany(static provider => provider.GetChildKeys([], null))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

        var errors = new List<string>();
        foreach (var child in configuration.GetChildren())
        {
            if (string.IsNullOrWhiteSpace(child.Key)
                || !child.GetChildren().Any()
                || GatewaySections.Concat(HostSections).Contains(child.Key, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var suggestion = GatewaySections
                .Select(known => (known, distance: EditDistance(known.ToLowerInvariant(), child.Key.ToLowerInvariant())))
                .OrderBy(static candidate => candidate.distance)
                .First();
            // Short names tolerate one edit, longer ones two: a loose threshold would reject unrelated variables of other programs.
            var nearMiss = suggestion.distance <= (suggestion.known.Length >= 6 ? 2 : 1);
            if (!nearMiss && strictKeys is not null && !strictKeys.Contains(child.Key))
            {
                continue;
            }

            errors.Add(nearMiss
                ? $"Unknown configuration section '{child.Key}'. Did you mean '{suggestion.known}'?"
                : $"Unknown configuration section '{child.Key}'.");
        }

        if (errors.Count > 0)
        {
            throw new GatewayConfigurationException(errors);
        }
    }

    private static int EditDistance(string left, string right)
    {
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var j = 0; j <= right.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    private static T BindSection<T>(IConfiguration configuration, string name)
        where T : class, new()
    {
        try
        {
            return configuration.GetSection(name).Get<T>(static binder => binder.ErrorOnUnknownConfiguration = true) ?? new T();
        }
        catch (InvalidOperationException exception)
        {
            throw new GatewayConfigurationException([$"{name}: {exception.Message}"]);
        }
    }
}

/// <summary>
/// Validates every section at host startup (<c>ValidateOnStart</c>) and aggregates all problems into one
/// secret-free <see cref="GatewayConfigurationException"/>.
/// </summary>
public sealed class GatewayOptionsValidator(string contentRoot) : IValidateOptions<GatewayOptions>
{
    private const int MinimumAdminTokenLength = 32;
    private const int MaximumAdminTokenLength = 512;
    private const int MaximumMcpOrigins = 50;

    private static readonly string[] PlaceholderAdminTokens =
    [
        "changeme",
        "change-me",
        "replace-me",
        "password",
        "admin",
        "secret",
    ];

    private readonly string contentRoot = contentRoot ?? throw new ArgumentNullException(nameof(contentRoot));

    public ValidateOptionsResult Validate(string? name, GatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        ValidateDataSource(options.DataSource, errors);
        ValidateControlStore(options.ControlStore, errors);
        ValidateCatalog(options.Catalog, errors);
        ValidateQuery(options.Query, errors);
        ValidateOAuth(options.OAuth, errors);
        ValidateAdmin(options.Admin, errors);
        ValidateSecurity(options.Security, errors);
        ValidateHosting(options.Hosting, errors);
        ValidateMcp(options.Mcp, errors);
        if (options.Features.OData)
        {
            ValidateOData(options.OData, options.Query, errors);
        }

        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }

    private static void ValidateDataSource(DataSourceSection dataSource, List<string> errors)
    {
        if (!string.Equals(dataSource.Provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("DataSource:Provider must be 'SqlServer' in this release.");
        }

        if (string.IsNullOrWhiteSpace(dataSource.ConnectionString))
        {
            errors.Add("DataSource:ConnectionString is required.");
        }
        else
        {
            try
            {
                var builder = new SqlConnectionStringBuilder(dataSource.ConnectionString);
                if (string.IsNullOrWhiteSpace(builder.DataSource))
                {
                    errors.Add("DataSource:ConnectionString must name a server.");
                }
            }
            catch (ArgumentException)
            {
                // Never echo the value: it is a secret-bearing setting.
                errors.Add("DataSource:ConnectionString is not a valid SQL Server connection string.");
            }
        }

        var schemas = dataSource.IncludedSchemas ?? [];
        if (schemas.Count == 0)
        {
            errors.Add("DataSource:IncludedSchemas must contain at least one schema; discovery never falls back to dbo.");
        }

        if (dataSource.CommandTimeoutSeconds is < 1 or > 600)
        {
            errors.Add("DataSource:CommandTimeoutSeconds must be between 1 and 600.");
        }

        // Reuse the provider's own startup validation for schema/exclusion syntax and duplicate rules.
        try
        {
            _ = new TheSqlODataMcp.SqlServer.SqlServerCatalogIntrospectionOptions(
                schemas,
                dataSource.ExcludedObjects ?? [],
                dataSource.CommandTimeoutSeconds);
        }
        catch (ArgumentException exception)
        {
            errors.Add($"DataSource:IncludedSchemas/ExcludedObjects are invalid: {exception.Message}");
        }
    }

    private static void ValidateControlStore(ControlStoreSection controlStore, List<string> errors)
    {
        if (!string.Equals(controlStore.Provider, "Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("ControlStore:Provider must be 'Sqlite' in this release.");
        }

        if (string.IsNullOrWhiteSpace(controlStore.ConnectionString))
        {
            errors.Add("ControlStore:ConnectionString is required.");
            return;
        }

        try
        {
            var builder = new SqliteConnectionStringBuilder(controlStore.ConnectionString);
            var dataSource = builder.DataSource;
            if (string.IsNullOrWhiteSpace(dataSource))
            {
                errors.Add("ControlStore:ConnectionString must name a database file.");
            }
            else if (builder.Mode == SqliteOpenMode.Memory
                || string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase)
                || dataSource.Contains("mode=memory", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("ControlStore:ConnectionString must be a file-backed database; an in-memory control store cannot survive a restart.");
            }
            else if (dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                // URI-form filenames can encode memory/cache modes in ways that are easy to get wrong; a
                // plain path is the only supported control-store location.
                errors.Add("ControlStore:ConnectionString must be a plain file path; SQLite URI-form connection strings are not supported.");
            }
            else if (IsExistingDirectory(dataSource))
            {
                errors.Add("ControlStore:ConnectionString points to a directory, not a database file.");
            }
        }
        catch (ArgumentException)
        {
            errors.Add("ControlStore:ConnectionString is not a valid SQLite connection string.");
        }
    }

    private static bool IsExistingDirectory(string dataSource)
    {
        try
        {
            return Directory.Exists(Path.GetFullPath(dataSource));
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (PathTooLongException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private void ValidateCatalog(CatalogSection catalog, List<string> errors)
    {
        if (!string.Equals(catalog.ValidationMode, "Strict", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Catalog:ValidationMode must be 'Strict'; no other mode is implemented.");
        }

        if (catalog.RetrySeconds is < 1 or > 3_600)
        {
            errors.Add("Catalog:RetrySeconds must be between 1 and 3600.");
        }

        ValidateOptionalFile(catalog.BootstrapMarkdownPath, "Catalog:BootstrapMarkdownPath", errors);
        ValidateOptionalFile(catalog.BootstrapYamlPath, "Catalog:BootstrapYamlPath", errors);
    }

    private void ValidateOptionalFile(string? configuredPath, string key, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return;
        }

        var resolved = Path.IsPathRooted(configuredPath)
            ? Path.GetFullPath(configuredPath)
            : Path.GetFullPath(configuredPath, contentRoot);

        if (!File.Exists(resolved))
        {
            errors.Add($"{key} does not exist or is not a file.");
        }
    }

    private static void ValidateQuery(QuerySection query, List<string> errors)
    {
        if (query.TimeoutSeconds is < 1 or > 3_600)
        {
            errors.Add("Query:TimeoutSeconds must be between 1 and 3600.");
        }

        if (query.DefaultPageSize < 1)
        {
            errors.Add("Query:DefaultPageSize must be positive.");
        }

        // The published CQM schema fixes joins (8), groupBy (12), page.limit (5000), select (1000), orderBy (12)
        // and arguments (100); a host setting above those caps would advertise and accept limits that the JSON
        // boundary or the schema rejects, so the configuration is refused at startup instead.
        if (query.MaxPageSize < 1 || query.MaxPageSize > 5_000)
        {
            errors.Add("Query:MaxPageSize must be between 1 and 5000 (the published CQM page.limit maximum).");
        }
        else if (query.DefaultPageSize > query.MaxPageSize)
        {
            errors.Add("Query:DefaultPageSize cannot exceed Query:MaxPageSize.");
        }

        if (query.MaxRows is < 1 or > 1_000_000)
        {
            errors.Add("Query:MaxRows must be between 1 and 1000000.");
        }

        if (query.MaxResultBytes is < 1_024 or > 1_073_741_824)
        {
            errors.Add("Query:MaxResultBytes must be between 1024 and 1073741824.");
        }

        if (query.MaxJoins is < 0 or > 8)
        {
            errors.Add("Query:MaxJoins must be between 0 and 8 (the published CQM joins maximum).");
        }

        if (query.MaxGroupByFields is < 0 or > 12)
        {
            errors.Add("Query:MaxGroupByFields must be between 0 and 12 (the published CQM groupBy maximum).");
        }

        if (query.MaxAggregates is < 0 or > 256)
        {
            errors.Add("Query:MaxAggregates must be between 0 and 256.");
        }

        // The fixed request-boundary guard caps JSON nesting at 64. The worst placement is a select expression:
        // document, select array, select item and expression root take 4 levels and each nested operator adds
        // two (arguments array + child expression), so 30 nested operators plus the leaf is the deepest expression
        // a compliant document can carry (binder depth 31). Higher settings would never be reachable.
        if (query.MaxExpressionDepth is < 1 or > 31)
        {
            errors.Add("Query:MaxExpressionDepth must be between 1 and 31 (the fixed 64-level JSON request depth allows at most 31 expression levels).");
        }

        // 100 is the default SqlClient pool ceiling: more permits than pooled connections would only queue inside the driver.
        if (query.MaxConcurrentQueries is < 1 or > 100)
        {
            errors.Add("Query:MaxConcurrentQueries must be between 1 and 100.");
        }

        if (query.MaxQueuedQueries is < 0 or > 1_000)
        {
            errors.Add("Query:MaxQueuedQueries must be between 0 and 1000.");
        }

        // Worst-case buffered result memory is permits x result budget (plus the response copy): keep it inside a sane envelope.
        if (query.MaxConcurrentQueries >= 1 && query.MaxResultBytes >= 1_024
            && (long)query.MaxConcurrentQueries * query.MaxResultBytes > 1_073_741_824L)
        {
            errors.Add("Query:MaxConcurrentQueries x Query:MaxResultBytes must not exceed 1073741824 (1 GiB) of buffered result data.");
        }
    }

    private static void ValidateOAuth(OAuthSection oauth, List<string> errors)
    {
        if (oauth.AccessTokenLifetimeMinutes is < 1 or > 1_440)
        {
            errors.Add("OAuth:AccessTokenLifetimeMinutes must be between 1 and 1440.");
        }

        if (oauth.RefreshTokenLifetimeDays is < 1 or > 365)
        {
            errors.Add("OAuth:RefreshTokenLifetimeDays must be between 1 and 365.");
        }

        if (oauth.DynamicRegistrationLimit is < 1 or > 10_000)
        {
            errors.Add("OAuth:DynamicRegistrationLimit must be between 1 and 10000.");
        }
    }

    private static void ValidateSecurity(SecuritySection security, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(security.MasterKey))
        {
            return;
        }

        try
        {
            var bytes = Convert.FromBase64String(security.MasterKey);
            if (bytes.Length is < GatewayKeyMaterial.MasterKeyBytes or > GatewayKeyMaterial.MaximumConfiguredMasterKeyBytes
                || bytes.Distinct().Count() < 8)
            {
                errors.Add($"Security:MasterKey must be {GatewayKeyMaterial.MasterKeyBytes}-{GatewayKeyMaterial.MaximumConfiguredMasterKeyBytes} random bytes encoded as base64, or empty to use the key file.");
            }
        }
        catch (FormatException)
        {
            errors.Add("Security:MasterKey must be valid base64, or empty to use the key file.");
        }
    }

    private const int MinimumAdminTokenDistinctCharacters = 10;

    private static readonly string[] WeakAdminTokenFragments = ["changeme", "change-me", "password", "passw0rd", "qwerty", "letmein", "generate", "<", ">"];

    private static void ValidateAdmin(AdminSection admin, List<string> errors)
    {
        var token = admin.BootstrapToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            // Empty means the administrator surface is disabled. Never fall back to a default secret.
            return;
        }

        if (PlaceholderAdminTokens.Contains(token, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add("Admin:BootstrapToken is a well-known placeholder; use a randomly generated secret or leave it empty.");
        }
        else if (token.Length is < MinimumAdminTokenLength or > MaximumAdminTokenLength)
        {
            errors.Add($"Admin:BootstrapToken must be between {MinimumAdminTokenLength} and {MaximumAdminTokenLength} characters, or empty to disable admin access.");
        }
        else if (token.Distinct().Count() < MinimumAdminTokenDistinctCharacters
            || WeakAdminTokenFragments.Any(fragment => token.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
        {
            // A long but trivially guessable value ("aaaa...", "changemechangeme...") is as good as a placeholder.
            errors.Add("Admin:BootstrapToken is too predictable; use a randomly generated secret (for example 32 random bytes, base64url) or leave it empty.");
        }
    }

    private static void ValidateHosting(HostingSection hosting, List<string> errors)
    {
        if (hosting.ForwardedHeaderLimit is < 1 or > 5)
        {
            errors.Add("Hosting:ForwardedHeaderLimit must be between 1 and 5.");
        }

        var proxies = hosting.TrustedProxies ?? [];
        var networks = hosting.TrustedNetworks ?? [];

        foreach (var proxy in proxies)
        {
            if (!IPAddress.TryParse(proxy, out _))
            {
                errors.Add($"Hosting:TrustedProxies contains '{proxy}', which is not a valid IP address.");
            }
        }

        foreach (var network in networks)
        {
            if (!IPNetwork.TryParse(network, out _))
            {
                errors.Add($"Hosting:TrustedNetworks contains '{network}', which is not a valid CIDR network.");
            }
        }

        if (hosting.TrustForwardedHeaders && proxies.Count == 0 && networks.Count == 0)
        {
            errors.Add("Hosting:TrustForwardedHeaders requires an explicit Hosting:TrustedProxies or Hosting:TrustedNetworks entry.");
        }

        if (!string.IsNullOrWhiteSpace(hosting.PublicBaseUrl))
        {
            ValidatePublicUrl(hosting.PublicBaseUrl, "Hosting:PublicBaseUrl", hosting.AllowInsecureHttp, errors);
        }
        else if (hosting.TrustForwardedHeaders)
        {
            errors.Add("Hosting:PublicBaseUrl is required when Hosting:TrustForwardedHeaders is enabled.");
        }
    }

    private static void ValidateOData(ODataSection odata, QuerySection query, List<string> errors)
    {
        var ceiling = Math.Min(query.MaxPageSize, query.MaxRows) - 1;
        if (odata.PageSize < 1 || odata.PageSize > ceiling)
        {
            errors.Add($"OData:PageSize must be between 1 and {Math.Max(ceiling, 1)} (below Query:MaxPageSize and Query:MaxRows, because the adapter reads one extra row).");
        }
    }

    private static void ValidateMcp(McpSection mcp, List<string> errors)
    {
        var origins = mcp.AllowedOrigins ?? [];
        if (origins.Count > MaximumMcpOrigins)
        {
            errors.Add($"Mcp:AllowedOrigins cannot contain more than {MaximumMcpOrigins} entries.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var origin in origins)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !string.IsNullOrEmpty(uri.UserInfo)
                || uri.Query.Length > 0
                || uri.Fragment.Length > 0
                || uri.AbsolutePath != "/")
            {
                errors.Add($"Mcp:AllowedOrigins contains '{origin}', which is not an absolute http(s) origin without a path, query or fragment.");
                continue;
            }

            if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback
                && !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Mcp:AllowedOrigins contains a non-loopback http origin '{origin}'; use https.");
            }

            if (!seen.Add(origin))
            {
                errors.Add($"Mcp:AllowedOrigins contains the duplicate origin '{origin}'.");
            }
        }
    }

    private static void ValidatePublicUrl(string value, string key, bool allowInsecureHttp, List<string> errors)
    {
        if (!System.Text.Ascii.IsValid(value))
        {
            errors.Add($"{key} must contain only ASCII characters; use the punycode form for an internationalized host name.");
            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            errors.Add($"{key} must be an absolute http(s) URL without credentials, query or fragment.");
            return;
        }

        if (uri.AbsolutePath != "/")
        {
            errors.Add($"{key} must not contain a path.");
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !allowInsecureHttp && !uri.IsLoopback
            && !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{key} must use https; plain http is allowed only for loopback or with Hosting:AllowInsecureHttp for development.");
        }
    }
}
