using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers;

internal interface IMouseParametersProvider
{
    int[] GetMouseParameters();
    bool SetMouseParameters(int[] values);
}

internal sealed class Win32MouseParametersProvider : IMouseParametersProvider
{
    public int[] GetMouseParameters()
    {
        var p = new int[3];
        if (!NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETMOUSE, 0, p, 0)) throw new InvalidOperationException("SystemParametersInfo(SPI_GETMOUSE) failed.");
        return p;
    }

    public bool SetMouseParameters(int[] values)
    {
        var copy = new int[3];
        Array.Copy(values, copy, 3);
        return NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETMOUSE, 0, copy, NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
    }
}

public class MouseAccelerationOptimizer : IOptimizer
{
    private readonly IMouseParametersProvider _provider;
    private readonly bool _customProvider;
    public MouseAccelerationOptimizer() : this(new Win32MouseParametersProvider(), isCustomProvider: false) { }
    internal MouseAccelerationOptimizer(IMouseParametersProvider provider, bool isCustomProvider = true) => (_provider, _customProvider) = (provider, isCustomProvider);

    public string Id => "MouseAcceleration";
    public string Name => LocalizationManager.Instance["Opt_MouseAcceleration"];
    public string Description => LocalizationManager.Instance["Opt_MouseAcceleration_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Session;
    public string CategoryKey => "Gaming";
    public bool RequiresElevation => false;
    public bool RequiresReboot => false;
    public string TechnicalTarget => "User32!SystemParametersInfo(SPI_GETMOUSE / SPI_SETMOUSE) [t1, t2, accel]";
    public string TargetValueDisplay => LocalizationManager.Instance["Opt_MouseTargetDisplay"];
    public bool IsSupported() => OperatingSystem.IsWindows() || _customProvider;

    public Task<string> QueryCurrentValueAsync() => RegistryDwordChange.QueryTextAsync(IsSupported(), "Unsupported", () =>
    {
        int[] v = _provider.GetMouseParameters();
        string ser = Serialize(v);
        return v[0] == 0 && v[1] == 0 && v[2] == 0 ? $"Raw Input / No Accel ({ser})" : $"Accel Active ({ser})";
    });

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        if (!IsSupported()) return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Unsupported"));
        try
        {
            int[] v = _provider.GetMouseParameters();
            string ser = Serialize(v);
            bool off = v[0] == 0 && v[1] == 0 && v[2] == 0;
            return Task.FromResult(new OptimizerLiveState(off ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default,
                string.Format(LocalizationManager.Instance[off ? "Opt_MouseDisabledState" : "Opt_MouseDefaultState"], ser), ser));
        }
        catch { return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown")); }
    }

    public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        if (!IsSupported()) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Unsupported, "Mouse acceleration adjustment requires Windows."));
        try
        {
            string before = Serialize(_provider.GetMouseParameters());
            const string target = "0,0,0";
            if (before == target) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Mouse acceleration (Enhance pointer precision) is already disabled."));
            var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = "MouseParameters", BeforeValue = before, TargetValue = target });
            bool ok;
            try { ok = _provider.SetMouseParameters([0, 0, 0]); }
            catch { try { item.RecordObservedValue(Serialize(_provider.GetMouseParameters()), false); } catch { } throw; }
            string actual = Serialize(_provider.GetMouseParameters());
            bool verified = ok && actual == target;
            item.RecordObservedValue(actual, verified);
            return Task.FromResult(RegistryDwordChange.Result(this, verified ? OptimizerStatus.Success : OptimizerStatus.Failed,
                verified ? "Disabled mouse acceleration for the game session." : "Could not verify mouse acceleration parameters.", before: before, target: target, actual: actual));
        }
        catch (Exception ex) { return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message)); }
    }

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
        snapshot.Items.FirstOrDefault(i => i.Category == Id && i.NeedsRestore) is { } item ? RestoreItemAsync(snapshot, item) : Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No mouse acceleration change requires restoration."));

    public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
    {
        if (!item.NeedsRestore) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No mouse acceleration change requires restoration."));
        if (!TryParse(item.BeforeValue, out int[] beforeArr)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Stored mouse parameters in snapshot are invalid."));
        try
        {
            string current = Serialize(_provider.GetMouseParameters());
            if (string.Equals(current, item.BeforeValue, StringComparison.Ordinal)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Original mouse acceleration parameters are already active.", alreadySatisfied: true));
            if (RestoreValueGuard.Check(this, item, current) is { } guarded) return Task.FromResult(guarded);
            bool verified = _provider.SetMouseParameters(beforeArr) && string.Equals(Serialize(_provider.GetMouseParameters()), item.BeforeValue, StringComparison.Ordinal);
            return Task.FromResult(RegistryDwordChange.Result(this, verified ? OptimizerStatus.Success : OptimizerStatus.Failed,
                verified ? $"Restored mouse parameters to [{item.BeforeValue}]." : "Could not verify mouse parameter restoration."));
        }
        catch (Exception ex) { return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message)); }
    }

    internal static string Serialize(int[] values) => values is { Length: >= 3 }
        ? string.Create(CultureInfo.InvariantCulture, $"{values[0]},{values[1]},{values[2]}")
        : throw new ArgumentException("Mouse parameters must have 3 elements.", nameof(values));

    internal static bool TryParse(string? raw, out int[] values)
    {
        values = new int[3];
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string[] parts = raw.Split(',');
        if (parts.Length != 3) return false;
        for (int i = 0; i < 3; i++) { if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) || num < 0) return false; values[i] = num; }
        return true;
    }
}
