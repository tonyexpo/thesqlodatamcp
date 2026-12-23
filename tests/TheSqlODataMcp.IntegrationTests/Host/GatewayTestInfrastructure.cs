using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.CatalogStore;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// Hosts the real <c>Program</c> pipeline over an in-process TestServer with a deterministic catalog
/// source and a file-backed SQLite control store. Configuration is supplied through the same sections a
/// deployment uses, so startup validation, readiness and trust configuration are exercised end to end.
/// </summary>
internal sealed class GatewayTestHost : WebApplicationFactory<Program>
{
    public const string SourceSecret = "Server=gateway-test;Database=unused;User Id=gateway;Password=CONNECTION-SECRET-42;Encrypt=False;TrustServerCertificate=True";
    public const string AdminSecret = "admin-secret-value-that-must-never-be-logged-0123456789";

    private readonly Dictionary<string, string?> settings;
    private readonly ITechnicalCatalogSource source;
    private readonly LogCapture capture = new();

    private GatewayTestHost(string databasePath, ITechnicalCatalogSource source, Action<Dictionary<string, string?>>? configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(source);

        this.source = source;
        settings = CreateSettings(databasePath);
        configure?.Invoke(settings);
    }

    public LogCapture Logs => capture;

    /// <summary>Disposes the host and closes pooled SQLite connections so a WAL-mode store is checkpointed into its main file.</summary>
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    /// <summary>Optional service replacements applied after the host's own registrations (set before the first request).</summary>
    public Action<IServiceCollection>? ServiceOverrides { get; set; }

    public static GatewayTestHost Create(
        string databasePath,
        ITechnicalCatalogSource source,
        Action<Dictionary<string, string?>>? configure = null) =>
        new(databasePath, source, configure);

    /// <summary>Base configuration for a test host: fake source, file-backed control store, deny defaults.</summary>
    public static Dictionary<string, string?> CreateSettings(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["DataSource:Provider"] = "SqlServer",
            ["DataSource:ConnectionString"] = SourceSecret,
            ["DataSource:IncludedSchemas:0"] = "sales",
            ["ControlStore:Provider"] = "Sqlite",
            ["ControlStore:ConnectionString"] = $"Data Source={databasePath}",
            ["Catalog:BootstrapMode"] = "ImportIfEmpty",
            ["Catalog:RetrySeconds"] = "1",
            ["Hosting:PublicBaseUrl"] = "https://gateway.test",
            ["Admin:BootstrapToken"] = string.Empty,
        };
    }

    public static string CreateDatabasePath()
    {
        var directory = Path.Combine(Path.GetTempPath(), "thesqlodatamcp-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "gateway.db");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
        builder.UseContentRoot(AppContext.BaseDirectory);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
        builder.ConfigureLogging(logging => logging.AddProvider(capture));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ITechnicalCatalogSource>();
            services.AddSingleton(source);
            ServiceOverrides?.Invoke(services);
        });
    }
}

/// <summary>
/// Captures log output so tests can prove secrets never reach the log pipeline. <see cref="Messages"/> keeps the rendered
/// messages; <see cref="Everything"/> additionally carries the category, the structured state values, the scopes and the
/// full exception text (inner exceptions included), which is where leaks hide.
/// </summary>
internal sealed class LogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<string> messages = new();
    private readonly ConcurrentQueue<string> everything = new();

    public IReadOnlyCollection<string> Messages => messages.ToArray();

    public IReadOnlyCollection<string> Everything => everything.ToArray();

    public ILogger CreateLogger(string categoryName) => new CaptureLogger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class CaptureLogger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            owner.everything.Enqueue($"[scope] {category}: {Describe(state)}");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            var message = formatter(state, exception);
            owner.messages.Enqueue(message);
            owner.everything.Enqueue($"[{logLevel}] {category} ({eventId.Id}): {message} | {Describe(state)} | {exception}");
        }

        private static string Describe<TState>(TState state) =>
            state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join("; ", pairs.Select(static pair => $"{pair.Key}={pair.Value}"))
                : state?.ToString() ?? string.Empty;
    }
}

/// <summary>A fake source that answers each attempt from a caller-supplied behavior.</summary>
internal sealed class FakeCatalogSource : ITechnicalCatalogSource
{
    private readonly Func<int, Task<TechnicalCatalog>> behavior;
    private int attempts;

    public FakeCatalogSource(Func<int, Task<TechnicalCatalog>> behavior)
    {
        ArgumentNullException.ThrowIfNull(behavior);
        this.behavior = behavior;
    }

    public FakeCatalogSource(TechnicalCatalog catalog)
        : this(_ => Task.FromResult(catalog))
    {
    }

    public int Attempts => Volatile.Read(ref attempts);

    public Task<TechnicalCatalog> IntrospectAsync(CancellationToken cancellationToken = default)
    {
        var attempt = Interlocked.Increment(ref attempts);
        return behavior(attempt);
    }
}

/// <summary>A source that stays in its first attempt until the test releases it.</summary>
internal sealed class BlockingCatalogSource : ITechnicalCatalogSource
{
    private int attempts;

    public TaskCompletionSource<TechnicalCatalog> Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Attempts => Volatile.Read(ref attempts);

    public async Task<TechnicalCatalog> IntrospectAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref attempts);
        return await Gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}

internal static class TestCatalog
{
    public static TechnicalCatalog Create(string schema = "sales")
    {
        var customers = new TechnicalEntity(
            new PhysicalObjectIdentity(schema, "Customers"),
            CatalogObjectKind.Table,
            [
                new TechnicalField("CustomerId", 0, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int"), isNullable: false, isIdentity: true),
                new TechnicalField("Name", 1, CanonicalScalarType.String, new ProviderTypeDetails("nvarchar", "nvarchar(100)", length: 100), isNullable: false),
            ],
            [new CatalogKey("PK_Customers", ["CustomerId"], isPrimary: true)]);

        return new TechnicalCatalog("1.0", "fixture", [customers]);
    }
}

internal static class TestCatalogWithHidden
{
    /// <summary>Two entities; the overlay returned by <see cref="HideSecretsOverlay"/> hides <c>sales.Secrets</c>.</summary>
    public static TechnicalCatalog Create()
    {
        var customers = TestCatalog.Create().Entities.Single();
        var secrets = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Secrets"),
            CatalogObjectKind.Table,
            [new TechnicalField("SecretId", 0, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int"), isNullable: false)],
            [new CatalogKey("PK_Secrets", ["SecretId"], isPrimary: true)]);
        var orders = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", "Orders"),
            CatalogObjectKind.Table,
            [
                new TechnicalField("OrderId", 0, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int"), isNullable: false),
                new TechnicalField("CustomerId", 1, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int"), isNullable: false),
                new TechnicalField("SecretId", 2, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int"), isNullable: true),
            ],
            [new CatalogKey("PK_Orders", ["OrderId"], isPrimary: true)],
            relationships:
            [
                new CatalogRelationship("FK_Orders_Customer", new PhysicalObjectIdentity("sales", "Customers"), [new RelationshipFieldPair("CustomerId", "CustomerId")]),
                new CatalogRelationship("FK_Orders_Secret", new PhysicalObjectIdentity("sales", "Secrets"), [new RelationshipFieldPair("SecretId", "SecretId")]),
            ]);
        return new TechnicalCatalog("1.0", "fixture", [customers, secrets, orders]);
    }

    /// <summary>The same catalog plus one more table, to prove a refresh picks up source changes.</summary>
    public static TechnicalCatalog CreateWithExtraTable(string table)
    {
        var baseline = Create();
        var extra = new TechnicalEntity(
            new PhysicalObjectIdentity("sales", table),
            CatalogObjectKind.Table,
            [new TechnicalField(table + "Id", 0, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int"), isNullable: false)],
            [new CatalogKey("PK_" + table, [table + "Id"], isPrimary: true)]);
        return new TechnicalCatalog("1.0", "fixture", [.. baseline.Entities, extra]);
    }

    public const string HideSecretsOverlay = "---\ncatalogVersion: \"1.0\"\nname: \"Internal catalog name Secrets\"\ndescription: \"Internal narrative about Secrets\"\npublicGuide: \"Ask about customers and orders.\"\nentities:\n  - source: \"sales.Secrets\"\n    exposed: false\n---\n# Catalog\n";
}

internal static class GatewayTestDatabase
{
    public static async Task<long> SeedActiveRevisionAsync(string databasePath, DateTimeOffset activatedAt, TechnicalCatalog? catalog = null)
    {
        var options = new DbContextOptionsBuilder<ControlStoreDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;

        await using var dbContext = new ControlStoreDbContext(options);
        await dbContext.Database.MigrateAsync();
        var store = new CatalogRevisionStore(dbContext);
        var technicalCatalog = catalog ?? TestCatalog.Create();
        var revision = CatalogRevisionFactory.Create(technicalCatalog, overlay: null, activatedAt);
        var id = await store.SaveAsync(technicalCatalog, revision, CancellationToken.None);
        await store.ActivateAsync(id, activatedAt, CancellationToken.None);
        return id;
    }

    public static async Task ApplyInitialMigrationOnlyAsync(string databasePath)
    {
        var options = new DbContextOptionsBuilder<ControlStoreDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;

        await using var dbContext = new ControlStoreDbContext(options);
        var migrator = dbContext.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20260906180919_InitialCreate");
    }
}

internal static class GatewayTestHttp
{
    public static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    public static async Task<JsonElement> WaitForReadyAsync(HttpClient client, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync("/health/ready");
            if (response.IsSuccessStatusCode)
            {
                return await ReadJsonAsync(response);
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The gateway did not become ready within the test timeout.");
    }

    public static async Task<JsonElement> WaitForReasonAsync(HttpClient client, string reason, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        JsonElement? last = null;
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync("/health/ready");
            last = await ReadJsonAsync(response);
            if (last.Value.TryGetProperty("reason", out var value)
                && string.Equals(value.GetString(), reason, StringComparison.Ordinal))
            {
                return last.Value;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"The gateway never reported readiness reason '{reason}'. Last body: {last}");
    }

    public static string Describe(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join(" | ", messages);
    }

    public static IPAddress UnusedRemoteAddress { get; } = IPAddress.Parse("10.255.255.1");
}

/// <summary>A disposable scratch directory holding the control-store file and optional bootstrap documents.</summary>
internal sealed class TemporaryDirectory : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), "thesqlodatamcp-test-" + Guid.NewGuid().ToString("N"));

    public TemporaryDirectory()
    {
        Directory.CreateDirectory(path);
        DatabasePath = Path.Combine(path, "gateway.db");
    }

    public string DatabasePath { get; }

    public string WriteFile(string name, string content)
    {
        var filePath = Path.Combine(path, name);
        File.WriteAllText(filePath, content);
        return filePath;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
