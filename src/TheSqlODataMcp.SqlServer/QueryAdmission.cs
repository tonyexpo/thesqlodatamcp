namespace TheSqlODataMcp.SqlServer;

/// <summary>How an admission request ended.</summary>
internal enum AdmissionOutcome
{
    /// <summary>A permit was granted; the caller must <see cref="QueryAdmission.Release"/> it exactly once.</summary>
    Admitted,

    /// <summary>No permit was free and either the wait queue was full or the wait expired.</summary>
    Busy,

    /// <summary>The caller cancelled while waiting for a permit.</summary>
    Cancelled,
}

/// <summary>
/// Bounded admission to the query executor: <c>maxConcurrent</c> permits, at most <c>maxQueued</c> requests waiting for one,
/// and a wait deadline. A burst beyond the bound is shed immediately instead of parking an unbounded number of tasks.
/// </summary>
internal sealed class QueryAdmission : IDisposable
{
    private readonly SemaphoreSlim permits;
    private readonly int maxQueued;
    private readonly TimeSpan maxWait;
    private int waiting;

    public QueryAdmission(int maxConcurrent, int maxQueued, TimeSpan maxWait)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrent, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxQueued);
        this.permits = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        this.maxQueued = maxQueued;
        this.maxWait = maxWait;
    }

    /// <summary>Permits currently free.</summary>
    public int Available => permits.CurrentCount;

    /// <summary>Requests currently waiting for a permit.</summary>
    public int Waiting => Volatile.Read(ref waiting);

    public async ValueTask<AdmissionOutcome> AcquireAsync(CancellationToken cancellationToken)
    {
        if (permits.Wait(0, CancellationToken.None))
        {
            return AdmissionOutcome.Admitted;
        }

        // No free permit: queue only up to the bound, so a burst is shed instead of parked.
        if (Interlocked.Increment(ref waiting) > maxQueued)
        {
            Interlocked.Decrement(ref waiting);
            return AdmissionOutcome.Busy;
        }

        try
        {
            return await permits.WaitAsync(maxWait, cancellationToken).ConfigureAwait(false)
                ? AdmissionOutcome.Admitted
                : AdmissionOutcome.Busy;
        }
        catch (OperationCanceledException)
        {
            return AdmissionOutcome.Cancelled;
        }
        finally
        {
            Interlocked.Decrement(ref waiting);
        }
    }

    public void Release() => permits.Release();

    public void Dispose() => permits.Dispose();
}
