using System.Net;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;
using TheSqlODataMcp.SqlServer;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Raw, bindable form of the handoff's configuration sections (docs/AI_DATA_GATEWAY_HANDOFF.md §17).
/// Every section is bound with unknown-key rejection, and <see cref="GatewayOptionsValidator"/> turns the
/// raw values into one aggregated startup failure instead of a process that half-starts.
/// </summary>
public sealed class GatewayOptions
{
    public DataSourceSection DataSource { get; set; } = new();

    public ControlStoreSection ControlStore { get; set; } = new();

    public CatalogSection Catalog { get; set; } = new();

    public QuerySection Query { get; set; } = new();

    public OAuthSection OAuth { get; set; } = new();

    public AdminSection Admin { get; set; } = new();

    public SecuritySection Security { get; set; } = new();

    public HostingSection Hosting { get; set; } = new();

    public McpSection Mcp { get; set; } = new();

    public ODataSection OData { get; set; } = new();

    public FeaturesSection Features { get; set; } = new();
}

public sealed class DataSourceSection
{
    public string? Provider { get; set; } = "SqlServer";

    public string? ConnectionString { get; set; }

    public List<string>? IncludedSchemas { get; set; } = [];

    public List<string>? ExcludedObjects { get; set; } = [];

    public int CommandTimeoutSeconds { get; set; } = 30;
}

public sealed class ControlStoreSection
{
    public string? Provider { get; set; } = "Sqlite";

    public string? ConnectionString { get; set; }
}

public sealed class CatalogSection
{
    public CatalogBootstrapMode BootstrapMode { get; set; } = CatalogBootstrapMode.ImportIfChanged;

    public string? BootstrapMarkdownPath { get; set; }

    public string? BootstrapYamlPath { get; set; }

    public string? ValidationMode { get; set; } = "Strict";

    /// <summary>How long the host waits before retrying a transient startup failure (source/control store).</summary>
    public int RetrySeconds { get; set; } = 30;
}

public sealed class QuerySection
{
    public int TimeoutSeconds { get; set; } = 60;

    public int DefaultPageSize { get; set; } = 100;

    public int MaxPageSize { get; set; } = 5_000;

    public int MaxRows { get; set; } = 10_000;

    public int MaxResultBytes { get; set; } = 10 * 1024 * 1024;

    public int MaxJoins { get; set; } = 8;

    public int MaxGroupByFields { get; set; } = 12;

    public int MaxAggregates { get; set; } = 20;

    public int MaxExpressionDepth { get; set; } = 20;

    public int MaxConcurrentQueries { get; set; } = 8;

    /// <summary>Requests allowed to wait for an execution permit; more are refused as busy at once.</summary>
    public int MaxQueuedQueries { get; set; } = 64;
}

public sealed class OAuthSection
{
    public int AccessTokenLifetimeMinutes { get; set; } = 60;

    public int RefreshTokenLifetimeDays { get; set; } = 30;

    public int DynamicRegistrationLimit { get; set; } = 100;
}

public sealed class AdminSection
{
    /// <summary>Empty or absent disables the administrator surface; it never falls back to a default secret.</summary>
    public string? BootstrapToken { get; set; }
}

public sealed class SecuritySection
{
    /// <summary>
    /// Optional base64 master secret (32–128 bytes) from the environment or a secret store. When absent a key file is
    /// created next to the SQLite file with owner-only permissions. The control store never holds this value.
    /// </summary>
    public string? MasterKey { get; set; }
}

public sealed class HostingSection
{
    /// <summary>Canonical public URL used by OAuth and links. When set it must be https (loopback may use http).</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>Trust <c>X-Forwarded-*</c> only from the configured proxies/networks below.</summary>
    public bool TrustForwardedHeaders { get; set; }

    public List<string>? TrustedProxies { get; set; } = [];

    public List<string>? TrustedNetworks { get; set; } = [];

    /// <summary>Development-only escape hatch for a non-loopback http public URL.</summary>
    public bool AllowInsecureHttp { get; set; }

    public int ForwardedHeaderLimit { get; set; } = 1;
}

public sealed class McpSection
{
    /// <summary>Browser origins allowed to call the MCP endpoint; empty means no browser origin is trusted.</summary>
    public List<string>? AllowedOrigins { get; set; } = [];
}

public sealed class ODataSection
{
    /// <summary>Rows per server-driven OData page (the adapter reads one extra row to detect the next page).</summary>
    public int PageSize { get; set; } = 1_000;
}

public sealed class FeaturesSection
{
    public bool Mcp { get; set; }

    public bool OData { get; set; }

    public bool JsonApi { get; set; }

    public bool HttpQueryMethod { get; set; }
}

/// <summary>
/// Fully validated, immutable configuration. Created once at startup from <see cref="GatewayOptions"/>.
/// It deliberately keeps secrets (connection strings, admin token) out of <c>ToString</c>: the record is
/// never logged, and no member exposes them through the health surface.
/// </summary>
public sealed class GatewaySettings
{
    private GatewaySettings(
        SqlServerCatalogIntrospectionOptions dataSource,
        string sourceConnectionString,
        string controlStoreConnectionString,
        CatalogBootstrapMode bootstrapMode,
        string? bootstrapMarkdownPath,
        string? bootstrapYamlPath,
        int bootstrapRetrySeconds,
        CqmQueryLimits queryLimits,
        SqlServerExecutionOptions executionOptions,
        int defaultPageSize,
        int maxPageSize,
        string? adminBootstrapToken,
        byte[]? masterKey,
        Uri? publicBaseUrl,
        bool trustForwardedHeaders,
        bool allowInsecureHttp,
        OAuthSection oauth,
        IReadOnlyList<IPAddress> trustedProxies,
        IReadOnlyList<IPNetwork> trustedNetworks,
        int forwardedHeaderLimit,
        McpOriginPolicy mcpOriginPolicy,
        FeaturesSection features,
        int oDataPageSize)
    {
        DataSource = dataSource;
        SourceConnectionString = sourceConnectionString;
        ControlStoreConnectionString = controlStoreConnectionString;
        BootstrapMode = bootstrapMode;
        BootstrapMarkdownPath = bootstrapMarkdownPath;
        BootstrapYamlPath = bootstrapYamlPath;
        BootstrapRetrySeconds = bootstrapRetrySeconds;
        QueryLimits = queryLimits;
        ExecutionOptions = executionOptions;
        DefaultPageSize = defaultPageSize;
        MaxPageSize = maxPageSize;
        AdminBootstrapToken = adminBootstrapToken;
        MasterKey = masterKey;
        PublicBaseUrl = publicBaseUrl;
        TrustForwardedHeaders = trustForwardedHeaders;
        AllowInsecureHttp = allowInsecureHttp;
        OAuth = oauth;
        TrustedProxies = trustedProxies;
        TrustedNetworks = trustedNetworks;
        ForwardedHeaderLimit = forwardedHeaderLimit;
        McpOriginPolicy = mcpOriginPolicy;
        Features = features;
        ODataPageSize = oDataPageSize;
    }

    public SqlServerCatalogIntrospectionOptions DataSource { get; }

    public string SourceConnectionString { get; }

    public string ControlStoreConnectionString { get; }

    public CatalogBootstrapMode BootstrapMode { get; }

    public string? BootstrapMarkdownPath { get; }

    public string? BootstrapYamlPath { get; }

    public int BootstrapRetrySeconds { get; }

    public CqmQueryLimits QueryLimits { get; }

    public SqlServerExecutionOptions ExecutionOptions { get; }

    public int DefaultPageSize { get; }

    public int MaxPageSize { get; }

    /// <summary>Null when the administrator surface is disabled (the only safe default).</summary>
    public string? AdminBootstrapToken { get; }

    public bool AdminEnabled => AdminBootstrapToken is not null;

    /// <summary>The configured master secret, or null when the key file is used. Never logged or serialized.</summary>
    public byte[]? MasterKey { get; }

    /// <summary>Absolute path of the SQLite control store file.</summary>
    public string ControlStoreFilePath => Path.GetFullPath(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(ControlStoreConnectionString).DataSource);

    /// <summary>The key file that holds the master secret when <c>Security:MasterKey</c> is not configured.</summary>
    public string KeyFilePath => ControlStoreFilePath + ".keys";

    public Uri? PublicBaseUrl { get; }

    public bool TrustForwardedHeaders { get; }

    /// <summary>Development escape hatch: allow OAuth over plain http on a non-loopback public URL.</summary>
    public bool AllowInsecureHttp { get; }

    public OAuthSection OAuth { get; }

    public IReadOnlyList<IPAddress> TrustedProxies { get; }

    public IReadOnlyList<IPNetwork> TrustedNetworks { get; }

    public int ForwardedHeaderLimit { get; }

    public McpOriginPolicy McpOriginPolicy { get; }

    public FeaturesSection Features { get; }

    public int ODataPageSize { get; }

    public static GatewaySettings Create(GatewayOptions options, string contentRoot)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(contentRoot);

        var dataSource = new SqlServerCatalogIntrospectionOptions(
            options.DataSource.IncludedSchemas ?? [],
            options.DataSource.ExcludedObjects ?? [],
            options.DataSource.CommandTimeoutSeconds);

        return new GatewaySettings(
            dataSource,
            options.DataSource.ConnectionString!,
            options.ControlStore.ConnectionString!,
            options.Catalog.BootstrapMode,
            ResolveOptionalPath(contentRoot, options.Catalog.BootstrapMarkdownPath),
            ResolveOptionalPath(contentRoot, options.Catalog.BootstrapYamlPath),
            options.Catalog.RetrySeconds,
            new CqmQueryLimits
            {
                Structural = CqmLimits.Default with
                {
                    MaxJoins = options.Query.MaxJoins,
                    MaxGroupByFields = options.Query.MaxGroupByFields,
                    MaxPageSize = options.Query.MaxPageSize,
                    MaxExpressionDepth = options.Query.MaxExpressionDepth,
                    MaxAggregates = options.Query.MaxAggregates,
                },
                MaxRows = options.Query.MaxRows,
            },
            new SqlServerExecutionOptions
            {
                TimeoutSeconds = options.Query.TimeoutSeconds,
                MaxResultBytes = options.Query.MaxResultBytes,
                MaxConcurrentQueries = options.Query.MaxConcurrentQueries,
                MaxQueuedQueries = options.Query.MaxQueuedQueries,
                MaxRows = options.Query.MaxRows,
            },
            options.Query.DefaultPageSize,
            options.Query.MaxPageSize,
            string.IsNullOrWhiteSpace(options.Admin.BootstrapToken) ? null : options.Admin.BootstrapToken,
            string.IsNullOrWhiteSpace(options.Security.MasterKey) ? null : Convert.FromBase64String(options.Security.MasterKey),
            string.IsNullOrWhiteSpace(options.Hosting.PublicBaseUrl) ? null : new Uri(options.Hosting.PublicBaseUrl, UriKind.Absolute),
            options.Hosting.TrustForwardedHeaders,
            options.Hosting.AllowInsecureHttp,
            options.OAuth,
            (options.Hosting.TrustedProxies ?? []).Select(IPAddress.Parse).ToArray(),
            (options.Hosting.TrustedNetworks ?? []).Select(IPNetwork.Parse).ToArray(),
            options.Hosting.ForwardedHeaderLimit,
            new McpOriginPolicy((options.Mcp.AllowedOrigins ?? []).Select(origin => new Uri(origin, UriKind.Absolute))),
            options.Features,
            options.OData.PageSize);
    }

    private static string? ResolveOptionalPath(string contentRoot, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(path, contentRoot);
    }
}

/// <summary>
/// Origin policy for the MCP endpoint (TS-06). A request without an <c>Origin</c> header is a non-browser
/// client and is allowed; a browser <c>Origin</c> must exactly match a configured origin. The literal
/// <c>null</c> origin (sandboxed iframe / opaque origin) is always denied.
/// </summary>
public sealed class McpOriginPolicy
{
    private readonly HashSet<string> allowed;

    public McpOriginPolicy(IEnumerable<Uri> allowedOrigins)
    {
        ArgumentNullException.ThrowIfNull(allowedOrigins);
        allowed = allowedOrigins.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<string> AllowedOrigins => allowed;

    public bool HasAllowedOrigins => allowed.Count > 0;

    public bool IsAllowed(string? origin)
    {
        if (string.IsNullOrEmpty(origin))
        {
            return true;
        }

        if (string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        return allowed.Contains(Normalize(uri));
    }

    private static string Normalize(Uri uri) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{uri.Scheme.ToLowerInvariant()}://{uri.IdnHost.ToLowerInvariant()}:{uri.Port}");
}

/// <summary>
/// Aggregated, secret-free configuration failure. Messages name the configuration key and never echo a
/// connection string or an administrator token.
/// </summary>
public sealed class GatewayConfigurationException : Exception
{
    public GatewayConfigurationException(IReadOnlyList<string> errors)
        : base("The gateway configuration is invalid:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(static error => " - " + error)))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}
