using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Snapshot;
using Veloce.Core.SystemInfo;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests
{
    public class NewOptimizersAndAuditTests
    {
        private sealed class FakeStringRegistryBackend : IStringRegistryBackend
        {
            public Dictionary<(string Path, string Name), string> Store { get; } = new();

            public string? ReadString(string path, string name) =>
                Store.TryGetValue((path, name), out var val) ? val : null;

            public void WriteString(string path, string name, string value) =>
                Store[(path, name)] = value;

            public void DeleteValue(string path, string name) =>
                Store.Remove((path, name));
        }

        private sealed class FakeMouseProvider : IMouseParametersProvider
        {
            public int[] Current { get; set; } = new[] { 6, 10, 1 };

            public int[] GetMouseParameters() => (int[])Current.Clone();

            public bool SetMouseParameters(int[] values)
            {
                Current = (int[])values.Clone();
                return true;
            }
        }

        private sealed class FakeEcoQosBackend : IEcoQosBackend
        {
            public bool FailRestoreWithIdentityMismatch { get; set; }
            public int DisableCalls { get; private set; }
            public int RestoreCalls { get; private set; }
            public (int Pid, DateTime StartUtc, string? ExePath)? LastRestoreIdentity { get; private set; }

            public EcoQosActionOutcome DisableEcoQos(int processId, DateTime expectedStartTimeUtc, string? expectedExecutablePath, out string message)
            {
                DisableCalls++;
                message = "Disabled EcoQoS (mock)";
                return EcoQosActionOutcome.Success;
            }

            public EcoQosActionOutcome RestoreEcoQos(int processId, DateTime expectedStartTimeUtc, string? expectedExecutablePath, out string message)
            {
                RestoreCalls++;
                LastRestoreIdentity = (processId, expectedStartTimeUtc, expectedExecutablePath);
                if (FailRestoreWithIdentityMismatch)
                {
                    message = "PID reused";
                    return EcoQosActionOutcome.IdentityMismatch;
                }
                message = "Restored EcoQoS (mock)";
                return EcoQosActionOutcome.Success;
            }
        }

        private sealed class FakeNvidiaBackend : INvidiaTelemetryBackend
        {
            public bool ServiceExists { get; set; } = true;
            public string ServiceStartType { get; set; } = "Automatic";
            public string ServiceStatus { get; set; } = "Running";
            public List<(string Path, bool Enabled, string Xml)> Tasks { get; } = new()
            {
                (@"\NvTmRep_Test", true, "<Task />")
            };

            public NvidiaTelemetryHostTargets InspectHost() =>
                new(ServiceExists, ServiceStartType, ServiceStatus, Tasks.ToArray());

            public PowerBrokerActionResult ExecuteAction(PowerBrokerActionItem action)
            {
                if (action.ActionType == PowerBrokerActionType.SetServiceStateAndStartType)
                {
                    ServiceStartType = action.TargetStartType;
                    ServiceStatus = action.TargetStatus;
                    return new PowerBrokerActionResult { ActionType = action.ActionType, Outcome = PowerBrokerOutcome.Applied, Message = "OK" };
                }

                if (action.ActionType == PowerBrokerActionType.SetScheduledTaskState)
                {
                    for (int i = 0; i < Tasks.Count; i++)
                    {
                        if (string.Equals(Tasks[i].Path, action.TaskPath, StringComparison.OrdinalIgnoreCase))
                        {
                            Tasks[i] = (Tasks[i].Path, action.TargetEnabled, Tasks[i].Xml);
                        }
                    }
                    return new PowerBrokerActionResult { ActionType = action.ActionType, Outcome = PowerBrokerOutcome.Applied, Message = "OK" };
                }

                return new PowerBrokerActionResult { ActionType = action.ActionType, Outcome = PowerBrokerOutcome.Refused, Message = "Unsupported" };
            }
        }

        private sealed class FakeNetworkDnsProvider : INetworkAdapterDnsProvider
        {
            public AdapterDnsStateSnapshot Adapter { get; } = new()
            {
                InterfaceGuid = "7f2f8236-1111-4444-8888-9999aaaa0001",
                AdapterName = "Ethernet",
                UseDhcp = true
            };

            public IReadOnlyList<AdapterDnsStateSnapshot> GetActivePhysicalAdapters() =>
                new[] { Adapter };

            public PowerBrokerActionResult ExecuteDnsAction(PowerBrokerActionItem action)
            {
                Adapter.UseDhcp = action.UseDhcp;
                Adapter.Ipv4Servers = new List<string>(action.Ipv4Servers);
                Adapter.Ipv6Servers = new List<string>(action.Ipv6Servers);
                Adapter.DohTemplate = action.DohTemplate;
                return new PowerBrokerActionResult
                {
                    ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                    Outcome = PowerBrokerOutcome.Applied,
                    Message = action.UseDhcp ? "DHCP Restored" : $"Applied {action.DnsPresetId}"
                };
            }
        }

        [Fact]
        public async Task WindowedGameFlipOptimizer_PreservesExistingDirectXTokens_AndGatesOnWin11_22H2()
        {
            using var isolation = new TestDataIsolation("flip-opt");
            var registry = new FakeStringRegistryBackend();
            registry.Store[(WindowedGameFlipOptimizer.RegistryPath, WindowedGameFlipOptimizer.ValueName)] = "VRROptimizeEnable=1;";

            var opt = new WindowedGameFlipOptimizer(registry);
            var snapshot = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("Test", "test", PerformanceProfileType.Gaming);

            using (WindowsVersionInfo.OverrideForTesting(19045))
            {
                Assert.False(opt.IsSupported());
                var unsupported = await opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming);
                Assert.Equal(OptimizerStatus.Unsupported, unsupported.Status);
            }

            using (WindowsVersionInfo.OverrideForTesting(22621))
            {
                Assert.True(opt.IsSupported());
                var applied = await opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming);
                Assert.Equal(OptimizerStatus.Success, applied.Status);

                string? afterApply = registry.ReadString(WindowedGameFlipOptimizer.RegistryPath, WindowedGameFlipOptimizer.ValueName);
                Assert.NotNull(afterApply);
                Assert.Contains("VRROptimizeEnable=1", afterApply!);
                Assert.Contains("SwapEffectUpgradeEnable=1", afterApply!);

                var restored = await opt.RestoreAsync(snapshot);
                Assert.Equal(OptimizerStatus.Success, restored.Status);
                Assert.Equal("VRROptimizeEnable=1;",
                    registry.ReadString(WindowedGameFlipOptimizer.RegistryPath, WindowedGameFlipOptimizer.ValueName));
            }
        }

        [Fact]
        public async Task MouseAccelerationOptimizer_SavesAndRestoresThreeIntTuple_AndFlagsExternalConflict()
        {
            using var isolation = new TestDataIsolation("mouse-opt");
            var mouse = new FakeMouseProvider { Current = new[] { 6, 10, 1 } };
            var opt = new MouseAccelerationOptimizer(mouse, isCustomProvider: true);
            var snapshot = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("Test", "test", PerformanceProfileType.Gaming);

            var applyRes = await opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming);
            Assert.Equal(OptimizerStatus.Success, applyRes.Status);
            Assert.Equal(new[] { 0, 0, 0 }, mouse.Current);

            // External modification while session active
            mouse.Current = new[] { 2, 4, 1 };
            var conflictRes = await opt.RestoreAsync(snapshot);
            Assert.Equal(OptimizerStatus.Failed, conflictRes.Status);
            Assert.False(string.IsNullOrEmpty(conflictRes.RestoreConflictValue));

            // Reset observed back to applied and restore cleanly
            mouse.Current = new[] { 0, 0, 0 };
            var okRes = await opt.RestoreAsync(snapshot);
            Assert.Equal(OptimizerStatus.Success, okRes.Status);
            Assert.Equal(new[] { 6, 10, 1 }, mouse.Current);
        }

        [Fact]
        public async Task ProcessEcoQosOptimizer_VerifiesTripleIdentity_AndRefusesReusedPidOnRestore()
        {
            using var isolation = new TestDataIsolation("ecoqos-opt");
            var backend = new FakeEcoQosBackend();
            var opt = new ProcessEcoQosOptimizer(backend);
            var snapshot = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("Test", "test", PerformanceProfileType.Gaming);
            var startUtc = new DateTime(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);
            const string exePath = @"C:\Games\Shooter.exe";

            var applyRes = await opt.ApplyCoreAsync(snapshot, 4242, "Shooter", startUtc, exePath);
            Assert.Equal(OptimizerStatus.Success, applyRes.Status);
            Assert.Equal(1, backend.DisableCalls);

            backend.FailRestoreWithIdentityMismatch = true;
            var mismatchRes = await opt.RestoreAsync(snapshot);
            Assert.Equal(OptimizerStatus.Failed, mismatchRes.Status);

            backend.FailRestoreWithIdentityMismatch = false;
            var restoreRes = await opt.RestoreAsync(snapshot);
            Assert.Equal(OptimizerStatus.Success, restoreRes.Status);
            Assert.Equal((4242, startUtc, exePath), backend.LastRestoreIdentity);
        }

        [Fact]
        public async Task WindowsRecallOptimizer_GatesOn24H2AndMarksRebootRequired()
        {
            var recall = new WindowsRecallOptimizer();
            Assert.True(recall.RequiresElevation);
            Assert.True(recall.RequiresReboot);

            using (WindowsVersionInfo.OverrideForTesting(22631))
            {
                Assert.False(recall.IsSupported());
                var unsupported = await recall.ApplyAsync(new SnapshotRecord(), PerformanceProfileType.Gaming);
                Assert.Equal(OptimizerStatus.Unsupported, unsupported.Status);
            }

            using (WindowsVersionInfo.OverrideForTesting(26100))
            {
                Assert.True(recall.IsSupported());
            }
        }

        [Fact]
        public void OsTelemetryPolicyOptimizer_NeverUsesAllowTelemetryZero()
        {
            var tel = new OsTelemetryPolicyOptimizer();
            Assert.DoesNotContain("AllowTelemetry=0", tel.TargetValueDisplay, StringComparison.OrdinalIgnoreCase);
            Assert.False(PowerBrokerRegistryWhitelist.IsAllowed(
                OsTelemetryPolicyOptimizer.DataCollectionPath,
                OsTelemetryPolicyOptimizer.AllowTelemetryValue,
                RegistryValueKind.DWord,
                "0",
                deleteValue: false,
                out _));
            Assert.True(PowerBrokerRegistryWhitelist.IsAllowed(
                OsTelemetryPolicyOptimizer.DataCollectionPath,
                OsTelemetryPolicyOptimizer.AllowTelemetryValue,
                RegistryValueKind.DWord,
                "1",
                deleteValue: false,
                out _));
        }

        [Fact]
        public async Task NvidiaTelemetryOptimizer_AppliesAndRestoresServiceAndTasksReversibly()
        {
            using var isolation = new TestDataIsolation("nvidia-opt");
            var backend = new FakeNvidiaBackend();
            var opt = new NvidiaTelemetryOptimizer(backend);
            var snapshot = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("Test", "test", PerformanceProfileType.Gaming);

            Assert.True(opt.IsSupported());
            var applyRes = await opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming);
            Assert.Equal(OptimizerStatus.Success, applyRes.Status);
            Assert.Equal("Manual", backend.ServiceStartType);
            Assert.Equal("Stopped", backend.ServiceStatus);
            Assert.False(backend.Tasks[0].Enabled);

            var restoreRes = await opt.RestoreAsync(snapshot);
            Assert.Equal(OptimizerStatus.Success, restoreRes.Status);
            Assert.Equal("Automatic", backend.ServiceStartType);
            Assert.Equal("Running", backend.ServiceStatus);
            Assert.True(backend.Tasks[0].Enabled);
        }

        [Fact]
        public async Task NetworkDnsOptimizer_PersistsDhcpBeforeState_AppliesPreset_AndRestoresDhcp()
        {
            using var isolation = new TestDataIsolation("netdns-opt");
            ConfigurationManager.Current.PreferredDnsPreset = "Cloudflare";

            var provider = new FakeNetworkDnsProvider();
            var opt = new NetworkDnsOptimizer(provider);
            var snapshot = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("Test", "test", PerformanceProfileType.Gaming);

            var applyRes = await opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming);
            Assert.Equal(OptimizerStatus.Success, applyRes.Status);
            Assert.False(provider.Adapter.UseDhcp);
            Assert.Contains("1.1.1.1", provider.Adapter.Ipv4Servers);

            var live = await opt.QueryLiveStateAsync();
            Assert.Equal(OptimizerLiveStatus.Optimized, live.Status);

            var restoreRes = await opt.RestoreAsync(snapshot);
            Assert.Equal(OptimizerStatus.Success, restoreRes.Status);
            Assert.True(provider.Adapter.UseDhcp);
            Assert.Empty(provider.Adapter.Ipv4Servers);
        }

        [Fact]
        public void VbsHvciQueryAudit_IsStrictlyReadOnly()
        {
            var audit = new VbsHvciQueryAudit();
            Assert.False(typeof(IOptimizer).IsAssignableFrom(typeof(VbsHvciQueryAudit)));
            Assert.True(audit is ISystemAudit);
            Assert.Null(typeof(VbsHvciQueryAudit).GetMethod("ApplyAsync"));
            Assert.Null(typeof(VbsHvciQueryAudit).GetMethod("RestoreAsync"));
        }

        [Fact]
        public async Task NetworkDnsOptimizer_RequiresMatchingDohTemplate_ForPresetMatchAndStaticRestore()
        {
            using var isolation = new TestDataIsolation("netdns-doh-match");
            string previousPreset = ConfigurationManager.Current.PreferredDnsPreset;
            try
            {
                ConfigurationManager.Current.PreferredDnsPreset = "Cloudflare";

                var provider = new FakeNetworkDnsProvider();
                provider.Adapter.UseDhcp = false;
                provider.Adapter.Ipv4Servers = new List<string>(NetworkDnsPresets.Cloudflare.Ipv4Servers);
                provider.Adapter.Ipv6Servers = new List<string>(NetworkDnsPresets.Cloudflare.Ipv6Servers);
                provider.Adapter.DohTemplate = string.Empty;

                var opt = new NetworkDnsOptimizer(provider);
                var liveBefore = await opt.QueryLiveStateAsync();
                Assert.Equal(OptimizerLiveStatus.Custom, liveBefore.Status);

                var snapshot = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("Test", "test", PerformanceProfileType.Gaming);
                var applyRes = await opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming);
                Assert.Equal(OptimizerStatus.Success, applyRes.Status);
                Assert.Equal(NetworkDnsPresets.Cloudflare.DohTemplate, provider.Adapter.DohTemplate);

                var liveAfter = await opt.QueryLiveStateAsync();
                Assert.Equal(OptimizerLiveStatus.Optimized, liveAfter.Status);

                var restoreRes = await opt.RestoreAsync(snapshot);
                Assert.Equal(OptimizerStatus.Success, restoreRes.Status);
                Assert.False(provider.Adapter.UseDhcp);
                Assert.Equal(NetworkDnsPresets.Cloudflare.Ipv4Servers, provider.Adapter.Ipv4Servers);
                Assert.Equal(string.Empty, provider.Adapter.DohTemplate);
            }
            finally
            {
                ConfigurationManager.Current.PreferredDnsPreset = previousPreset;
            }
        }

        [Fact]
        public async Task PresentMonCapture_GuardBlocksArm64Cleanly()
        {
            using (PresentMonCapture.OverrideArchitectureSupportForTesting(false))
            {
                Assert.False(PresentMonCapture.IsCurrentArchitectureSupported());
                await Assert.ThrowsAsync<PlatformNotSupportedException>(() =>
                    PresentMonCapture.RunAsync("PresentMon-2.6.0-x64.exe", 1234, "Game", null));
            }
        }

        [Fact]
        public async Task NetworkDnsOptimizer_ApplyAsync_FailsCleanlyOnCancelledOrEmptyBrokerBatch()
        {
            using var isolation = new TestDataIsolation("netdns-batch-fail");
            string previousPreset = ConfigurationManager.Current.PreferredDnsPreset;
            try
            {
                ConfigurationManager.Current.PreferredDnsPreset = "Cloudflare";
                var store = new SnapshotEngine(isolation.SnapshotsDirectory);

                var cancelledProvider = new StubBatchDnsProvider(_ => new[]
                {
                    new PowerBrokerActionResult
                    {
                        Index = 0,
                        ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                        Outcome = PowerBrokerOutcome.Refused,
                        Message = "User cancelled UAC."
                    }
                });
                var snap1 = store.CreateSnapshot("Test", "test", PerformanceProfileType.Gaming);
                var res1 = await new NetworkDnsOptimizer(cancelledProvider).ApplyAsync(snap1, PerformanceProfileType.Gaming);
                Assert.Equal(OptimizerStatus.Failed, res1.Status);
                Assert.Equal("User cancelled UAC.", res1.Message);
                Assert.False(Assert.Single(snap1.Items).IsMutated);

                var emptyProvider = new StubBatchDnsProvider(_ => Array.Empty<PowerBrokerActionResult>());
                var snap2 = store.CreateSnapshot("Test", "test", PerformanceProfileType.Gaming);
                var res2 = await new NetworkDnsOptimizer(emptyProvider).ApplyAsync(snap2, PerformanceProfileType.Gaming);
                Assert.Equal(OptimizerStatus.Failed, res2.Status);
                Assert.Contains("did not confirm", res2.Message, StringComparison.OrdinalIgnoreCase);
                Assert.False(Assert.Single(snap2.Items).IsMutated);
            }
            finally
            {
                ConfigurationManager.Current.PreferredDnsPreset = previousPreset;
            }
        }

        [Fact]
        public async Task NvidiaTelemetryOptimizer_RestoreConflictDecision_SyncsServiceBackupForBrokerValidation()
        {
            using var isolation = new TestDataIsolation("nvidia-conflict-broker");
            var backend = new FakeNvidiaWithCaptureBackend();
            var opt = new NvidiaTelemetryOptimizer(backend);
            var store = new SnapshotEngine(isolation.SnapshotsDirectory);
            var engine = new BoostEngine(store, new IOptimizer[] { opt });

            var summary = await engine.ApplyPersistentTweaksAsync(new[] { "NvidiaTelemetry" });
            Assert.Equal(1, summary.AppliedCount);
            var snapshot = summary.Snapshot!;

            // Simulate external change after apply so restore triggers RestoreValueGuard conflict.
            backend.ServiceStartType = "Disabled";
            backend.ServiceStatus = "Stopped";

            var firstRestore = await engine.RestoreWithResultAsync(snapshot);
            Assert.False(firstRestore.SettingsRestored);
            var item = Assert.Single(snapshot.Items);
            Assert.True(item.HasRestoreConflict);
            Assert.Equal("Disabled/Stopped", item.RestoreConflictValue);

            var resolved = await engine.ResolveRestoreConflictAsync(snapshot, 0, "Disabled/Stopped", keepCurrentValue: false);
            Assert.NotNull(resolved);
            Assert.True(resolved!.SettingsRestored);
            Assert.NotNull(backend.CapturedRestoreAction);
            Assert.False(string.IsNullOrWhiteSpace(backend.CapturedServicesJson));

            const string requesterSid = "S-1-5-21-1004336348-1177238915-682003330-1001";
            string profileRoot = Path.Combine(Path.GetTempPath(), "veloce-nvidia-conflict-profile");
            string dataDir = Path.Combine(profileRoot, "AppData", "Local", "Veloce");
            var request = new PowerBrokerRequest
            {
                Version = PowerBrokerProtocol.BatchVersion,
                RequestId = Guid.NewGuid().ToString("N"),
                Operation = PowerBrokerProtocol.ExecuteBatchOperation,
                RequesterSid = requesterSid,
                CreatedUtc = DateTime.UtcNow,
                Actions = new List<PowerBrokerActionItem> { backend.CapturedRestoreAction! }
            };
            var validation = PowerBrokerRequestValidator.ValidateBatch(
                request,
                PowerBrokerProtocol.GetRequestPath(dataDir, request.RequestId),
                sid => sid == requesterSid ? profileRoot : null,
                _ => null,
                rel => rel == "ManagementBackups/services.json" ? backend.CapturedServicesJson : null,
                new[] { Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e") },
                Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e"),
                DateTime.UtcNow);
            Assert.True(validation.IsValid, validation.Error);
        }

        private sealed class StubBatchDnsProvider(Func<IReadOnlyList<PowerBrokerActionItem>, IReadOnlyList<PowerBrokerActionResult>> handler) : INetworkAdapterDnsProvider
        {
            private readonly AdapterDnsStateSnapshot _adapter = new()
            {
                InterfaceGuid = "7f2f8236-1111-4444-8888-9999aaaa0002",
                AdapterName = "Ethernet",
                UseDhcp = true
            };

            public IReadOnlyList<AdapterDnsStateSnapshot> GetActivePhysicalAdapters() => new[] { _adapter };
            public PowerBrokerActionResult ExecuteDnsAction(PowerBrokerActionItem action) => handler(new[] { action }).FirstOrDefault() ?? new PowerBrokerActionResult { Outcome = PowerBrokerOutcome.Refused };
            public Task<IReadOnlyList<PowerBrokerActionResult>> ExecuteDnsBatchAsync(IReadOnlyList<PowerBrokerActionItem> actions) => Task.FromResult(handler(actions));
        }

        private sealed class FakeNvidiaWithCaptureBackend : INvidiaTelemetryBackend
        {
            public string ServiceStartType { get; set; } = "Automatic";
            public string ServiceStatus { get; set; } = "Running";
            public PowerBrokerActionItem? CapturedRestoreAction { get; private set; }
            public string? CapturedServicesJson { get; private set; }

            public NvidiaTelemetryHostTargets InspectHost() =>
                new(true, ServiceStartType, ServiceStatus, Array.Empty<(string, bool, string)>());

            public PowerBrokerActionResult ExecuteAction(PowerBrokerActionItem action)
            {
                if (action.IsRestore)
                {
                    CapturedRestoreAction = action;
                    string path = Veloce.Core.Storage.VeloceDataPaths.GetManagementBackupPath("services.json");
                    if (File.Exists(path)) CapturedServicesJson = File.ReadAllText(path);
                }
                ServiceStartType = action.TargetStartType;
                ServiceStatus = action.TargetStatus;
                return new PowerBrokerActionResult { ActionType = action.ActionType, Outcome = PowerBrokerOutcome.Applied, Message = "OK" };
            }
        }
    }
}
