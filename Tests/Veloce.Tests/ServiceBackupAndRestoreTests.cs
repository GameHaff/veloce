using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    public class ServiceBackupAndRestoreTests
    {
        private sealed class FakeServiceBackend : IServiceControlBackend
        {
            public string Status { get; set; } = "Running";
            public string StartType { get; set; } = "Automatic";
            public bool CanStop { get; set; } = true;
            public IReadOnlyList<string> RunningDependents { get; set; } = Array.Empty<string>();
            public PowerBrokerActionItem? LastAction { get; private set; }
            public int ExecuteCalls { get; private set; }

            public (string Status, string StartType, bool CanStop, IReadOnlyList<string> RunningDependents) InspectService(string serviceName)
                => (Status, StartType, CanStop, RunningDependents);

            public void StartService(string serviceName)
            {
                Status = "Running";
            }

            public PowerBrokerActionResult ExecuteServiceAction(PowerBrokerActionItem action, bool isElevated, PowerBrokerClient brokerClient)
            {
                ExecuteCalls++;
                LastAction = action;
                StartType = action.TargetStartType;
                Status = action.TargetStatus;
                return new PowerBrokerActionResult
                {
                    ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                    Outcome = PowerBrokerOutcome.Applied,
                    Message = $"Set {action.ServiceName} -> {action.TargetStartType}/{action.TargetStatus}"
                };
            }
        }

        [Fact]
        public async Task StopService_PersistsOriginalStartTypeAndStatusBeforeMutating_AndRestoresToOriginal()
        {
            using var isolation = new TestDataIsolation("svc-backup-restore");
            var backend = new FakeServiceBackend { Status = "Running", StartType = "Automatic" };
            var mgr = new ServiceManager(backend, new PowerBrokerClient());
            var item = new WindowsServiceItem { ServiceName = "Spooler", DisplayName = "Print Spooler", RiskLevel = ServiceRiskLevel.Safe };

            var (stopped, stopMsg) = await mgr.StopServiceAsync(item);
            Assert.True(stopped, stopMsg);
            Assert.Equal("Manual", backend.StartType);
            Assert.Equal("Stopped", backend.Status);
            Assert.True(item.HasBackup);

            var backups = mgr.ReadBackups();
            var backup = Assert.Single(backups);
            Assert.Equal("Spooler", backup.ServiceName);
            Assert.Equal("Automatic", backup.OriginalStartType);
            Assert.Equal("Running", backup.OriginalStatus);

            var restoreRes = await mgr.RestoreServiceAsync(item);
            Assert.True(restoreRes.Success, restoreRes.Message);
            Assert.False(restoreRes.ConflictDetected);
            Assert.Equal("Automatic", backend.StartType);
            Assert.Equal("Running", backend.Status);
            Assert.False(item.HasBackup);
            Assert.Empty(mgr.ReadBackups());
        }

        [Fact]
        public async Task RestoreService_DetectsExternalConflict_UntilExplicitlyConfirmed()
        {
            using var isolation = new TestDataIsolation("svc-conflict");
            var backend = new FakeServiceBackend { Status = "Running", StartType = "Automatic" };
            var mgr = new ServiceManager(backend, new PowerBrokerClient());
            var item = new WindowsServiceItem { ServiceName = "SysMain", DisplayName = "SysMain", RiskLevel = ServiceRiskLevel.Safe };

            var (ok, _) = await mgr.StopServiceAsync(item);
            Assert.True(ok);

            // External modification changes start type to Disabled
            backend.StartType = "Disabled";

            var firstTry = await mgr.RestoreServiceAsync(item, forceOverwriteConflict: false);
            Assert.False(firstTry.Success);
            Assert.True(firstTry.ConflictDetected);
            Assert.Equal("Disabled", backend.StartType);

            var confirmed = await mgr.RestoreServiceAsync(item, forceOverwriteConflict: true);
            Assert.True(confirmed.Success, confirmed.Message);
            Assert.False(confirmed.ConflictDetected);
            Assert.Equal("Automatic", backend.StartType);
            Assert.Equal("Running", backend.Status);
        }

        [Fact]
        public async Task ProtectedService_OrServiceWithRunningDependents_IsRefusedWithoutWritingBackup()
        {
            using var isolation = new TestDataIsolation("svc-protected");
            var backend = new FakeServiceBackend();
            var mgr = new ServiceManager(backend, new PowerBrokerClient());

            var defender = new WindowsServiceItem { ServiceName = "WinDefend", RiskLevel = ServiceRiskLevel.Protected };
            var (defOk, _) = await mgr.StopServiceAsync(defender);
            Assert.False(defOk);
            Assert.Equal(0, backend.ExecuteCalls);

            backend.RunningDependents = new[] { "DependentFoo" };
            var depSvc = new WindowsServiceItem { ServiceName = "Spooler", RiskLevel = ServiceRiskLevel.Safe };
            var (depOk, _) = await mgr.StopServiceAsync(depSvc);
            Assert.False(depOk);
            Assert.Equal(0, backend.ExecuteCalls);
            Assert.Empty(mgr.ReadBackups());
        }

        [Fact]
        public async Task DebloatManager_EnforcesConsentOnNeedsReviewPackages_AndFormatsStoreRecoveryUri()
        {
            using var isolation = new TestDataIsolation("debloat-consent");
            var unclassified = new AppxPackageItem
            {
                Name = "Contoso.UnclassifiedApp",
                PackageFullName = "Contoso.UnclassifiedApp_1.0_x64__abc",
                PackageFamilyName = "Contoso.UnclassifiedApp_abc",
                RecommendationCode = "NeedsReview"
            };
            var protectedPkg = new AppxPackageItem
            {
                Name = "Microsoft.WindowsStore",
                PackageFullName = "Microsoft.WindowsStore_224.0_x64__8wekyb3d8bbwe",
                PackageFamilyName = "Microsoft.WindowsStore_8wekyb3d8bbwe",
                IsProtected = true,
                RecommendationCode = "Protected"
            };

            Assert.False(unclassified.IsRemovable);
            Assert.True(unclassified.CanRemoveWithConsent);
            Assert.False(protectedPkg.IsRemovable);
            Assert.False(protectedPkg.CanRemoveWithConsent);

            var mgr = new DebloatManager();
            Assert.Equal(DebloatRemovalState.RemoveFailed, await mgr.RemovePackageAsync(unclassified));
            Assert.Equal(DebloatRemovalState.RemoveFailed, await mgr.RemovePackageAsync(protectedPkg, allowUnclassifiedConfirmed: true));

            Assert.Equal("ms-windows-store://pdp/?PFN=Microsoft.WindowsStore_8wekyb3d8bbwe",
                DebloatManager.BuildStoreRecoveryUri("Microsoft.WindowsStore_8wekyb3d8bbwe"));
            Assert.Null(DebloatManager.BuildStoreRecoveryUri("invalid pfn!"));
        }

        [Fact]
        public void ChangeHistoryAndLegacyBackups_AggregateSnapshotsManagementBackupsAndQuarantineFiles()
        {
            using var isolation = new TestDataIsolation("ledgers-test");
            var snapshotEngine = new SnapshotEngine(isolation.SnapshotsDirectory);
            var snap = snapshotEngine.CreateSnapshot("System Tweaks", "System", PerformanceProfileType.Gaming);
            snap.Items.Add(new SnapshotItem
            {
                Category = "GameDvr",
                TargetName = "GameDVR_Enabled",
                BeforeValue = "1",
                TargetValue = "0",
                AfterActualValue = "0",
                IsMutated = true,
                IsRestorable = true,
                Status = OptimizerStatus.Success
            });
            Assert.True(snapshotEngine.SaveSnapshot(snap));

            Directory.CreateDirectory(isolation.ManagementBackupsDirectory);
            AtomicFileStore.WriteJsonAtomic(
                Path.Combine(isolation.ManagementBackupsDirectory, "services.json"),
                new[]
                {
                    new ServiceBackupRecord
                    {
                        ServiceName = "Spooler",
                        OriginalStartType = "Automatic",
                        OriginalStatus = "Running",
                        TargetStartType = "Manual",
                        TargetStatus = "Stopped",
                        IsPendingOrApplied = true
                    }
                });

            string quarantineDir = Path.Combine(isolation.RootDirectory, "Quarantine");
            Directory.CreateDirectory(quarantineDir);
            string corruptPath = Path.Combine(quarantineDir, "old.corrupt.json");
            File.WriteAllText(corruptPath, "{corrupt");

            var ledger = new ChangeHistoryService(snapshotEngine).GetUnifiedHistory();
            Assert.Contains(ledger, e => e.TargetName.Contains("GameDVR_Enabled", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(ledger, e => e.TargetName.Contains("Spooler", StringComparison.OrdinalIgnoreCase));

            var legacyService = new LegacyBackupService(snapshotEngine, isolation.SnapshotsDirectory, quarantineDir);
            var legacyEntries = legacyService.GetLegacyBackups();
            var quarantineEntry = Assert.Single(legacyEntries, e => e.BackupType == "Quarantine");
            Assert.True(legacyService.DeleteEntry(quarantineEntry));
            Assert.False(File.Exists(corruptPath));
        }
    }
}
