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
            using var isolation = new TestDataIsolation("boost-engine-order");
            var snapshots = new SnapshotEngine(isolation.SnapshotsDirectory);
            var engine = new BoostEngine(snapshots);

            Assert.Equal(18, engine.Optimizers.Count);
            Assert.Equal(4, engine.SystemAudits.Count);
            Assert.DoesNotContain(engine.Optimizers, o => o.Id.Contains("Memory", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(engine.Optimizers, o => string.Equals(o.Id, "NetworkDns", StringComparison.OrdinalIgnoreCase));

            string[] expectedOptimizerIds =
            {
                "PowerPlan",
                "ProcessPriority",
                "TimerResolution",
                "ProcessEcoQos",
                "MouseAcceleration",
                "GameMode",
                "Registry",
                "CoreParking",
                "GameDvr",
                "WindowedGameFlip",
                "WindowsCopilot",
                "WindowsRecall",
                "WindowsWidgets",
                "BuiltInAppAi",
                "WindowsUpdateDriverPolicy",
                "WindowsUpdateNoAutoReboot",
                "OsTelemetryPolicy",
                "NvidiaTelemetry"
            };
            Assert.Equal(expectedOptimizerIds, engine.Optimizers.Select(o => o.Id).ToArray());

            Assert.Equal(5, engine.Optimizers.Count(o => o.Scope == OptimizationScope.Session));
            Assert.Equal(13, engine.Optimizers.Count(o => o.Scope == OptimizationScope.Persistent));
            Assert.Equal(new[] { "HAGS", "HPET", "BCD", "VbsHvci" }, engine.SystemAudits.Select(a => a.Id).ToArray());
        }

        [Fact]
        public async Task ManualBoostAndRestore_ExecutesCleanly()
        {
            using var isolation = new TestDataIsolation("boost-engine-run");
            var snapshots = new SnapshotEngine(isolation.SnapshotsDirectory);
            var engine = new BoostEngine(snapshots);

            var summary = await engine.BoostAsync("TestGame", "test", PerformanceProfileType.Safe);
            Assert.NotEmpty(summary.Results);
            Assert.NotNull(summary.Snapshot);

            try
            {
                _ = await engine.RestoreSnapshotAsync(summary.Snapshot);
            }
            finally
            {
                snapshots.DeleteSnapshot(summary.Snapshot.Id);
            }
        }
    }
}
