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
            var snapshots = new SnapshotEngine();
            var engine = new BoostEngine(snapshots);

            var summary = await engine.BoostAsync("TestGame", "test", PerformanceProfileType.Safe);

            var sb = new System.Text.StringBuilder();
            foreach (var r in summary.Results) {
                sb.AppendLine($"BOOST: {r.OptimizerName} - {r.Status} - {r.Message}");
            }

            string logPath = System.IO.Path.Combine(AppContext.BaseDirectory, "debug.log");
            System.IO.File.WriteAllText(logPath, sb.ToString());

            bool restored = await engine.RestoreSnapshotAsync(summary.Snapshot);
            snapshots.DeleteSnapshot(summary.Snapshot.Id);
        }
    }
}
