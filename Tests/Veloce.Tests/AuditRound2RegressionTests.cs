using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.Core.Storage;
using Veloce.Management;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests
{
    public class AuditRound2RegressionTests
    {
        private sealed class ThrowingServiceBackend : IServiceControlBackend
        {
            public string Status { get; set; } = "Running";
            public string StartType { get; set; } = "Automatic";
            public Exception ExceptionToThrow { get; set; } = new OperationCanceledException("UAC cancelled");

            public (string Status, string StartType, bool CanStop, IReadOnlyList<string> RunningDependents) InspectService(string serviceName)
                => (Status, StartType, true, Array.Empty<string>());

            public void StartService(string serviceName) { }

            public PowerBrokerActionResult ExecuteServiceAction(PowerBrokerActionItem action, bool isElevated, PowerBrokerClient brokerClient)
                => throw ExceptionToThrow;
        }

        private sealed class ConfigurableNvidiaBackend : INvidiaTelemetryBackend
        {
            public bool ServiceExists { get; set; } = true;
            public string ServiceStartType { get; set; } = "Manual";
            public string ServiceStatus { get; set; } = "Stopped";
            public List<(string Path, bool Enabled, string Xml)> Tasks { get; } = [];
            public Func<PowerBrokerActionItem, PowerBrokerActionResult>? Handler { get; set; }

            public NvidiaTelemetryHostTargets InspectHost() =>
                new(ServiceExists, ServiceStartType, ServiceStatus, Tasks.ToArray());

            public PowerBrokerActionResult ExecuteAction(PowerBrokerActionItem action) =>
                Handler != null ? Handler(action) : new PowerBrokerActionResult { ActionType = action.ActionType, Outcome = PowerBrokerOutcome.Failed, Message = "Failed" };
        }

        private sealed class CancelingDnsProvider : INetworkAdapterDnsProvider
        {
            private readonly AdapterDnsStateSnapshot _adapter = new()
            {
                InterfaceGuid = "7f2f8236-1111-4444-8888-9999aaaa0002",
                AdapterName = "Ethernet",
                UseDhcp = true
            };

            public IReadOnlyList<AdapterDnsStateSnapshot> GetActivePhysicalAdapters() => new[] { _adapter };
            public PowerBrokerActionResult ExecuteDnsAction(PowerBrokerActionItem action) => throw new OperationCanceledException("UAC cancelled");
            public Task<IReadOnlyList<PowerBrokerActionResult>> ExecuteDnsBatchAsync(IReadOnlyList<PowerBrokerActionItem> actions) =>
                Task.FromException<IReadOnlyList<PowerBrokerActionResult>>(new OperationCanceledException("UAC cancelled"));
        }

        private sealed class FakeBatchOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
        {
            public string Id { get; init; } = "BatchOpt";
            public string Name => Id;
            public string Description => Id;
            public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
            public OptimizationScope Scope => OptimizationScope.Persistent;
            public bool RequiresElevation => true;
            public string Value { get; set; } = "Old";
            public int PrepareCalls { get; private set; }
            public bool ShouldFailFinalize { get; set; }

            public bool IsSupported() => true;
            public Task<string> QueryCurrentValueAsync() => Task.FromResult(Value);

            public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
            {
                PrepareCalls++;
                var item = snapshot.RecordPendingChange(new SnapshotItem
                {
                    Category = Id,
                    TargetName = "Val",
                    BeforeValue = Value,
                    TargetValue = "New"
                });
                return new[]
                {
                    new PreparedBrokerChange(this, item, new PowerBrokerActionItem
                    {
                        ActionType = PowerBrokerActionType.SetWhitelistedRegistryValue,
                        SnapshotId = snapshot.Id,
                        OptimizerId = Id,
                        ValueName = "Val",
                        ValueData = "New",
                        ExpectedCurrentValue = Value
                    })
                };
            }

            public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared, IReadOnlyList<PowerBrokerActionResult> actionResults)
            {
                bool ok = !ShouldFailFinalize && actionResults.FirstOrDefault()?.Outcome == PowerBrokerOutcome.Applied;
                if (ok) Value = "New";
                prepared[0].SnapshotItem.RecordObservedValue(ok ? "New" : "Old", ok);
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = ok ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    Message = ok ? "Applied" : "Failed"
                };
            }

            public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null) =>
                Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped });

            public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
            {
                var item = snapshot.Items.FirstOrDefault(i => i.Category == Id && i.NeedsRestore);
                if (item == null) return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped });
                Value = item.BeforeValue;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Restored" });
            }
        }

        private sealed class ThrowingCreateSnapshotEngine(string dir) : SnapshotEngine(dir)
        {
            public override SnapshotRecord CreateSnapshot(string gameName, string processName, PerformanceProfileType profileType) =>
                throw new InvalidOperationException("Simulated CreateSnapshot failure");
        }

        [Fact]
        public void StringToVisibilityConverter_NoParameter_ShowsNonEmptyAndCollapsesEmpty()
        {
            var converter = new StringToVisibilityConverter();
            Assert.Equal(Visibility.Collapsed, converter.Convert(null!, typeof(Visibility), null!, CultureInfo.InvariantCulture));
            Assert.Equal(Visibility.Collapsed, converter.Convert("", typeof(Visibility), null!, CultureInfo.InvariantCulture));
            Assert.Equal(Visibility.Collapsed, converter.Convert("   ", typeof(Visibility), null!, CultureInfo.InvariantCulture));
            Assert.Equal(Visibility.Visible, converter.Convert(@"HKLM\SOFTWARE\Test", typeof(Visibility), null!, CultureInfo.InvariantCulture));

            Assert.Equal(Visibility.Visible, converter.Convert("boost", typeof(Visibility), "Boost", CultureInfo.InvariantCulture));
            Assert.Equal(Visibility.Collapsed, converter.Convert("Games", typeof(Visibility), "Boost", CultureInfo.InvariantCulture));
            Assert.Equal(Visibility.Collapsed, converter.Convert(null!, typeof(Visibility), "Boost", CultureInfo.InvariantCulture));
        }

        [Fact]
        public async Task ServiceManager_StopService_RollsBackNewBackupOnUacCancel_AndPreservesExistingBackup()
        {
            using var isolation = new TestDataIsolation("svc-cancel-rollback");
            var backend = new ThrowingServiceBackend();
            var mgr = new ServiceManager(backend, new PowerBrokerClient());

            var item = new WindowsServiceItem { ServiceName = "SysMain", DisplayName = "SysMain", RiskLevel = ServiceRiskLevel.Safe };
            var (ok1, _) = await mgr.StopServiceAsync(item);
            Assert.False(ok1);
            Assert.False(item.HasBackup);
            Assert.Empty(mgr.ReadBackups());

            Directory.CreateDirectory(isolation.ManagementBackupsDirectory);
            AtomicFileStore.WriteJsonAtomic(Path.Combine(isolation.ManagementBackupsDirectory, "services.json"), new[]
            {
                new ServiceBackupRecord
                {
                    ServiceName = "SysMain",
                    DisplayName = "SysMain",
                    OriginalStartType = "Automatic",
                    OriginalStatus = "Running",
                    TargetStartType = "Manual",
                    TargetStatus = "Stopped",
                    IsPendingOrApplied = true
                }
            });

            var (ok2, _) = await mgr.StopServiceAsync(item);
            Assert.False(ok2);
            var preserved = Assert.Single(mgr.ReadBackups());
            Assert.Equal("SysMain", preserved.ServiceName);
        }

        [Fact]
        public async Task StartupManager_ToggleHklmItem_RemovesPendingBackupOnBrokerCancelOrFailure()
        {
            using var isolation = new TestDataIsolation("startup-cancel");
            string fakeBroker = Path.Combine(isolation.RootDirectory, "Veloce.PowerBroker.exe");
            File.WriteAllText(fakeBroker, string.Empty);

            var cancelClient = new PowerBrokerClient(() => isolation.RootDirectory, fakeBroker, () => false, () => "S-1-5-21-1-2-3-1000",
                (_, _) => throw new OperationCanceledException("cancelled"));
            var item = new StartupItem { Name = "ContosoUpdater", Command = "updater.exe", Location = "Registry (System)", IsEnabled = true };
            var (ok1, _) = await new StartupManager(cancelClient).ToggleStartupItemAsync(item);
            Assert.False(ok1);
            string startupJson = Path.Combine(isolation.ManagementBackupsDirectory, "startup.json");
            Assert.Empty(AtomicFileStore.ReadJsonOrDefault<List<StartupBackupRecord>>(startupJson) ?? []);

            var refuseClient = new PowerBrokerClient(() => isolation.RootDirectory, fakeBroker, () => false, () => "S-1-5-21-1-2-3-1000",
                (_, requestPath) =>
                {
                    var req = PowerBrokerProtocol.Deserialize<PowerBrokerRequest>(File.ReadAllText(requestPath))!;
                    PowerBrokerProtocol.WriteFileAtomic(PowerBrokerProtocol.GetResultPath(isolation.RootDirectory, req.RequestId),
                        PowerBrokerProtocol.Serialize(new PowerBrokerResult { Version = req.Version, RequestId = req.RequestId, Outcome = PowerBrokerOutcome.Refused, Message = "Refused" }));
                    return 2;
                });
            var (ok2, msg2) = await new StartupManager(refuseClient).ToggleStartupItemAsync(item);
            Assert.False(ok2);
            Assert.Equal("Refused", msg2);
            Assert.Empty(AtomicFileStore.ReadJsonOrDefault<List<StartupBackupRecord>>(startupJson) ?? []);
        }

        [Fact]
        public async Task NvidiaTelemetryOptimizer_Apply_CleansUpBackupsIntentsAndIsMutated_OnFailureAndException()
        {
            using var isolation = new TestDataIsolation("nvidia-cleanup");
            var snapshot = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("System Tweaks", "System", PerformanceProfileType.Gaming);

            var svcThrowBackend = new ConfigurableNvidiaBackend
            {
                ServiceExists = true, ServiceStartType = "Automatic", ServiceStatus = "Running",
                Handler = _ => throw new OperationCanceledException("cancelled")
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => new NvidiaTelemetryOptimizer(svcThrowBackend).ApplyAsync(snapshot, PerformanceProfileType.Gaming));
            Assert.Empty(AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(VeloceDataPaths.GetManagementBackupPath("services.json")) ?? []);
            Assert.DoesNotContain(snapshot.Items, i => i.IsMutated);

            var taskFailBackend = new ConfigurableNvidiaBackend
            {
                ServiceExists = false,
                Handler = a => new PowerBrokerActionResult { ActionType = a.ActionType, Outcome = PowerBrokerOutcome.Failed, Message = "Refused" }
            };
            taskFailBackend.Tasks.Add((@"\NvTmRep_Test", true, "<Task />"));
            var res = await new NvidiaTelemetryOptimizer(taskFailBackend).ApplyAsync(snapshot, PerformanceProfileType.Gaming);
            Assert.Equal(OptimizerStatus.Failed, res.Status);
            Assert.False(Directory.Exists(isolation.TaskBackupsDirectory) && Directory.GetFiles(isolation.TaskBackupsDirectory, "*.json").Length > 0);
            Assert.Empty(AtomicFileStore.ReadJsonOrDefault<List<TaskIntentRecord>>(VeloceDataPaths.GetManagementBackupPath("task-intents.json")) ?? []);
            Assert.DoesNotContain(snapshot.Items, i => i.IsMutated);
        }

        [Fact]
        public async Task NetworkDnsOptimizer_Apply_ClearsIsMutated_OnBrokerCancel()
        {
            using var isolation = new TestDataIsolation("dns-cancel");
            var snapshot = new SnapshotEngine(isolation.SnapshotsDirectory).CreateSnapshot("System Tweaks", "System", PerformanceProfileType.Gaming);
            var opt = new NetworkDnsOptimizer(new CancelingDnsProvider());
            await Assert.ThrowsAsync<OperationCanceledException>(() => opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming));
            Assert.NotEmpty(snapshot.Items);
            Assert.All(snapshot.Items, i => Assert.False(i.IsMutated));
        }

        [Fact]
        public async Task BoostEngine_PersistentBatch_RespectsConfigEnablement_AndRollsBackPartialFailure()
        {
            using var isolation = new TestDataIsolation("batch-policy-rollback");
            string fakeBroker = Path.Combine(isolation.RootDirectory, "Veloce.PowerBroker.exe");
            File.WriteAllText(fakeBroker, string.Empty);

            var brokerClient = new PowerBrokerClient(() => isolation.RootDirectory, fakeBroker, () => false, () => "S-1-5-21-1-2-3-1000",
                (_, requestPath) =>
                {
                    var req = PowerBrokerProtocol.Deserialize<PowerBrokerRequest>(File.ReadAllText(requestPath))!;
                    var actionResults = req.Actions.Select((a, idx) => new PowerBrokerActionResult
                    {
                        Index = idx,
                        ActionType = a.ActionType,
                        Outcome = idx == 0 ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                        Message = idx == 0 ? "Applied" : "Failed"
                    }).ToList();
                    PowerBrokerProtocol.WriteFileAtomic(PowerBrokerProtocol.GetResultPath(isolation.RootDirectory, req.RequestId),
                        PowerBrokerProtocol.Serialize(new PowerBrokerResult
                        {
                            Version = req.Version,
                            RequestId = req.RequestId,
                            Outcome = actionResults.All(r => r.Outcome == PowerBrokerOutcome.Applied) ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                            ActionResults = actionResults
                        }));
                    return 0;
                });

            var prevGameMode = ConfigurationManager.Current.EnableGameModeOptimization;
            try
            {
                ConfigurationManager.Current.EnableGameModeOptimization = false;
                var optApplied = new FakeBatchOptimizer { Id = "GameDvr" };
                var optDisabled = new FakeBatchOptimizer { Id = "GameMode" };
                var engineA = new BoostEngine(new SnapshotEngine(isolation.SnapshotsDirectory), new IOptimizer[] { optApplied, optDisabled }, Array.Empty<ISystemAudit>(), brokerClient);
                var sumA = await engineA.BoostAsync("System Tweaks", "System", PerformanceProfileType.Gaming, scopeFilter: OptimizationScope.Persistent);
                Assert.Equal(0, optDisabled.PrepareCalls);
                Assert.Contains(sumA.Snapshot!.SkippedOptimizations, s => s.ReasonKey == "Opt_DisabledInSettings");

                var opt1 = new FakeBatchOptimizer { Id = "Opt1" };
                var opt2 = new FakeBatchOptimizer { Id = "Opt2", ShouldFailFinalize = true };
                var engineB = new BoostEngine(new SnapshotEngine(isolation.SnapshotsDirectory), new IOptimizer[] { opt1, opt2 }, Array.Empty<ISystemAudit>(), brokerClient);
                var sumB = await engineB.BoostAsync("System Tweaks", "System", PerformanceProfileType.Gaming, scopeFilter: OptimizationScope.Persistent);
                Assert.True(sumB.FailedCount > 0);
                Assert.Equal("Old", opt1.Value);
                Assert.True(sumB.Snapshot!.IsRestored);
            }
            finally { ConfigurationManager.Current.EnableGameModeOptimization = prevGameMode; }
        }

        [Fact]
        public void ChangeHistoryService_SurvivesCorruptBackupFiles_AndPresetService_SurvivesNullGameTemplates()
        {
            using var isolation = new TestDataIsolation("corrupt-ledger-preset");
            Directory.CreateDirectory(isolation.ManagementBackupsDirectory);
            foreach (string name in new[] { "services.json", "startup.json", "debloat-history.json", "restore-points.json" })
                File.WriteAllText(Path.Combine(isolation.ManagementBackupsDirectory, name), "{corrupt-json");

            var history = new ChangeHistoryService(new SnapshotEngine(isolation.SnapshotsDirectory)).GetUnifiedHistory();
            Assert.NotNull(history);

            string nullListPreset = Path.Combine(isolation.RootDirectory, "null-list.veloce-preset.json");
            File.WriteAllText(nullListPreset, """{"SchemaVersion":1,"GameTemplates":null}""");
            var preview1 = PresetService.PreviewImport(nullListPreset, new AppConfig(), Array.Empty<GameProfile>());
            Assert.NotNull(preview1);
            Assert.Equal(0, preview1.MatchedGamesCount);

            string nullItemPreset = Path.Combine(isolation.RootDirectory, "null-item.veloce-preset.json");
            File.WriteAllText(nullItemPreset, """{"SchemaVersion":1,"GameTemplates":[null]}""");
            var preview2 = PresetService.PreviewImport(nullItemPreset, new AppConfig(), Array.Empty<GameProfile>());
            Assert.NotNull(preview2);
            Assert.Empty(preview2.Package.GameTemplates);
        }

        [Fact]
        public async Task MainViewModel_CurrentPowerPlan_NotifiesDisplay_AndSessionBoostDoesNotHangOnException()
        {
            Task test = Task.CompletedTask;
            await WpfTestHost.RunAsync(() => { test = VerifyPowerPlanNotifyAndSessionBoostExceptionAsync(); });
            await test.WaitAsync(TimeSpan.FromSeconds(15));
        }

        private static async Task VerifyPowerPlanNotifyAndSessionBoostExceptionAsync()
        {
            using var isolation = new TestDataIsolation("vm-plan-session-ex");
            var throwingSnapshots = new ThrowingCreateSnapshotEngine(isolation.SnapshotsDirectory);
            var vm = new MainViewModel(throwingSnapshots, new BoostEngine(throwingSnapshots, Array.Empty<IOptimizer>()));

            var changedProps = new List<string>();
            vm.PropertyChanged += (_, e) => { if (e.PropertyName != null) changedProps.Add(e.PropertyName); };
            vm.CurrentPowerPlan = "High Performance";
            Assert.Contains(nameof(MainViewModel.CurrentPowerPlanDisplay), changedProps);

            bool previousSafeMode = Veloce.App.App.IsSafeMode;
            try
            {
                Veloce.App.App.IsSafeMode = false;
                var profile = new GameProfile { Name = "CrashGame", ProcessName = "crash", ProfileType = PerformanceProfileType.Gaming };
                var result = await vm.RunSessionBoostForProfileAsync(profile).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Null(result);
            }
            finally { Veloce.App.App.IsSafeMode = previousSafeMode; }
        }
    }
}
