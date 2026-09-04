using System;
using System.IO;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Xunit;

namespace Veloce.Tests
{
    public class SnapshotEngineTests : IsolatedTest
    {
        [Fact]
        public void CreateAndPersistSnapshot_SavesAndRetrievesAccurately()
        {
            var engine = new SnapshotEngine(SnapshotPath);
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
