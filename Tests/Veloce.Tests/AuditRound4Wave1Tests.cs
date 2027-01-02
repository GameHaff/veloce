using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Cleaner.Modules;
using Veloce.Core.Configuration;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests
{
    public class AuditRound4Wave1Tests
    {
        private const string RequesterSid = "S-1-5-21-1004336348-1177238915-682003330-1001";
        private static readonly string ProfileRoot = Path.Combine(Path.GetTempPath(), "veloce-wave1-profile");
        private static readonly string DataDirectory = Path.Combine(ProfileRoot, "AppData", "Local", "Veloce");
        private static readonly Guid BeforeScheme = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
        private static readonly Guid TargetScheme = Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        private static readonly IReadOnlyCollection<Guid> KnownSchemes = [BeforeScheme, TargetScheme];

        private static PowerBrokerRequest CreateBatchRequest(params PowerBrokerActionItem[] actions) => new()
        {
            Version = PowerBrokerProtocol.BatchVersion,
            RequestId = Guid.NewGuid().ToString("N"),
            Operation = PowerBrokerProtocol.ExecuteBatchOperation,
            RequesterSid = RequesterSid,
            CreatedUtc = Now,
            Actions = [.. actions]
        };

        private static PowerBrokerValidation ValidateBatch(
            PowerBrokerRequest request,
            Func<string, string?>? readSnapshotJson = null,
            Func<string, string?>? readRelativeDataJson = null) =>
            PowerBrokerRequestValidator.ValidateBatch(
                request,
                PowerBrokerProtocol.GetRequestPath(DataDirectory, request.RequestId),
                sid => sid == RequesterSid ? ProfileRoot : null,
                readSnapshotJson ?? (_ => null),
                readRelativeDataJson ?? (_ => null),
                KnownSchemes,
                BeforeScheme,
                Now);

        [Fact]
        public void PersistentSnapshot_DoesNotBlockSessionBoost_OrTriggerCrashRecovery()
        {
            using var isolation = new TestDataIsolation("wave1-persistent-recovery");
            var engine = new SnapshotEngine(isolation.SnapshotsDirectory);
            var recovery = new CrashRecoveryEngine(engine);

            var persistent = engine.CreateSnapshot("System Tweaks", "System", PerformanceProfileType.Gaming);
            persistent.IsPersistent = true;
            persistent.IsActive = true;
            persistent.RecoveryRequired = false;
            persistent.Items.Add(new SnapshotItem { Category = "GameMode", TargetName = "AutoGameModeEnabled", BeforeValue = "0", TargetValue = "1", AfterActualValue = "1", Status = OptimizerStatus.Success, IsMutated = true });
            Assert.True(engine.SaveSnapshot(persistent));

            Assert.False(recovery.HasUnfinishedSessions(out var pending));
            Assert.Empty(pending);

            persistent.RecoveryRequired = true;
            Assert.True(engine.SaveSnapshot(persistent));
            Assert.True(recovery.HasUnfinishedSessions(out var failedPending));
            Assert.Contains(failedPending, s => s.Id == persistent.Id);

            recovery.DismissSnapshot(persistent.Id);
            var dismissed = engine.GetSnapshot(persistent.Id);
            Assert.NotNull(dismissed);
            Assert.False(dismissed!.IsActive);
            Assert.False(dismissed.RecoveryRequired);
        }

        [Theory]
        [InlineData(@"\\server\share\req.json", false)]
        [InlineData("//server/share/req.json", false)]
        [InlineData(@"\/server\share\req.json", false)]
        [InlineData(@"/\server\share\req.json", false)]
        [InlineData(@"\\?\C:\temp\req.json", false)]
        [InlineData(@"\??\C:\temp\req.json", false)]
        [InlineData(@"\?\C:\temp\req.json", false)]
        [InlineData("relative/path.json", false)]
        [InlineData("C:\\temp\\bad\0.json", false)]
        [InlineData("", false)]
        public void PowerBrokerProtocol_IsSafeLocalFilePath_RejectsMixedUncAndDevicePaths(string path, bool expected)
        {
            Assert.Equal(expected, PowerBrokerProtocol.IsSafeLocalFilePath(path));
        }

        [Fact]
        public void PowerBrokerValidator_AllowTelemetryZero_RejectedOnApply_AllowedOnCorroboratedRestore()
        {
            string snapId = Guid.NewGuid().ToString("N");
            var applyAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                SnapshotId = snapId,
                OptimizerId = "OsTelemetryPolicy",
                SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                ValueName = "AllowTelemetry",
                ValueKind = RegistryValueKind.DWord,
                ValueData = "0",
                ExpectedCurrentValue = "3",
                IsRestore = false
            };

            var applySnap = new SnapshotRecord { Id = snapId, GameName = "System", ProcessName = "System" };
            applySnap.Items.Add(new SnapshotItem { Category = "OsTelemetryPolicy", TargetName = "AllowTelemetry", BeforeValue = "3", TargetValue = "0", Status = OptimizerStatus.Running });
            Assert.False(ValidateBatch(CreateBatchRequest(applyAction), id => id == snapId ? JsonSerializer.Serialize(applySnap) : null).IsValid);

            var restoreAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                SnapshotId = snapId,
                OptimizerId = "OsTelemetryPolicy",
                SubKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                ValueName = "AllowTelemetry",
                ValueKind = RegistryValueKind.DWord,
                ValueData = "0",
                ExpectedCurrentValue = "1",
                IsRestore = true
            };
            var restoreSnap = new SnapshotRecord { Id = snapId, GameName = "System", ProcessName = "System" };
            restoreSnap.Items.Add(new SnapshotItem { Category = "OsTelemetryPolicy", TargetName = "AllowTelemetry", BeforeValue = "0", TargetValue = "1", AfterActualValue = "1", Status = OptimizerStatus.Success, IsMutated = true });

            var restoreResult = ValidateBatch(CreateBatchRequest(restoreAction), id => id == snapId ? JsonSerializer.Serialize(restoreSnap) : null);
            Assert.True(restoreResult.IsValid, restoreResult.Error);
        }

        [Fact]
        public void PowerBrokerValidator_DnsRestore_AllowsCorroboratedLoopback_WhileApplyStillRejects()
        {
            string snapId = Guid.NewGuid().ToString("N");
            string ifaceGuid = Guid.NewGuid().ToString("D");

            var applyAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                SnapshotId = snapId,
                OptimizerId = "NetworkDns",
                AdapterName = "Ethernet",
                InterfaceGuid = ifaceGuid,
                DnsPresetId = "Cloudflare",
                UseDhcp = false,
                Ipv4Servers = ["127.0.0.1"],
                IsRestore = false
            };
            Assert.False(NetworkDnsPresets.IsSafeDnsAddress("127.0.0.1", AddressFamily.InterNetwork));
            Assert.False(NetworkDnsPresets.IsSafeDnsAddress(" 1.1.1.1", AddressFamily.InterNetwork));
            Assert.False(NetworkDnsPresets.IsSafeDnsAddress("fe80::1%12", AddressFamily.InterNetworkV6));
            Assert.False(NetworkDnsPresets.IsSafeDnsAddress("::ffff:1.1.1.1", AddressFamily.InterNetworkV6));
            Assert.False(NetworkDnsPresets.IsSafeDnsAddress("0.0.0.0", AddressFamily.InterNetwork));
            Assert.True(NetworkDnsPresets.IsValidRestoreDnsAddress("127.0.0.1", AddressFamily.InterNetwork));
            Assert.False(ValidateBatch(CreateBatchRequest(applyAction)).IsValid);

            var beforeState = new AdapterDnsStateSnapshot { InterfaceGuid = ifaceGuid, AdapterName = "Ethernet", UseDhcp = false, Ipv4Servers = ["127.0.0.1"], DohTemplate = "https://dns.example/dns-query" };
            var snap = new SnapshotRecord { Id = snapId, GameName = "System", ProcessName = "System" };
            snap.Items.Add(new SnapshotItem { Category = "NetworkDns", TargetName = ifaceGuid, BeforeValue = JsonSerializer.Serialize(beforeState), TargetValue = "Cloudflare", AfterActualValue = "Cloudflare", Status = OptimizerStatus.Success, IsMutated = true });

            var restoreAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                SnapshotId = snapId,
                OptimizerId = "NetworkDns",
                AdapterName = "Ethernet",
                InterfaceGuid = ifaceGuid,
                UseDhcp = false,
                Ipv4Servers = ["127.0.0.1"],
                DohTemplate = "https://dns.example/dns-query",
                ExpectedCurrentValue = "Cloudflare",
                IsRestore = true
            };
            var restoreRes = ValidateBatch(CreateBatchRequest(restoreAction), id => id == snapId ? JsonSerializer.Serialize(snap) : null);
            Assert.True(restoreRes.IsValid, restoreRes.Error);
        }

        [Fact]
        public void PowerBrokerValidator_HklmStartup_RejectsProtectedEntryAndNonSystemLocation()
        {
            var protectedAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.ToggleHklmStartup,
                EntryName = "SecurityHealth",
                Use32BitView = false,
                TargetEnabled = false
            };
            var protectedBackup = JsonSerializer.Serialize(new[]
            {
                new StartupBackupRecord { Name = "SecurityHealth", Location = "Registry (System)", Use32BitView = false, TargetEnabled = false, IsPendingOrApplied = true }
            });
            Assert.False(ValidateBatch(CreateBatchRequest(protectedAction), readRelativeDataJson: rel => rel == "ManagementBackups/startup.json" ? protectedBackup : null).IsValid);

            var wrongLocationAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.ToggleHklmStartup,
                EntryName = "CustomStartupApp",
                Use32BitView = false,
                TargetEnabled = false
            };
            var wrongLocationBackup = JsonSerializer.Serialize(new[]
            {
                new StartupBackupRecord { Name = "CustomStartupApp", Location = "Registry (User)", Use32BitView = false, TargetEnabled = false, IsPendingOrApplied = true }
            });
            Assert.False(ValidateBatch(CreateBatchRequest(wrongLocationAction), readRelativeDataJson: rel => rel == "ManagementBackups/startup.json" ? wrongLocationBackup : null).IsValid);
        }

        [Fact]
        public void PowerBrokerValidator_ScheduledTask_RejectsStaleIntent()
        {
            const string taskPath = @"\Vendor\UpdateTask";
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(taskPath.ToUpperInvariant())));
            var action = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetScheduledTaskState,
                TaskPath = taskPath,
                TargetEnabled = false,
                IsRestore = false
            };
            string backupJson = JsonSerializer.Serialize(new TaskBackupRecord(taskPath, true, "<Task/>"));
            string staleIntentJson = JsonSerializer.Serialize(new[]
            {
                new TaskIntentRecord { Path = taskPath, TargetEnabled = false, IsRestore = false, RequestedAtUtc = Now - PowerBrokerProtocol.MaxRequestAge - TimeSpan.FromSeconds(5) }
            });

            var res = ValidateBatch(CreateBatchRequest(action), readRelativeDataJson: rel =>
                rel == $"TaskBackups/{hash}.json" ? backupJson :
                rel == "ManagementBackups/task-intents.json" ? staleIntentJson : null);
            Assert.False(res.IsValid);
        }

        [Fact]
        public void SafeDirectoryCleaner_SkipsReparseRootsAndDangerousRoots_AndFiltersCrashDumps()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "veloce-wave1-cleaner-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                string dumpFile = Path.Combine(tempRoot, "app.dmp");
                string txtFile = Path.Combine(tempRoot, "keep.txt");
                File.WriteAllText(dumpFile, "dump");
                File.WriteAllText(txtFile, "keep");

                var (bytes, count) = SafeDirectoryCleaner.ScanDirectory(tempRoot, "*.dmp");
                Assert.Equal(1, count);
                Assert.Equal(4, bytes);

                var cleaned = SafeDirectoryCleaner.CleanDirectory(tempRoot, "*.dmp");
                Assert.Equal(1, cleaned.DeletedFiles);
                Assert.False(File.Exists(dumpFile));
                Assert.True(File.Exists(txtFile));

                string driveRoot = Path.GetPathRoot(tempRoot)!;
                Assert.Equal((0L, 0L), SafeDirectoryCleaner.ScanDirectory(driveRoot));
                Assert.Equal((0L, 0L), SafeDirectoryCleaner.ScanDirectory("relative/dir"));
                Assert.Equal((0L, 0L), SafeDirectoryCleaner.ScanDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }
        }

        private sealed class EmptyAdapterDnsProvider : INetworkAdapterDnsProvider
        {
            public List<AdapterDnsStateSnapshot> Adapters { get; set; } = [];
            public IReadOnlyList<AdapterDnsStateSnapshot> GetActivePhysicalAdapters() => Adapters;
            public PowerBrokerActionResult ExecuteDnsAction(PowerBrokerActionItem action) =>
                new() { ActionType = action.ActionType, Outcome = PowerBrokerOutcome.Applied };
        }

        [Fact]
        public async Task NetworkDnsOptimizer_DisconnectedAdapter_StaysRestorable()
        {
            using var isolation = new TestDataIsolation("wave1-dns-disconnect");
            var provider = new EmptyAdapterDnsProvider();
            var optimizer = new NetworkDnsOptimizer(provider);
            string guid = Guid.NewGuid().ToString("D");
            var before = new AdapterDnsStateSnapshot { InterfaceGuid = guid, AdapterName = "Ethernet", UseDhcp = true };
            var snap = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("System", "System", PerformanceProfileType.Gaming);
            var item = new SnapshotItem
            {
                Category = "NetworkDns",
                TargetName = guid,
                BeforeValue = JsonSerializer.Serialize(before),
                TargetValue = "Cloudflare",
                AfterActualValue = "Cloudflare",
                Status = OptimizerStatus.Success,
                IsMutated = true
            };
            snap.Items.Add(item);

            var res = await optimizer.RestoreItemAsync(snap, item);
            Assert.Equal(OptimizerStatus.Failed, res.Status);
            Assert.False(res.RestoreAlreadySatisfied);
            Assert.True(item.NeedsRestore);
        }

        [Theory]
        [InlineData("vgc")]
        [InlineData("vgk")]
        [InlineData("FACEIT")]
        public void CatalogAndExplanation_ProtectedAntiCheatServices_AlwaysProtected(string serviceName)
        {
            var exp = ExplanationMetadataRepository.GetServiceExplanation(serviceName);
            Assert.True(exp.IsProtected);
            Assert.Equal("Protected", exp.RecommendationCode);
            Assert.Equal("Protected", exp.RiskLevel);
        }

        [Fact]
        public void PresetService_IgnoresLegacyConfigDns_AndDeduplicatesGameTemplates()
        {
            using var isolation = new TestDataIsolation("wave1-preset");
            string presetPath = Path.Combine(isolation.RootDirectory, "test.veloce-preset.json");
            var pkg = new VelocePresetPackage
            {
                SchemaVersion = PresetService.SupportedSchemaVersion,
                PreferredDnsPreset = string.Empty,
                Config = new AppConfig { PreferredDnsPreset = "Google" },
                GameTemplates =
                [
                    new GameProfileTemplate { Name = "Sample", ProcessName = "samplegame", ExecutableFileName = "samplegame.exe", AutoBoost = true, Priority = (ProcessPriorityLevel)999, PowerPlanGuid = "not-a-guid" },
                    new GameProfileTemplate { Name = "Sample Duplicate", ProcessName = "samplegame", ExecutableFileName = "samplegame.exe", AutoBoost = false }
                ]
            };
            AtomicFileStore.WriteJsonAtomic(presetPath, pkg);

            var targetConfig = new AppConfig { PreferredDnsPreset = "Cloudflare" };
            var localGame = new GameProfile { Name = "Sample", ProcessName = "samplegame", ExecutablePath = @"C:\Games\samplegame.exe", AutoBoost = false };
            var preview = PresetService.PreviewImport(presetPath, targetConfig, [localGame]);

            Assert.DoesNotContain(preview.Changes, c => c.Field == "PreferredDnsPreset");
            Assert.Equal(1, preview.MatchedGamesCount);
            Assert.Equal(ProcessPriorityLevel.Unchanged, preview.Package.GameTemplates[0].Priority);
            Assert.Equal(GameProfile.KeepCurrentPowerPlan, preview.Package.GameTemplates[0].PowerPlanGuid);

            var updated = PresetService.ApplyImport(preview, targetConfig, [localGame]);
            Assert.Single(updated);
            Assert.Equal("Cloudflare", targetConfig.PreferredDnsPreset);
        }
    }
}
