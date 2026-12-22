using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TheSqlODataMcp.Web.Hosting;
using Xunit;

namespace TheSqlODataMcp.IntegrationTests.Host;

/// <summary>The last-resort error surface: stable code, no exception text, correct class of failure.</summary>
public sealed class GatewayExceptionMiddlewareTests
{
    private const string Leak = "LEAKED-EXCEPTION-TEXT C:\\secret\\path";

    [Fact]
    public async Task AnUnexpectedExceptionIsAGeneric500WithATraceIdAndNoExceptionText()
    {
        var (context, logs) = await RunAsync(static _ => throw new InvalidOperationException(Leak));

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        var body = Body(context);
        Assert.DoesNotContain("LEAKED", body, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", body, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("gateway.internalError", document.RootElement.GetProperty("code").GetString());
        Assert.Equal("trace-1", document.RootElement.GetProperty("traceId").GetString());
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.False(context.Response.Headers.ContainsKey("Retry-After"));
        Assert.DoesNotContain(logs, static line => line.Contains("LEAKED", StringComparison.Ordinal));
        Assert.Contains(logs, static line => line.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
    }

    [Fact]
    public async Task AControlStoreFailureIsATemporary503WithRetryAfter()
    {
        var (context, _) = await RunAsync(static _ => throw new InvalidOperationException("wrapper", new TestDbException(Leak)));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("5", context.Response.Headers.RetryAfter.ToString());
        var body = Body(context);
        Assert.Contains("gateway.storeUnavailable", body, StringComparison.Ordinal);
        Assert.DoesNotContain("LEAKED", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARequestFaultStaysWithKestrelInsteadOfBecomingAStoreOutage()
    {
        // BadHttpRequestException derives from IOException, which the store classifier treats as a store failure.
        var fault = await Assert.ThrowsAsync<BadHttpRequestException>(() => RunAsync(static _ => throw new BadHttpRequestException("too large", StatusCodes.Status413PayloadTooLarge)));
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, fault.StatusCode);

        var wrapped = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(static _ => throw new InvalidOperationException("wrapped", new BadHttpRequestException("slow", StatusCodes.Status408RequestTimeout))));
        Assert.IsType<BadHttpRequestException>(wrapped.InnerException);
    }

    [Fact]
    public async Task AnAbortedRequestIsNotTurnedIntoAnErrorResponse()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(static _ => throw new InvalidOperationException(Leak), aborted.Token));
    }

    private static string Body(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return new StreamReader(context.Response.Body).ReadToEnd();
    }

    private static async Task<(HttpContext Context, IReadOnlyList<string> Logs)> RunAsync(RequestDelegate terminal, CancellationToken aborted = default)
    {
        var capture = new LogCapture();
        var factory = Microsoft.Extensions.Logging.LoggerFactory.Create(builder => builder.AddProvider(capture));
        var services = new ServiceCollection().AddSingleton(factory).BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseGatewayExceptionHandling();
        app.Run(terminal);
        var pipeline = app.Build();

        var context = new DefaultHttpContext { RequestServices = services, TraceIdentifier = "trace-1", RequestAborted = aborted };
        context.Response.Body = new MemoryStream();
        await pipeline(context);
        return (context, capture.Everything.ToArray());
    }

    private sealed class TestDbException(string message) : DbException(message);
}
