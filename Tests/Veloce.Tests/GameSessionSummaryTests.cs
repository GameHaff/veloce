using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Veloce.App.ViewModels;
using Veloce.App.Views;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests;

public class GameSessionSummaryTests
{
    [Fact]
    public async Task LegacyAutoBoostSelectionsDoNotAuthorizeWritesAtGameStart()
    {
        await WpfTestHost.RunAsync(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var snapshots = new SnapshotEngine(directory);
            var optimizer = new FakeMutableResourceOptimizer { Id = "PowerPlan" };
            var vm = new MainViewModel(snapshots, new BoostEngine(snapshots, [optimizer]));
            var profile = new GameProfile { Name = "Old profile", AutoBoost = true, PowerPlanGuid = Guid.NewGuid().ToString() };
            using var process = Process.GetCurrentProcess();
            try
            {
                vm.OnGameStartedAsync(profile, process, new GameSessionRecord { ProfileId = profile.Id }).GetAwaiter().GetResult();
                Assert.Equal("A", optimizer.CurrentValue);
                Assert.Empty(snapshots.GetAllSnapshots());
            }
            finally { Directory.Delete(directory, true); }
        });
    }

    [Fact]
    public async Task RestoreDistinguishesPartialFailureAndFailureToSaveVerifiedSettings()
    {
        var snapshots = new FailingSnapshotEngine();
        var first = new FakeMutableResourceOptimizer { Id = "first" };
        var second = new FakeMutableResourceOptimizer { Id = "second", SucceedOnRestore = false };
        var engine = new BoostEngine(snapshots, new[] { first, second });
        var summary = await engine.BoostAsync("Restore test", "test", PerformanceProfileType.Gaming);
        var snapshot = Assert.IsType<SnapshotRecord>(summary.Snapshot);
        try
        {
            var partial = await engine.RestoreWithResultAsync(snapshot);
            Assert.False(partial.SettingsRestored);
            Assert.True(partial.Saved);
            var reloaded = snapshots.GetSnapshot(snapshot.Id)!;
            Assert.Equal(OptimizerStatus.Success, reloaded.Items.Single(item => item.Category == "first").RestoreStatus);
            Assert.Equal(OptimizerStatus.Failed, reloaded.Items.Single(item => item.Category == "second").RestoreStatus);

            second.SucceedOnRestore = true;
            snapshots.SaveBehavior = _ => false;
            var unsaved = await engine.RestoreWithResultAsync(reloaded);
            Assert.True(unsaved.SettingsRestored);
            Assert.False(unsaved.Saved);
            Assert.False(reloaded.RecoveryRequired);
            Assert.False(reloaded.IsPersisted);
            Assert.Equal("A", second.CurrentValue);
        }
        finally { snapshots.DeleteSnapshot(snapshot.Id); }
    }

    [Fact]
    public void LegacySnapshotRetainsUnknownSessionAndItemRestoreStatus()
    {
        const string legacy = """
            {"GameName":"Legacy","Items":[{"TargetName":"Setting","BeforeValue":"0",
              "AfterActualValue":"1","IsMutated":true,"IsRestorable":true}],"IsRestored":true}
            """;
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<SnapshotRecord>(legacy)!;
        Assert.Null(snapshot.GameSession);
        Assert.Null(Assert.Single(snapshot.Items).RestoreStatus);
        Assert.Equal(1, snapshot.ChangedCount);
    }

    [Fact]
    public void VerifiedFailedApplyKeepsTheObservedValueAsTheRollbackBaseline()
    {
        var item = new SnapshotItem { BeforeValue = "A", TargetValue = "B" };
        Assert.True(item.MatchesAppliedValue("B"));
        item.RecordObservedValue("C", success: false);
        Assert.True(item.NeedsRestore);
        Assert.True(item.MatchesAppliedValue("C"));
        Assert.False(item.MatchesAppliedValue("B"));
        Assert.False(item.MatchesAppliedValue("D"));
    }

    [Fact]
    public async Task ProcessOnlyBoostLeavesSharedOptimizersUntouched()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var snapshots = new SnapshotEngine(directory);
        var shared = new FakeMutableResourceOptimizer { Id = "PowerPlan" };
        var priority = new FakeMutableResourceOptimizer { Id = "ProcessPriority" };
        var engine = new BoostEngine(snapshots, [shared, priority]);
        bool enabled = Veloce.Core.Configuration.ConfigurationManager.Current.EnableProcessPriorityOptimization;
        try
        {
            Veloce.Core.Configuration.ConfigurationManager.Current.EnableProcessPriorityOptimization = true;
            var first = await engine.BoostAsync("First game", "first", PerformanceProfileType.Gaming, processOnly: true);
            Assert.Equal("A", shared.CurrentValue);
            Assert.Equal("B", priority.CurrentValue);
            Assert.Equal("ProcessPriority", Assert.Single(first.Snapshot!.ChangedItems).Category);

            Veloce.Core.Configuration.ConfigurationManager.Current.EnableProcessPriorityOptimization = false;
            priority.CurrentValue = "A";
            var second = await engine.BoostAsync("Second game", "second", PerformanceProfileType.Aggressive, processOnly: true);
            Assert.Empty(second.Snapshot!.ChangedItems);
            Assert.Equal("A", priority.CurrentValue);
        }
        finally
        {
            Veloce.Core.Configuration.ConfigurationManager.Current.EnableProcessPriorityOptimization = enabled;
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SharedSettingsRestoreOnlyAfterTheLastGameExits()
    {
        Task test = Task.CompletedTask;
        await WpfTestHost.RunAsync(() => { test = VerifyOverlappingGameSessionsAsync(); });
        await test.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static async Task VerifyOverlappingGameSessionsAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var snapshots = new SnapshotEngine(directory);
        var optimizer = new FakeMutableResourceOptimizer { Id = "PowerPlan" };
        var vm = new MainViewModel(snapshots, new BoostEngine(snapshots, new[] { optimizer }));
        bool safeMode = Veloce.App.App.IsSafeMode;
        bool autoBoost = vm.Config.EnableAutoBoost;
        bool autoRestore = vm.Config.EnableAutoRestore;
        try
        {
            Veloce.App.App.IsSafeMode = false;
            vm.Config.EnableAutoBoost = true;
            vm.Config.EnableAutoRestore = true;
            using var process = Process.GetCurrentProcess();
            var first = new GameProfile { Name = "First" };
            var second = new GameProfile { Name = "Second" };
            var firstSession = new GameSessionRecord { ProfileId = first.Id, DetectedAt = DateTime.UtcNow };
            var secondSession = new GameSessionRecord { ProfileId = second.Id, DetectedAt = DateTime.UtcNow };
            await vm.OnGameStartedAsync(first, process, firstSession);
            await vm.ApplyApprovedPowerPlanToSessionAsync(first, process, firstSession, new(Guid.NewGuid(), Guid.NewGuid()));
            await vm.OnGameStartedAsync(second, process, secondSession);
            await vm.ExecuteRestoreAsync();
            Assert.Equal("B", optimizer.CurrentValue);
            Assert.True(Assert.Single(snapshots.GetAllSnapshots()).IsActive);
            firstSession.EndedAt = DateTime.UtcNow;
            await vm.OnGameExitedAsync(first, firstSession);
            Assert.Equal("B", optimizer.CurrentValue);
            Assert.True(Assert.Single(snapshots.GetAllSnapshots()).IsActive);
            secondSession.EndedAt = DateTime.UtcNow;
            await vm.OnGameExitedAsync(second, secondSession);
            Assert.Equal("A", optimizer.CurrentValue);
            Assert.Equal(2, snapshots.GetAllSnapshots().Count);
            Assert.True(Assert.Single(snapshots.GetAllSnapshots(), snapshot => snapshot.GameName == "First").IsRestored);
        }
        finally
        {
            Veloce.App.App.IsSafeMode = safeMode;
            vm.Config.EnableAutoBoost = autoBoost;
            vm.Config.EnableAutoRestore = autoRestore;
            Directory.Delete(directory, recursive: true);
        }
    }

}
