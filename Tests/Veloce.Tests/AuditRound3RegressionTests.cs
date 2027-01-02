using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Threading.Tasks;
using Veloce.App;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;
using Veloce.Optimization;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests
{
    public class AuditRound3RegressionTests
    {
        private sealed class FakeSessionNotifyOptimizer : IOptimizer
        {
            public string Id => "FakeSession";
            public string Name => "Fake Session Optimizer";
            public string Description => "Fake Session Optimizer";
            public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
            public OptimizationScope Scope => OptimizationScope.Session;
            public bool RequiresElevation => false;

            public bool IsSupported() => true;
            public Task<string> QueryCurrentValueAsync() => Task.FromResult("Default");

            public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
            {
                var item = snapshot.RecordPendingChange(new SnapshotItem
                {
                    Category = Id,
                    TargetName = "Setting",
                    BeforeValue = "Off",
                    TargetValue = "On"
                });
                item.RecordObservedValue("On", true);
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Applied" });
            }

            public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
            {
                foreach (var item in snapshot.Items.Where(i => i.Category == Id && i.NeedsRestore))
                    item.RestoreStatus = OptimizerStatus.Success;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Restored" });
            }
        }

        [Fact]
        public void ReadDisplayDriverFingerprints_SkipsInaccessiblePropertiesKey_AndReturnsValidDrivers()
        {
            var drivers = MainViewModel.ReadDisplayDriverFingerprints(
                new[] { "0001", "Properties", "Denied", "0000", "Empty" },
                name => name switch
                {
                    "Properties" => throw new SecurityException("Requested registry access is not allowed."),
                    "Denied" => throw new UnauthorizedAccessException("Access denied"),
                    "Empty" => (null, ""),
                    "0000" => (@"PCI\VEN_10DE", "32.0.15.6094"),
                    "0001" => (@"PCI\VEN_8086", "31.0.101.5590"),
                    _ => (null, null)
                });

            Assert.Equal(
                new[] { @"0000:PCI\VEN_10DE:32.0.15.6094", @"0001:PCI\VEN_8086:31.0.101.5590" },
                drivers);
        }

        [Fact]
        public void ApplyAdapterDnsCore_SkipsIpv6WhenDisabled_OnApplyAndDhcpRestore()
        {
            var calls = new List<string[]>();
            var preset = NetworkDnsPresets.Cloudflare;
            var applyAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                AdapterName = "Ethernet",
                DnsPresetId = preset.Id,
                Ipv4Servers = new List<string>(preset.Ipv4Servers),
                Ipv6Servers = new List<string>(preset.Ipv6Servers),
                DohTemplate = preset.DohTemplate
            };

            bool ipv6Applied = ElevatedActionExecutor.ApplyAdapterDnsCore("Ethernet", true, false, applyAction, a => calls.Add(a));
            Assert.False(ipv6Applied);
            Assert.DoesNotContain(calls, a => a.Length > 1 && a[1] == "ipv6");
            Assert.Contains(calls, a => a.Length > 1 && a[1] == "ipv4" && a.Contains("1.1.1.1"));

            calls.Clear();
            var dhcpAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                AdapterName = "Ethernet",
                UseDhcp = true,
                IsRestore = true
            };
            bool restoredV6 = ElevatedActionExecutor.ApplyAdapterDnsCore("Ethernet", true, false, dhcpAction, a => calls.Add(a));
            Assert.False(restoredV6);
            var singleCall = Assert.Single(calls);
            Assert.Equal("ipv4", singleCall[1]);
        }

        [Fact]
        public void ApplyAdapterDnsCore_DegradesGracefullyWhenIpv6NetshFailsOnApply_AndFailsWhenBothProtocolsDisabled()
        {
            var preset = NetworkDnsPresets.Cloudflare;
            var applyAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                AdapterName = "Wi-Fi",
                Ipv4Servers = new List<string>(preset.Ipv4Servers),
                Ipv6Servers = new List<string>(preset.Ipv6Servers),
                IsRestore = false
            };

            bool ipv6Applied = ElevatedActionExecutor.ApplyAdapterDnsCore("Wi-Fi", true, true, applyAction, a =>
            {
                if (a.Length > 1 && a[1] == "ipv6") throw new InvalidOperationException("netsh exited with 1");
            });
            Assert.False(ipv6Applied);

            var restoreAction = new PowerBrokerActionItem
            {
                ActionType = PowerBrokerActionType.SetNetworkAdapterDns,
                AdapterName = "Wi-Fi",
                Ipv4Servers = new List<string>(preset.Ipv4Servers),
                Ipv6Servers = new List<string>(preset.Ipv6Servers),
                IsRestore = true
            };
            Assert.Throws<InvalidOperationException>(() => ElevatedActionExecutor.ApplyAdapterDnsCore("Wi-Fi", true, true, restoreAction, a =>
            {
                if (a.Length > 1 && a[1] == "ipv6") throw new InvalidOperationException("netsh exited with 1");
            }));

            Assert.Throws<InvalidOperationException>(() =>
                ElevatedActionExecutor.ApplyAdapterDnsCore("Wi-Fi", false, false, applyAction, _ => { }));
        }

        [Fact]
        public async Task MainViewModel_Notifications_RespectEnableNotificationsFlag_AndTrimBounds()
        {
            Assert.Equal(string.Empty, TrayIcon.TrimForNotify("   ", 63));
            Assert.Equal("ok", TrayIcon.TrimForNotify(" ok ", 63));
            string trimmedTitle = TrayIcon.TrimForNotify(new string('A', 80), 63);
            Assert.Equal(63, trimmedTitle.Length);
            Assert.EndsWith("…", trimmedTitle);
            string trimmedBody = TrayIcon.TrimForNotify(new string('B', 300), 255);
            Assert.Equal(255, trimmedBody.Length);
            Assert.EndsWith("…", trimmedBody);

            Task test = Task.CompletedTask;
            await WpfTestHost.RunAsync(() => { test = VerifyNotificationsAsync(); });
            await test.WaitAsync(TimeSpan.FromSeconds(15));
        }

        private static async Task VerifyNotificationsAsync()
        {
            using var isolation = new TestDataIsolation("vm-notify");
            var snapshots = new SnapshotEngine(isolation.SnapshotsDirectory);
            var fakeOpt = new FakeSessionNotifyOptimizer();
            var vm = new MainViewModel(snapshots, new BoostEngine(snapshots, new IOptimizer[] { fakeOpt }));
            var notices = new List<(string Title, string Body)>();
            vm.NotifyUserAction = (t, b) => notices.Add((t, b));

            bool previousSafeMode = Veloce.App.App.IsSafeMode;
            bool previousNotify = ConfigurationManager.Current.EnableNotifications;
            try
            {
                Veloce.App.App.IsSafeMode = false;
                var profile = new GameProfile { Name = "NotifyGame", ProcessName = "notifygame", ProfileType = PerformanceProfileType.Gaming };

                ConfigurationManager.Current.EnableNotifications = false;
                await vm.ExecuteBoostForProfileAsync(profile, new[] { fakeOpt.Id });
                await vm.RestoreAllSnapshotsAsync();
                Assert.Empty(notices);

                ConfigurationManager.Current.EnableNotifications = true;
                await vm.ExecuteBoostForProfileAsync(profile, new[] { fakeOpt.Id });
                await vm.RestoreAllSnapshotsAsync();
                Assert.Equal(2, notices.Count);
            }
            finally
            {
                ConfigurationManager.Current.EnableNotifications = previousNotify;
                Veloce.App.App.IsSafeMode = previousSafeMode;
            }
        }

        [Fact]
        public async Task MainViewModel_FrameCaptureStore_RespectsVeloceDataDir()
        {
            Task test = Task.CompletedTask;
            await WpfTestHost.RunAsync(() => { test = VerifyFrameCaptureStorePathAsync(); });
            await test.WaitAsync(TimeSpan.FromSeconds(15));
        }

        private static async Task VerifyFrameCaptureStorePathAsync()
        {
            using var isolation = new TestDataIsolation("vm-perf-dir");
            string sessionId = Guid.NewGuid().ToString("N");
            var frames = new[] { new FrameSample(0.0, 10.0), new FrameSample(0.01, 10.0) };
            var capture = new FrameCapture(DateTimeOffset.UtcNow, "PerfGame", sessionId, 1234, "0x1", frames, FrameStatistics.Calculate(frames))
            {
                CaptureId = Guid.NewGuid()
            };
            await new FrameCaptureStore(VeloceDataPaths.PerformanceDirectory).SaveAsync(capture);

            var snapshots = new SnapshotEngine(isolation.SnapshotsDirectory);
            var vm = new MainViewModel(snapshots, new BoostEngine(snapshots, Array.Empty<IOptimizer>()));
            var method = typeof(MainViewModel).GetMethod("LoadSessionPerformance", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method);
            method!.Invoke(vm, new object?[] { sessionId });

            Assert.False(string.IsNullOrWhiteSpace(vm.SessionPerformanceDisplay));
        }
    }
}
