using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class FakeResourceOptimizer : IOptimizer
    {
        public string Id { get; set; } = "FakeOpt";
        public string Name => Id;
        public string Description => "Fake";
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public bool IsSupported() => true;

        public string CurrentValue { get; set; } = "A";
        
        public bool SucceedOnApply { get; set; } = true;
        public bool SucceedOnRestore { get; set; } = true;
        public bool ForceVerifyFailure { get; set; } = false;

        public Task<string> QueryCurrentValueAsync() => Task.FromResult(CurrentValue);

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            string beforeValue = CurrentValue;
            if (SucceedOnApply)
            {
                CurrentValue = "B";
                snapshot.Items.Add(new SnapshotItem
                {
                    Category = Id,
                    TargetName = "FakeResource",
                    BeforeValue = beforeValue,
                    TargetValue = "B",
                    AfterActualValue = CurrentValue,
                    Status = OptimizerStatus.Success,
                    IsRestorable = true,
                    IsMutated = true
                });

                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Applied" });
            }
            else
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Apply failed" });
            }
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var item = snapshot.Items.FirstOrDefault(i => i.Category == Id);
            if (item == null || !item.IsMutated) return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No item" });

            if (SucceedOnRestore)
            {
                CurrentValue = item.BeforeValue;
            }

            if (ForceVerifyFailure || CurrentValue != item.BeforeValue)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Restore verification failed" });
            }

            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Restored" });
        }
    }

    public class MockSnapshotEngine : SnapshotEngine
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

    public class StrictInvariantTests
    {
        [Fact]
        public async Task TestA_Opt1Succeeds_Opt2Fails_Opt1Restored()
        {
            var mockSnap = new MockSnapshotEngine();

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(mockSnap);
            engine.Optimizers.Clear();
            engine.Optimizers.Add(opt1);
            engine.Optimizers.Add(opt2);

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal("A", opt1.CurrentValue);
            Assert.True(summary.FailedCount > 0);
            Assert.True(summary.Snapshot.IsRestored);
            Assert.False(summary.Snapshot.RecoveryRequired);
        }

        [Fact]
        public async Task TestB_Opt1Succeeds_SaveFails_Opt1Restored()
        {
            var mockSnap = new MockSnapshotEngine();
            mockSnap.SaveBehavior = calls => calls != 2;

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = true };

            var engine = new BoostEngine(mockSnap);
            engine.Optimizers.Clear();
            engine.Optimizers.Add(opt1);
            engine.Optimizers.Add(opt2);

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal("A", opt1.CurrentValue);
            Assert.Equal("A", opt2.CurrentValue);
            
            Assert.True(summary.Snapshot.IsRestored);
            Assert.False(summary.Snapshot.RecoveryRequired);
        }

        [Fact]
        public async Task TestC_Opt1Succeeds_RestoreFails_RecoveryRequired()
        {
            var mockSnap = new MockSnapshotEngine();

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true, SucceedOnRestore = false };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(mockSnap);
            engine.Optimizers.Clear();
            engine.Optimizers.Add(opt1);
            engine.Optimizers.Add(opt2);

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal("B", opt1.CurrentValue);
            Assert.False(summary.Snapshot.IsRestored);
            Assert.True(summary.Snapshot.RecoveryRequired);
        }

        [Fact]
        public async Task TestD_RestoreReportsVerifyFailure_RecoveryRequired()
        {
            var mockSnap = new MockSnapshotEngine();

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true, ForceVerifyFailure = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(mockSnap);
            engine.Optimizers.Clear();
            engine.Optimizers.Add(opt1);
            engine.Optimizers.Add(opt2);

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.False(summary.Snapshot.IsRestored);
            Assert.True(summary.Snapshot.RecoveryRequired);
        }
    }
}
