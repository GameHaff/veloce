using System;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class RestoreVerificationTests : IsolatedTest
    {
        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Relies on real system mutations which will fail strictly on dev environments")]
        public async Task RestoreCenter_RestoresAllSnapshotItemsAndUpdatesAuditState()
        {
            var snapshotEngine = new SnapshotEngine(SnapshotPath);
            var boostEngine = new BoostEngine(snapshotEngine);

            // 1. Create and apply Boost
            var summary = await boostEngine.BoostAsync("AuditVerificationGame", "audit_proc", PerformanceProfileType.Gaming);
            Assert.NotNull(summary);
            Assert.NotNull(summary.Snapshot);
            Assert.True(summary.AppliedCount >= 1);
            Assert.NotEmpty(summary.Snapshot.Items);

            var snapshot = summary.Snapshot;
            Assert.True(snapshot.IsActive);
            Assert.False(snapshot.IsRestored);

            // Verify items have Before and Target values recorded
            foreach (var item in snapshot.Items)
            {
                Assert.False(string.IsNullOrEmpty(item.Category));
                Assert.False(string.IsNullOrEmpty(item.BeforeValue));
            }

            // 2. Perform Full Restoration
            bool restoredSuccess = await boostEngine.RestoreSnapshotAsync(snapshot);
            Assert.True(restoredSuccess);

            // 3. Verify Audit Trail State
            var reloadedSnapshot = snapshotEngine.GetSnapshot(snapshot.Id);
            Assert.NotNull(reloadedSnapshot);
            Assert.True(reloadedSnapshot.IsRestored);
            Assert.False(reloadedSnapshot.IsActive);
            Assert.NotNull(reloadedSnapshot.RestoredAt);

            // Cleanup
            snapshotEngine.DeleteSnapshot(snapshot.Id);
        }
    }
}
