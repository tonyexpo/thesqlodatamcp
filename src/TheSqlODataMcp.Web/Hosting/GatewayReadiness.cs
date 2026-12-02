using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Web.Hosting;

/// <summary>Stable readiness reasons exposed by <c>GET /health/ready</c>. They name a category, never a secret.</summary>
public static class GatewayReadinessReasons
{
    public const string Starting = "starting";
    public const string ControlStoreUnavailable = "control-store-unavailable";
    public const string SourceUnavailable = "source-unavailable";
    public const string CatalogMissing = "catalog-missing";
    public const string CatalogInvalid = "catalog-invalid";
}

/// <summary>One immutable readiness snapshot. Replaced wholesale, never mutated in place.</summary>
public sealed record GatewayStatus(
    bool IsReady,
    string Status,
    string? Reason,
    long? CatalogRevision,
    DateTimeOffset? CatalogActivatedAt,
    int EntityCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Process-wide readiness. Liveness is "the process is up"; readiness additionally requires the control
/// store to be migrated, an active catalog to be loadable, and the source to be reachable when the
/// bootstrap mode requires introspection (handoff §16/§18).
/// </summary>
public sealed class GatewayReadiness
{
    private readonly object gate = new();
    private GatewayStatus current = new(
        IsReady: false,
        Status: "starting",
        Reason: GatewayReadinessReasons.Starting,
        CatalogRevision: null,
        CatalogActivatedAt: null,
        EntityCount: 0,
        Warnings: []);

    public GatewayStatus Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    public void ReportStarting()
    {
        lock (gate)
        {
            current = new GatewayStatus(false, "starting", GatewayReadinessReasons.Starting, null, null, 0, []);
        }
    }

    public void ReportNotReady(string reason)
    {
        lock (gate)
        {
            current = new GatewayStatus(false, "not-ready", reason, null, null, 0, []);
        }
    }

    public void ReportReady(long catalogRevision, DateTimeOffset? activatedAt, int entityCount, IReadOnlyList<string> warnings)
    {
        lock (gate)
        {
            current = new GatewayStatus(true, "ready", null, catalogRevision, activatedAt, entityCount, warnings);
        }
    }
}

/// <summary>
/// Holds the exposed-only catalog the adapters may serve, together with the revision it came from. It
/// only ever exposes <see cref="CatalogReadView"/>; the internal merged/technical graphs stay inside the
/// startup pipeline (TS-01, enforced by <c>CatalogBoundaryTests</c>).
/// </summary>
public sealed class GatewayCatalog
{
    private readonly object gate = new();
    private CatalogReadView? current;

    public CatalogReadView? Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    public void Set(CatalogReadView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        lock (gate)
        {
            current = view;
        }
    }
}
