using System;
using System.IO;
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

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private sealed class RejectingStore(string path) : SnapshotEngine(path)
    {
        public override bool SaveSnapshot(SnapshotRecord snapshot) => false;
    }
}
