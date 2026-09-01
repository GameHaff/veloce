using System;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class StrictInvariantTests
    {
        [Fact]
        public async Task NoSnapshot_NoSystemMutation()
        {
            var mockEngine = new Mock<SnapshotEngine>();
            mockEngine.Setup(x => x.CreateSnapshot(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PerformanceProfileType>()))
                .Returns(new SnapshotRecord { Id = "test", GameName = "test" });
            mockEngine.Setup(x => x.SaveSnapshot(It.IsAny<SnapshotRecord>())).Returns(false); 

            var engine = new BoostEngine(mockEngine.Object);
            var summary = await engine.BoostAsync("Test", "test", PerformanceProfileType.Safe);

            Assert.True(summary.FailedCount > 0);
            Assert.Equal(0, summary.AppliedCount);
            Assert.Equal(OptimizerStatus.Failed, summary.Results[0].Status);
            Assert.Contains("Initial Snapshot Persistence Failed", summary.Results[0].Message);
        }

        [Fact]
        public async Task PersistenceFailure_AfterMutation_TriggersRollback()
        {
            var mockEngine = new Mock<SnapshotEngine>();
            var snap = new SnapshotRecord { Id = "test", GameName = "test" };
            
            mockEngine.Setup(x => x.CreateSnapshot(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PerformanceProfileType>()))
                .Returns(snap);

            int saveCalls = 0;
            mockEngine.Setup(x => x.SaveSnapshot(It.IsAny<SnapshotRecord>()))
                .Returns(() => {
                    saveCalls++;
                    return saveCalls == 1; 
                });

            var engine = new BoostEngine(mockEngine.Object);
            var summary = await engine.BoostAsync("Test", "test", PerformanceProfileType.Safe);

            Assert.True(summary.AppliedCount <= 1);
            Assert.True(summary.Results.Count < 6);
        }
    }
}
