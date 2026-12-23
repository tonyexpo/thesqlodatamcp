using System.Net;
using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TheSqlODataMcp.Web.Hosting;
using TheSqlODataMcp.Web.Hosting.Security;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// SQL-15 recovery and failure behaviour of the SQLite control store and its key material: lost or wrong keys, a database
/// from a newer gateway, a second instance, a garbage file, a store that disappears while running, and a full disk. Every
/// case must fail closed, say why with a stable reason, never overwrite what it cannot read, and keep serving liveness.
/// </summary>
[Collection(GatewayHostTestGroup.Name)]
public sealed class ControlStoreRecoveryTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static GatewayTestHost NewHost(string databasePath, Action<Dictionary<string, string?>>? configure = null) =>
        GatewayTestHost.Create(databasePath, new FakeCatalogSource(TestCatalog.Create()), configure);

    [Fact]
    public async Task AKeyFileRestoredAfterAMismatchIsPickedUpWithoutARestart()
    {
        using var source = new TemporaryDirectory();
        using var restored = new TemporaryDirectory();
        await using (var first = NewHost(source.DatabasePath))
        {
            await WaitForControlStoreAsync(first);
        }

        File.Copy(source.DatabasePath, restored.DatabasePath);

        await using var host = NewHost(restored.DatabasePath);
        using var client = host.CreateClient();
        await WaitForReasonAsync(client, "security-key-mismatch");
        Assert.False(host.Services.GetRequiredService<GatewayControlStoreState>().IsReady);

        // The operator puts the right key file back; the running host recovers on its next retry.
        File.Copy(source.DatabasePath + ".keys", restored.DatabasePath + ".keys");
        await WaitForControlStoreAsync(host);
        using var ready = await client.GetAsync("/health/ready");
        Assert.True(ready.StatusCode == HttpStatusCode.OK, await ready.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AWellFormedButWrongKeyFileIsRefusedAndTheRightOneIsPickedUpLater()
    {
        using var source = new TemporaryDirectory();
        using var stranger = new TemporaryDirectory();
        using var restored = new TemporaryDirectory();
        await using (var first = NewHost(source.DatabasePath))
        {
            await WaitForControlStoreAsync(first);
        }

        await using (var other = NewHost(stranger.DatabasePath))
        {
            await WaitForControlStoreAsync(other);
        }

        // A key file that parses but belongs to another installation: material is resolved, then proven wrong by the keys.
        File.Copy(source.DatabasePath, restored.DatabasePath);
        File.Copy(stranger.DatabasePath + ".keys", restored.DatabasePath + ".keys");
        await using var host = NewHost(restored.DatabasePath);
        using var client = host.CreateClient();
        await WaitForReasonAsync(client, "security-key-mismatch");

        // The unproven material must not be kept: the right file, restored later, is read again without a restart.
        File.Copy(source.DatabasePath + ".keys", restored.DatabasePath + ".keys", overwrite: true);
        await WaitForControlStoreAsync(host);
        Assert.Null(host.Services.GetRequiredService<GatewayControlStoreState>().FailureReason);
    }

    [Fact]
    public async Task ADatabaseFromANewerGatewayIsRefusedAndLeftUntouched()
    {
        using var directory = new TemporaryDirectory();
        await using (var first = NewHost(directory.DatabasePath))
        {
            await WaitForControlStoreAsync(first);
        }

        await using (var connection = new SqliteConnection($"Data Source={directory.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('29990101000000_FromTheFuture', '99.0.0')";
            await command.ExecuteNonQueryAsync();
        }

        await using var host = NewHost(directory.DatabasePath);
        using var client = host.CreateClient();

        await WaitForReasonAsync(client, "control-store-newer-than-binary");
        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.False(host.Services.GetRequiredService<GatewayControlStoreState>().IsReady);
        Assert.Equal("29990101000000_FromTheFuture", await LastMigrationAsync(directory.DatabasePath));
    }

    [Fact]
    public async Task AGarbageDatabaseFileKeepsLivenessNeverBecomesReadyAndIsNeverOverwritten()
    {
        using var directory = new TemporaryDirectory();
        var garbage = RandomNumberGenerator.GetBytes(4096);
        await File.WriteAllBytesAsync(directory.DatabasePath, garbage);

        await using var host = NewHost(directory.DatabasePath);
        using var client = host.CreateClient();
        await WaitForLogAsync(host, "The security store is unavailable");

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.False(host.Services.GetRequiredService<GatewayControlStoreState>().IsReady);
        Assert.Equal(garbage, await ReadSharedAsync(directory.DatabasePath));

        // Operators get the framework's own diagnostics, but the file's content is never echoed into the log.
        var fragment = Convert.ToBase64String(garbage.AsSpan(0, 24));
        Assert.DoesNotContain(host.Logs.Everything, line => line.Contains(fragment, StringComparison.Ordinal) || line.Contains(Convert.ToHexString(garbage.AsSpan(0, 12)), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ASecondInstanceOnTheSameControlStoreIsRefusedWhileTheFirstKeepsServing()
    {
        using var directory = new TemporaryDirectory();
        await using var first = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(first);

        await using var second = NewHost(directory.DatabasePath);
        using var client = second.CreateClient();
        await WaitForReasonAsync(client, "control-store-in-use");

        Assert.False(second.Services.GetRequiredService<GatewayControlStoreState>().IsReady);
        Assert.True(first.Services.GetRequiredService<GatewayControlStoreState>().IsReady);

        // The refused instance must not touch the store at all: no migration, no catalog activation under the first one.
        var catalogReadiness = second.Services.GetRequiredService<GatewayReadiness>().Current;
        Assert.False(catalogReadiness.IsReady);
        Assert.Equal("control-store-in-use", catalogReadiness.Reason);
        Assert.Null(second.Services.GetRequiredService<GatewayCatalog>().Current);
        using var firstClient = first.CreateClient();
        using var firstLive = await firstClient.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, firstLive.StatusCode);
    }

    [Fact]
    public async Task AFirstStartOnAnEmptyDirectoryLogsNoErrors()
    {
        // A clean install must not print a stack trace for a condition that resolves itself: the Data Protection key ring
        // is read on first use, after the control store has its tables, not when the host starts.
        using var directory = new TemporaryDirectory();
        await using var host = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(host);
        using var client = host.CreateClient();
        await WaitForReadyAsync(client);

        var problems = host.Logs.Everything
            .Where(static line => line.StartsWith("[Error]", StringComparison.Ordinal)
                || line.StartsWith("[Critical]", StringComparison.Ordinal)
                || line.Contains("no such table", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.True(problems.Length == 0, string.Join(Environment.NewLine, problems) + Environment.NewLine + "--- log ---" + Environment.NewLine + string.Join(Environment.NewLine, host.Logs.Everything.Select(static line => line.Length > 240 ? line[..240] : line)));
    }

    [Fact]
    public async Task ARefusedSecondInstanceBecomesReadyOnceTheFirstOneReleasesTheStore()
    {
        using var directory = new TemporaryDirectory();
        var first = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(first);

        await using var second = NewHost(directory.DatabasePath);
        using var client = second.CreateClient();
        await WaitForReasonAsync(client, "control-store-in-use");

        // The first instance exits (rolling restart): the second must start serving without a restart of its own.
        await first.DisposeAsync();
        await WaitForReadyAsync(client);
        Assert.True(second.Services.GetRequiredService<GatewayControlStoreState>().IsReady);
    }

    [Fact]
    public async Task AWriterHoldingTheStoreBusyDoesNotMakeTheProbeReportAnOutage()
    {
        using var directory = new TemporaryDirectory();
        await using var host = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(host);
        using var client = host.CreateClient();
        await WaitForReadyAsync(client);

        using var health = new ControlStoreHealth(host.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        Assert.True(await health.IsHealthyAsync(CancellationToken.None));

        // Another writer holds the write lock for the whole probe: busy is alive, not broken.
        await using var writer = new SqliteConnection($"Data Source={directory.DatabasePath};Pooling=False");
        await writer.OpenAsync();
        await using var begin = writer.CreateCommand();
        begin.CommandText = "BEGIN IMMEDIATE";
        await begin.ExecuteNonQueryAsync();

        using var busy = new ControlStoreHealth(host.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        Assert.True(await busy.IsHealthyAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ReadinessFlipsWhenTheControlStoreIsReplacedByAnEmptyFileWhileRunning()
    {
        using var directory = new TemporaryDirectory();
        await using var host = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(host);
        using var client = host.CreateClient();
        await WaitForReadyAsync(client);

        // An operator deletes or replaces the file under the running process, without any help for the application's pool.
        File.Delete(directory.DatabasePath);
        File.Delete(directory.DatabasePath + "-wal");
        File.Delete(directory.DatabasePath + "-shm");
        await File.WriteAllBytesAsync(directory.DatabasePath, []);

        await WaitForReasonAsync(client, "control-store-unavailable");
        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task ReadinessFlipsWhenTheControlStoreFileIsDeletedWhileRunning()
    {
        using var directory = new TemporaryDirectory();
        await using var host = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(host);
        using var client = host.CreateClient();
        await WaitForReadyAsync(client);

        // Pooled connections still hold the unlinked file; the probe must look at the path, not at them.
        File.Delete(directory.DatabasePath);
        File.Delete(directory.DatabasePath + "-wal");
        File.Delete(directory.DatabasePath + "-shm");

        await WaitForReasonAsync(client, "control-store-unavailable");
    }

    [Fact]
    public async Task ADiskFullFailureInTheControlStoreIsATemporary503WithNoDetailAndTheHostRecovers()
    {
        using var directory = new TemporaryDirectory();
        var interceptor = new DiskFullInterceptor();
        await using var host = NewHost(directory.DatabasePath, static settings => settings["Hosting:PublicBaseUrl"] = "https://gateway.test");
        host.ServiceOverrides = services => services.ConfigureDbContext<TheSqlODataMcp.Persistence.CatalogStore.ControlStoreDbContext>(options => options.AddInterceptors(interceptor));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://gateway.test"), AllowAutoRedirect = false });
        await WaitForControlStoreAsync(host);
        await WaitForReadyAsync(client);

        interceptor.Full = true;
        using var failing = await client.PostAsync("/connect/register", new StringContent("""{"redirect_uris":["https://x.example/cb"]}""", System.Text.Encoding.UTF8, "application/json"));
        var body = await failing.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failing.StatusCode);
        Assert.Equal("5", failing.Headers.RetryAfter?.Delta?.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("gateway.storeUnavailable", body, StringComparison.Ordinal);
        Assert.DoesNotContain("disk", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Sqlite", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(directory.DatabasePath, body, StringComparison.Ordinal);
        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        interceptor.Full = false;
        using var recovered = await client.PostAsync("/connect/register", new StringContent("""{"redirect_uris":["https://x.example/cb"]}""", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, recovered.StatusCode);
    }

    [Fact]
    public async Task TheStoreLocationIsLoggedWithoutAnySecret()
    {
        using var directory = new TemporaryDirectory();
        await using var host = NewHost(directory.DatabasePath);
        await WaitForControlStoreAsync(host);

        Assert.Contains(host.Logs.Messages, message => message.Contains(directory.DatabasePath, StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Everything, line => line.Contains(File.ReadAllText(directory.DatabasePath + ".keys").Split('"')[7], StringComparison.Ordinal));
    }

    private static async Task<byte[]> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }

    private static async Task<string?> LastMigrationAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\" DESC LIMIT 1";
        return (string?)await command.ExecuteScalarAsync();
    }

    private static async Task WaitForControlStoreAsync(GatewayTestHost host)
    {
        var state = host.Services.GetRequiredService<GatewayControlStoreState>();
        var deadline = DateTime.UtcNow + Timeout;
        while (!state.IsReady)
        {
            Assert.True(DateTime.UtcNow < deadline, "The control store did not become ready in time. Last log lines: " + string.Join(" | ", host.Logs.Messages.TakeLast(8)));
            await Task.Delay(50);
        }
    }

    private static async Task WaitForReadyAsync(HttpClient client)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            using var response = await client.GetAsync("/health/ready");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return;
            }

            Assert.True(DateTime.UtcNow < deadline, "Not ready in time: " + await response.Content.ReadAsStringAsync());
            await Task.Delay(100);
        }
    }

    internal static async Task WaitForLogAsync(GatewayTestHost host, string fragment)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (host.Logs.Messages.Any(message => message.Contains(fragment, StringComparison.Ordinal)))
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"No log line containing '{fragment}' was written.");
    }

    private static async Task WaitForReasonAsync(HttpClient client, string reason)
    {
        var deadline = DateTime.UtcNow + Timeout;
        string last = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync("/health/ready");
            last = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable && last.Contains(reason, StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(200);
        }

        Assert.Fail($"Readiness never reported '{reason}'; last answer: {last}");
    }

    private sealed class DiskFullInterceptor : DbCommandInterceptor
    {
        public volatile bool Full;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            ThrowIfFull(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            ThrowIfFull(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void ThrowIfFull(DbCommand command)
        {
            if (Full && command.CommandText.Contains("INSERT", StringComparison.OrdinalIgnoreCase))
            {
                // SQLITE_FULL (13): "database or disk is full", the message a real full volume produces.
                throw new SqliteException("database or disk is full", 13);
            }
        }
    }
}
