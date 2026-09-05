using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using Veloce.App.ViewModels;
using Veloce.Core.Models;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests;

public class RecoveryLifecycleTests : IsolatedTest
{
    private static GameProfile Profile => new() { Name = "Fake game", ProcessName = "fake", ProfileType = PerformanceProfileType.Safe };
    private MainViewModel ViewModel(SnapshotEngine store, params IOptimizer[] optimizers) =>
        new(_ => { }, store, new BoostEngine(store, optimizers), new CrashRecoveryEngine(store, _ => SessionOwnerState.Alive), action => action());

    [Fact]
    public void RestoredSnapshot_IsNotRecoveryCandidate()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var snapshot = store.CreateSnapshot("Restored", "fake", PerformanceProfileType.Safe);
        snapshot.IsRestored = true; snapshot.IsActive = false;
        Assert.True(store.SaveSnapshot(snapshot));
        Assert.False(new CrashRecoveryEngine(store, _ => SessionOwnerState.Ended).HasUnfinishedSessions(out _));
    }

    [Theory]
    [InlineData(SessionOwnerState.Alive, false, RecoveryReason.None)]
    [InlineData(SessionOwnerState.Ended, true, RecoveryReason.OwnerEnded)]
    [InlineData(SessionOwnerState.Unknown, true, RecoveryReason.OwnerUnknown)]
    public void OwnerIdentity_ClassifiesWithoutInventingCrash(SessionOwnerState owner, bool pending, RecoveryReason reason)
    {
        var store = new SnapshotEngine(SnapshotPath);
        var snapshot = store.CreateSnapshot("Live", "fake", PerformanceProfileType.Safe);
        Assert.True(store.SaveSnapshot(snapshot));
        Assert.Equal(pending, new CrashRecoveryEngine(store, _ => owner).HasUnfinishedSessions(out var sessions));
        if (pending) Assert.Equal(reason, Assert.Single(sessions).RecoveryReasons);
    }

    [Fact]
    public void PartialOwnerIdentity_IsUnknownRatherThanLegacy()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var snapshot = store.CreateSnapshot("Owner", "fake", PerformanceProfileType.Safe);
        snapshot.OwnerExecutablePath = null;
        Assert.True(store.SaveSnapshot(snapshot));
        Assert.True(new CrashRecoveryEngine(store).HasUnfinishedSessions(out var pending));
        var visible = Assert.Single(pending);
        Assert.True(visible.RecoveryReasons.HasFlag(RecoveryReason.OwnerUnknown));
        Assert.False(visible.RecoveryReasons.HasFlag(RecoveryReason.LegacyUnknown));
    }

    [Fact]
    public void ReusedPid_DoesNotCountAsOriginalLiveOwner()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var snapshot = store.CreateSnapshot("Owner", "fake", PerformanceProfileType.Safe);
        Assert.Equal(SessionOwnerState.Alive, SessionOwner.Probe(snapshot));
        snapshot.OwnerStartTimeUtc = snapshot.OwnerStartTimeUtc!.Value.AddMinutes(-1);
        Assert.Equal(SessionOwnerState.Ended, SessionOwner.Probe(snapshot));
    }

    [Fact]
    public void LegacyJson_LoadsWithoutRewritingOrAssertingCrash()
    {
        var store = new SnapshotEngine(SnapshotPath);
        const string json = "{\"Id\":\"legacy\",\"GameName\":\"Old\",\"IsActive\":true,\"IsRestored\":false,\"Items\":[]}";
        var path = Path.Combine(SnapshotPath, "legacy.json");
        File.WriteAllText(path, json);
        var snapshot = store.GetSnapshot("legacy")!;
        Assert.Equal(RecoveryReason.None, snapshot.RecoveryReasons);
        Assert.True(new CrashRecoveryEngine(store).HasUnfinishedSessions(out var pending));
        Assert.Equal(RecoveryReason.LegacyUnknown, Assert.Single(pending).RecoveryReasons);
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public async Task RollbackFailure_ReasonSurvivesReload()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var a = new FakeMutableResourceOptimizer { Id = "A", SucceedOnRestore = false };
        var b = new FakeMutableResourceOptimizer { Id = "B", SucceedOnApply = false };
        var summary = await new BoostEngine(store, new[] { a, b }).BoostAsync("T", "fake", PerformanceProfileType.Safe);
        var saved = store.GetSnapshot(summary.Snapshot!.Id)!;
        Assert.True(saved.RecoveryRequired);
        Assert.True(saved.RecoveryReasons.HasFlag(RecoveryReason.RollbackFailed));
        Assert.True(saved.RecoveryReasons.HasFlag(RecoveryReason.ApplyFailed));
    }

    [Fact]
    public async Task RollbackAndSaveFailure_KeepBothIndependentFailures()
    {
        var store = new FailingSnapshotEngine(SnapshotPath) { SaveBehavior = call => call != 6 };
        var a = new FakeMutableResourceOptimizer { Id = "A", SucceedOnRestore = false };
        var b = new FakeMutableResourceOptimizer { Id = "B", SucceedOnApply = false };
        var summary = await new BoostEngine(store, new[] { a, b }).BoostAsync("T", "fake", PerformanceProfileType.Safe);
        var visible = Assert.Single(store.GetAllSnapshots());
        Assert.Same(summary.Snapshot, visible);
        Assert.True(visible.RecoveryRequired); Assert.True(visible.PersistenceFailed);
        Assert.True(visible.RecoveryReasons.HasFlag(RecoveryReason.RollbackFailed));
        Assert.True(visible.RecoveryReasons.HasFlag(RecoveryReason.PersistenceFailed));
    }

    [Fact]
    public async Task MissingOptimizer_CannotReportRecoverySuccess()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var a = new FakeMutableResourceOptimizer();
        var summary = await new BoostEngine(store, new[] { a }).BoostAsync("T", "fake", PerformanceProfileType.Safe);
        Assert.False(await new BoostEngine(store, Array.Empty<IOptimizer>()).RestoreSnapshotAsync(summary.Snapshot!));
        Assert.True(summary.Snapshot!.RecoveryRequired);
        Assert.True(summary.Snapshot.RecoveryReasons.HasFlag(RecoveryReason.MissingOptimizer));
        Assert.Equal("B", a.CurrentValue);
    }

    [Fact]
    public async Task AutoBoostFailure_DoesNotBecomeBoostActive()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer { SucceedOnApply = false };
        var vm = ViewModel(store, resource);
        await vm.HandleGameStartedAsync(Profile);
        Assert.Equal(1, resource.ApplyCalls);
        Assert.Equal(OptimizationState.Error, vm.CurrentState);
        Assert.True(vm.HasErrorMessage);
        Assert.True(Assert.Single(vm.Snapshots).IsRestored);
    }

    [Fact]
    public async Task AutoRestoreFailure_DoesNotBecomeIdleOrRestored()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer { SucceedOnRestore = false };
        var vm = ViewModel(store, resource);
        await vm.HandleGameStartedAsync(Profile);
        Assert.Equal(OptimizationState.BoostActive, vm.CurrentState);
        await vm.HandleGameExitedAsync(Profile);
        Assert.Equal(OptimizationState.RecoveryRequired, vm.CurrentState);
        Assert.True(vm.HasUnfinishedSessions);
        Assert.True(Assert.Single(vm.Snapshots).RecoveryReasons.HasFlag(RecoveryReason.RestoreFailed));
        Assert.Equal("B", resource.CurrentValue);
    }

    [Fact]
    public async Task SaveFailureAfterRestore_KeepsSystemRestoredAndRetriesOnlySave()
    {
        var order = new List<string>();
        var store = new FailingSnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer { RestoreOrder = order };
        var vm = ViewModel(store, resource);
        await vm.HandleGameStartedAsync(Profile);
        store.SaveBehavior = _ => false;
        await vm.HandleGameExitedAsync(Profile);
        var snapshot = Assert.Single(vm.Snapshots);
        Assert.Equal("A", resource.CurrentValue);
        Assert.True(snapshot.IsRestored); Assert.False(snapshot.RecoveryRequired); Assert.True(snapshot.PersistenceFailed);
        Assert.Equal(OptimizationState.Error, vm.CurrentState);
        Assert.True(vm.HasUnfinishedSessions);
        Assert.Contains("저장 실패", Assert.Single(vm.SnapshotDetails).PersistenceDisplay);
        store.SaveBehavior = _ => true;
        await vm.RecoverCrashSessionAsync();
        Assert.Single(order);
        Assert.Equal(OptimizationState.Idle, vm.CurrentState);
        Assert.False(vm.HasUnfinishedSessions);
        Assert.False(Assert.Single(vm.Snapshots).PersistenceFailed);
    }

    [Fact]
    public async Task StartupRecovery_SuccessMatchesSnapshotAndUi()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer();
        await new BoostEngine(store, new[] { resource }).BoostAsync("T", "fake", PerformanceProfileType.Safe);
        var vm = new MainViewModel(_ => { }, store, new BoostEngine(store, new[] { resource }),
            new CrashRecoveryEngine(store, _ => SessionOwnerState.Ended), action => action());
        vm.CheckRecoveryAtStartup();
        Assert.Equal(OptimizationState.RecoveryRequired, vm.CurrentState);
        await vm.RecoverCrashSessionAsync();
        Assert.Equal("A", resource.CurrentValue);
        Assert.Equal(OptimizationState.Idle, vm.CurrentState);
        Assert.False(vm.HasUnfinishedSessions);
        var snapshot = Assert.Single(vm.Snapshots);
        Assert.True(snapshot.IsRestored); Assert.False(snapshot.IsActive); Assert.False(snapshot.RecoveryRequired);
        Assert.Equal(RecoveryReason.None, snapshot.RecoveryReasons);
    }

    [Fact]
    public async Task StartupRecovery_FailureStaysVisible()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer { SucceedOnRestore = false };
        await new BoostEngine(store, new[] { resource }).BoostAsync("T", "fake", PerformanceProfileType.Safe);
        var vm = new MainViewModel(_ => { }, store, new BoostEngine(store, new[] { resource }),
            new CrashRecoveryEngine(store, _ => SessionOwnerState.Ended), action => action());
        vm.CheckRecoveryAtStartup();
        await vm.RecoverCrashSessionAsync();
        Assert.Equal(OptimizationState.RecoveryRequired, vm.CurrentState);
        Assert.True(vm.HasUnfinishedSessions);
        Assert.True(Assert.Single(vm.Snapshots).RecoveryReasons.HasFlag(RecoveryReason.RestoreFailed));
    }

    [Fact]
    public async Task MultipleSnapshots_AllRemainVisibleAndRestoreNewestFirst()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var order = new List<string>();
        var a = new FakeMutableResourceOptimizer { Id = "A", RestoreOrder = order };
        var b = new FakeMutableResourceOptimizer { Id = "B", RestoreOrder = order, SucceedOnRestore = false };
        await new BoostEngine(store, new[] { a }).BoostAsync("Same", "fake", PerformanceProfileType.Safe);
        await new BoostEngine(store, new[] { b }).BoostAsync("Same", "fake", PerformanceProfileType.Safe);
        var vm = new MainViewModel(_ => { }, store, new BoostEngine(store, new[] { a, b }),
            new CrashRecoveryEngine(store, _ => SessionOwnerState.Ended), action => action());
        vm.CheckRecoveryAtStartup();
        Assert.Equal(2, vm.SnapshotDetails.Count);
        await vm.RecoverCrashSessionAsync();
        Assert.Equal(new[] { "B", "A" }, order);
        Assert.Equal(OptimizationState.RecoveryRequired, vm.CurrentState);
        Assert.Single(vm.Snapshots.Where(s => s.IsRestored));
        Assert.Single(vm.Snapshots.Where(s => s.RecoveryRequired));
    }

    [Fact]
    public async Task LegacyEmptyJournal_CannotClaimVerifiedRestore()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var snapshot = new SnapshotRecord { GameName = "Legacy" };
        Assert.True(store.SaveSnapshot(snapshot));
        var recovery = new CrashRecoveryEngine(store);
        Assert.True(recovery.HasUnfinishedSessions(out var pending));
        Assert.False(await new BoostEngine(store, Array.Empty<IOptimizer>()).RestoreSnapshotAsync(Assert.Single(pending)));
        var saved = store.GetSnapshot(snapshot.Id)!;
        Assert.False(saved.IsRestored);
        Assert.True(saved.RecoveryRequired);
        Assert.True(saved.RecoveryReasons.HasFlag(RecoveryReason.LegacyUnknown));
    }

    [Fact]
    public async Task MissingOptimizer_UiDoesNotReportRecoveryComplete()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer();
        await new BoostEngine(store, new[] { resource }).BoostAsync("T", "fake", PerformanceProfileType.Safe);
        var vm = new MainViewModel(_ => { }, store, new BoostEngine(store, Array.Empty<IOptimizer>()),
            new CrashRecoveryEngine(store, _ => SessionOwnerState.Ended), action => action());
        vm.CheckRecoveryAtStartup();
        await vm.RecoverCrashSessionAsync();
        Assert.Equal(OptimizationState.RecoveryRequired, vm.CurrentState);
        Assert.Contains("복원 처리 모듈 없음", Assert.Single(vm.SnapshotDetails).ReasonDisplay);
        Assert.True(vm.HasUnfinishedSessions);
    }

    [Fact]
    public async Task IncompleteBeforeValueJournal_CannotClaimRestoreSuccess()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer();
        var snapshot = (await new BoostEngine(store, new[] { resource }).BoostAsync("T", "fake", PerformanceProfileType.Safe)).Snapshot!;
        snapshot.Items[0].BeforeValueCaptured = false;
        Assert.False(await new BoostEngine(store, new[] { resource }).RestoreSnapshotAsync(snapshot));
        Assert.True(snapshot.RecoveryRequired);
        Assert.True(snapshot.RecoveryReasons.HasFlag(RecoveryReason.IncompleteMutationJournal));
        Assert.Equal("B", resource.CurrentValue);
    }
}
