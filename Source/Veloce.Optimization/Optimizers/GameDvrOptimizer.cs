using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers;

public class GameDvrOptimizer : IOptimizer
{
    internal const string GameConfigStorePath = @"System\GameConfigStore";
    internal const string GameDvrEnabledValue = "GameDVR_Enabled";
    internal const string GameDvrPolicyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    internal const string AppCaptureEnabledValue = "AppCaptureEnabled";

    public string Id => "GameDvr";
    public string Name => LocalizationManager.Instance["Opt_GameDvr"];
    public string Description => LocalizationManager.Instance["Opt_GameDvr_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Persistent;
    public string CategoryKey => "Gaming";
    public bool RequiresElevation => false;
    public bool RequiresReboot => false;
    public string TechnicalTarget => $@"HKCU\{GameConfigStorePath}\{GameDvrEnabledValue}, HKCU\{GameDvrPolicyPath}\{AppCaptureEnabledValue} (REG_DWORD)";
    public string TargetValueDisplay => "0 (Game DVR Disabled)";
    public bool IsSupported() => true;

    private static (string Dvr, string Cap) ReadState() => (
        RegistryDwordChange.Read(Registry.CurrentUser, GameConfigStorePath, GameDvrEnabledValue),
        RegistryDwordChange.Read(Registry.CurrentUser, GameDvrPolicyPath, AppCaptureEnabledValue));

    public Task<string> QueryCurrentValueAsync() => RegistryDwordChange.QueryTextAsync(true, "", () =>
    {
        var (dvr, cap) = ReadState();
        return dvr == "0" && cap == "0" ? "Game DVR: OFF (Disabled)" : $"Game DVR: {(dvr == "0" ? "0" : "Default/1")}, AppCapture: {(cap == "0" ? "0" : "Default/1")}";
    });

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        try
        {
            var (dvr, cap) = ReadState();
            return Task.FromResult(dvr == "0" && cap == "0"
                ? new OptimizerLiveState(OptimizerLiveStatus.Optimized, "Game DVR: OFF", "0,0")
                : (string.IsNullOrEmpty(dvr) || dvr == "1") && (string.IsNullOrEmpty(cap) || cap == "1")
                    ? new OptimizerLiveState(OptimizerLiveStatus.Default, "Game DVR: ON (Default)", $"{dvr},{cap}")
                    : new OptimizerLiveState(OptimizerLiveStatus.Custom, $"GameDVR={dvr}, AppCapture={cap}", $"{dvr},{cap}"));
        }
        catch { return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown")); }
    }

    public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        var r1 = RegistryDwordChange.Apply(this, snapshot, Registry.CurrentUser, GameConfigStorePath, GameDvrEnabledValue, 0);
        if (r1.Status == OptimizerStatus.Failed) return Task.FromResult(r1);
        var r2 = RegistryDwordChange.Apply(this, snapshot, Registry.CurrentUser, GameDvrPolicyPath, AppCaptureEnabledValue, 0);
        if (r2.Status == OptimizerStatus.Failed) return Task.FromResult(r2);
        return Task.FromResult(r1.Status == OptimizerStatus.Skipped && r2.Status == OptimizerStatus.Skipped
            ? RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Game DVR background recording is already disabled.")
            : RegistryDwordChange.Result(this, OptimizerStatus.Success, "Disabled Xbox Game DVR background capture safely.", before: $"{r1.BeforeValue ?? "-"}/{r2.BeforeValue ?? "-"}", target: "0/0", actual: "0/0"));
    }

    public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item) =>
        string.Equals(item.TargetName, GameDvrEnabledValue, StringComparison.OrdinalIgnoreCase)
            ? RegistryDwordChange.RestoreItemAsync(this, snapshot, Registry.CurrentUser, GameConfigStorePath, GameDvrEnabledValue, item)
            : string.Equals(item.TargetName, AppCaptureEnabledValue, StringComparison.OrdinalIgnoreCase)
                ? RegistryDwordChange.RestoreItemAsync(this, snapshot, Registry.CurrentUser, GameDvrPolicyPath, AppCaptureEnabledValue, item)
                : Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, $"Unknown GameDVR snapshot target '{item.TargetName}'."));

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
        RegistryDwordChange.RestoreMatchingItemsAsync(this, snapshot, i => RestoreItemAsync(snapshot, i),
            "No Game DVR changes require restoration.", "Restored Game DVR registry settings.", "Original Game DVR settings already present.");
}
