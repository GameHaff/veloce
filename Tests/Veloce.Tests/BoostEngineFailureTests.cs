using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Models;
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

        public override SnapshotRecord CreateSnapshot(string gameName, string processName, PerformanceProfileType profileType)
        {
            return new SnapshotRecord { Id = Guid.NewGuid().ToString("N"), GameName = gameName };
        }

        public override bool SaveSnapshot(SnapshotRecord snapshot)
        {
            SaveCalls++;
            return SaveBehavior(SaveCalls);
        }
    }

    public class BoostEngineFailureTests
    {
        [Fact]
        public async Task TestA_OptimizerFails_TriggersRollback_RestoresResource()
        {
            var snapshotEngine = new FailingSnapshotEngine();
            var opt1 = new FakeMutableResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            var opt2 = new FakeMutableResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(snapshotEngine, new List<IOptimizer> { opt1, opt2 });
            var summary = await engine.BoostAsync("TestGame", "test.exe", PerformanceProfileType.Gaming);

            // Assert rollbacked successfully
            Assert.Equal("A", opt1.CurrentValue);
            
            // Assert states
            Assert.True(summary.Snapshot!.IsRestored);
            Assert.False(summary.Snapshot!.RecoveryRequired);
        }

        [Fact]
        public async Task TestB_SnapshotPersistenceFails_TriggersRollback_RestoresResource()
        {
            var snapshotEngine = new FailingSnapshotEngine();
            // Succeed on call 1 (Initial), fail on call 2 (after Opt1 success)
            snapshotEngine.SaveBehavior = calls => calls != 2;
            var opt1 = new FakeMutableResourceOptimizer { Id = "Opt1", SucceedOnApply = true };

            var engine = new BoostEngine(snapshotEngine, new List<IOptimizer> { opt1 });
            var summary = await engine.BoostAsync("TestGame", "test.exe", PerformanceProfileType.Gaming);

            // Assert rollbacked successfully because SaveSnapshot failed after Opt1 mutated it to B
            Assert.Equal("A", opt1.CurrentValue);

            // Assert states
            Assert.True(summary.Snapshot!.IsRestored);
            Assert.False(summary.Snapshot!.RecoveryRequired);
            
            // Call 3 (Final save in BoostEngine) or save during Restore might fail based on logic, 
            // but the test B requested is that the persistence failure triggers rollback and A is restored.
        }

        [Fact]
        public async Task TestC_RestoreFails_LeavesRecoveryRequired_True()
        {
            var snapshotEngine = new FailingSnapshotEngine();
            var opt1 = new FakeMutableResourceOptimizer { Id = "Opt1", SucceedOnApply = true, SucceedOnRestore = false };
            var opt2 = new FakeMutableResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(snapshotEngine, new List<IOptimizer> { opt1, opt2 });
            var summary = await engine.BoostAsync("TestGame", "test.exe", PerformanceProfileType.Gaming);

            // Restore fails, so CurrentValue stays B
            Assert.Equal("B", opt1.CurrentValue);
            
            // Assert recovery states
            Assert.False(summary.Snapshot!.IsRestored);
            Assert.True(summary.Snapshot!.IsActive);
            Assert.True(summary.Snapshot!.RecoveryRequired);
        }
    }
}
