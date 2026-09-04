using System;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class BoostEngineTests : IsolatedTest
    {
        [Fact]
        public void BoostEngine_ContainsAllOptimizersInPriorityOrder()
        {
            var snapshots = new SnapshotEngine(SnapshotPath);
            var engine = new BoostEngine(snapshots);

            Assert.Equal(6, engine.Optimizers.Count);
            Assert.Equal("PowerPlan", engine.Optimizers[0].Id);
            Assert.Equal("ProcessPriority", engine.Optimizers[1].Id);
            Assert.Equal("GameMode", engine.Optimizers[2].Id);
            Assert.Equal("Registry", engine.Optimizers[3].Id);
            Assert.Equal("CoreParking", engine.Optimizers[4].Id);
            Assert.Equal("TimerResolution", engine.Optimizers[5].Id);
        }

        [Fact]
        public async Task ManualBoostAndRestore_ExecutesCleanly()
        {
            var snapshots = new SnapshotEngine(SnapshotPath);
            var resource = new FakeMutableResourceOptimizer();
            var engine = new BoostEngine(snapshots, new IOptimizer[] { resource });
            var summary = await engine.BoostAsync("TestGame", "test", PerformanceProfileType.Safe);
            Assert.NotNull(summary.Snapshot);
            Assert.Equal(1, summary.AppliedCount);
            Assert.Equal("B", resource.CurrentValue);
            Assert.True(summary.Snapshot.IsActive);
            Assert.True(await engine.RestoreSnapshotAsync(summary.Snapshot));
            Assert.Equal("A", resource.CurrentValue);
            var stored = snapshots.GetSnapshot(summary.Snapshot.Id);
            Assert.NotNull(stored);
            Assert.True(stored.IsRestored);
            Assert.False(stored.IsActive);
            Assert.False(stored.RecoveryRequired);
        }
    }
}
