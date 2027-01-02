using System;
using System.IO;
using System.Threading.Tasks;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Veloce.Core.Recovery;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Xunit;

namespace Veloce.Tests;

public sealed class SnapshotJournalTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "veloce-journal-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void OriginalValueIsRecoverableBeforeAnApiCanWrite()
    {
        var store = new SnapshotEngine(directory);
        var snapshot = store.CreateSnapshot("Game", "game", PerformanceProfileType.Gaming);
        var item = snapshot.RecordPendingChange(new SnapshotItem
        {
            Category = "PowerPlan", TargetName = "ActivePowerScheme", BeforeValue = "original", TargetValue = "requested"
        });

        var pending = Assert.Single(Assert.Single(new SnapshotEngine(directory).GetActiveUnrestoredSnapshots()).Items);
        Assert.Equal("original", pending.BeforeValue);
        Assert.Equal(OptimizerStatus.Running, pending.Status);
        Assert.True(pending.NeedsRestore);
        Assert.True(pending.MatchesAppliedValue("requested"));
        Assert.False(pending.MatchesAppliedValue("external"));
        item.RecordObservedValue("original", false);
        Assert.False(item.NeedsRestore);
    }

    [Fact]
    public void FailedJournalWriteDoesNotReturnAChangeToApply()
    {
        var store = new RejectingStore(directory);
        var snapshot = store.CreateSnapshot("Game", "game", PerformanceProfileType.Gaming);
        Assert.Throws<IOException>(() => snapshot.RecordPendingChange(new SnapshotItem
        {
            Category = "PowerPlan", BeforeValue = "original", TargetValue = "requested"
        }));
        Assert.Empty(snapshot.Items);
    }

    [Fact]
    public async Task FailedIntentWriteDoesNotSwitchThePowerPlan()
    {
        var store = new RejectingIntentStore(directory);
        var before = Guid.NewGuid();
        var target = Guid.NewGuid();
        int writes = 0;
        var optimizer = new PowerPlanOptimizer(() => before, () => [(before, "A"), (target, "B")],
            _ => { writes++; return 0; });
        var engine = new BoostEngine(store, [optimizer]);
        var result = await engine.BoostAsync("Game", "game", PerformanceProfileType.Gaming,
            approvedPowerPlan: new(before, target));
        Assert.Equal(0, writes);
        Assert.True(result.Snapshot!.ApplyFailed);
    }

    [Fact]
    public async Task UnknownApplyResultSurvivesRestartAndPreservesExternalValue()
    {
        var before = Guid.NewGuid();
        var target = Guid.NewGuid();
        var external = Guid.NewGuid();
        Guid current = before;
        var store = new SnapshotEngine(directory);
        var optimizer = new PowerPlanOptimizer(() => current, () => [(before, "A"), (target, "B")],
            _ => { current = Guid.Empty; return 0; });
        var engine = new BoostEngine(store, [optimizer]);
        var result = await engine.BoostAsync("Game", "game", PerformanceProfileType.Gaming,
            approvedPowerPlan: new(before, target));
        Assert.True(result.Snapshot!.RecoveryRequired);
        Assert.Null(Assert.Single(result.Snapshot.Items).AfterActualValue);

        current = external;
        var reopened = new SnapshotEngine(directory);
        Assert.True(new CrashRecoveryEngine(reopened).HasUnfinishedSessions(out var recovery));
        var snapshot = Assert.Single(recovery);
        Assert.Null(snapshot.ApprovedPowerPlan);
        var outcome = await new BoostEngine(reopened, [optimizer]).RestoreWithResultAsync(snapshot);
        Assert.False(outcome.SettingsRestored);
        Assert.Equal(external, current);
        Assert.Equal(external.ToString(), Assert.Single(snapshot.Items).RestoreConflictValue);
    }

    [Fact]
    public void CorruptRecordBlocksRecoveryFromReportingAnEmptyJournal()
    {
        var store = new SnapshotEngine(directory);
        var file = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{\"Items\":[");
        Assert.True(new CrashRecoveryEngine(store).HasUnfinishedSessions(out var readable));
        Assert.Empty(readable);
        Assert.True(File.Exists(file));
    }

    private sealed class RejectingIntentStore(string path) : SnapshotEngine(path)
    {
        public override bool SaveSnapshot(SnapshotRecord snapshot) =>
            snapshot.Items.Count == 0 && base.SaveSnapshot(snapshot);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private sealed class RejectingStore(string path) : SnapshotEngine(path)
    {
        public override bool SaveSnapshot(SnapshotRecord snapshot) => false;
    }
}
