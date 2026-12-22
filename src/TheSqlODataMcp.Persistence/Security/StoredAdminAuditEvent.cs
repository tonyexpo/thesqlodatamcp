namespace TheSqlODataMcp.Persistence.Security;

/// <summary>One minimal, sanitized administrator audit event (handoff §16). It never carries secrets or data.</summary>
public sealed class StoredAdminAuditEvent
{
    private StoredAdminAuditEvent()
    {
        Action = null!;
        Outcome = null!;
        DetailsJson = null!;
    }

    public StoredAdminAuditEvent(DateTimeOffset timestamp, string action, string outcome, string detailsJson)
    {
        Timestamp = timestamp;
        Action = action;
        Outcome = outcome;
        DetailsJson = detailsJson;
    }

    public long Id { get; private set; }

    public DateTimeOffset Timestamp { get; private set; }

    public string Action { get; private set; }

    public string Outcome { get; private set; }

    public string DetailsJson { get; private set; }
}
