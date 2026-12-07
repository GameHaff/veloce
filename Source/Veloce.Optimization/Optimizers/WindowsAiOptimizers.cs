using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.SystemInfo;

namespace Veloce.Optimization.Optimizers
{
    public sealed class WindowsCopilotOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
    {
        internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot";
        internal const string ValueName = "TurnOffWindowsCopilot";

        public string Id => "WindowsCopilot";
        public string Name => LocalizationManager.Instance["Opt_WindowsCopilot"];
        public string Description => LocalizationManager.Instance["Opt_WindowsCopilot_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "Ai";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => $@"HKLM\{RegistryPath}\{ValueName} (REG_DWORD)";
        public string TargetValueDisplay => "1 (Copilot Disabled by Policy)";

        public bool IsSupported() => WindowsVersionInfo.IsWindows11_22H2OrLater;

        public Task<string> QueryCurrentValueAsync()
        {
            if (!IsSupported()) return Task.FromResult("Windows 11 22H2+ Required");
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                return Task.FromResult(val == "1" ? "Copilot: Disabled (Policy)" : "Copilot: Default / Enabled");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            if (!IsSupported())
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Windows 11 22H2+ Required"));
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                if (val == "1")
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, "Disabled (1)", "1"));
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

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (!IsSupported())
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Unsupported,
                    Message = "Windows Copilot policy requires Windows 11 22H2+."
                });
            }

            return RegistryDwordChange.ApplyAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName, 1);
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
            RegistryDwordChange.RestoreAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName);

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            if (!IsSupported()) return Array.Empty<PreparedBrokerChange>();
            var change = RegistryDwordChange.PrepareHklmApply(this, snapshot, RegistryPath, ValueName, 1);
            return change == null ? Array.Empty<PreparedBrokerChange>() : new[] { change };
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults)
        {
            return RegistryDwordChange.FinalizeHklmBatchApply(
                this,
                prepared.Select(p => (RegistryPath, ValueName, p)).ToArray(),
                actionResults);
        }
    }

    public sealed class WindowsRecallOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
    {
        internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI";
        internal const string ValueName = "DisableAIDataAnalysis";

        public string Id => "WindowsRecall";
        public string Name => LocalizationManager.Instance["Opt_WindowsRecall"];
        public string Description => LocalizationManager.Instance["Opt_WindowsRecall_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "Ai";
        public bool RequiresElevation => true;
        public bool RequiresReboot => true;
        public string TechnicalTarget => $@"HKLM\{RegistryPath}\{ValueName} (REG_DWORD)";
        public string TargetValueDisplay => "1 (Recall Snapshots Disabled)";

        public bool IsSupported() => WindowsVersionInfo.IsWindows11_24H2OrLater;

        public Task<string> QueryCurrentValueAsync()
        {
            if (!IsSupported()) return Task.FromResult("Windows 11 24H2+ Required");
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                return Task.FromResult(val == "1" ? "Recall: Disabled (Policy)" : "Recall: Default");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            if (!IsSupported())
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Windows 11 24H2+ Required"));
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                if (val == "1")
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, "Disabled (1)", "1"));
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

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (!IsSupported())
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Unsupported,
                    Message = "Windows Recall policy requires Windows 11 24H2 (Build 26100)+."
                });
            }

            return RegistryDwordChange.ApplyAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName, 1);
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
            RegistryDwordChange.RestoreAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName);

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            if (!IsSupported()) return Array.Empty<PreparedBrokerChange>();
            var change = RegistryDwordChange.PrepareHklmApply(this, snapshot, RegistryPath, ValueName, 1);
            return change == null ? Array.Empty<PreparedBrokerChange>() : new[] { change };
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults)
        {
            return RegistryDwordChange.FinalizeHklmBatchApply(
                this,
                prepared.Select(p => (RegistryPath, ValueName, p)).ToArray(),
                actionResults);
        }
    }

    public sealed class WindowsWidgetsOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
    {
        internal const string RegistryPath = @"SOFTWARE\Policies\Microsoft\Dsh";
        internal const string ValueName = "AllowNewsAndInterests";

        public string Id => "WindowsWidgets";
        public string Name => LocalizationManager.Instance["Opt_WindowsWidgets"];
        public string Description => LocalizationManager.Instance["Opt_WindowsWidgets_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "Ai";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => $@"HKLM\{RegistryPath}\{ValueName} (REG_DWORD)";
        public string TargetValueDisplay => "0 (Widgets Feed Disabled)";

        public bool IsSupported() => WindowsVersionInfo.IsWindows11;

        public Task<string> QueryCurrentValueAsync()
        {
            if (!IsSupported()) return Task.FromResult("Windows 11 Required");
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                return Task.FromResult(val == "0" ? "Widgets: Disabled (Policy)" : "Widgets: Default / Enabled");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            if (!IsSupported())
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Windows 11 Required"));
            try
            {
                string val = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
                if (val == "0")
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, "Disabled (0)", "0"));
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

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (!IsSupported())
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Unsupported,
                    Message = "Windows Widgets policy control requires Windows 11."
                });
            }

            return RegistryDwordChange.ApplyAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName, 0);
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
            RegistryDwordChange.RestoreAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName);

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            if (!IsSupported()) return Array.Empty<PreparedBrokerChange>();
            var change = RegistryDwordChange.PrepareHklmApply(this, snapshot, RegistryPath, ValueName, 0);
            return change == null ? Array.Empty<PreparedBrokerChange>() : new[] { change };
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults)
        {
            return RegistryDwordChange.FinalizeHklmBatchApply(
                this,
                prepared.Select(p => (RegistryPath, ValueName, p)).ToArray(),
                actionResults);
        }
    }

    public sealed class BuiltInAppAiOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
    {
        private static readonly (string Path, string ValueName, int Desired)[] PolicyTargets =
        {
            (@"SOFTWARE\Policies\Microsoft\WindowsNotepad", "DisableAIFeatures", 1),
            (@"SOFTWARE\Policies\Microsoft\Paint", "DisableCocreator", 1),
            (@"SOFTWARE\Policies\Microsoft\Paint", "DisableImageCreator", 1),
            (@"SOFTWARE\Policies\Microsoft\Paint", "DisableGenerativeFill", 1)
        };

        public string Id => "BuiltInAppAi";
        public string Name => LocalizationManager.Instance["Opt_BuiltInAppAi"];
        public string Description => LocalizationManager.Instance["Opt_BuiltInAppAi_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "Ai";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => @"HKLM\SOFTWARE\Policies\Microsoft\{WindowsNotepad, Paint}\Disable* (REG_DWORD = 1)";
        public string TargetValueDisplay => "1 (Notepad / Paint AI Disabled)";

        public bool IsSupported() => WindowsVersionInfo.IsWindows11_22H2OrLater;

        internal static bool IsOptionalAiFabricServicePresent()
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                return ServiceController.GetServices().Any(s =>
                {
                    using (s)
                    {
                        return string.Equals(s.ServiceName, "AIFabricSvc", StringComparison.OrdinalIgnoreCase);
                    }
                });
            }
            catch
            {
                return false;
            }
        }

        public Task<string> QueryCurrentValueAsync()
        {
            if (!IsSupported()) return Task.FromResult("Windows 11 22H2+ Required");
            try
            {
                int disabledCount = PolicyTargets.Count(t =>
                    RegistryDwordChange.Read(Registry.LocalMachine, t.Path, t.ValueName) == t.Desired.ToString());
                return Task.FromResult($"{disabledCount}/{PolicyTargets.Length} AI Policies Active");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            if (!IsSupported())
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Windows 11 22H2+ Required"));
            try
            {
                var values = PolicyTargets.Select(t => RegistryDwordChange.Read(Registry.LocalMachine, t.Path, t.ValueName)).ToArray();
                int activeCount = values.Count(v => v == "1");
                if (activeCount == PolicyTargets.Length)
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, "All Disabled (4/4)", "4/4"));
                if (values.All(string.IsNullOrEmpty))
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, "Default (Unset)", "0/4"));
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Custom, $"Partial ({activeCount}/4)", $"{activeCount}/4"));
            }
            catch
            {
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
            }
        }

        public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (!IsSupported())
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Unsupported,
                    Message = "Built-in app AI policies require Windows 11 22H2+."
                };
            }

            var prepared = PrepareApplyBatch(snapshot, profile);
            if (prepared.Count == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "Notepad and Paint AI policies are already disabled."
                };
            }

            if (PowerBrokerClient.IsElevated())
            {
                foreach (var p in prepared)
                {
                    var target = PolicyTargets.First(t => t.ValueName == p.SnapshotItem.TargetName);
                    using var key = Registry.LocalMachine.CreateSubKey(target.Path, writable: true)
                        ?? throw new InvalidOperationException($"Registry key '{target.Path}' is unavailable.");
                    key.SetValue(target.ValueName, target.Desired, RegistryValueKind.DWord);
                }

                return FinalizeBatchApply(snapshot, prepared, Array.Empty<PowerBrokerActionResult>());
            }

            var client = new PowerBrokerClient();
            var brokerResult = await client.ExecuteBatchAsync(prepared.Select(p => p.Action).ToArray()).ConfigureAwait(false);
            return FinalizeBatchApply(snapshot, prepared, brokerResult.ActionResults);
        }

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            if (!IsSupported()) return Array.Empty<PreparedBrokerChange>();

            var list = new List<PreparedBrokerChange>();
            foreach (var (path, valueName, desired) in PolicyTargets)
            {
                var change = RegistryDwordChange.PrepareHklmApply(this, snapshot, path, valueName, desired);
                if (change != null) list.Add(change);
            }
            return list;
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults)
        {
            var tuples = new List<(string, string, PreparedBrokerChange)>(prepared.Count);
            foreach (var change in prepared)
            {
                var target = PolicyTargets.First(t =>
                    string.Equals(t.ValueName, change.SnapshotItem.TargetName, StringComparison.OrdinalIgnoreCase));
                tuples.Add((target.Path, target.ValueName, change));
            }
            return RegistryDwordChange.FinalizeHklmBatchApply(this, tuples, actionResults);
        }

        public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            var match = PolicyTargets.FirstOrDefault(t =>
                string.Equals(t.ValueName, item.TargetName, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(match.Path))
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = $"Unknown BuiltInAppAi target '{item.TargetName}'."
                });
            }

            return RegistryDwordChange.RestoreItemAsync(this, snapshot, Registry.LocalMachine, match.Path, match.ValueName, item);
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
                    Message = "No built-in app AI policies require restoration."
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
                Message = anySuccess ? "Restored Notepad/Paint AI policies." : "Original AI policy values already present."
            };
        }
    }
}
