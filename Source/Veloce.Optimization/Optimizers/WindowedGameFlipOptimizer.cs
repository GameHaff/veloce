using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.SystemInfo;

namespace Veloce.Optimization.Optimizers;

internal interface IStringRegistryBackend
{
    string? ReadString(string path, string name);
    void WriteString(string path, string name, string value);
    void DeleteValue(string path, string name);
}

internal sealed class HkcuStringRegistryBackend : IStringRegistryBackend
{
    public string? ReadString(string path, string name) { using var key = Registry.CurrentUser.OpenSubKey(path, false); return key?.GetValue(name) as string; }
    public void WriteString(string path, string name, string value)
    { using var key = Registry.CurrentUser.CreateSubKey(path, writable: true) ?? throw new InvalidOperationException($"Registry key '{path}' is unavailable."); key.SetValue(name, value, RegistryValueKind.String); }
    public void DeleteValue(string path, string name) { using var key = Registry.CurrentUser.OpenSubKey(path, writable: true); key?.DeleteValue(name, throwOnMissingValue: false); }
}

public class WindowedGameFlipOptimizer : IOptimizer
{
    internal const string RegistryPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    internal const string ValueName = "DirectXUserGlobalSettings";
    internal const string TokenName = "SwapEffectUpgradeEnable";
    internal const string DesiredTokenValue = "1";

    private readonly IStringRegistryBackend _backend;
    public WindowedGameFlipOptimizer() : this(new HkcuStringRegistryBackend()) { }
    internal WindowedGameFlipOptimizer(IStringRegistryBackend backend) => _backend = backend;

    public string Id => "WindowedGameFlip";
    public string Name => LocalizationManager.Instance["Opt_WindowedGameFlip"];
    public string Description => LocalizationManager.Instance["Opt_WindowedGameFlip_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Persistent;
    public string CategoryKey => "Gaming";
    public bool RequiresElevation => false;
    public bool RequiresReboot => false;
    public string TechnicalTarget => $@"HKCU\{RegistryPath}\{ValueName} (REG_SZ · {TokenName}=1;)";
    public string TargetValueDisplay => $"{TokenName}=1";
    public bool IsSupported() => WindowsVersionInfo.IsWindows11_22H2OrLater;

    internal static bool TryGetToken(string? raw, string key, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        foreach (string seg in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = seg.IndexOf('=');
            if (eq > 0 && string.Equals(seg[..eq].Trim(), key, StringComparison.OrdinalIgnoreCase)) { value = seg[(eq + 1)..].Trim(); return true; }
        }
        return false;
    }

    internal static string SetToken(string? raw, string key, string value)
    {
        var tokens = new List<(string Key, string Value)>();
        bool replaced = false;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            foreach (string seg in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = seg.IndexOf('=');
                if (eq <= 0) continue;
                string k = seg[..eq].Trim(), v = seg[(eq + 1)..].Trim();
                if (!string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) tokens.Add((k, v));
                else if (!replaced) { tokens.Add((key, value)); replaced = true; }
            }
        }
        if (!replaced) tokens.Add((key, value));
        return tokens.Count == 0 ? string.Empty : string.Join(";", tokens.Select(t => $"{t.Key}={t.Value}")) + ";";
    }

    public Task<string> QueryCurrentValueAsync() => RegistryDwordChange.QueryTextAsync(IsSupported(), "Requires Windows 11 22H2+", () =>
    {
        string? raw = _backend.ReadString(RegistryPath, ValueName);
        return TryGetToken(raw, TokenName, out string tv) ? $"{TokenName}={tv}" : string.IsNullOrWhiteSpace(raw) ? "Default (Unset)" : raw;
    });

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        if (!IsSupported()) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Windows 11 22H2+ Required"));
        try
        {
            string? raw = _backend.ReadString(RegistryPath, ValueName);
            return Task.FromResult(TryGetToken(raw, TokenName, out string tv)
                ? new OptimizerLiveState(tv == DesiredTokenValue ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Custom, tv == DesiredTokenValue ? $"{TokenName}=1 (Enabled)" : $"{TokenName}={tv}", raw ?? string.Empty)
                : new OptimizerLiveState(OptimizerLiveStatus.Default, "Default (Disabled / Unset)", raw ?? string.Empty));
        }
        catch { return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown")); }
    }

    public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        if (!IsSupported()) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Unsupported, "Windowed game optimization requires Windows 11 22H2 (Build 22621) or later."));
        string before = _backend.ReadString(RegistryPath, ValueName) ?? string.Empty;
        if (TryGetToken(before, TokenName, out string existing) && existing == DesiredTokenValue)
            return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Windowed game flip-model optimization is already enabled."));

        string target = SetToken(before, TokenName, DesiredTokenValue);
        var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = ValueName, BeforeValue = before, TargetValue = target });
        try { _backend.WriteString(RegistryPath, ValueName, target); }
        catch { string obs = before; try { obs = _backend.ReadString(RegistryPath, ValueName) ?? string.Empty; } catch { } item.RecordObservedValue(obs, false); throw; }

        string actual = _backend.ReadString(RegistryPath, ValueName) ?? string.Empty;
        bool verified = string.Equals(actual, target, StringComparison.Ordinal);
        item.RecordObservedValue(actual, verified);
        return Task.FromResult(RegistryDwordChange.Result(this, item.Status,
            verified ? "Enabled Windowed Game DirectX Flip Model while preserving existing GPU preferences." : "Could not verify DirectX UserGpuPreferences update.",
            before: string.IsNullOrEmpty(before) ? "(Unset)" : before, target: target, actual: actual));
    }

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
        snapshot.Items.FirstOrDefault(i => i.Category == Id && i.NeedsRestore) is { } item
            ? RestoreItemAsync(snapshot, item)
            : Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No windowed game preference change requires restoration."));

    public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
    {
        if (!item.NeedsRestore) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No windowed game preference change requires restoration."));
        string current = _backend.ReadString(RegistryPath, ValueName) ?? string.Empty;
        if (string.Equals(current, item.BeforeValue, StringComparison.Ordinal)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Original DirectX GPU preferences are already present.", alreadySatisfied: true));
        if (RestoreValueGuard.Check(this, item, current) is { } guarded) return Task.FromResult(guarded);
        if (string.IsNullOrEmpty(item.BeforeValue)) _backend.DeleteValue(RegistryPath, ValueName); else _backend.WriteString(RegistryPath, ValueName, item.BeforeValue);
        bool ok = string.Equals(_backend.ReadString(RegistryPath, ValueName) ?? string.Empty, item.BeforeValue, StringComparison.Ordinal);
        return Task.FromResult(RegistryDwordChange.Result(this, ok ? OptimizerStatus.Success : OptimizerStatus.Failed,
            ok ? "Restored DirectX UserGpuPreferences setting cleanly." : "Could not verify DirectX UserGpuPreferences restoration."));
    }
}
