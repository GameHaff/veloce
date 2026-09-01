using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Diagnostics;
using Moq;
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
        
        // Behaviors to inject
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
                // Restore actual
                CurrentValue = item.BeforeValue;
            }

            // Verify
            if (ForceVerifyFailure || CurrentValue != item.BeforeValue)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Restore verification failed" });
            }

            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Restored" });
        }
    }

    public class StrictInvariantTests
    {
        [Fact]
        public async Task TestA_Opt1Succeeds_Opt2Fails_Opt1Restored()
        {
            var snapEngine = new SnapshotEngine(); // Uses real directory but we can mock
            var mockSnap = new Mock<SnapshotEngine>();
            var snap = new SnapshotRecord { Id = Guid.NewGuid().ToString("N"), GameName = "Test" };
            mockSnap.Setup(x => x.CreateSnapshot(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PerformanceProfileType>())).Returns(snap);
            mockSnap.Setup(x => x.SaveSnapshot(It.IsAny<SnapshotRecord>())).Returns(true);

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(mockSnap.Object);
            // Replace optimizers
            engine.Optimizers.Clear();
            engine.Optimizers.Add(opt1);
            engine.Optimizers.Add(opt2);

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            // Assert Opt1 was restored
            Assert.Equal("A", opt1.CurrentValue);
            Assert.True(summary.FailedCount > 0);
            Assert.False(snap.IsRestored); // Because allSuccessful logic: if apply fails, rollback occurs, but is it considered fully successful session? Wait, RestoreSnapshotAsync sets IsRestored = true if ALL restores succeed.
            // Wait, if opt1 restored successfully, and opt2 had nothing to restore (skipped), allSuccessful should be true!
            // Let's check snap.IsRestored:
            Assert.True(snap.IsRestored);
            Assert.False(snap.RecoveryRequired);
        }

        [Fact]
        public async Task TestB_Opt1Succeeds_SaveFails_Opt1Restored()
        {
            var mockSnap = new Mock<SnapshotEngine>();
            var snap = new SnapshotRecord { Id = Guid.NewGuid().ToString("N"), GameName = "Test" };
            mockSnap.Setup(x => x.CreateSnapshot(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PerformanceProfileType>())).Returns(snap);
            
            int saveCalls = 0;
            mockSnap.Setup(x => x.SaveSnapshot(It.IsAny<SnapshotRecord>())).Returns(() => {
                saveCalls++;
                return saveCalls != 2; // Initial (1) succeeds, After Opt1 (2) fails, Rollback saves (3, 4) succeed.
            });

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = true };

            var engine = new BoostEngine(mockSnap.Object);
            engine.Optimizers.Clear();
            engine.Optimizers.Add(opt1);
            engine.Optimizers.Add(opt2);

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            // Opt1 should be reverted to A
            Assert.Equal("A", opt1.CurrentValue);
            // Opt2 should never have executed
            Assert.Equal("A", opt2.CurrentValue);
            
            // Wait, if Opt1 is restored, IsRestored should be true
            Assert.True(snap.IsRestored);
            Assert.False(snap.RecoveryRequired);
        }

        [Fact]
        public async Task TestC_Opt1Succeeds_RestoreFails_RecoveryRequired()
        {
            var mockSnap = new Mock<SnapshotEngine>();
            var snap = new SnapshotRecord { Id = Guid.NewGuid().ToString("N"), GameName = "Test" };
            mockSnap.Setup(x => x.CreateSnapshot(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PerformanceProfileType>())).Returns(snap);
            mockSnap.Setup(x => x.SaveSnapshot(It.IsAny<SnapshotRecord>())).Returns(true);

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true, SucceedOnRestore = false };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false }; // Triggers rollback

            var engine = new BoostEngine(mockSnap.Object);
            engine.Optimizers.Clear();
            engine.Optimizers.Add(opt1);
            engine.Optimizers.Add(opt2);

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            // Opt1 failed to restore
            Assert.Equal("B", opt1.CurrentValue);
            Assert.False(snap.IsRestored);
            Assert.True(snap.RecoveryRequired);
        }

        [Fact]
        public async Task TestD_RestoreReportsVerifyFailure_RecoveryRequired()
        {
            var mockSnap = new Mock<SnapshotEngine>();
            var snap = new SnapshotRecord { Id = Guid.NewGuid().ToString("N"), GameName = "Test" };
            mockSnap.Setup(x => x.CreateSnapshot(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PerformanceProfileType>())).Returns(snap);
            mockSnap.Setup(x => x.SaveSnapshot(It.IsAny<SnapshotRecord>())).Returns(true);

            // ForceVerifyFailure simulates the API succeeding but the verification query failing
            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true, ForceVerifyFailure = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false }; // Triggers rollback

            var engine = new BoostEngine(mockSnap.Object);
            engine.Optimizers.Clear();
            engine.Optimizers.Add(opt1);
            engine.Optimizers.Add(opt2);

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            // Even though it tried to restore, verify failed
            Assert.False(snap.IsRestored);
            Assert.True(snap.RecoveryRequired);
        }
    }
}
