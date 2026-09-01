using System;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class BoostEngineTests
    {
        [Fact]
        public void BoostEngine_ContainsAllOptimizersInPriorityOrder()
        {
            var snapshots = new SnapshotEngine();
            var engine = new BoostEngine(snapshots);

            Assert.Equal(7, engine.Optimizers.Count);
            Assert.Equal("PowerPlan", engine.Optimizers[0].Id);
            Assert.Equal("ProcessPriority", engine.Optimizers[1].Id);
            Assert.Equal("GameMode", engine.Optimizers[2].Id);
            Assert.Equal("Memory", engine.Optimizers[3].Id);
            Assert.Equal("Registry", engine.Optimizers[4].Id);
            Assert.Equal("CoreParking", engine.Optimizers[5].Id);
            Assert.Equal("TimerResolution", engine.Optimizers[6].Id);
        }

        [Fact]
        public async Task ManualBoostAndRestore_ExecutesCleanly()
        {
            var snapshots = new SnapshotEngine();
            var engine = new BoostEngine(snapshots);

            var summary = await engine.BoostAsync("TestGame", "test", PerformanceProfileType.Safe);
            Assert.NotNull(summary);
            Assert.NotNull(summary.Snapshot);
            Assert.True(summary.AppliedCount >= 1);

            var sb = new System.Text.StringBuilder();
            foreach (var r in summary.Results) {
                sb.AppendLine($"BOOST: {r.OptimizerName} - {r.Status} - {r.Message}");
            }

            bool restored = await engine.RestoreSnapshotAsync(summary.Snapshot);
            foreach (var r in engine.Optimizers) {
                var item = summary.Snapshot.Items.FirstOrDefault(i => i.Category == r.Id);
                if (item != null) sb.AppendLine($"RESTORE: {r.Id} - Mutated:{item.IsMutated} Target:{item.TargetValue} Restored:{summary.Snapshot.IsRestored}");
            }
            System.IO.File.WriteAllText("c:\\Users\\PC\\Desktop\\벨로체\\debug.log", sb.ToString());

            Assert.True(restored);
            Assert.True(summary.Snapshot.IsRestored);

            // Cleanup
            snapshots.DeleteSnapshot(summary.Snapshot.Id);
        }
    }
}
