using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Optimization.Optimizers
{
    public sealed class WindowsUpdateDriverPolicyOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
    {
        internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        internal const string ValueName = "ExcludeWUDriversInQualityUpdate";

        public string Id => "WindowsUpdateDriverPolicy";
        public string Name => LocalizationManager.Instance["Opt_WindowsUpdateDriverPolicy"];
        public string Description => LocalizationManager.Instance["Opt_WindowsUpdateDriverPolicy_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "UpdateTelemetry";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => $@"HKLM\{RegistryPath}\{ValueName} (REG_DWORD)";
        public string TargetValueDisplay => "1 (Exclude GPU Drivers via WU)";

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                return Task.FromResult(val == "1" ? "Driver Updates Excluded (1)" : "Default (Included)");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                if (val == "1")
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, "Excluded (1)", "1"));
                return Task.FromResult(new OptimizerLiveState(
                    string.IsNullOrEmpty(val) ? OptimizerLiveStatus.Default : OptimizerLiveStatus.Custom,
                    string.IsNullOrEmpty(val) ? "Default (Unset)" : val,
                    val));
            }
            catch
            {
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
            }
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null) =>
            RegistryDwordChange.ApplyAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName, 1);

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
            RegistryDwordChange.RestoreAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName);

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            var change = RegistryDwordChange.PrepareHklmApply(this, snapshot, RegistryPath, ValueName, 1);
            return change == null ? Array.Empty<PreparedBrokerChange>() : new[] { change };
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults) =>
            RegistryDwordChange.FinalizeHklmBatchApply(
                this,
                prepared.Select(p => (RegistryPath, ValueName, p)).ToArray(),
                actionResults);
    }

    public sealed class WindowsUpdateNoAutoRebootOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
    {
        internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
        internal const string ValueName = "NoAutoRebootWithLoggedOnUsers";

        public string Id => "WindowsUpdateNoAutoReboot";
        public string Name => LocalizationManager.Instance["Opt_WindowsUpdateNoAutoReboot"];
        public string Description => LocalizationManager.Instance["Opt_WindowsUpdateNoAutoReboot_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "UpdateTelemetry";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => $@"HKLM\{RegistryPath}\{ValueName} (REG_DWORD)";
        public string TargetValueDisplay => "1 (No Auto-Reboot While Logged On)";

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                return Task.FromResult(val == "1" ? "Auto-Reboot Prevented (1)" : "Default");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                if (val == "1")
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, "Protected (1)", "1"));
                return Task.FromResult(new OptimizerLiveState(
                    string.IsNullOrEmpty(val) ? OptimizerLiveStatus.Default : OptimizerLiveStatus.Custom,
                    string.IsNullOrEmpty(val) ? "Default (Unset)" : val,
                    val));
            }
            catch
            {
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
            }
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null) =>
            RegistryDwordChange.ApplyAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName, 1);

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
            RegistryDwordChange.RestoreAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName);

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            var change = RegistryDwordChange.PrepareHklmApply(this, snapshot, RegistryPath, ValueName, 1);
            return change == null ? Array.Empty<PreparedBrokerChange>() : new[] { change };
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults) =>
            RegistryDwordChange.FinalizeHklmBatchApply(
                this,
                prepared.Select(p => (RegistryPath, ValueName, p)).ToArray(),
                actionResults);
    }

    public sealed class OsTelemetryPolicyOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
    {
        internal const string DataCollectionPath = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection";
        internal const string AllowTelemetryValue = "AllowTelemetry";
        internal const int MinimumSupportedTelemetryLevel = 1; // Never set 0.

        internal const string ContentDeliveryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
        internal static readonly string[] ContentDeliveryFlags =
        {
            "SubscribedContent-338388Enabled",
            "SubscribedContent-338389Enabled",
            "SubscribedContent-353694Enabled",
            "SubscribedContent-353696Enabled",
            "RotatingLockScreenOverlayEnabled",
            "SystemPaneSuggestionsEnabled"
        };

        public string Id => "OsTelemetryPolicy";
        public string Name => LocalizationManager.Instance["Opt_OsTelemetryPolicy"];
        public string Description => LocalizationManager.Instance["Opt_OsTelemetryPolicy_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "UpdateTelemetry";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => $@"HKLM\{DataCollectionPath}\{AllowTelemetryValue}=1 + HKCU\...\ContentDeliveryManager (6 flags=0)";
        public string TargetValueDisplay => "AllowTelemetry=1 (Min Supported) & Suggestions=0";

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                string tel = RegistryDwordChange.Read(Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue);
                int offFlags = ContentDeliveryFlags.Count(flag =>
                    RegistryDwordChange.Read(Registry.CurrentUser, ContentDeliveryPath, flag) == "0");
                return Task.FromResult($"AllowTelemetry: {(string.IsNullOrEmpty(tel) ? "Default" : tel)}, Ads/Tips Off: {offFlags}/{ContentDeliveryFlags.Length}");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            try
            {
                string tel = RegistryDwordChange.Read(Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue);
                int offFlags = ContentDeliveryFlags.Count(flag =>
                    RegistryDwordChange.Read(Registry.CurrentUser, ContentDeliveryPath, flag) == "0");
                if (tel == "1" && offFlags == ContentDeliveryFlags.Length)
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, $"AllowTelemetry=1 · {offFlags}/6 Off", "1,6/6"));
                if (string.IsNullOrEmpty(tel) && offFlags == 0)
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, "Default", "Default"));
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Custom, $"Tel={(string.IsNullOrEmpty(tel) ? "Default" : tel)} · {offFlags}/6", $"{tel},{offFlags}"));
            }
            catch
            {
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
            }
        }

        public bool HasPendingLocalChanges()
        {
            try
            {
                return ContentDeliveryFlags.Any(flag =>
                    RegistryDwordChange.Read(Registry.CurrentUser, ContentDeliveryPath, flag) != "0");
            }
            catch
            {
                return false;
            }
        }

        public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var hklmResult = await RegistryDwordChange.ApplyAsync(
                this, snapshot, Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue, MinimumSupportedTelemetryLevel).ConfigureAwait(false);
            if (hklmResult.Status == OptimizerStatus.Failed)
                return hklmResult;

            var hkcuResults = ApplyContentDeliveryFlags(snapshot);
            if (hkcuResults.FirstOrDefault(r => r.Status == OptimizerStatus.Failed) is { } failed)
                return failed;

            bool anyApplied = hklmResult.Status == OptimizerStatus.Success ||
                              hkcuResults.Any(r => r.Status == OptimizerStatus.Success);

            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = anyApplied ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                BeforeValue = hklmResult.BeforeValue,
                TargetValue = "AllowTelemetry=1, Ads/Tips=0",
                ActualValue = "AllowTelemetry=1, Ads/Tips=0",
                Message = anyApplied
                    ? "Applied OS minimal diagnostic policy (1) and disabled consumer suggestions."
                    : "OS telemetry and suggestion settings already match the target."
            };
        }

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            var change = RegistryDwordChange.PrepareHklmApply(
                this, snapshot, DataCollectionPath, AllowTelemetryValue, MinimumSupportedTelemetryLevel);
            return change == null ? Array.Empty<PreparedBrokerChange>() : new[] { change };
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults)
        {
            OptimizationResult hklmResult = prepared.Count > 0
                ? RegistryDwordChange.FinalizeHklmBatchApply(
                    this,
                    prepared.Select(p => (DataCollectionPath, AllowTelemetryValue, p)).ToArray(),
                    actionResults)
                : new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped };

            if (hklmResult.Status == OptimizerStatus.Failed)
                return hklmResult;

            var hkcuResults = ApplyContentDeliveryFlags(snapshot);
            if (hkcuResults.FirstOrDefault(r => r.Status == OptimizerStatus.Failed) is { } failed)
                return failed;

            bool anyApplied = hklmResult.Status == OptimizerStatus.Success ||
                              hkcuResults.Any(r => r.Status == OptimizerStatus.Success);

            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = anyApplied ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                Message = anyApplied
                    ? "Applied OS minimal diagnostic policy (1) and disabled consumer suggestions."
                    : "OS telemetry and suggestion settings already match the target."
            };
        }

        private List<OptimizationResult> ApplyContentDeliveryFlags(SnapshotRecord snapshot)
        {
            var results = new List<OptimizationResult>(ContentDeliveryFlags.Length);
            foreach (string flag in ContentDeliveryFlags)
            {
                var r = RegistryDwordChange.Apply(this, snapshot, Registry.CurrentUser, ContentDeliveryPath, flag, 0);
                results.Add(r);
                if (r.Status == OptimizerStatus.Failed) break;
            }
            return results;
        }

        public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            if (string.Equals(item.TargetName, AllowTelemetryValue, StringComparison.OrdinalIgnoreCase))
            {
                return RegistryDwordChange.RestoreItemAsync(
                    this, snapshot, Registry.LocalMachine, DataCollectionPath, AllowTelemetryValue, item);
            }

            string? matchedFlag = ContentDeliveryFlags.FirstOrDefault(f =>
                string.Equals(f, item.TargetName, StringComparison.OrdinalIgnoreCase));
            if (matchedFlag != null)
            {
                return RegistryDwordChange.RestoreItemAsync(
                    this, snapshot, Registry.CurrentUser, ContentDeliveryPath, matchedFlag, item);
            }

            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Failed,
                Message = $"Unknown telemetry snapshot target '{item.TargetName}'."
            });
        }

        public async Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var items = snapshot.Items.Where(i => i.Category == Id && i.NeedsRestore).ToArray();
            if (items.Length == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No telemetry changes require restoration."
                };
            }

            bool anySuccess = false;
            bool allSatisfied = true;
            foreach (var item in items)
            {
                var res = await RestoreItemAsync(snapshot, item).ConfigureAwait(false);
                if (res.Status == OptimizerStatus.Failed) return res;
                if (res.Status == OptimizerStatus.Success) anySuccess = true;
                if (!res.RestoreAlreadySatisfied) allSatisfied = false;
            }

            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = anySuccess ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                RestoreAlreadySatisfied = !anySuccess && allSatisfied,
                Message = anySuccess ? "Restored OS telemetry and suggestion policies." : "Original telemetry settings already present."
            };
        }
    }

    internal sealed record NvidiaTelemetryHostTargets(
        bool ServiceExists,
        string ServiceStartType,
        string ServiceStatus,
        IReadOnlyList<(string Path, bool Enabled, string Xml)> Tasks);

    internal interface INvidiaTelemetryBackend
    {
        NvidiaTelemetryHostTargets InspectHost();
        PowerBrokerActionResult ExecuteAction(PowerBrokerActionItem action);
    }

    internal sealed class WindowsNvidiaTelemetryBackend : INvidiaTelemetryBackend
    {
        public NvidiaTelemetryHostTargets InspectHost()
        {
            if (!OperatingSystem.IsWindows())
                return new NvidiaTelemetryHostTargets(false, string.Empty, string.Empty, Array.Empty<(string, bool, string)>());

            bool serviceExists = false;
            string serviceStartType = string.Empty;
            string serviceStatus = string.Empty;

            try
            {
                using var svc = ServiceController.GetServices().FirstOrDefault(s =>
                    string.Equals(s.ServiceName, "NvTelemetryContainer", StringComparison.OrdinalIgnoreCase));
                if (svc != null)
                {
                    serviceExists = true;
                    serviceStatus = svc.Status.ToString();
                    serviceStartType = ElevatedActionExecutor.ReadServiceStartType("NvTelemetryContainer");
                }
            }
            catch { }

            var tasks = new List<(string Path, bool Enabled, string Xml)>();
            try
            {
                Type? serviceType = Type.GetTypeFromProgID("Schedule.Service");
                if (serviceType != null)
                {
                    dynamic scheduler = Activator.CreateInstance(serviceType)!;
                    try
                    {
                        scheduler.Connect();
                        CollectNvidiaTasks(scheduler.GetFolder("\\"), tasks);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(scheduler);
                    }
                }
            }
            catch { }

            return new NvidiaTelemetryHostTargets(serviceExists, serviceStartType, serviceStatus, tasks);
        }

        private static void CollectNvidiaTasks(dynamic folder, List<(string Path, bool Enabled, string Xml)> result)
        {
            try
            {
                dynamic tasks = folder.GetTasks(0);
                try
                {
                    for (int i = 1; i <= (int)tasks.Count; i++)
                    {
                        dynamic task = tasks.Item(i);
                        try
                        {
                            string path = task.Path;
                            if (!path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
                            {
                                string leaf = path[(path.LastIndexOf('\\') + 1)..];
                                if (leaf.StartsWith("NvTmRep_", StringComparison.OrdinalIgnoreCase) ||
                                    leaf.StartsWith("NvTmMon_", StringComparison.OrdinalIgnoreCase))
                                {
                                    result.Add((path, (bool)task.Enabled, (string)task.Xml));
                                }
                            }
                        }
                        finally { Marshal.ReleaseComObject(task); }
                    }
                }
                finally { Marshal.ReleaseComObject(tasks); }

                dynamic folders = folder.GetFolders(0);
                try
                {
                    for (int i = 1; i <= (int)folders.Count; i++)
                        CollectNvidiaTasks(folders.Item(i), result);
                }
                finally { Marshal.ReleaseComObject(folders); }
            }
            finally { Marshal.ReleaseComObject(folder); }
        }

        public PowerBrokerActionResult ExecuteAction(PowerBrokerActionItem action)
        {
            if (PowerBrokerClient.IsElevated())
            {
                return ElevatedActionExecutor.ExecuteAction(0, action, rel =>
                {
                    string p = Path.Combine(VeloceDataPaths.GetBaseDirectory(), rel.Replace('/', Path.DirectorySeparatorChar));
                    return File.Exists(p) ? File.ReadAllText(p) : null;
                });
            }

            var client = new PowerBrokerClient();
            var result = client.ExecuteBatchAsync(new[] { action }).GetAwaiter().GetResult();
            return result.ActionResults.FirstOrDefault() ?? new PowerBrokerActionResult
            {
                Outcome = result.Outcome,
                Message = result.Message
            };
        }
    }

    public sealed class NvidiaTelemetryOptimizer : IOptimizer
    {
        private readonly INvidiaTelemetryBackend _backend;

        public NvidiaTelemetryOptimizer()
            : this(new WindowsNvidiaTelemetryBackend())
        {
        }

        internal NvidiaTelemetryOptimizer(INvidiaTelemetryBackend backend)
        {
            _backend = backend;
        }

        public string Id => "NvidiaTelemetry";
        public string Name => LocalizationManager.Instance["Opt_NvidiaTelemetry"];
        public string Description => LocalizationManager.Instance["Opt_NvidiaTelemetry_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "UpdateTelemetry";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => @"NvTelemetryContainer service (Manual) + \NvTmRep_* / \NvTmMon_* scheduled tasks";
        public string TargetValueDisplay => "NVIDIA Telemetry Service & Tasks Disabled";

        public bool IsSupported()
        {
            var targets = _backend.InspectHost();
            return targets.ServiceExists || targets.Tasks.Count > 0;
        }

        public Task<string> QueryCurrentValueAsync()
        {
            var targets = _backend.InspectHost();
            if (!targets.ServiceExists && targets.Tasks.Count == 0)
                return Task.FromResult("Not Installed");

            int enabledTasks = targets.Tasks.Count(t => t.Enabled);
            string svcDesc = targets.ServiceExists ? $"{targets.ServiceStartType}/{targets.ServiceStatus}" : "Absent";
            return Task.FromResult($"Service: {svcDesc} | Tasks Active: {enabledTasks}/{targets.Tasks.Count}");
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            var targets = _backend.InspectHost();
            if (!targets.ServiceExists && targets.Tasks.Count == 0)
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "NVIDIA Telemetry Absent"));

            bool svcOptimized = !targets.ServiceExists ||
                (string.Equals(targets.ServiceStartType, "Manual", StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(targets.ServiceStatus, "Stopped", StringComparison.OrdinalIgnoreCase));
            int enabledTasks = targets.Tasks.Count(t => t.Enabled);
            string display = targets.ServiceExists
                ? $"Svc={targets.ServiceStartType}/{targets.ServiceStatus}, Tasks={enabledTasks}/{targets.Tasks.Count}"
                : $"Tasks={enabledTasks}/{targets.Tasks.Count}";

            if (svcOptimized && enabledTasks == 0)
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, display, "Disabled"));

            return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, display, "Active"));
        }

        public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var targets = _backend.InspectHost();
            if (!targets.ServiceExists && targets.Tasks.Count == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Unsupported,
                    Message = "NVIDIA Telemetry service and scheduled tasks were not found."
                };
            }

            return await Task.Run(() =>
            {
                int changedCount = 0;

                if (targets.ServiceExists &&
                    (!string.Equals(targets.ServiceStartType, "Manual", StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(targets.ServiceStatus, "Stopped", StringComparison.OrdinalIgnoreCase)))
                {
                    string beforeSvc = $"{targets.ServiceStartType}/{targets.ServiceStatus}";
                    UpsertServiceBackup(new ServiceBackupRecord
                    {
                        ServiceName = "NvTelemetryContainer",
                        DisplayName = "NVIDIA Telemetry Container",
                        OriginalStartType = targets.ServiceStartType,
                        OriginalStatus = targets.ServiceStatus,
                        TargetStartType = "Manual",
                        TargetStatus = "Stopped",
                        IsPendingOrApplied = true,
                        ChangedAtUtc = DateTime.UtcNow
                    });

                    var item = snapshot.RecordPendingChange(new SnapshotItem
                    {
                        Category = Id,
                        TargetName = "Service:NvTelemetryContainer",
                        BeforeValue = beforeSvc,
                        TargetValue = "Manual/Stopped"
                    });

                    var action = new PowerBrokerActionItem
                    {
                        ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                        ServiceName = "NvTelemetryContainer",
                        TargetStartType = "Manual",
                        TargetStatus = "Stopped",
                        ExpectedCurrentStartType = targets.ServiceStartType,
                        ExpectedCurrentStatus = targets.ServiceStatus,
                        IsRestore = false
                    };

                    var execResult = _backend.ExecuteAction(action);
                    if (execResult.Outcome != PowerBrokerOutcome.Applied)
                    {
                        item.RecordObservedValue(beforeSvc, false);
                        return new OptimizationResult
                        {
                            OptimizerName = Name,
                            RiskLevel = RiskLevel,
                            Status = OptimizerStatus.Failed,
                            Message = execResult.Message
                        };
                    }

                    UpdateObservedServiceBackup("NvTelemetryContainer", "Manual", "Stopped");
                    item.RecordObservedValue("Manual/Stopped", true);
                    changedCount++;
                }

                foreach (var (taskPath, enabled, xml) in targets.Tasks.Where(t => t.Enabled))
                {
                    UpsertTaskBackupAndIntent(taskPath, enabled, xml, targetEnabled: false);
                    var item = snapshot.RecordPendingChange(new SnapshotItem
                    {
                        Category = Id,
                        TargetName = $"Task:{taskPath}",
                        BeforeValue = "Enabled",
                        TargetValue = "Disabled"
                    });

                    var action = new PowerBrokerActionItem
                    {
                        ActionType = PowerBrokerActionType.SetScheduledTaskState,
                        TaskPath = taskPath,
                        TargetEnabled = false,
                        IsRestore = false
                    };

                    var execResult = _backend.ExecuteAction(action);
                    ClearTaskIntent(taskPath);

                    if (execResult.Outcome != PowerBrokerOutcome.Applied)
                    {
                        item.RecordObservedValue("Enabled", false);
                        return new OptimizationResult
                        {
                            OptimizerName = Name,
                            RiskLevel = RiskLevel,
                            Status = OptimizerStatus.Failed,
                            Message = execResult.Message
                        };
                    }

                    item.RecordObservedValue("Disabled", true);
                    changedCount++;
                }

                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = changedCount > 0 ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                    Message = changedCount > 0
                        ? $"Reversibly disabled {changedCount} NVIDIA Telemetry target(s)."
                        : "NVIDIA Telemetry components are already disabled."
                };
            }).ConfigureAwait(false);
        }

        public async Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            if (!item.NeedsRestore)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No NVIDIA telemetry change requires restoration."
                };
            }

            var targets = _backend.InspectHost();
            if (string.Equals(item.TargetName, "Service:NvTelemetryContainer", StringComparison.OrdinalIgnoreCase))
            {
                if (!targets.ServiceExists)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        Message = "NvTelemetryContainer service is no longer present."
                    };
                }

                string[] beforeParts = item.BeforeValue.Split('/');
                if (beforeParts.Length != 2)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = "Corrupt NvTelemetryContainer snapshot value."
                    };
                }

                string current = $"{targets.ServiceStartType}/{targets.ServiceStatus}";
                if (string.Equals(current, item.BeforeValue, StringComparison.OrdinalIgnoreCase))
                {
                    RemoveServiceBackup("NvTelemetryContainer");
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        Message = "NvTelemetryContainer is already at its original state."
                    };
                }

                if (RestoreValueGuard.Check(this, item, current) is { } guarded)
                    return guarded;

                var action = new PowerBrokerActionItem
                {
                    ActionType = PowerBrokerActionType.SetServiceStateAndStartType,
                    ServiceName = "NvTelemetryContainer",
                    TargetStartType = beforeParts[0],
                    TargetStatus = beforeParts[1],
                    ExpectedCurrentStartType = targets.ServiceStartType,
                    ExpectedCurrentStatus = targets.ServiceStatus,
                    IsRestore = true
                };

                var res = _backend.ExecuteAction(action);
                if (res.Outcome != PowerBrokerOutcome.Applied)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = res.Message
                    };
                }

                RemoveServiceBackup("NvTelemetryContainer");
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Success,
                    Message = $"Restored NvTelemetryContainer to {item.BeforeValue}."
                };
            }

            if (item.TargetName.StartsWith("Task:", StringComparison.OrdinalIgnoreCase))
            {
                string taskPath = item.TargetName["Task:".Length..];
                var liveTask = targets.Tasks.FirstOrDefault(t => string.Equals(t.Path, taskPath, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(liveTask.Path))
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        Message = $"Task '{taskPath}' is no longer present."
                    };
                }

                string observed = liveTask.Enabled ? "Enabled" : "Disabled";
                if (string.Equals(observed, item.BeforeValue, StringComparison.OrdinalIgnoreCase))
                {
                    DeleteTaskBackup(taskPath);
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        Message = $"Task '{taskPath}' is already at its original state."
                    };
                }

                if (RestoreValueGuard.Check(this, item, observed) is { } guarded)
                    return guarded;

                bool origEnabled = string.Equals(item.BeforeValue, "Enabled", StringComparison.OrdinalIgnoreCase);
                var action = new PowerBrokerActionItem
                {
                    ActionType = PowerBrokerActionType.SetScheduledTaskState,
                    TaskPath = taskPath,
                    TargetEnabled = origEnabled,
                    IsRestore = true
                };

                var res = _backend.ExecuteAction(action);
                if (res.Outcome != PowerBrokerOutcome.Applied)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = res.Message
                    };
                }

                DeleteTaskBackup(taskPath);
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Success,
                    Message = $"Restored scheduled task '{taskPath}'."
                };
            }

            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Failed,
                Message = $"Unknown NVIDIA telemetry snapshot item '{item.TargetName}'."
            };
        }

        public async Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var items = snapshot.Items.Where(i => i.Category == Id && i.NeedsRestore).ToArray();
            if (items.Length == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No NVIDIA telemetry changes require restoration."
                };
            }

            bool anySuccess = false;
            bool allSatisfied = true;
            foreach (var item in items)
            {
                var res = await RestoreItemAsync(snapshot, item).ConfigureAwait(false);
                if (res.Status == OptimizerStatus.Failed) return res;
                if (res.Status == OptimizerStatus.Success) anySuccess = true;
                if (!res.RestoreAlreadySatisfied) allSatisfied = false;
            }

            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = anySuccess ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                RestoreAlreadySatisfied = !anySuccess && allSatisfied,
                Message = anySuccess ? "Restored NVIDIA telemetry targets." : "Original NVIDIA telemetry states already active."
            };
        }

        private static void UpsertServiceBackup(ServiceBackupRecord candidate)
        {
            string path = VeloceDataPaths.GetManagementBackupPath("services.json");
            var records = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(path) ?? new List<ServiceBackupRecord>();
            var existing = records.FirstOrDefault(r => string.Equals(r.ServiceName, candidate.ServiceName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.TargetStartType = candidate.TargetStartType;
                existing.TargetStatus = candidate.TargetStatus;
                existing.IsPendingOrApplied = true;
                existing.ChangedAtUtc = DateTime.UtcNow;
            }
            else
            {
                records.Add(candidate);
            }
            AtomicFileStore.WriteJsonAtomic(path, records);
        }

        private static void UpdateObservedServiceBackup(string serviceName, string observedStart, string observedStatus)
        {
            string path = VeloceDataPaths.GetManagementBackupPath("services.json");
            var records = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(path) ?? new List<ServiceBackupRecord>();
            var match = records.FirstOrDefault(r => string.Equals(r.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
            if (match == null) return;
            match.ObservedStartType = observedStart;
            match.ObservedStatus = observedStatus;
            AtomicFileStore.WriteJsonAtomic(path, records);
        }

        private static void RemoveServiceBackup(string serviceName)
        {
            string path = VeloceDataPaths.GetManagementBackupPath("services.json");
            if (!File.Exists(path)) return;
            var records = AtomicFileStore.ReadJsonOrDefault<List<ServiceBackupRecord>>(path) ?? new List<ServiceBackupRecord>();
            records.RemoveAll(r => string.Equals(r.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
            AtomicFileStore.WriteJsonAtomic(path, records);
        }

        private static string TaskBackupPath(string taskPath) => Path.Combine(
            VeloceDataPaths.TaskBackupsDirectory,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(taskPath.ToUpperInvariant()))) + ".json");

        private static void UpsertTaskBackupAndIntent(string taskPath, bool originalEnabled, string xml, bool targetEnabled)
        {
            string backupFile = TaskBackupPath(taskPath);
            if (!File.Exists(backupFile))
                AtomicFileStore.WriteJsonAtomic(backupFile, new TaskBackupRecord(taskPath, originalEnabled, xml));

            string intentPath = VeloceDataPaths.GetManagementBackupPath("task-intents.json");
            var intents = AtomicFileStore.ReadJsonOrDefault<List<TaskIntentRecord>>(intentPath) ?? new List<TaskIntentRecord>();
            intents.RemoveAll(i => string.Equals(i.Path, taskPath, StringComparison.OrdinalIgnoreCase));
            intents.Add(new TaskIntentRecord { Path = taskPath, TargetEnabled = targetEnabled, IsRestore = false, RequestedAtUtc = DateTime.UtcNow });
            AtomicFileStore.WriteJsonAtomic(intentPath, intents);
        }

        private static void ClearTaskIntent(string taskPath)
        {
            try
            {
                string intentPath = VeloceDataPaths.GetManagementBackupPath("task-intents.json");
                if (!File.Exists(intentPath)) return;
                var intents = AtomicFileStore.ReadJsonOrDefault<List<TaskIntentRecord>>(intentPath) ?? new List<TaskIntentRecord>();
                intents.RemoveAll(i => string.Equals(i.Path, taskPath, StringComparison.OrdinalIgnoreCase));
                AtomicFileStore.WriteJsonAtomic(intentPath, intents);
            }
            catch { }
        }

        private static void DeleteTaskBackup(string taskPath)
        {
            try
            {
                string backupFile = TaskBackupPath(taskPath);
                if (File.Exists(backupFile)) File.Delete(backupFile);
            }
            catch { }
        }
    }
}
