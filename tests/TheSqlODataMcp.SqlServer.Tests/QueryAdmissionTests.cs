using TheSqlODataMcp.SqlServer;
using Xunit;

namespace TheSqlODataMcp.SqlServer.Tests;

public sealed class QueryAdmissionTests
{
    private static readonly TimeSpan LongWait = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task FreePermitsAreGrantedWithoutQueueingAndComeBack()
    {
        using var admission = new QueryAdmission(2, 0, LongWait);

        Assert.Equal(AdmissionOutcome.Admitted, await admission.AcquireAsync(CancellationToken.None));
        Assert.Equal(AdmissionOutcome.Admitted, await admission.AcquireAsync(CancellationToken.None));
        Assert.Equal(0, admission.Available);
        Assert.Equal(0, admission.Waiting);

        admission.Release();
        admission.Release();
        Assert.Equal(2, admission.Available);
    }

    [Fact]
    public async Task WithAZeroQueueEverythingBeyondThePermitsIsShedAtOnce()
    {
        using var admission = new QueryAdmission(1, 0, LongWait);
        Assert.Equal(AdmissionOutcome.Admitted, await admission.AcquireAsync(CancellationToken.None));

        Assert.Equal(AdmissionOutcome.Busy, await admission.AcquireAsync(CancellationToken.None));
        Assert.Equal(0, admission.Waiting);
    }

    [Fact]
    public async Task OnlyTheConfiguredNumberOfRequestsWaitAndTheRestAreShed()
    {
        using var admission = new QueryAdmission(1, 2, LongWait);
        Assert.Equal(AdmissionOutcome.Admitted, await admission.AcquireAsync(CancellationToken.None));

        var firstWaiter = admission.AcquireAsync(CancellationToken.None).AsTask();
        var secondWaiter = admission.AcquireAsync(CancellationToken.None).AsTask();
        Assert.Equal(2, admission.Waiting);

        // The queue is full: a third request is refused immediately, without waiting.
        Assert.Equal(AdmissionOutcome.Busy, await admission.AcquireAsync(CancellationToken.None));
        Assert.Equal(2, admission.Waiting);
        Assert.False(firstWaiter.IsCompleted);

        // Releasing hands the permit to the waiters one by one, and the counter drains back to zero.
        admission.Release();
        Assert.Equal(AdmissionOutcome.Admitted, await firstWaiter);
        admission.Release();
        Assert.Equal(AdmissionOutcome.Admitted, await secondWaiter);
        admission.Release();
        Assert.Equal(0, admission.Waiting);
        Assert.Equal(1, admission.Available);
    }

    [Fact]
    public async Task AWaitThatExpiresIsBusyAndLeavesNoWaiterBehind()
    {
        using var admission = new QueryAdmission(1, 4, TimeSpan.FromMilliseconds(50));
        Assert.Equal(AdmissionOutcome.Admitted, await admission.AcquireAsync(CancellationToken.None));

        Assert.Equal(AdmissionOutcome.Busy, await admission.AcquireAsync(CancellationToken.None));
        Assert.Equal(0, admission.Waiting);
        Assert.Equal(0, admission.Available);
    }

    [Fact]
    public async Task CancellingWhileWaitingIsCancelledNotBusyAndLeavesNoWaiterBehind()
    {
        using var admission = new QueryAdmission(1, 4, LongWait);
        Assert.Equal(AdmissionOutcome.Admitted, await admission.AcquireAsync(CancellationToken.None));

        using var cancellation = new CancellationTokenSource();
        var waiter = admission.AcquireAsync(cancellation.Token).AsTask();
        Assert.Equal(1, admission.Waiting);
        await cancellation.CancelAsync();

        Assert.Equal(AdmissionOutcome.Cancelled, await waiter);
        Assert.Equal(0, admission.Waiting);

        // The permit that was never granted is not lost: releasing the holder frees exactly one.
        admission.Release();
        Assert.Equal(1, admission.Available);
    }

    [Fact]
    public async Task AFreePermitIsGrantedEvenToAnAlreadyCancelledCaller()
    {
        // Documented fast path: a free permit never queues, so cancellation is observed by the work that follows.
        using var admission = new QueryAdmission(1, 0, LongWait);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        Assert.Equal(AdmissionOutcome.Admitted, await admission.AcquireAsync(cancelled.Token));
    }

    [Fact]
    public async Task AParallelBurstNeverExceedsPermitsPlusQueueAndEveryPermitComesBack()
    {
        const int permits = 3;
        const int queue = 5;
        using var admission = new QueryAdmission(permits, queue, LongWait);
        using var gate = new SemaphoreSlim(0);
        var admitted = 0;
        var busy = 0;
        var concurrent = 0;
        var maxConcurrent = 0;

        var tasks = Enumerable.Range(0, 40).Select(_ => Task.Run(async () =>
        {
            switch (await admission.AcquireAsync(CancellationToken.None))
            {
                case AdmissionOutcome.Admitted:
                    Interlocked.Increment(ref admitted);
                    var now = Interlocked.Increment(ref concurrent);
                    int seen;
                    while (now > (seen = Volatile.Read(ref maxConcurrent)) && Interlocked.CompareExchange(ref maxConcurrent, now, seen) != seen)
                    {
                    }

                    await gate.WaitAsync();
                    Interlocked.Decrement(ref concurrent);
                    admission.Release();
                    break;
                case AdmissionOutcome.Busy:
                    Interlocked.Increment(ref busy);
                    break;
            }
        })).ToArray();

        // Let the burst settle: permits are held, the queue is full, everything else was shed.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while ((Volatile.Read(ref busy) < 40 - permits - queue || admission.Waiting != queue) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.Equal(40 - permits - queue, Volatile.Read(ref busy));
        Assert.Equal(queue, admission.Waiting);

        gate.Release(permits + queue);
        await Task.WhenAll(tasks);

        Assert.Equal(permits + queue, admitted);
        Assert.True(maxConcurrent <= permits, $"{maxConcurrent} ran at once with {permits} permits.");
        Assert.Equal(permits, admission.Available);
        Assert.Equal(0, admission.Waiting);
    }
}
