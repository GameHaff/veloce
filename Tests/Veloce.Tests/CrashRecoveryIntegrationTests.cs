using System;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class CrashRecoveryIntegrationTests : IsolatedTest
    {
        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task CrashRecovery_DetectsUnfinishedSessionAndRestoresBaseline()
        {
            var snapshotEngine = new SnapshotEngine(SnapshotPath);
            var recoveryEngine = new CrashRecoveryEngine(snapshotEngine);
            var boostEngine = new BoostEngine(snapshotEngine);

            // 1. Simulate an unclosed session (e.g. process terminated mid-game)
            var orphanedSnapshot = snapshotEngine.CreateSnapshot("CrashedGameSession", "crashed.exe", PerformanceProfileType.Gaming);
            orphanedSnapshot.Items.Add(new SnapshotItem
            {
                Category = "PowerPlan",
                TargetName = "ActivePowerScheme",
                BeforeValue = "381b4222-f694-41f0-9685-ff5bb260df2e", // Balanced
                TargetValue = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", // High Performance
                AfterActualValue = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
                Status = OptimizerStatus.Success,
                IsRestorable = true
            });
            orphanedSnapshot.IsActive = true;
            orphanedSnapshot.IsRestored = false;
            snapshotEngine.SaveSnapshot(orphanedSnapshot);

            // 2. Application Startup Detection
            bool hasPending = recoveryEngine.HasUnfinishedSessions(out var pendingList);
            Assert.True(hasPending);
            Assert.Contains(pendingList, s => s.Id == orphanedSnapshot.Id);

            // 3. Execute Recovery Restore
            foreach (var session in pendingList)
            {
                await boostEngine.RestoreSnapshotAsync(session);
            }

            // 4. Verify no pending sessions remain
            bool hasPendingAfter = recoveryEngine.HasUnfinishedSessions(out var cleanList);
            Assert.DoesNotContain(cleanList, s => s.Id == orphanedSnapshot.Id);

            // Cleanup
            snapshotEngine.DeleteSnapshot(orphanedSnapshot.Id);
        }
    }
}
