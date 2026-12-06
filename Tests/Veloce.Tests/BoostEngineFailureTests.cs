using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Configuration;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class FakeMutableResourceOptimizer : IOptimizer
    {
        public string Id { get; set; } = "FakeMutable";
        public string Name => Id;
        public string Description => "Fake Mutable Resource";
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;

        public bool IsSupported() => true;
        public string CurrentValue { get; set; } = "A";

        public bool SucceedOnApply { get; set; } = true;
        public bool SucceedOnRestore { get; set; } = true;

        public Task<string> QueryCurrentValueAsync() => Task.FromResult(CurrentValue);

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (SucceedOnApply)
            {
                string before = CurrentValue;
                CurrentValue = "B";
                snapshot.Items.Add(new SnapshotItem
                {
                    Category = Id,
                    TargetName = "FakeResource",
                    BeforeValue = before,
                    TargetValue = "B",
                    AfterActualValue = CurrentValue,
                    Status = OptimizerStatus.Success,
                    IsRestorable = true,
                    IsMutated = true
                });

                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Applied B" });
            }
            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Failed Apply" });
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var item = snapshot.Items.FirstOrDefault(i => i.Category == Id);
            if (item == null || !item.IsMutated) 
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No item" });

            if (SucceedOnRestore)
            {
                CurrentValue = item.BeforeValue;
            }

            if (CurrentValue != item.BeforeValue)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Restore validation failed" });
            }

            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Restored A" });
        }
    }

    public class FailingSnapshotEngine : SnapshotEngine
    {
        public int SaveCalls { get; set; } = 0;
        public Func<int, bool> SaveBehavior { get; set; } = _ => true;

        public override bool SaveSnapshot(SnapshotRecord snapshot)
        {
            SaveCalls++;
            if (SaveBehavior(SaveCalls))
            {
                return base.SaveSnapshot(snapshot);
            }
            return false;
        }
    }

    public class BoostEngineFailureTests : IDisposable
    {
        private List<string> _createdSnapshots = new();

        private void TrackSnapshot(SnapshotRecord snapshot)
        {
            if (snapshot != null)
                _createdSnapshots.Add(snapshot.Id);
        }

        public void Dispose()
        {
            var engine = new SnapshotEngine();
            foreach (var id in _createdSnapshots)
            {
                engine.DeleteSnapshot(id);
            }
        }

        [Fact]
        public async Task DisabledRegistryOptimizationDoesNotApplyOrCreateRestoreTargets()
        {
            var config = ConfigurationManager.Current;
            var previous = config.EnableRegistryOptimization;
            config.EnableRegistryOptimization = false;
            try
            {
                var optimizer = new FakeMutableResourceOptimizer { Id = "Registry" };
                var snapshotEngine = new FailingSnapshotEngine();
                var engine = new BoostEngine(snapshotEngine, new[] { optimizer });
                var result = await engine.BoostAsync("Test game", "test", PerformanceProfileType.Gaming);
                TrackSnapshot(result.Snapshot!);

                Assert.Equal("A", optimizer.CurrentValue);
                Assert.Empty(result.Snapshot!.Items);
                Assert.Equal(OptimizerStatus.Skipped, Assert.Single(result.Results).Status);
                var saved = Assert.IsType<SnapshotRecord>(snapshotEngine.GetSnapshot(result.Snapshot.Id));
                Assert.Equal("Opt_DisabledInSettings", Assert.Single(saved.SkippedOptimizations).ReasonKey);
                Assert.Equal(0, saved.ChangedCount);
            }
            finally { config.EnableRegistryOptimization = previous; }
        }

        [Fact]
        public async Task TestA_OptimizerFails_TriggersRollback_RestoresResource()
        {
            var snapshotEngine = new FailingSnapshotEngine();
            var opt1 = new FakeMutableResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            var opt2 = new FakeMutableResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(snapshotEngine, new List<IOptimizer> { opt1, opt2 });
            var summary = await engine.BoostAsync("TestGame", "test.exe", PerformanceProfileType.Gaming);
            Assert.NotNull(summary.Snapshot);
            TrackSnapshot(summary.Snapshot);

            // Assert actual resource rolled back
            Assert.Equal("A", opt1.CurrentValue);
            
            // Assert in-memory states
            Assert.True(summary.Snapshot.IsRestored);
            Assert.False(summary.Snapshot.RecoveryRequired);
            Assert.False(summary.PersistenceFailed);

            // Verify actual durability by reloading from disk
            var reloaded = snapshotEngine.GetSnapshot(summary.Snapshot.Id);
            Assert.NotNull(reloaded);
            Assert.True(reloaded.IsRestored);
            Assert.False(reloaded.RecoveryRequired);
        }

        [Fact]
        public async Task TestB_FinalPersistenceFailsAfterSuccessfulRollback()
        {
            var snapshotEngine = new FailingSnapshotEngine();
            // Call 1 (Initial): Succeeds
            // Call 2 (After Opt1 applies): Fails -> Triggers rollback!
            // Call 3 (Inside RestoreSnapshotAsync): Succeeds -> Disk records IsRestored=true
            // Call 4 (Final SaveSnapshot in BoostAsync): Fails -> Sets PersistenceFailed=true
            snapshotEngine.SaveBehavior = calls => calls == 1 || calls == 3;

            var opt1 = new FakeMutableResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            // Opt2 is not strictly necessary to trigger failure because Call 2 fails persistence and triggers rollback directly.
            // But let's include it to match exact flow (A -> B -> normal save -> Opt 2 fails -> rollback -> final save fails).
            // Wait, if Call 2 fails, Opt2 never runs! The prompt says "A->B -> 정상 Snapshot 저장 -> Optimizer failure -> B->A rollback -> 최종 Snapshot 저장 실패".
            // Let's match the prompt exactly:
            // Call 1 (Initial): true
            // Call 2 (After Opt1): true (정상 Snapshot 저장)
            // Opt2 fails application -> triggers rollback!
            // Call 3 (Inside Restore): true
            // Call 4 (Final Save): false (최종 저장 실패)
            snapshotEngine.SaveBehavior = calls => calls != 4;
            var opt2 = new FakeMutableResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(snapshotEngine, new List<IOptimizer> { opt1, opt2 });
            var summary = await engine.BoostAsync("TestGame", "test.exe", PerformanceProfileType.Gaming);
            Assert.NotNull(summary.Snapshot);
            TrackSnapshot(summary.Snapshot);

            // Assert actual resource
            Assert.Equal("A", opt1.CurrentValue);
            
            // System must not report complete success if final persistence fails
            Assert.True(summary.PersistenceFailed);
            
            // Verify what is actually on disk (since Call 3 succeeded, disk has recovered state)
            var reloaded = snapshotEngine.GetSnapshot(summary.Snapshot.Id);
            Assert.NotNull(reloaded);
            Assert.True(reloaded.IsRestored); // The actual disk state is restored
        }

        [Fact]
        public async Task TestC_RollbackFails_RecoveryStatePersisted()
        {
            var snapshotEngine = new FailingSnapshotEngine();
            // Everything succeeds except rollback itself
            var opt1 = new FakeMutableResourceOptimizer { Id = "Opt1", SucceedOnApply = true, SucceedOnRestore = false };
            var opt2 = new FakeMutableResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(snapshotEngine, new List<IOptimizer> { opt1, opt2 });
            var summary = await engine.BoostAsync("TestGame", "test.exe", PerformanceProfileType.Gaming);
            Assert.NotNull(summary.Snapshot);
            TrackSnapshot(summary.Snapshot);

            Assert.Equal("B", opt1.CurrentValue);
            Assert.False(summary.Snapshot.IsRestored);
            Assert.True(summary.Snapshot.IsActive);
            Assert.True(summary.Snapshot.RecoveryRequired);
            Assert.False(summary.PersistenceFailed);

            // Verify actual disk persistence of recovery state
            var reloaded = snapshotEngine.GetSnapshot(summary.Snapshot.Id);
            Assert.NotNull(reloaded);
            Assert.True(reloaded.RecoveryRequired);
            Assert.False(reloaded.IsRestored);
        }

        [Fact]
        public async Task TestD_RollbackFails_And_RecoveryStatePersistenceFails()
        {
            var snapshotEngine = new FailingSnapshotEngine();
            // Call 1 (Initial): true
            // Call 2 (After Opt1): true
            // Opt2 fails -> rollback triggered
            // Rollback fails
            // Call 3 (Inside RestoreSnapshotAsync): false (Recovery state persistence fails)
            // Call 4 (Final SaveSnapshot): false
            snapshotEngine.SaveBehavior = calls => calls < 3;

            var opt1 = new FakeMutableResourceOptimizer { Id = "Opt1", SucceedOnApply = true, SucceedOnRestore = false };
            var opt2 = new FakeMutableResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(snapshotEngine, new List<IOptimizer> { opt1, opt2 });
            var summary = await engine.BoostAsync("TestGame", "test.exe", PerformanceProfileType.Gaming);
            Assert.NotNull(summary.Snapshot);
            TrackSnapshot(summary.Snapshot);

            Assert.Equal("B", opt1.CurrentValue);
            
            // Memory state must reflect the failure
            Assert.True(summary.Snapshot!.RecoveryRequired);
            Assert.False(summary.Snapshot!.IsRestored);
            Assert.True(summary.Snapshot!.IsActive);
            Assert.True(summary.PersistenceFailed);

            // Verify disk state (since Call 3 and 4 failed, the disk does NOT have RecoveryRequired=true! It has the state from Call 2)
            var reloaded = snapshotEngine.GetSnapshot(summary.Snapshot.Id);
            Assert.NotNull(reloaded);
            
            // The disk still thinks it's perfectly active and doesn't explicitly know RecoveryRequired=true yet
            Assert.False(reloaded.RecoveryRequired); 
            Assert.False(reloaded.IsRestored);
        }
    }
}
