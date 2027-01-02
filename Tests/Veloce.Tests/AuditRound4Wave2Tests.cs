using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Veloce.App.Cli;
using Veloce.App.Converters;
using Veloce.App.Preload;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;
using Veloce.GameDetection.Discovery;
using Veloce.Management;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests
{
    public class AuditRound4Wave2Tests
    {
        private sealed class FakeServiceBackend : IServiceControlBackend
        {
            public string Status { get; set; } = "Stopped";
            public string StartType { get; set; } = "Disabled";
            public bool CanStop { get; set; } = true;
            public IReadOnlyList<string> RunningDependents { get; set; } = [];
            public int ExecuteCalls { get; private set; }
            public int DirectStartCalls { get; private set; }
            public PowerBrokerActionItem? LastAction { get; private set; }

            public (string Status, string StartType, bool CanStop, IReadOnlyList<string> RunningDependents) InspectService(string serviceName)
                => (Status, StartType, CanStop, RunningDependents);

            public void StartService(string serviceName)
            {
                DirectStartCalls++;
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
                    ActionType = action.ActionType,
                    Outcome = PowerBrokerOutcome.Applied,
                    Message = "Applied"
                };
            }
        }

        [Fact]
        public async Task ServiceManager_DeduplicatesBackups_AndSkipsDisabledStopped_AndRoutesStartViaBroker()
        {
            using var isolation = new TestDataIsolation("wave2-service-mgr");
            string servicesJson = Path.Combine(isolation.ManagementBackupsDirectory, "services.json");
            Directory.CreateDirectory(isolation.ManagementBackupsDirectory);
            AtomicFileStore.WriteJsonAtomic(servicesJson, new[]
            {
                new ServiceBackupRecord { ServiceName = "Spooler", OriginalStartType = "Automatic", OriginalStatus = "Running", ChangedAtUtc = DateTime.UtcNow.AddMinutes(-10) },
                new ServiceBackupRecord { ServiceName = "spooler", OriginalStartType = "Manual", OriginalStatus = "Stopped", ChangedAtUtc = DateTime.UtcNow }
            });

            var backend = new FakeServiceBackend { Status = "Stopped", StartType = "Disabled" };
            var nonElevatedClient = new PowerBrokerClient(() => isolation.RootDirectory, Path.Combine(isolation.RootDirectory, "broker.exe"), () => false, () => "S-1-5-21-1-2-3-1000", (_, _) => 0);
            var mgr = new ServiceManager(backend, nonElevatedClient, () => servicesJson);

            var (disabledOk, _) = await mgr.StopServiceAsync(new WindowsServiceItem { ServiceName = "Fax", RiskLevel = ServiceRiskLevel.Safe });
            Assert.True(disabledOk);
            Assert.Equal(0, backend.ExecuteCalls);

            backend.Status = "Paused";
            backend.StartType = "Automatic";
            var (pausedOk, _) = await mgr.StopServiceAsync(new WindowsServiceItem { ServiceName = "Fax", RiskLevel = ServiceRiskLevel.Safe });
            Assert.False(pausedOk);
            Assert.Equal(0, backend.ExecuteCalls);

            backend.Status = "Stopped";
            backend.StartType = "Manual";
            var (startOk, startMsg) = await mgr.StartServiceAsync(new WindowsServiceItem { ServiceName = "Fax", RiskLevel = ServiceRiskLevel.Safe });
            Assert.True(startOk, startMsg);
            Assert.Equal(0, backend.DirectStartCalls);
            Assert.Equal(1, backend.ExecuteCalls);
            Assert.Equal("Running", backend.LastAction?.TargetStatus);
            Assert.DoesNotContain(mgr.ReadBackups(), b => b.ServiceName.Equals("Fax", StringComparison.OrdinalIgnoreCase));

            var list = await mgr.GetAllServicesAsync();
            Assert.NotNull(list);
        }

        [Fact]
        public async Task StartupManager_ReverifiesProtected_AndBlocksReparseFolderEscape()
        {
            using var isolation = new TestDataIsolation("wave2-startup");
            var mgr = new StartupManager();
            var forgedProtected = new StartupItem { Name = "SecurityHealth", Location = "Registry (System)", IsProtected = false, IsEnabled = true };
            var (ok, _) = await mgr.ToggleStartupItemAsync(forgedProtected);
            Assert.False(ok);

            string root = Path.Combine(isolation.RootDirectory, "startup-root");
            string sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(sub);
            string nestedFile = Path.Combine(sub, "app.lnk");
            string directFile = Path.Combine(root, "direct.lnk");
            File.WriteAllText(nestedFile, "nested");
            File.WriteAllText(directFile, "direct");

            Assert.False(StartupManager.TryResolveContainedFile(nestedFile, root, out _, out _));
            Assert.True(StartupManager.TryResolveContainedFile(directFile, root, out string resolved, out string name));
            Assert.Equal("direct.lnk", name);
            Assert.Equal(Path.GetFullPath(directFile), resolved);
        }

        [Fact]
        public void SecurityScanner_RejectsBlankPublisher_AndBlockedShellUninstaller_AndUsesExeBoundary()
        {
            var entry = new SecurityCatalogEntry
            {
                Id = "SampleSec",
                DisplayNamePatterns = ["SampleSec"],
                PublisherPatterns = ["SampleCorp"]
            };

            Assert.False(SecurityScanner.MatchesRegistryEntry(entry, new UninstallRegistryEntry("SampleSec Agent", "", "", "")));
            Assert.False(SecurityScanner.MatchesRegistryEntry(entry, new UninstallRegistryEntry("SampleSec Agent", "OtherVendor", "", "")));
            Assert.True(SecurityScanner.MatchesRegistryEntry(entry, new UninstallRegistryEntry("SampleSec Agent", "SampleCorp Inc.", "", "")));

            string tempDir = Path.Combine(Path.GetTempPath(), "veloce-wave2-sec-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string cmdExe = Path.Combine(tempDir, "cmd.exe");
                string trickyExe = Path.Combine(tempDir, "my.exe.helper.exe");
                File.WriteAllText(cmdExe, "fake");
                File.WriteAllText(trickyExe, "fake");

                Assert.False(SecurityScanner.TryValidateUninstallerPath(tempDir, cmdExe, out _));
                Assert.False(SecurityScanner.TryExtractSafeUninstallerExe($"\"{cmdExe}\" /u", tempDir, out _, out _));
                Assert.True(SecurityScanner.TryExtractSafeUninstallerExe($"{trickyExe} /silent", tempDir, out string extracted, out _));
                Assert.Equal(Path.GetFullPath(trickyExe), extracted);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void GameDiscovery_HandlesQuotedUbisoftComma_EpicIncomplete_AndNonCrashAuxExe()
        {
            string root = Path.Combine(Path.GetTempPath(), "veloce-wave2-discovery-" + Guid.NewGuid().ToString("N"));
            string commaFolder = Path.Combine(root, "Foo, Bar");
            Directory.CreateDirectory(commaFolder);
            try
            {
                string gameExe = Path.Combine(commaFolder, "SampleGame.exe");
                File.WriteAllText(gameExe, "game");

                var ubisoft = UbisoftScanner.ReadInstalledGame("Foo Bar", commaFolder, $"\"{gameExe}\",0");
                Assert.NotNull(ubisoft);
                Assert.Equal(Path.GetFullPath(gameExe), ubisoft!.ExecutablePath);

                using var incompleteDoc = JsonDocument.Parse("{\"bIsIncompleteInstall\":true,\"AppCategories\":[\"games\"]}");
                using var engineDoc = JsonDocument.Parse("{\"bIsIncompleteInstall\":false,\"AppCategories\":[\"engines\"]}");
                using var gameDoc = JsonDocument.Parse("{\"bIsIncompleteInstall\":false,\"AppCategories\":[\"games\"]}");
                Assert.True(EpicGamesScanner.IsExcludedManifest(incompleteDoc.RootElement));
                Assert.True(EpicGamesScanner.IsExcludedManifest(engineDoc.RootElement));
                Assert.False(EpicGamesScanner.IsExcludedManifest(gameDoc.RootElement));

                Assert.False(ExecutableCandidate.IsAuxiliary(@"C:\Games\CrashBandicoot.exe"));
                Assert.True(ExecutableCandidate.IsAuxiliary(@"C:\Games\CrashReportClient.exe"));
                Assert.True(ExecutableCandidate.IsAuxiliary(@"C:\Games\crashpad_handler.exe"));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public async Task FrameCapture_CsvQuotedFields_BlankLines_QpcPrecision_AndNonPositiveIntervalFilter()
        {
            var start = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
            long origin = 1_000_000_000_000L;
            long qpc1 = origin + Stopwatch.Frequency;
            long qpc2 = origin + (2L * Stopwatch.Frequency);
            using var csv = new StringReader($"""
                Application,ProcessID,SwapChainAddress,TimeInQPC,MsBetweenDisplayChange,Dropped

                "Game, Deluxe",42,0x1,{qpc1},16.0,0
                bad,row
                "Game, Deluxe",42,0x1,{qpc2},16.0,0

                """);

            var reading = await PresentMonCapture.ReadAsync(csv, start, 42, "Game", null, qpcOrigin: origin);
            Assert.Equal([1d, 2d], reading.Frames.Select(f => f.TimeSeconds));
            Assert.Equal(1, reading.RejectedRows);

            using var emptyCsv = new StringReader("""
                Application,ProcessID,SwapChainAddress,TimeInSeconds,MsBetweenDisplayChange,Dropped
                bad,row
                """);
            var emptyReading = await PresentMonCapture.ReadAsync(emptyCsv, start, 42, "Game", null);
            Assert.Null(emptyReading.Statistics);
            Assert.Equal(1, emptyReading.RejectedRows);

            Assert.Null(FrameStatistics.Calculate([new FrameSample(0, 0), new FrameSample(1, -5), new FrameSample(2, double.NaN)]));
            var filtered = FrameStatistics.Calculate([new FrameSample(0, 0), new FrameSample(1, 10), new FrameSample(2, double.PositiveInfinity)]);
            Assert.NotNull(filtered);
            Assert.Equal(1, filtered!.Count);
        }

        [Fact]
        public void CaptureComparison_BlocksNullPowerPlanCrossBypass_AndSortsOptimizationValues()
        {
            var start = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
            var frames = new[] { new FrameSample(0, 16), new FrameSample(25, 16) };
            var stats = FrameStatistics.Calculate(frames);

            var baseline = new FrameCapture(start, "Game", null, 1, "0x1", frames, stats)
            {
                Conditions = new CaptureConditions("p1", "game.exe", 100, start.UtcDateTime, " Scene A ", ["B=2", "A=1"], PowerPlan: "plan-a", OriginalPowerPlan: null)
            };
            var candidate = new FrameCapture(start, "Game", null, 1, "0x1", frames, stats)
            {
                Conditions = new CaptureConditions("p1", "game.exe", 100, start.UtcDateTime, "Scene A", ["A=1", "B=2"], PowerPlan: null, OriginalPowerPlan: "plan-b")
            };

            var mismatched = CaptureComparison.Compare(baseline, candidate);
            Assert.NotNull(mismatched);
            Assert.False(mismatched!.MatchingConditions);
            Assert.False(mismatched.ChangedOptimization);

            var matchedSamePlan = CaptureComparison.Compare(baseline, candidate with
            {
                Conditions = candidate.Conditions! with { PowerPlan = "plan-a" }
            });
            Assert.NotNull(matchedSamePlan);
            Assert.True(matchedSamePlan!.MatchingConditions);
            Assert.False(matchedSamePlan.ChangedOptimization);
        }

        [Fact]
        public async Task HeadlessCli_IgnoresTraySwitch_AndReportsUnreadableSnapshots()
        {
            using var isolation = new TestDataIsolation("wave2-headless-cli");
            Directory.CreateDirectory(isolation.SnapshotsDirectory);
            File.WriteAllText(Path.Combine(isolation.SnapshotsDirectory, "corrupt.json"), "{not-valid-json");

            var engine = new SnapshotEngine(isolation.SnapshotsDirectory);
            using var statusOut = new StringWriter();
            int statusCode = await HeadlessCliRunner.ExecuteAsync(["-tray", "--status"], statusOut, snapshotEngine: engine);
            Assert.Equal(0, statusCode);
            using var statusDoc = JsonDocument.Parse(statusOut.ToString());
            Assert.True(statusDoc.RootElement.GetProperty("hasUnreadableSnapshots").GetBoolean());
            Assert.True(statusDoc.RootElement.GetProperty("recoveryRequired").GetBoolean());

            using var restoreOut = new StringWriter();
            int restoreCode = await HeadlessCliRunner.ExecuteAsync(["--minimized", "--restore-all"], restoreOut, snapshotEngine: engine);
            Assert.Equal(1, restoreCode);
            using var restoreDoc = JsonDocument.Parse(restoreOut.ToString());
            Assert.False(restoreDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(restoreDoc.RootElement.GetProperty("hasUnreadableSnapshots").GetBoolean());
        }

        [Fact]
        public async Task ConvertersAndPreload_StringEquals_BadgeProtected_AndPreloadDisposeReset()
        {
            var strEq = new StringEqualsConverter();
            Assert.Equal(true, strEq.Convert("Protected", typeof(bool), "protected", CultureInfo.InvariantCulture));
            Assert.Equal(false, strEq.Convert("All", typeof(bool), "Protected", CultureInfo.InvariantCulture));
            Assert.Same(System.Windows.Data.Binding.DoNothing, strEq.ConvertBack(true, typeof(string), "All", CultureInfo.InvariantCulture));

            await WpfTestHost.RunAsync(() =>
            {
                var expectedProtected = Application.Current.TryFindResource("BadgeProtectedBgBrush");
                var actualProtected = BadgeLookup.Resolve("보호 (핵심 서비스)", "BgBrush", Colors.Gray);
                Assert.Same(expectedProtected, actualProtected);
            });

            if (BackgroundPreloadManager.HasInstance)
                BackgroundPreloadManager.Instance.Dispose();
            Assert.False(BackgroundPreloadManager.HasInstance);
            var instance = BackgroundPreloadManager.Instance;
            Assert.True(BackgroundPreloadManager.HasInstance);
            Assert.False(instance.IsPreloadActive);
            instance.Dispose();
            Assert.False(BackgroundPreloadManager.HasInstance);
        }
    }
}
