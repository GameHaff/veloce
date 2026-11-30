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
    public async Task GameExitWaitsForBoostAndRecordsExactlyOneSession()
    {
        Task test = Task.CompletedTask;
        await WpfTestHost.RunAsync(() => { test = VerifyGameExitAsync(); });
        await test.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static async Task VerifyGameExitAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var snapshots = new SnapshotEngine(directory);
        var optimizer = new DelayedOptimizer();
        var engine = new BoostEngine(snapshots, new[] { optimizer });
        var viewModel = new MainViewModel(snapshots, engine);
        bool previousSafeMode = Veloce.App.App.IsSafeMode;
        Veloce.App.App.IsSafeMode = false;
        bool previousBoost = viewModel.Config.EnableAutoBoost;
        bool previousRestore = viewModel.Config.EnableAutoRestore;
        viewModel.Config.EnableAutoBoost = true;
        viewModel.Config.EnableAutoRestore = true;
        try
        {
            using var process = Process.GetCurrentProcess();
            var profile = new GameProfile { Name = "Test session" };
            var session = new GameSessionRecord { ProfileId = profile.Id, DetectedAt = DateTime.UtcNow.AddMinutes(-3) };
            var started = viewModel.OnGameStartedAsync(profile, process, session);
            await optimizer.Applying.Task;
            var end = new GameSessionRecord
            {
                Id = session.Id, ProfileId = session.ProfileId,
                DetectedAt = session.DetectedAt, EndedAt = DateTime.UtcNow
            };
            var exited = viewModel.OnGameExitedAsync(profile, end);
            await viewModel.OnGameExitedAsync(profile, end);
            Assert.False(exited.IsCompleted);
            Assert.Equal(0, optimizer.RestoreCalls);
            optimizer.Continue.TrySetResult();
            await Task.WhenAll(started, exited);

            var restored = Assert.Single(snapshots.GetAllSnapshots());
            Assert.Equal(session.Id, restored.GameSession!.Id);
            Assert.True(restored.IsRestored);
            Assert.Equal(1, restored.ChangedCount);
            Assert.Equal(OptimizerStatus.Success, Assert.Single(restored.Items).RestoreStatus);
            Assert.Equal(1, optimizer.RestoreCalls);
            Assert.Contains(viewModel.RecentLogs, log => log.Contains(viewModel.LastGameSessionText, StringComparison.Ordinal));

            var reloaded = new MainViewModel(snapshots, engine);
            Assert.Equal(restored.Id, reloaded.LastGameSession?.Id);
            reloaded.OpenLastSessionCommand.Execute(null);
            Assert.Equal("Snapshots", reloaded.CurrentView);
            Assert.Equal(restored.Id, reloaded.SessionDetails?.Id);
            _ = new DashboardView { DataContext = reloaded };
            _ = new SnapshotsView { DataContext = reloaded };

            var oldSnapshot = snapshots.CreateSnapshot(profile.Name, "old", profile.ProfileType);
            oldSnapshot.Items.Add(new SnapshotItem { Category = optimizer.Id, IsMutated = true });
            Assert.True(snapshots.SaveSnapshot(oldSnapshot));
            profile.AutoBoost = false;
            var disabled = new GameSessionRecord { ProfileId = profile.Id, DetectedAt = DateTime.UtcNow };
            await reloaded.OnGameStartedAsync(profile, process, disabled);
            disabled.EndedAt = DateTime.UtcNow;
            await reloaded.OnGameExitedAsync(profile, disabled);
            Assert.True(snapshots.GetSnapshot(oldSnapshot.Id)!.IsActive);
            Assert.Equal(0, reloaded.LastGameSession!.ChangedCount);
            Assert.Equal(disabled.Id, reloaded.LastGameSession.GameSession!.Id);
            Assert.Equal(1, optimizer.RestoreCalls);
        }
        finally
        {
            Veloce.App.App.IsSafeMode = previousSafeMode;
            viewModel.Config.EnableAutoBoost = previousBoost;
            viewModel.Config.EnableAutoRestore = previousRestore;
            Directory.Delete(directory, true);
        }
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
        var optimizer = new FakeMutableResourceOptimizer { Id = "Shared" };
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
            await vm.OnGameStartedAsync(second, process, secondSession);
            Assert.Equal("B", optimizer.CurrentValue);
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

    private sealed class DelayedOptimizer : IOptimizer
    {
        private readonly FakeMutableResourceOptimizer _optimizer = new();
        public TaskCompletionSource Applying { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int RestoreCalls { get; private set; }
        public string Id => _optimizer.Id;
        public string Name => _optimizer.Name;
        public string Description => _optimizer.Description;
        public OptimizationRiskLevel RiskLevel => _optimizer.RiskLevel;
        public bool IsSupported() => true;
        public Task<string> QueryCurrentValueAsync() => _optimizer.QueryCurrentValueAsync();

        public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile,
            Process? process = null)
        {
            Applying.TrySetResult();
            await Continue.Task;
            return await _optimizer.ApplyAsync(snapshot, profile, process);
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            RestoreCalls++;
            return _optimizer.RestoreAsync(snapshot);
        }
    }
}
