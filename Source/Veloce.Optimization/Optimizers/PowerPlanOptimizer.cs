using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers;

public class PowerPlanOptimizer : IOptimizer
{
    private readonly Func<Guid> _readActive;
    private readonly Func<List<(Guid Guid, string Name)>> _readSchemes;
    private readonly IPowerSchemeSetter _setter;

    public PowerPlanOptimizer() : this(GetActiveSchemeGuid, EnumerateAllSchemes, new NativePowerSchemeSetter()) { }
    public PowerPlanOptimizer(IPowerSchemeSetter setter) : this(GetActiveSchemeGuid, EnumerateAllSchemes, setter) { }
    internal PowerPlanOptimizer(Func<Guid> readActive, Func<List<(Guid Guid, string Name)>> readSchemes, Func<Guid, uint> setActive)
        : this(readActive, readSchemes, new FuncPowerSchemeSetter(setActive)) { }
    private PowerPlanOptimizer(Func<Guid> readActive, Func<List<(Guid Guid, string Name)>> readSchemes, IPowerSchemeSetter setter) =>
        (_readActive, _readSchemes, _setter) = (readActive, readSchemes, setter);

    private sealed class FuncPowerSchemeSetter(Func<Guid, uint> setActive) : IPowerSchemeSetter { public uint SetActiveScheme(Guid schemeGuid, PowerSchemeSetContext context) => setActive(schemeGuid); }

    public string Id => "PowerPlan";
    public string Name => LocalizationManager.Instance["Opt_PowerPlan"];
    public string Description => LocalizationManager.Instance["Opt_PowerPlan_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Session;
    public string CategoryKey => "Gaming";
    public bool RequiresElevation => true;
    public bool RequiresReboot => false;
    public string TechnicalTarget => @"PowrProf!PowerSetActiveScheme (GUID_MIN_POWER_SAVINGS / Profile Plan)";
    public string TargetValueDisplay => $"{LocalizationManager.Instance["PowerPlan_High"]} (8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c)";
    public static readonly Guid GUID_OEM_HIGH_PERFORMANCE_1 = new("8d8b1b6a-966d-4bf1-825a-02142648e613");
    public static readonly Guid GUID_OEM_HIGH_PERFORMANCE_2 = new("b1302cdd-e652-498a-a66c-d95f39192055");

    public bool IsSupported() => true;
    public Task<string> QueryCurrentValueAsync() => Task.FromResult(GetPlanFriendlyName(GetActiveSchemeGuid()));

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        Guid g = GetActiveSchemeGuid();
        bool highPerf = g == NativeMethods.GUID_MIN_POWER_SAVINGS || g == NativeMethods.GUID_ULTIMATE_PERFORMANCE || g == GUID_OEM_HIGH_PERFORMANCE_1 || g == GUID_OEM_HIGH_PERFORMANCE_2;
        return Task.FromResult(new OptimizerLiveState(g == Guid.Empty ? OptimizerLiveStatus.Unknown : highPerf ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default, GetPlanFriendlyName(g), g.ToString("D")));
    }

    public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        var sw = Stopwatch.StartNew();
        if (snapshot.ApprovedPowerPlan == null && string.Equals(snapshot.RequestedProfile?.PowerPlanGuid, GameProfile.KeepCurrentPowerPlan, StringComparison.OrdinalIgnoreCase))
            return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, LocalizationManager.Instance["Games_ProfileKeepCurrent"]);
        try
        {
            Guid current = _readActive();
            if (current == Guid.Empty) return RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Failed to query current power scheme", duration: sw.Elapsed, messageKey: "Opt_Fail_PowerPlanQuery");
            string beforeStr = GetPlanFriendlyName(current);
            var schemes = _readSchemes();
            Guid target = SelectHighPerformanceScheme(schemes);

            if (snapshot.ApprovedPowerPlan is { } approval)
            {
                if (current != approval.Before || approval.Before == approval.Target || !schemes.Any(p => p.Guid == approval.Before) || !schemes.Any(p => p.Guid == approval.Target))
                    throw new InvalidOperationException("The approved power plans changed. Review the preview again.");
                target = approval.Target;
            }
            else if (snapshot.RequestedProfile is { } requested)
            {
                if (!Guid.TryParse(requested.PowerPlanGuid, out var preferred)) throw new InvalidOperationException("The game profile has an invalid power plan GUID.");
                if (schemes.Any(p => p.Guid == preferred)) target = preferred;
                else if (preferred != NativeMethods.GUID_MIN_POWER_SAVINGS) throw new InvalidOperationException("The selected game power plan is unavailable.");
            }
            if (target == Guid.Empty) return RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Could not locate a valid high performance scheme on this system.", duration: sw.Elapsed, messageKey: "Opt_Fail_PowerPlanLocate");

            string targetStr = GetPlanFriendlyName(target);
            if (current == target)
            {
                snapshot.Items.Add(new SnapshotItem { Category = "PowerPlan", TargetName = "ActivePowerScheme", BeforeValue = current.ToString(), TargetValue = target.ToString(), AfterActualValue = current.ToString(), Status = OptimizerStatus.Skipped, IsRestorable = false, IsMutated = false });
                return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Power plan is already optimal", before: beforeStr, target: targetStr, actual: beforeStr, duration: sw.Elapsed);
            }

            var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = "ActivePowerScheme", BeforeValue = current.ToString(), TargetValue = target.ToString() });
            if (snapshot.ApprovedPowerPlan != null && _readActive() != current) { item.IsMutated = false; item.Status = OptimizerStatus.Failed; throw new InvalidOperationException("The active power plan changed after approval. No change was made."); }

            uint result;
            try { result = await _setter.SetActiveSchemeAsync(target, new PowerSchemeSetContext(snapshot.Id, current, false)).ConfigureAwait(false); }
            catch { Guid afterEx = _readActive(); if (afterEx == current) item.RecordObservedValue(afterEx.ToString(), false); else item.Status = OptimizerStatus.Failed; throw; }

            Guid actual = _readActive();
            if (actual == Guid.Empty) { item.Status = OptimizerStatus.Failed; throw new InvalidOperationException("Could not verify the active power plan."); }
            bool success = result == 0 && actual == target;
            item.RecordObservedValue(actual.ToString(), success);
            string actualStr = GetPlanFriendlyName(actual);
            return RegistryDwordChange.Result(this, item.Status, success ? $"Power plan set to {actualStr}" : "Failed to set power scheme", before: beforeStr, target: targetStr, actual: actualStr, duration: sw.Elapsed, messageKey: success ? null : "Opt_Fail_PowerPlanApply");
        }
        catch (Exception ex) { return RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, duration: sw.Elapsed); }
    }

    public async Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
    {
        var sw = Stopwatch.StartNew();
        var item = snapshot.Items.FirstOrDefault(i => i.Category == "PowerPlan");
        if (item == null || !Guid.TryParse(item.BeforeValue, out Guid origGuid) || origGuid == Guid.Empty)
            return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No power plan snapshot", duration: sw.Elapsed);
        if (!item.IsRestorable || !item.IsMutated)
            return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Optimization was not successfully applied previously, skipping restore.", duration: sw.Elapsed);
        try
        {
            Guid current = _readActive();
            if (current == Guid.Empty) throw new InvalidOperationException("Could not verify the active Windows power plan.");
            string beforeStr = GetPlanFriendlyName(current), origStr = GetPlanFriendlyName(origGuid);
            if (current == origGuid)
                return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Original power plan is already active", alreadySatisfied: true, before: beforeStr, target: origStr, actual: beforeStr, duration: sw.Elapsed);
            if (RestoreValueGuard.Check(this, item, current.ToString(), snapshot.IsPowerPlanExperiment ? item.TargetValue : null) is { } guarded) return guarded;
            uint res = await _setter.SetActiveSchemeAsync(origGuid, new PowerSchemeSetContext(snapshot.Id, current, true)).ConfigureAwait(false);
            Guid actual = _readActive();
            string actualStr = GetPlanFriendlyName(actual);
            bool success = res == 0 && actual == origGuid;
            return RegistryDwordChange.Result(this, success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                success ? $"Restored power plan to {actualStr}" : "Failed to restore original power plan", before: beforeStr, target: origStr, actual: actualStr, duration: sw.Elapsed, messageKey: success ? null : "Opt_Fail_PowerPlanRestore");
        }
        catch (Exception ex) { return RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, duration: sw.Elapsed); }
    }

    public static Guid GetBestHighPerformanceScheme() { try { return SelectHighPerformanceScheme(EnumerateAllSchemes()); } catch { return Guid.Empty; } }

    private static Guid SelectHighPerformanceScheme(IReadOnlyList<(Guid Guid, string Name)> schemes)
    {
        var high = schemes.FirstOrDefault(s => s.Guid == NativeMethods.GUID_ULTIMATE_PERFORMANCE || s.Guid == NativeMethods.GUID_MIN_POWER_SAVINGS || s.Guid == GUID_OEM_HIGH_PERFORMANCE_1 || s.Guid == GUID_OEM_HIGH_PERFORMANCE_2).Guid;
        return high != Guid.Empty ? high : schemes.FirstOrDefault(s => s.Guid != NativeMethods.GUID_TYPICAL_POWER_SAVINGS && s.Guid != NativeMethods.GUID_MAX_POWER_SAVINGS).Guid;
    }

    public static List<(Guid Guid, string Name)> EnumerateAllSchemes()
    {
        var list = new List<(Guid Guid, string Name)>();
        IntPtr buffer = Marshal.AllocHGlobal(16);
        try
        {
            for (uint i = 0; ; i++)
            {
                uint size = 16;
                if (NativeMethods.PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, i, buffer, ref size) != 0 || size != 16) break;
                var guid = Marshal.PtrToStructure<Guid>(buffer);
                if (guid != Guid.Empty) list.Add((guid, ReadSchemeName(guid) ?? GetPlanFriendlyName(guid)));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    private static string? ReadSchemeName(Guid guid)
    {
        uint bytes = 0;
        NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref bytes);
        if (bytes < 2 || bytes > 64 * 1024) return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)bytes);
        try { return NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, buffer, ref bytes) == 0 ? Marshal.PtrToStringUni(buffer) : null; }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static Guid GetActiveSchemeGuid()
    {
        if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
        {
            try { return Marshal.PtrToStructure<Guid>(ptr); } finally { NativeMethods.LocalFree(ptr); }
        }
        return Guid.Empty;
    }

    public static string GetPlanFriendlyName(Guid g) =>
        g == NativeMethods.GUID_MIN_POWER_SAVINGS ? LocalizationManager.Instance["PowerPlan_High"] :
        g == NativeMethods.GUID_TYPICAL_POWER_SAVINGS ? LocalizationManager.Instance["PowerPlan_Balanced"] :
        g == NativeMethods.GUID_MAX_POWER_SAVINGS ? LocalizationManager.Instance["PowerPlan_PowerSaver"] :
        g == NativeMethods.GUID_ULTIMATE_PERFORMANCE ? LocalizationManager.Instance["PowerPlan_Ultimate"] :
        g == GUID_OEM_HIGH_PERFORMANCE_1 ? LocalizationManager.Instance["PowerPlan_HighOem"] :
        g == GUID_OEM_HIGH_PERFORMANCE_2 ? LocalizationManager.Instance["PowerPlan_HighLaptop"] :
        string.Format(LocalizationManager.Instance["PowerPlan_CustomScheme"], g.ToString()[..8]);
}
