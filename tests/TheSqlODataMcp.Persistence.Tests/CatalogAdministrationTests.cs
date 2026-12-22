using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Persistence.CatalogStore;
using Xunit;

namespace TheSqlODataMcp.Persistence.Tests;

/// <summary>Administrator catalog operations (SQL-11) against a real SQLite control store and a scripted source.</summary>
public sealed class CatalogAdministrationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);

    private const int OverlaySourceLogMaxRows = 50;
    private const string HideSecretsOverlay = "---\ncatalogVersion: \"1.0\"\nentities:\n  - source: \"sales.Secrets\"\n    exposed: false\n---\n# Catalog\n";

    [Fact]
    public async Task ApplyingAValidOverlayActivatesItAndKeepsTheSourceText()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var source = new ScriptedSource(TwoEntities());
        var admin = Administration(fixture, source);

        var result = await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0, CancellationToken.None);

        Assert.True(result.ServesCatalog);
        Assert.Equal(1, result.EntityCount);
        var stored = await fixture.DbContext.OverlaySources.AsNoTracking().SingleAsync();
        Assert.Equal(HideSecretsOverlay, stored.MarkdownText);
        Assert.Equal(result.RevisionId, stored.RevisionId);
        Assert.Equal(result.RevisionId, (await new CatalogRevisionStore(fixture.DbContext).GetActiveAsync(CancellationToken.None))!.Id);
    }

    [Fact]
    public async Task ValidationStoresNothingAndInvalidOverlaysNeverReachTheStore()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));

        var valid = await admin.ValidateOverlayAsync(HideSecretsOverlay, null, T0, CancellationToken.None);
        Assert.Equal(CatalogAdminOutcome.Valid, valid.Outcome);
        Assert.Equal(1, valid.EntityCount);

        foreach (var text in new[] { "no front matter", "---\n: : [\n---\n", "---\ncatalogVersion: \"1.0\"\nentities:\n  - source: \"sales.Missing\"\n    exposed: false\n---\n" })
        {
            var validate = await admin.ValidateOverlayAsync(text, null, T0, CancellationToken.None);
            var apply = await admin.ApplyOverlayAsync(text, null, T0, CancellationToken.None);
            Assert.Equal(CatalogAdminOutcome.Rejected, validate.Outcome);
            Assert.Equal(CatalogAdminOutcome.Rejected, apply.Outcome);
            Assert.StartsWith("overlay.", Assert.Single(apply.ErrorCodes.Take(1)), StringComparison.Ordinal);
        }

        Assert.Equal(0, await fixture.DbContext.CatalogRevisions.CountAsync());
        Assert.Equal(0, await fixture.DbContext.OverlaySources.CountAsync());
    }

    [Fact]
    public async Task RefreshReappliesTheLatestUploadedOverlayToTheNewTechnicalCatalog()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var source = new ScriptedSource(TwoEntities());
        var admin = Administration(fixture, source);
        await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0, CancellationToken.None);

        source.Catalog = ThreeEntities();
        var refreshed = await admin.RefreshTechnicalAsync(T0.AddMinutes(1), CancellationToken.None);

        Assert.True(refreshed.ServesCatalog);
        Assert.Equal(2, refreshed.EntityCount);
        var names = refreshed.Catalog!.Catalog.Entities.Select(static entity => entity.Physical.Identity.ObjectName).Order().ToArray();
        Assert.Equal(["Customers", "Invoices"], names);
    }

    [Fact]
    public async Task RefreshWithoutAnyOverlayUsesTheConfiguredBootstrapFiles()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var path = Path.Combine(Path.GetTempPath(), $"overlay-{Guid.NewGuid():N}.md");
        await File.WriteAllTextAsync(path, HideSecretsOverlay);
        try
        {
            var admin = new CatalogAdministration(
                fixture.DbContext,
                new ScriptedSource(TwoEntities()),
                new CatalogStartupInputs(CatalogBootstrapMode.ImportIfChanged, path, null));

            var refreshed = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);
            Assert.True(refreshed.ServesCatalog);
            Assert.Equal(1, refreshed.EntityCount);

            File.Delete(path);
            var unreadable = await admin.RefreshTechnicalAsync(T0.AddMinutes(1), CancellationToken.None);
            Assert.Equal(CatalogAdminOutcome.Rejected, unreadable.Outcome);
            Assert.Equal("catalog.bootstrapFileTooLarge", Assert.Single(unreadable.ErrorCodes));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SourceFailuresAreClassifiedAndNeverChangeTheActiveRevision()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var source = new ScriptedSource(TwoEntities());
        var admin = Administration(fixture, source);
        var first = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);
        Assert.True(first.ServesCatalog);

        source.Failure = new CatalogSourceUnavailableException("Server=secret;Password=hunter2");
        var transient = await admin.RefreshTechnicalAsync(T0.AddMinutes(1), CancellationToken.None);
        Assert.Equal(CatalogAdminOutcome.SourceUnavailable, transient.Outcome);
        Assert.Equal("source.unavailable", Assert.Single(transient.ErrorCodes));

        source.Failure = new CatalogSourceUnavailableException("denied", null, CatalogSourceUnavailableException.PermissionDeniedCode, isPermanent: true);
        var permanent = await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0.AddMinutes(2), CancellationToken.None);
        Assert.Equal(CatalogAdminOutcome.SourceRejected, permanent.Outcome);
        Assert.Equal("source.permissionDenied", Assert.Single(permanent.ErrorCodes));

        var test = await admin.TestSourceAsync(CancellationToken.None);
        Assert.False(test.Reachable);
        Assert.True(test.Permanent);
        Assert.Equal("source.permissionDenied", test.Code);

        source.Failure = null;
        var ok = await admin.TestSourceAsync(CancellationToken.None);
        Assert.True(ok.Reachable);
        Assert.Equal("source.ok", ok.Code);
        Assert.Equal(first.RevisionId, (await new CatalogRevisionStore(fixture.DbContext).GetActiveAsync(CancellationToken.None))!.Id);
    }

    [Fact]
    public async Task RecoveryReplacesACorruptActiveRevisionAndDoesNothingWhenItIsHealthy()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));
        var good = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);
        var newer = await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0.AddMinutes(1), CancellationToken.None);

        Assert.Equal(CatalogAdminOutcome.NothingToRecover, (await admin.RecoverLastValidAsync(T0.AddMinutes(2), CancellationToken.None)).Outcome);

        await fixture.DbContext.Database.ExecuteSqlRawAsync("UPDATE CatalogRevisions SET MergedCatalogJson = 'broken' WHERE Id = {0}", newer.RevisionId!.Value);
        var recovered = await admin.RecoverLastValidAsync(T0.AddMinutes(3), CancellationToken.None);

        Assert.True(recovered.ServesCatalog);
        Assert.Equal(good.RevisionId, recovered.RevisionId);
        Assert.Equal(good.RevisionId, (await new CatalogRevisionStore(fixture.DbContext).GetActiveAsync(CancellationToken.None))!.Id);
    }

    [Fact]
    public async Task RecoveryReportsWhenNoRevisionIsValid()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));

        var empty = await admin.RecoverLastValidAsync(T0, CancellationToken.None);
        Assert.Equal(CatalogAdminOutcome.NoValidRevision, empty.Outcome);

        var only = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);
        await fixture.DbContext.Database.ExecuteSqlRawAsync("UPDATE CatalogRevisions SET MergedCatalogJson = 'not json' WHERE Id = {0}", only.RevisionId!.Value);
        var corrupt = await admin.RecoverLastValidAsync(T0.AddMinutes(1), CancellationToken.None);
        Assert.Equal(CatalogAdminOutcome.NoValidRevision, corrupt.Outcome);
    }

    [Fact]
    public async Task ActivatingARevisionRefusesFailedMissingAndCorruptOnesAndCannotMoveTimeBackwards()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));
        var store = new CatalogRevisionStore(fixture.DbContext);
        var good = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);
        var failedRevision = CatalogRevisionFactory.Create(TwoEntities(), new SemanticOverlay("9.9", []), T0);
        var failedId = await store.SaveAsync(TwoEntities(), failedRevision, CancellationToken.None);

        Assert.Equal("catalog.revisionNotFound", Assert.Single((await admin.ActivateRevisionAsync(4242, T0.AddMinutes(1), CancellationToken.None)).ErrorCodes));
        Assert.Equal("catalog.revisionNotActivatable", Assert.Single((await admin.ActivateRevisionAsync(failedId, T0.AddMinutes(1), CancellationToken.None)).ErrorCodes));

        var second = await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0.AddMinutes(2), CancellationToken.None);
        var backwards = await admin.ActivateRevisionAsync(good.RevisionId!.Value, T0.AddMinutes(1), CancellationToken.None);
        Assert.Equal("catalog.activationRejected", Assert.Single(backwards.ErrorCodes));
        Assert.Equal(second.RevisionId, (await store.GetActiveAsync(CancellationToken.None))!.Id);

        var rolledBack = await admin.ActivateRevisionAsync(good.RevisionId.Value, T0.AddMinutes(3), CancellationToken.None);
        Assert.True(rolledBack.ServesCatalog);
        Assert.Equal(good.RevisionId, (await store.GetActiveAsync(CancellationToken.None))!.Id);
    }

    [Fact]
    public async Task ListingShowsStatusAndErrorCodesButNeverCatalogContent()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));
        var store = new CatalogRevisionStore(fixture.DbContext);
        var good = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);
        await store.SaveAsync(TwoEntities(), CatalogRevisionFactory.Create(TwoEntities(), new SemanticOverlay("9.9", []), T0), CancellationToken.None);

        var list = await admin.ListRevisionsAsync(10, CancellationToken.None);

        Assert.Equal(2, list.Count);
        Assert.False(list[0].Succeeded);
        Assert.NotEmpty(list[0].ErrorCodes);
        Assert.True(list[1].Succeeded);
        Assert.True(list[1].IsActive);
        Assert.Equal(good.RevisionId, list[1].Id);
        Assert.Single(await admin.ListRevisionsAsync(1, CancellationToken.None));
        Assert.Equal(await admin.ExportActiveMergedCatalogAsync(CancellationToken.None), (await store.GetActiveAsync(CancellationToken.None))!.MergedCatalogJson);
    }

    [Fact]
    public async Task PruningKeepsTheNewestTheActiveAndTheLastValidRevision()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var store = new CatalogRevisionStore(fixture.DbContext);
        var ids = new List<long>();
        for (var i = 0; i < 8; i++)
        {
            var overlay = i % 2 == 0 ? null : new SemanticOverlay("9.9", []);
            ids.Add(await store.SaveAsync(TwoEntities(), CatalogRevisionFactory.Create(TwoEntities(), overlay, T0.AddMinutes(i)), CancellationToken.None));
        }

        // ids[0], [2], [4], [6] succeeded; [1], [3], [5], [7] failed. Activate the oldest valid one.
        await store.ActivateAsync(ids[0], T0, CancellationToken.None);

        var deleted = await store.PruneAsync(2, CancellationToken.None);

        var remaining = await fixture.DbContext.CatalogRevisions.AsNoTracking().Select(static revision => revision.Id).OrderBy(static id => id).ToListAsync();
        Assert.Equal(5, deleted);
        // newest two (6,7), the newest valid (6, already kept) and the active (0).
        Assert.Equal([ids[0], ids[6], ids[7]], remaining);
        Assert.Equal(ids[0], (await store.GetActiveAsync(CancellationToken.None))!.Id);
        Assert.Equal(0, await store.PruneAsync(2, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.PruneAsync(0, CancellationToken.None));
    }

    [Fact]
    public async Task AdministrativePruningHasAFloorAndDropsOverlayRowsOfDeletedRevisions()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));
        for (var i = 0; i < 8; i++)
        {
            Assert.True((await admin.ApplyOverlayAsync(HideSecretsOverlay + new string('\n', i), null, T0.AddMinutes(i), CancellationToken.None)).ServesCatalog);
        }

        Assert.Equal(8, await fixture.DbContext.OverlaySources.CountAsync());
        var deleted = await admin.PruneRevisionsAsync(1, CancellationToken.None);

        Assert.Equal(5, deleted);
        // Overlay log rows follow their revisions: those of the three revisions that survive stay, the rest are dropped.
        var kept = await fixture.DbContext.OverlaySources.AsNoTracking().Select(static overlay => overlay.RevisionId).OrderBy(static id => id).ToListAsync();
        var revisions = await fixture.DbContext.CatalogRevisions.AsNoTracking().Select(static revision => (long?)revision.Id).OrderBy(static id => id).ToListAsync();
        Assert.Equal(revisions, kept);
        Assert.Equal(CatalogAdministration.MinRetainedRevisions, await fixture.DbContext.CatalogRevisions.CountAsync());
    }

    [Fact]
    public async Task TheOverlayLogKeepsTheRowOfEveryRevisionThatCanStillBeRolledBackTo()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));
        var hiding = await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0, CancellationToken.None);
        var other = await admin.ApplyOverlayAsync(HideSecretsOverlay + "\n\n", null, T0.AddMinutes(1), CancellationToken.None);
        var hidingId = hiding.RevisionId!.Value;

        // More rollbacks than the log holds: the row of the first revision is far outside the newest rows.
        for (var i = 0; i < OverlaySourceLogMaxRows + 10; i++)
        {
            Assert.True((await admin.ActivateRevisionAsync(other.RevisionId!.Value, T0.AddMinutes(2 + i), CancellationToken.None)).ServesCatalog);
        }

        Assert.True(await fixture.DbContext.OverlaySources.CountAsync() <= 2 * OverlaySourceLogMaxRows);
        var rolledBack = await admin.ActivateRevisionAsync(hidingId, T0.AddHours(5), CancellationToken.None);

        Assert.True(rolledBack.ServesCatalog);
        var newest = await fixture.DbContext.OverlaySources.AsNoTracking().OrderByDescending(static overlay => overlay.Id).FirstAsync();
        Assert.Equal(HideSecretsOverlay, newest.MarkdownText);
        Assert.Equal(hidingId, newest.RevisionId);
    }

    [Fact]
    public async Task ARevisionWithCorruptValidationJsonStillListsInsteadOfFailingThePage()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));
        Assert.False((await admin.ApplyOverlayAsync("not an overlay", null, T0, CancellationToken.None)).ServesCatalog);
        var store = new CatalogRevisionStore(fixture.DbContext);
        var failedId = await store.SaveAsync(TwoEntities(), CatalogRevisionFactory.Create(TwoEntities(), new SemanticOverlay("9.9", []), T0.AddMinutes(1)), CancellationToken.None);
        await fixture.DbContext.Database.ExecuteSqlAsync($"UPDATE CatalogRevisions SET ValidationResultJson = '{{\"truncated' WHERE Id = {failedId}");

        var listed = await admin.ListRevisionsAsync(10, CancellationToken.None);

        Assert.Contains(listed, revision => revision.Id == failedId && revision.ErrorCodes is ["catalog.invalid"]);
    }

    [Fact]
    public async Task ARejectedPermanentSourceStopsTheStartupPipelineWithoutRetrying()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var source = new ScriptedSource(TwoEntities())
        {
            Failure = new CatalogSourceUnavailableException("login", null, CatalogSourceUnavailableException.LoginFailedCode, isPermanent: true),
        };
        var runner = new CatalogStartupRunner(fixture.DbContext, source, new CatalogStartupInputs(CatalogBootstrapMode.ImportIfEmpty, null, null));

        var result = await runner.RunAsync(T0, CancellationToken.None).WaitAsync(Limit);

        Assert.Equal(CatalogStartupOutcome.SourceRejected, result.Outcome);
        Assert.Equal("source.loginFailed", Assert.Single(result.ErrorCodes));

        source.Failure = new CatalogSourceUnavailableException("down");
        var transient = await runner.RunAsync(T0, CancellationToken.None).WaitAsync(Limit);
        Assert.Equal(CatalogStartupOutcome.RetrySource, transient.Outcome);
    }

    [Fact]
    public async Task PruningProtectsTheNewestValidRevisionEvenWhenItIsOlderThanTheKeptWindow()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var store = new CatalogRevisionStore(fixture.DbContext);
        var ids = new List<long>();
        for (var i = 0; i < 8; i++)
        {
            // Only revision index 2 and 0 are valid; 3..7 all failed.
            var overlay = i is 0 or 2 ? null : new SemanticOverlay("9.9", []);
            ids.Add(await store.SaveAsync(TwoEntities(), CatalogRevisionFactory.Create(TwoEntities(), overlay, T0.AddMinutes(i)), CancellationToken.None));
        }

        await store.ActivateAsync(ids[0], T0, CancellationToken.None);
        var deleted = await store.PruneAsync(2, CancellationToken.None);

        var remaining = await fixture.DbContext.CatalogRevisions.AsNoTracking().Select(static revision => revision.Id).OrderBy(static id => id).ToListAsync();
        // newest two (6,7), the newest valid (2) and the active (0).
        Assert.Equal([ids[0], ids[2], ids[6], ids[7]], remaining);
        Assert.Equal(4, deleted);
    }

    [Fact]
    public async Task ARestartOfTheStartupPipelineKeepsTheUploadedOverlayInForce()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var source = new ScriptedSource(TwoEntities());
        var admin = Administration(fixture, source);
        var uploaded = await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0, CancellationToken.None);
        Assert.True(uploaded.ServesCatalog);

        // Same mode as the default (ImportIfChanged), no bootstrap files: the stored overlay must still apply.
        var runner = new CatalogStartupRunner(fixture.DbContext, source, new CatalogStartupInputs(CatalogBootstrapMode.ImportIfChanged, null, null));
        var restarted = await runner.RunAsync(T0.AddMinutes(5), CancellationToken.None).WaitAsync(Limit);

        Assert.Equal(CatalogStartupOutcome.Ready, restarted.Outcome);
        Assert.Equal(1, restarted.EntityCount);
        Assert.Equal(uploaded.RevisionId, restarted.RevisionId);
        Assert.Equal(1, await fixture.DbContext.CatalogRevisions.CountAsync());

        // AlwaysImport rebuilds with the same overlay: still one exposed entity.
        var always = new CatalogStartupRunner(fixture.DbContext, source, new CatalogStartupInputs(CatalogBootstrapMode.AlwaysImport, null, null));
        var rebuilt = await always.RunAsync(T0.AddMinutes(6), CancellationToken.None).WaitAsync(Limit);
        Assert.Equal(1, rebuilt.EntityCount);
    }

    [Fact]
    public async Task AnUploadedOverlayTakesPrecedenceOverTheConfiguredBootstrapFileOnRefresh()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var path = Path.Combine(Path.GetTempPath(), $"overlay-{Guid.NewGuid():N}.md");
        // The bootstrap file hides Customers instead of Secrets.
        await File.WriteAllTextAsync(path, HideSecretsOverlay.Replace("sales.Secrets", "sales.Customers", StringComparison.Ordinal));
        try
        {
            var admin = new CatalogAdministration(
                fixture.DbContext,
                new ScriptedSource(TwoEntities()),
                new CatalogStartupInputs(CatalogBootstrapMode.ImportIfChanged, path, null));

            Assert.Equal("bootstrap files", await admin.DescribeOverlayInForceAsync(CancellationToken.None));
            await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0, CancellationToken.None);
            Assert.StartsWith("uploaded", await admin.DescribeOverlayInForceAsync(CancellationToken.None), StringComparison.Ordinal);

            var refreshed = await admin.RefreshTechnicalAsync(T0.AddMinutes(1), CancellationToken.None);

            var exposed = refreshed.Catalog!.Catalog.Entities.Select(static entity => entity.Physical.Identity.ObjectName).ToArray();
            Assert.Equal(["Customers"], exposed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RecoveryOfAHealthyActiveRevisionStillReturnsItsViewSoTheHostCanServeIt()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));
        var active = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);

        var recovered = await admin.RecoverLastValidAsync(T0.AddMinutes(1), CancellationToken.None);

        Assert.Equal(CatalogAdminOutcome.NothingToRecover, recovered.Outcome);
        Assert.True(recovered.ServesCatalog);
        Assert.Equal(active.RevisionId, recovered.RevisionId);
    }

    [Fact]
    public async Task AnOverlayWhoseMergeFailsIsStoredAsFailedNeverActivatedAndItsTextIsNotKept()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var admin = Administration(fixture, new ScriptedSource(TwoEntities()));
        var good = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);

        // A catalogVersion that does not match the technical catalog imports but cannot merge.
        var mismatched = HideSecretsOverlay.Replace("catalogVersion: \"1.0\"", "catalogVersion: \"9.9\"", StringComparison.Ordinal);
        var result = await admin.ApplyOverlayAsync(mismatched, null, T0.AddMinutes(1), CancellationToken.None);

        Assert.Equal(CatalogAdminOutcome.Rejected, result.Outcome);
        Assert.False(result.ServesCatalog);
        Assert.Equal(good.RevisionId, (await new CatalogRevisionStore(fixture.DbContext).GetActiveAsync(CancellationToken.None))!.Id);
        // Only the marker of the earlier successful refresh exists; the rejected text was never logged.
        var rows = await fixture.DbContext.OverlaySources.AsNoTracking().ToListAsync();
        Assert.Equal(good.RevisionId, Assert.Single(rows).RevisionId);
        Assert.Equal(string.Empty, rows[0].MarkdownText);
    }

    [Fact]
    public async Task RollingBackThenRestartingOrRefreshingKeepsWhatWasRolledBackTo()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var source = new ScriptedSource(TwoEntities());
        var admin = Administration(fixture, source);
        var plain = await admin.RefreshTechnicalAsync(T0, CancellationToken.None);
        var hidden = await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0.AddMinutes(1), CancellationToken.None);
        Assert.Equal(1, hidden.EntityCount);

        // Roll back to the revision built without an uploaded overlay: both entities are exposed again, deliberately.
        var rolledBack = await admin.ActivateRevisionAsync(plain.RevisionId!.Value, T0.AddMinutes(2), CancellationToken.None);
        Assert.Equal(2, rolledBack.EntityCount);
        Assert.Equal("none", await admin.DescribeOverlayInForceAsync(CancellationToken.None));

        var runner = new CatalogStartupRunner(fixture.DbContext, source, new CatalogStartupInputs(CatalogBootstrapMode.ImportIfChanged, null, null));
        var restarted = await runner.RunAsync(T0.AddMinutes(3), CancellationToken.None).WaitAsync(Limit);
        Assert.Equal(2, restarted.EntityCount);
        Assert.Equal(plain.RevisionId, restarted.RevisionId);
        Assert.Equal(2, (await admin.RefreshTechnicalAsync(T0.AddMinutes(4), CancellationToken.None)).EntityCount);

        // Roll forward again to the revision built with the uploaded overlay: it hides Secrets across restarts again.
        var forward = await admin.ActivateRevisionAsync(hidden.RevisionId!.Value, T0.AddMinutes(5), CancellationToken.None);
        Assert.Equal(1, forward.EntityCount);
        Assert.StartsWith("uploaded", await admin.DescribeOverlayInForceAsync(CancellationToken.None), StringComparison.Ordinal);
        var again = await runner.RunAsync(T0.AddMinutes(6), CancellationToken.None).WaitAsync(Limit);
        Assert.Equal(1, again.EntityCount);
        Assert.Equal(forward.RevisionId, again.RevisionId);
        Assert.Equal(1, (await admin.RefreshTechnicalAsync(T0.AddMinutes(7), CancellationToken.None)).EntityCount);
    }

    [Fact]
    public async Task ARevisionTheStartupRebuildsWithAnUploadedOverlayKeepsThatOverlayWhenRolledBackToLater()
    {
        await using var fixture = await SqliteControlStoreFixture.CreateAsync(CancellationToken.None);
        var source = new ScriptedSource(TwoEntities());
        var admin = Administration(fixture, source);
        var hidden = await admin.ApplyOverlayAsync(HideSecretsOverlay, null, T0, CancellationToken.None);

        // The source gains a table, so the startup rebuilds a new revision with the uploaded overlay.
        source.Catalog = ThreeEntities();
        var runner = new CatalogStartupRunner(fixture.DbContext, source, new CatalogStartupInputs(CatalogBootstrapMode.ImportIfChanged, null, null));
        var rebuilt = await runner.RunAsync(T0.AddMinutes(1), CancellationToken.None).WaitAsync(Limit);
        Assert.Equal(2, rebuilt.EntityCount);
        Assert.NotEqual(hidden.RevisionId, rebuilt.RevisionId);
        var newest = await fixture.DbContext.OverlaySources.AsNoTracking().OrderByDescending(static overlay => overlay.Id).FirstAsync();
        Assert.Equal(rebuilt.RevisionId, newest.RevisionId);
        Assert.Equal(HideSecretsOverlay, newest.MarkdownText);

        await admin.ActivateRevisionAsync(hidden.RevisionId!.Value, T0.AddMinutes(2), CancellationToken.None);
        var back = await admin.ActivateRevisionAsync(rebuilt.RevisionId!.Value, T0.AddMinutes(3), CancellationToken.None);
        Assert.Equal(2, back.EntityCount);
        Assert.StartsWith("uploaded", await admin.DescribeOverlayInForceAsync(CancellationToken.None), StringComparison.Ordinal);
    }

    private static CatalogAdministration Administration(SqliteControlStoreFixture fixture, ITechnicalCatalogSource source) =>
        new(fixture.DbContext, source, new CatalogStartupInputs(CatalogBootstrapMode.ImportIfChanged, null, null));

    private static TechnicalCatalog TwoEntities() => new("1.0", "fixture", [Table("Customers"), Table("Secrets")]);

    private static TechnicalCatalog ThreeEntities() => new("1.0", "fixture", [Table("Customers"), Table("Secrets"), Table("Invoices")]);

    private static TechnicalEntity Table(string name) => new(
        new PhysicalObjectIdentity("sales", name),
        CatalogObjectKind.Table,
        [new TechnicalField(name + "Id", 0, CanonicalScalarType.Int32, new ProviderTypeDetails("int", "int"), isNullable: false)],
        [new CatalogKey("PK_" + name, [name + "Id"], isPrimary: true)]);

    private sealed class ScriptedSource(TechnicalCatalog catalog) : ITechnicalCatalogSource
    {
        public TechnicalCatalog Catalog { get; set; } = catalog;

        public Exception? Failure { get; set; }

        public Task<TechnicalCatalog> IntrospectAsync(CancellationToken cancellationToken = default) =>
            Failure is { } failure ? Task.FromException<TechnicalCatalog>(failure) : Task.FromResult(Catalog);
    }
}
