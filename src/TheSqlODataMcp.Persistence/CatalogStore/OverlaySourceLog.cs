using Microsoft.EntityFrameworkCore;

namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// The log of overlay text behind every administrator-activated (or overlay-rebuilt) revision. One rule makes the overlay
/// in force follow the active revision: every activation appends a row linked to the revision it produced, holding the
/// overlay text that built it or an empty <em>marker</em> meaning "no uploaded overlay" (the configured bootstrap files
/// apply). The newest row is the overlay in force, so a restart, a refresh and a rollback never undo each other.
/// </summary>
internal static class OverlaySourceLog
{
    /// <summary>A hard bound on the log; <c>PruneRevisionsAsync</c> additionally drops rows of deleted revisions.</summary>
    public const int MaxRows = 50;

    public static bool IsMarker(StoredOverlaySource source) => source.MarkdownText.Length == 0 && source.YamlText is null;

    /// <summary>The uploaded overlay in force, or null when the newest row is a marker or the log is empty.</summary>
    public static async Task<StoredOverlaySource?> NewestEffectiveAsync(ControlStoreDbContext dbContext, CancellationToken cancellationToken)
    {
        var newest = await dbContext.OverlaySources.AsNoTracking()
            .OrderByDescending(overlay => overlay.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return newest is null || IsMarker(newest) ? null : newest;
    }

    /// <summary>The text recorded for one revision (null when none or a marker).</summary>
    public static async Task<StoredOverlaySource?> ForRevisionAsync(ControlStoreDbContext dbContext, long revisionId, CancellationToken cancellationToken)
    {
        var row = await dbContext.OverlaySources.AsNoTracking()
            .Where(overlay => overlay.RevisionId == revisionId)
            .OrderByDescending(overlay => overlay.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return row is null || IsMarker(row) ? null : row;
    }

    /// <summary>Appends the row for a revision: the given overlay text, or a marker when <paramref name="source"/> is null. Saves.</summary>
    public static async Task RecordAsync(
        ControlStoreDbContext dbContext,
        long revisionId,
        StoredOverlaySource? source,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        dbContext.OverlaySources.Add(source is null
            ? new StoredOverlaySource(now, string.Empty, null, revisionId)
            : new StoredOverlaySource(now, source.MarkdownText, source.YamlText, revisionId));
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var stale = await dbContext.OverlaySources.AsNoTracking()
            .OrderByDescending(overlay => overlay.Id)
            .Skip(MaxRows)
            .Select(overlay => overlay.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (stale.Count > 0)
        {
            await dbContext.OverlaySources.Where(overlay => stale.Contains(overlay.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes the rows whose revision no longer exists (after a prune). Returns the number removed.</summary>
    public static async Task<int> DropOrphansAsync(ControlStoreDbContext dbContext, CancellationToken cancellationToken)
    {
        var revisionIds = await dbContext.CatalogRevisions.AsNoTracking().Select(revision => revision.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var keep = revisionIds.ToHashSet();
        var linked = await dbContext.OverlaySources.AsNoTracking()
            .Select(overlay => new { overlay.Id, overlay.RevisionId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var orphans = linked.Where(row => row.RevisionId is { } revision && !keep.Contains(revision)).Select(row => row.Id).ToList();
        var removed = 0;
        foreach (var chunk in orphans.Chunk(500))
        {
            removed += await dbContext.OverlaySources.Where(overlay => chunk.Contains(overlay.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        return removed;
    }
}
