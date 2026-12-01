using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests;

public sealed class RestoreConflictTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ExplicitRestoreRechecksTheDisplayedValueAndOnlyWritesTheSelectedSetting()
    {
        var store = new SnapshotEngine(_folder);
        var first = new TestOptimizer("first");
        var second = new TestOptimizer("second");
        var engine = new BoostEngine(store, [first, second]);
        var snapshot = Snapshot(store, first, second);

        Assert.False((await engine.RestoreWithResultAsync(snapshot)).SettingsRestored);
        Assert.Equal("external", snapshot.Items[0].RestoreConflictValue);
        Assert.Equal(0, first.Writes);
        Assert.Equal(0, second.Writes);

        first.Value = "external-again";
        var stale = await engine.ResolveRestoreConflictAsync(snapshot, 0, "external", keepCurrentValue: false);
        Assert.NotNull(stale);
        Assert.False(stale.SettingsRestored);
        Assert.Equal("external-again", snapshot.Items[0].RestoreConflictValue);
        Assert.Equal(0, first.Writes);

        var restored = await engine.ResolveRestoreConflictAsync(snapshot, 0, "external-again", keepCurrentValue: false);
        Assert.NotNull(restored);
        Assert.True(restored.SettingsRestored);
        Assert.Equal("original", first.Value);
        Assert.Equal(1, first.Writes);
        Assert.Equal(0, second.Writes);
        Assert.True(snapshot.Items[1].HasRestoreConflict);
        Assert.True(snapshot.RecoveryRequired);
    }

    [Fact]
    public async Task KeepingExternalSettingsTracksAResolvedDecisionWithoutClaimingRestoration()
    {
        var store = new SnapshotEngine(_folder);
        var optimizer = new TestOptimizer("first");
        var engine = new BoostEngine(store, [optimizer]);
        var snapshot = Snapshot(store, optimizer);
        await engine.RestoreWithResultAsync(snapshot);

        var result = await engine.ResolveRestoreConflictAsync(snapshot, 0, "external", keepCurrentValue: true);
        Assert.NotNull(result);
        Assert.True(result.Saved);
        Assert.Equal("external", optimizer.Value);
        Assert.Equal(0, optimizer.Writes);

        var loaded = Assert.IsType<SnapshotRecord>(store.GetSnapshot(snapshot.Id));
        Assert.False(loaded.IsRestored);
        Assert.False(loaded.CanRetry);
        Assert.True(loaded.Items[0].ExternalValueKept);
        Assert.True(loaded.Items[0].LastConflictDecision!.KeepCurrentValue);
    }

    [Fact]
    public async Task FailureToJournalAndReloadedIntentNeverAuthorizeAWrite()
    {
        var store = new ToggleSnapshotEngine(_folder);
        var optimizer = new TestOptimizer("first");
        var engine = new BoostEngine(store, [optimizer]);
        var snapshot = Snapshot(store, optimizer);
        await engine.RestoreWithResultAsync(snapshot);

        store.CanSave = false;
        var unsaved = await engine.ResolveRestoreConflictAsync(snapshot, 0, "external", keepCurrentValue: false);
        Assert.NotNull(unsaved);
        Assert.False(unsaved.Saved);
        Assert.Equal(0, optimizer.Writes);

        store.CanSave = true;
        snapshot.Items[0].LastConflictDecision = new("external", false, DateTime.UtcNow);
        snapshot.Items[0].AuthorizeConflictDecision = true;
        Assert.True(store.SaveSnapshot(snapshot));
        var loaded = Assert.IsType<SnapshotRecord>(store.GetSnapshot(snapshot.Id));
        Assert.False(loaded.Items[0].AuthorizeConflictDecision);
        Assert.False((await engine.RestoreWithResultAsync(loaded)).SettingsRestored);
        Assert.Equal(0, optimizer.Writes);
    }

    private static SnapshotRecord Snapshot(SnapshotEngine store, params TestOptimizer[] optimizers)
    {
        var snapshot = store.CreateSnapshot("Game", "game", PerformanceProfileType.Gaming);
        foreach (var optimizer in optimizers)
            snapshot.Items.Add(new SnapshotItem { Category = optimizer.Id, IsMutated = true,
                BeforeValue = "original", TargetValue = "applied", AfterActualValue = "applied" });
        return snapshot;
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private sealed class ToggleSnapshotEngine(string folder) : SnapshotEngine(folder)
    {
        public bool CanSave { get; set; } = true;
        public override bool SaveSnapshot(SnapshotRecord snapshot) => CanSave && base.SaveSnapshot(snapshot);
    }

    private sealed class TestOptimizer(string id) : IOptimizer
    {
        public string Id => id;
        public string Name => Id;
        public string Description => Id;
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public string Value { get; set; } = "external";
        public int Writes { get; private set; }
        public bool IsSupported() => true;
        public Task<string> QueryCurrentValueAsync() => Task.FromResult(Value);

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
            => throw new InvalidOperationException("This test only exercises restore decisions.");

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var item = snapshot.Items.Find(candidate => candidate.Category == Id)!;
            if (RestoreValueGuard.Check(this, item, Value) is { } outcome) return Task.FromResult(outcome);
            Value = item.BeforeValue;
            Writes++;
            return Task.FromResult(new OptimizationResult { Status = OptimizerStatus.Success });
        }
    }
}
