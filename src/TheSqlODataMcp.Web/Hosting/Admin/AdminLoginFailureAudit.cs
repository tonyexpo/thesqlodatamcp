namespace TheSqlODataMcp.Web.Hosting.Admin;

/// <summary>
/// Decides when a failed anonymous backoffice sign-in becomes an audit row. The audit table keeps a bounded history, so
/// one row per failure would let anyone without credentials push every real administrator action out of it: every failure is
/// logged by the caller, but the audit row is written at most once per window, carrying the number of attempts it stands for.
/// Attempts after the last row of a burst stay pending until the next failure; the log line of each attempt is the full record.
/// </summary>
public sealed class AdminLoginFailureAudit(TimeProvider timeProvider)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly Lock gate = new();
    private DateTimeOffset? lastWritten;
    private int pending;

    /// <summary>Records one failure. Returns the attempts the next audit row stands for, or 0 when none is due yet.</summary>
    public int Record()
    {
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            pending++;
            if (lastWritten is { } last && now - last < Window)
            {
                return 0;
            }

            lastWritten = now;
            var attempts = pending;
            pending = 0;
            return attempts;
        }
    }
}
