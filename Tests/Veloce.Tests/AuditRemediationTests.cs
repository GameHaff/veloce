using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Veloce.Cleaner.Modules;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.SingleInstance;
using Veloce.Core.Snapshot;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    public class AuditRemediationTests
    {
        [Fact]
        public void SafeDirectoryCleaner_ScansCleansAndSkipsJunctions()
        {
            string root = Path.Combine(Path.GetTempPath(), $"veloce-clean-root-{Guid.NewGuid():N}");
            string outside = Path.Combine(Path.GetTempPath(), $"veloce-clean-out-{Guid.NewGuid():N}");
            string nestedDir = Path.Combine(root, "sub", "deep");
            string file1 = Path.Combine(root, "a.tmp");
            string file2 = Path.Combine(nestedDir, "b.tmp");
            string outsideFile = Path.Combine(outside, "keep.txt");
            string junctionPath = Path.Combine(root, "junction-out");

            try
            {
                Directory.CreateDirectory(nestedDir);
                Directory.CreateDirectory(outside);
                File.WriteAllBytes(file1, new byte[120]);
                File.WriteAllBytes(file2, new byte[80]);
                File.WriteAllText(outsideFile, "do-not-delete");

                if (OperatingSystem.IsWindows())
                {
                    using var mklink = Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c mklink /J \"{junctionPath}\" \"{outside}\"",
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    Assert.NotNull(mklink);
                    mklink.WaitForExit();
                    Assert.Equal(0, mklink.ExitCode);
                }

                var (bytes, files) = SafeDirectoryCleaner.ScanDirectory(root);
                Assert.Equal(2, files);
                Assert.Equal(200, bytes);

                var summary = SafeDirectoryCleaner.CleanDirectory(root);
                Assert.Equal(2, summary.DeletedFiles);
                Assert.Equal(200, summary.DeletedBytes);
                Assert.False(File.Exists(file1));
                Assert.False(File.Exists(file2));
                Assert.True(File.Exists(outsideFile));
            }
            finally
            {
                if (Directory.Exists(junctionPath))
                {
                    try { Directory.Delete(junctionPath, recursive: false); } catch { }
                }
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
                if (Directory.Exists(outside))
                    Directory.Delete(outside, recursive: true);
            }
        }

        [Fact]
        public void ServiceManager_IsProtectedService_ProtectsCoreServicesOnly()
        {
            Assert.True(ServiceManager.IsProtectedService("RpcSs"));
            Assert.True(ServiceManager.IsProtectedService("WinDefend"));
            Assert.True(ServiceManager.IsProtectedService("ProfSvc"));
            Assert.True(ServiceManager.IsProtectedService("Power"));
            Assert.True(ServiceManager.IsProtectedService("vgk"));
            Assert.True(ServiceManager.IsProtectedService("VGC"));

            Assert.False(ServiceManager.IsProtectedService("DWM"));
            Assert.False(ServiceManager.IsProtectedService("Spooler"));
            Assert.False(ServiceManager.IsProtectedService(string.Empty));
            Assert.False(ServiceManager.IsProtectedService("   "));
        }

        [Fact]
        public void AppxPackageItem_IsRemovable_RespectsProtectedAndNonRemovableStates()
        {
            Assert.False(new AppxPackageItem { RecommendationCode = "NeedsReview", IsProtected = false }.IsRemovable);
            Assert.False(new AppxPackageItem { RecommendationCode = "Keep", IsProtected = false }.IsRemovable);
            Assert.False(new AppxPackageItem { RecommendationCode = "Protected", IsProtected = false }.IsRemovable);
            Assert.False(new AppxPackageItem { RecommendationCode = "Unknown", IsProtected = false }.IsRemovable);
            Assert.False(new AppxPackageItem { RecommendationCode = "Remove", IsProtected = true }.IsRemovable);
            Assert.True(new AppxPackageItem { RecommendationCode = "Remove", IsProtected = false }.IsRemovable);
        }

        [Fact]
        public void Logger_GetRecentLogs_And_Flush_WorkThreadSafely()
        {
            string marker = $"audit-marker-{Guid.NewGuid():N}";
            Logger.Info(marker, "AuditTest");
            Assert.True(Logger.Flush(TimeSpan.FromSeconds(2)));

            var logs = Logger.GetRecentLogs();
            Assert.Contains(logs, entry => entry.Message.Contains(marker, StringComparison.Ordinal));
        }

        [Fact]
        public void SnapshotRecord_ChangedItemsIsCaseInsensitive_And_CreatedAtLocalUsesLocalTime()
        {
            var utc = new DateTime(2026, 12, 5, 10, 20, 30, DateTimeKind.Utc);
            var record = new SnapshotRecord { CreatedAt = utc };
            record.Items.Add(new SnapshotItem
            {
                Category = "PowerPlan",
                TargetName = "ActivePowerScheme",
                BeforeValue = "abc",
                AfterActualValue = "ABC",
                IsMutated = true
            });

            Assert.Empty(record.ChangedItems);
            Assert.Equal(utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), record.CreatedAtLocal);
        }

        [Fact]
        public void SnapshotEngine_QuarantineUnreadableSnapshots_MovesCorruptFilesOnly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"veloce-snap-quarantine-{Guid.NewGuid():N}");
            try
            {
                var engine = new SnapshotEngine(tempDir);
                var valid = engine.CreateSnapshot("ValidGame", "validgame", PerformanceProfileType.Safe);
                Assert.True(engine.SaveSnapshot(valid));

                string corruptPath = Path.Combine(tempDir, "corrupt.json");
                File.WriteAllText(corruptPath, "{ not valid json");

                var loaded = engine.GetAllSnapshots();
                Assert.Single(loaded);
                Assert.True(engine.HasUnreadableSnapshots);

                int quarantined = engine.QuarantineUnreadableSnapshots();
                Assert.Equal(1, quarantined);
                Assert.False(engine.HasUnreadableSnapshots);
                Assert.False(File.Exists(corruptPath));
                Assert.True(File.Exists(Path.Combine(tempDir, $"{valid.Id}.json")));

                string quarantineDir = Path.Combine(tempDir, "Quarantine");
                Assert.True(Directory.Exists(quarantineDir));
                Assert.Single(Directory.GetFiles(quarantineDir));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void SingleInstanceMutex_CoordinatesInstancesAndSupportsDoubleDispose()
        {
            string uniqueName = $"Local\\Veloce_Test_Mutex_{Guid.NewGuid():N}";
            using var first = new SingleInstanceMutex(uniqueName);
            using var second = new SingleInstanceMutex(uniqueName);

            Assert.True(first.IsFirstInstance());
            Assert.False(second.IsFirstInstance());

            second.Dispose();
            first.Dispose();
            first.Dispose();
        }
    }
}
