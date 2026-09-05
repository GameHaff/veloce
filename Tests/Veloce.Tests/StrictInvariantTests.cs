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
    public class FakeResourceOptimizer : FakeMutableResourceOptimizer { }

    public class MockSnapshotEngine : SnapshotEngine
    {
        public MockSnapshotEngine(string storagePath) : base(storagePath) { }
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

    public class StrictInvariantTests : IsolatedTest
    {
        [Fact]
        public async Task TestA_Opt1Succeeds_Opt2Fails_Opt1Restored()
        {
            var mockSnap = new MockSnapshotEngine(SnapshotPath);

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(mockSnap, new IOptimizer[] { opt1, opt2 });

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal("A", opt1.CurrentValue);
            Assert.True(summary.FailedCount > 0);
            Assert.True(summary.Snapshot!.IsRestored);
            Assert.False(summary.Snapshot!.RecoveryRequired);
        }

        [Fact]
        public async Task TestB_Opt1Succeeds_SaveFails_Opt1Restored()
        {
            var mockSnap = new MockSnapshotEngine(SnapshotPath);
            mockSnap.SaveBehavior = calls => calls != 2;

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = true };

            var engine = new BoostEngine(mockSnap, new IOptimizer[] { opt1, opt2 });

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal("A", opt1.CurrentValue);
            Assert.Equal("A", opt2.CurrentValue);
            
            Assert.True(summary.Snapshot!.IsRestored);
            Assert.False(summary.Snapshot!.RecoveryRequired);
        }

        [Fact]
        public async Task TestC_Opt1Succeeds_RestoreFails_RecoveryRequired()
        {
            var mockSnap = new MockSnapshotEngine(SnapshotPath);

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true, SucceedOnRestore = false };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(mockSnap, new IOptimizer[] { opt1, opt2 });

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal("B", opt1.CurrentValue);
            Assert.False(summary.Snapshot!.IsRestored);
            Assert.True(summary.Snapshot!.RecoveryRequired);
        }

        [Fact]
        public async Task TestD_RestoreReportsVerifyFailure_RecoveryRequired()
        {
            var mockSnap = new MockSnapshotEngine(SnapshotPath);

            var opt1 = new FakeResourceOptimizer { Id = "Opt1", SucceedOnApply = true, ForceVerifyFailure = true };
            var opt2 = new FakeResourceOptimizer { Id = "Opt2", SucceedOnApply = false };

            var engine = new BoostEngine(mockSnap, new IOptimizer[] { opt1, opt2 });

            var summary = await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.False(summary.Snapshot!.IsRestored);
            Assert.True(summary.Snapshot!.RecoveryRequired);
        }
    }
}
