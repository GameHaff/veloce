using System;
using System.IO;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Xunit;

namespace Veloce.Tests
{
    public class SnapshotEngineTests
    {
        [Fact]
        public void CreateAndPersistSnapshot_SavesAndRetrievesAccurately()
        {
            using var isolation = new TestDataIsolation("snapshot-engine");
            var engine = new SnapshotEngine(isolation.SnapshotsDirectory);
            var snap = engine.CreateSnapshot("MapleStory", "MapleStory.exe", PerformanceProfileType.Gaming);

            snap.Items.Add(new SnapshotItem
            {
                Category = "PowerPlan",
                TargetName = "ActivePowerScheme",
                BeforeValue = "Balanced",
                TargetValue = "High Performance",
                AfterActualValue = "High Performance",
                Status = OptimizerStatus.Success,
                IsRestorable = true
            });

            engine.SaveSnapshot(snap);

            var loaded = engine.GetSnapshot(snap.Id);
            Assert.NotNull(loaded);
            Assert.Equal("MapleStory", loaded.GameName);
            Assert.Equal(PerformanceProfileType.Gaming, loaded.ProfileType);
            Assert.Single(loaded.Items);
            Assert.Equal("Balanced", loaded.Items[0].BeforeValue);
            Assert.Equal("High Performance", loaded.Items[0].AfterActualValue);

            // Cleanup
            engine.DeleteSnapshot(snap.Id);
            Assert.Null(engine.GetSnapshot(snap.Id));
        }
    }
}
