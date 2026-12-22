using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Persistence.CatalogStore;

namespace TheSqlODataMcp.Persistence.Security;

/// <summary>An audit event as shown to administrators.</summary>
public sealed record AdminAuditEntry(long Id, DateTimeOffset Timestamp, string Action, string Outcome, IReadOnlyDictionary<string, string> Details);

/// <summary>
/// Append-only, bounded administrator audit trail. Actions and outcomes are short machine tokens; detail values
/// are truncated and stripped of control characters. Callers pass identifiers and counts, never secrets, tokens,
/// literals or data (handoff §20); the store enforces shape and size, not meaning.
/// </summary>
public sealed partial class AdminAuditStore(ControlStoreDbContext dbContext, int maxRetainedEvents = AdminAuditStore.MaxRetainedEvents)
{
    public const int MaxRetainedEvents = 10_000;
    public const int MaxDetailEntries = 10;
    public const int MaxDetailValueLength = 200;
    public const int MaxPageSize = 200;

    public async Task AppendAsync(
        string action,
        string outcome,
        IReadOnlyDictionary<string, string?>? details,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!Token().IsMatch(action ?? string.Empty) || !Token().IsMatch(outcome ?? string.Empty))
        {
            throw new ArgumentException("Audit actions and outcomes must be short lowercase tokens.");
        }

        var safe = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in (details ?? new Dictionary<string, string?>()).Take(MaxDetailEntries))
        {
            if (Token().IsMatch(key))
            {
                safe[key] = Sanitize(value);
            }
        }

        var stored = new StoredAdminAuditEvent(now, action!, outcome!, JsonSerializer.Serialize(safe));
        dbContext.AdminAuditEvents.Add(stored);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // A failed insert must not stay tracked: the scoped context is shared with the rest of the request, and the next
            // SaveChanges would retry (and fail on) this same row.
            dbContext.Entry(stored).State = EntityState.Detached;
            throw;
        }

        var newest = await dbContext.AdminAuditEvents.MaxAsync(entry => entry.Id, cancellationToken).ConfigureAwait(false);
        var cutoff = newest - maxRetainedEvents;
        if (cutoff > 0)
        {
            await dbContext.AdminAuditEvents.Where(entry => entry.Id <= cutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<AdminAuditEntry>> ListRecentAsync(int take, CancellationToken cancellationToken)
    {
        var count = Math.Clamp(take, 1, MaxPageSize);
        var rows = await dbContext.AdminAuditEvents.AsNoTracking()
            .OrderByDescending(entry => entry.Id)
            .Take(count)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.Select(row => new AdminAuditEntry(
                row.Id,
                row.Timestamp,
                row.Action,
                row.Outcome,
                JsonSerializer.Deserialize<Dictionary<string, string>>(row.DetailsJson) ?? []))
            .ToArray();
    }

    private static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(value.Length, MaxDetailValueLength));
        foreach (var character in value)
        {
            if (builder.Length >= MaxDetailValueLength)
            {
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,63}\z")]
    private static partial Regex Token();
}
