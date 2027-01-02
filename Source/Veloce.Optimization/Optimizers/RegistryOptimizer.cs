using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;

namespace Veloce.Optimization.Optimizers;

public class RegistryOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
{
    internal const string RegistryPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    internal const string ValueName = "SystemResponsiveness";

    public string Id => "Registry";
    public string Name => LocalizationManager.Instance["Opt_Registry"];
    public string Description => LocalizationManager.Instance["Opt_Registry_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Advanced;
    public OptimizationScope Scope => OptimizationScope.Persistent;
    public string CategoryKey => "Gaming";
    public bool RequiresElevation => true;
    public bool RequiresReboot => false;
    public string TechnicalTarget => $@"HKLM\{RegistryPath}\{ValueName} (REG_DWORD)";
    public string TargetValueDisplay => "0 (100% Foreground Multimedia Priority)";
    public bool IsSupported() => true;

    public Task<string> QueryCurrentValueAsync() => RegistryDwordChange.QueryTextAsync(true, "", () =>
    { using var key = Registry.LocalMachine.OpenSubKey(RegistryPath); return $"SystemResponsiveness: {key?.GetValue(ValueName) ?? "Default (20)"}"; }, "Default (20)");

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        try
        {
            string raw = RegistryDwordChange.Read(Registry.LocalMachine, RegistryPath, ValueName);
            return Task.FromResult(raw == "0" ? new OptimizerLiveState(OptimizerLiveStatus.Optimized, "SystemResponsiveness: 0", "0")
                : string.IsNullOrEmpty(raw) || raw == "20" ? new OptimizerLiveState(OptimizerLiveStatus.Default, $"SystemResponsiveness: {(string.IsNullOrEmpty(raw) ? "Default (20)" : raw)}", raw)
                : new OptimizerLiveState(OptimizerLiveStatus.Custom, $"SystemResponsiveness: {raw}", raw));
        }
        catch { return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown")); }
    }

    public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null) =>
        RegistryDwordChange.ApplyAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName, 0);
    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) => RegistryDwordChange.RestoreAsync(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName);
    public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile) => RegistryDwordChange.PrepareSingleHklm(this, true, snapshot, RegistryPath, ValueName, 0);
    public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared, IReadOnlyList<PowerBrokerActionResult> actionResults) => RegistryDwordChange.FinalizeSingleHklm(this, RegistryPath, ValueName, prepared, actionResults);
}
