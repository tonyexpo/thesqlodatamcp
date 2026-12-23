using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TheSqlODataMcp.Web.Hosting;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>
/// The log floor must hold against every configuration shape the logging framework prefers over a plain category rule: a
/// provider-scoped default, a provider-scoped category, a longer category and a global trace default.
/// </summary>
public sealed class GatewayLogFloorTests
{
    private static readonly string[] FloorSamples =
    [
        "Microsoft.AspNetCore.Hosting.Diagnostics",
        "Microsoft.AspNetCore.Server.Kestrel",
        "Microsoft.AspNetCore.Server.Kestrel.Http2",
        "Microsoft.AspNetCore.Routing.EndpointMiddleware",
        "Microsoft.EntityFrameworkCore.Database.Command",
        "OpenIddict.Server.OpenIddictServerDispatcher",
        "ModelContextProtocol.Server.McpServer",
    ];

    public static TheoryData<string, string?> HostileConfigurations() => new()
    {
        { "global trace default", "Logging:LogLevel:Default" },
        { "provider-scoped default", "Logging:Capture:LogLevel:Default" },
        { "provider-scoped floor category", "Logging:Capture:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics" },
        { "provider-scoped longer category", "Logging:Capture:LogLevel:Microsoft.AspNetCore.Server.Kestrel.Http2" },
        { "provider-less longer category", "Logging:LogLevel:Microsoft.AspNetCore.Server.Kestrel.Http2" },
        { "provider-less sub category", "Logging:LogLevel:OpenIddict.Server.OpenIddictServerDispatcher" },
        { "provider-less sub category of ef", "Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command" },
    };

    [Theory]
    [MemberData(nameof(HostileConfigurations))]
    public void NoConfigurationShapeLetsAFloorCategoryLogBelowWarning(string shape, string? key)
    {
        _ = shape;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key!] = "Trace", ["Logging:Capture:LogLevel:Default"] = "Trace", ["Logging:LogLevel:Default"] = "Trace" })
            .Build();

        using var services = new ServiceCollection()
            .AddLogging(logging =>
            {
                logging.AddConfiguration(configuration.GetSection("Logging"));
                logging.AddProvider(new CaptureProvider());
                GatewayLogFloor.Apply(logging);
            })
            .BuildServiceProvider();
        var factory = services.GetRequiredService<ILoggerFactory>();

        foreach (var category in FloorSamples)
        {
            var logger = factory.CreateLogger(category);
            Assert.False(logger.IsEnabled(LogLevel.Information), $"{category} still logs Information.");
            Assert.False(logger.IsEnabled(LogLevel.Trace), $"{category} still logs Trace.");
            Assert.True(logger.IsEnabled(LogLevel.Warning), $"{category} no longer logs Warning.");
        }

        // The gateway's own categories stay under the operator's control.
        Assert.True(factory.CreateLogger("TheSqlODataMcp.Web.Hosting.Admin").IsEnabled(LogLevel.Information));
    }

    [Fact]
    public void TheGatewaysOwnCategoriesCanStillBeRaisedAndLoweredByConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Logging:LogLevel:Default"] = "Information", ["Logging:LogLevel:TheSqlODataMcp"] = "Error" })
            .Build();

        using var services = new ServiceCollection()
            .AddLogging(logging =>
            {
                logging.AddConfiguration(configuration.GetSection("Logging"));
                logging.AddProvider(new CaptureProvider());
                GatewayLogFloor.Apply(logging);
            })
            .BuildServiceProvider();

        var own = services.GetRequiredService<ILoggerFactory>().CreateLogger("TheSqlODataMcp.Web.Hosting.Admin");
        Assert.False(own.IsEnabled(LogLevel.Warning));
        Assert.True(own.IsEnabled(LogLevel.Error));
    }

    [ProviderAlias("Capture")]
    private sealed class CaptureProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CaptureLogger();

        public void Dispose()
        {
        }

        private sealed class CaptureLogger : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
            }
        }
    }
}
