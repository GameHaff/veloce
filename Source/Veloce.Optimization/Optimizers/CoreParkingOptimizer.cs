using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers;

public class CoreParkingOptimizer : IOptimizer, IBatchBrokerCapableOptimizer
{
    public string Id => "CoreParking";
    public string Name => LocalizationManager.Instance["Opt_CoreParking"];
    public string Description => LocalizationManager.Instance["Opt_CoreParking_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Advanced;
    public OptimizationScope Scope => OptimizationScope.Persistent;
    public string CategoryKey => "Gaming";
    public bool RequiresElevation => true;
    public bool RequiresReboot => false;
    public string TechnicalTarget => @"PowrProf!PowerWriteACValueIndex (SUB_PROCESSOR / CPMINCORES)";
    public string TargetValueDisplay => "100% (All CPU cores unparked)";
    public bool IsSupported() => true;

    public Task<string> QueryCurrentValueAsync()
    {
        try { if (TryReadActiveMinCores(out _, out uint val)) return Task.FromResult($"Min Cores: {val}%"); } catch { }
        return Task.FromResult("Dynamic Core Parking");
    }

    public Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        try { if (TryReadActiveMinCores(out _, out uint val)) return Task.FromResult(new OptimizerLiveState(val == 100 ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default, $"Min Cores: {val}%", val.ToString())); } catch { }
        return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
    }

    public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!TryReadActiveMinCores(out Guid activeGuid, out uint beforeVal)) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Active scheme inaccessible", duration: sw.Elapsed);
            const uint targetVal = 100;
            if (beforeVal == targetVal) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Core parking is already at target value", before: $"{beforeVal}%", target: $"{targetVal}%", actual: $"{beforeVal}%", duration: sw.Elapsed);
            var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = $"MinCores_{activeGuid:D}", BeforeValue = beforeVal.ToString(), TargetValue = targetVal.ToString() });
            try
            {
                if (!PowerBrokerClient.IsElevated())
                {
                    var br = await new PowerBrokerClient().ExecuteBatchAsync([BuildBrokerAction(snapshot.Id, activeGuid, (int)targetVal, (int)beforeVal, false)]).ConfigureAwait(false);
                    if (br.Outcome != PowerBrokerOutcome.Applied) throw new InvalidOperationException(br.Message);
                }
                else WriteCoreParkingAcValue(activeGuid, targetVal);

                uint actualVal = ReadCoreParkingAcValue(activeGuid);
                bool isMutated = actualVal != beforeVal, success = actualVal == targetVal;
                item.RecordObservedValue(actualVal.ToString(), success);
                return RegistryDwordChange.Result(this, success ? OptimizerStatus.Success : isMutated ? OptimizerStatus.Failed : OptimizerStatus.Skipped,
                    success ? "All CPU cores unparked (100% active)" : isMutated ? "Failed to fully unpark cores" : "Could not modify core parking",
                    before: $"{beforeVal}%", target: $"{targetVal}%", actual: $"{actualVal}%", duration: sw.Elapsed);
            }
            catch (Exception ex) { try { item.RecordObservedValue(ReadCoreParkingAcValue(activeGuid).ToString(), false); } catch { } return RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, duration: sw.Elapsed); }
        }
        catch (Exception ex) { return RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, duration: sw.Elapsed); }
    }

    public async Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
    {
        var sw = Stopwatch.StartNew();
        var item = snapshot.Items.FirstOrDefault(i => i.Category == Id);
        if (item == null || !uint.TryParse(item.BeforeValue, out uint origVal) || origVal > 100) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No core parking snapshot", duration: sw.Elapsed);
        if (!item.IsMutated) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Core parking was not mutated", duration: sw.Elapsed);
        try
        {
            Guid schemeGuid;
            if (item.TargetName.StartsWith("MinCores_") && Guid.TryParse(item.TargetName["MinCores_".Length..], out Guid parsedGuid)) schemeGuid = parsedGuid;
            else if (item.TargetName == "MinCores") { schemeGuid = GetActiveSchemeGuidSafe(); if (schemeGuid == Guid.Empty) return RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Cannot determine active scheme GUID for restore", duration: sw.Elapsed); }
            else return RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Snapshot does not contain valid scheme GUID", duration: sw.Elapsed);

            uint currentVal = ReadCoreParkingAcValue(schemeGuid);
            if (currentVal > 100) throw new InvalidOperationException("Could not verify a valid core parking percentage.");
            if (currentVal == origVal) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, $"Core parking is already at original value ({origVal}%)", alreadySatisfied: true, duration: sw.Elapsed);
            if (RestoreValueGuard.Check(this, item, currentVal.ToString()) is { } guarded) { if (item.TargetName == "MinCores") guarded.RestoreConflictValue = null; return guarded; }

            if (!PowerBrokerClient.IsElevated())
            {
                var br = await new PowerBrokerClient().ExecuteBatchAsync([BuildBrokerAction(snapshot.Id, schemeGuid, (int)origVal, (int)currentVal, true)]).ConfigureAwait(false);
                if (br.Outcome != PowerBrokerOutcome.Applied) return RegistryDwordChange.Result(this, OptimizerStatus.Failed, br.Message, duration: sw.Elapsed);
            }
            else WriteCoreParkingAcValue(schemeGuid, origVal);

            bool isRestored = ReadCoreParkingAcValue(schemeGuid) == origVal;
            return RegistryDwordChange.Result(this, isRestored ? OptimizerStatus.Success : OptimizerStatus.Failed,
                isRestored ? $"Restored core parking to {origVal}%" : $"Failed to restore core parking to {origVal}%", duration: sw.Elapsed);
        }
        catch (Exception ex) { return RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, duration: sw.Elapsed); }
    }

    public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
    {
        if (!TryReadActiveMinCores(out Guid activeGuid, out uint beforeVal) || beforeVal == 100) return Array.Empty<PreparedBrokerChange>();
        var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = $"MinCores_{activeGuid:D}", BeforeValue = beforeVal.ToString(), TargetValue = "100" });
        return [new PreparedBrokerChange(this, item, BuildBrokerAction(snapshot.Id, activeGuid, 100, (int)beforeVal, false))];
    }

    public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared, IReadOnlyList<PowerBrokerActionResult> actionResults)
    {
        if (prepared.Count == 0) return RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Core parking is already at target value");
        var item = prepared[0].SnapshotItem;
        if (prepared[0].Action.TargetSchemeGuid == Guid.Empty) return RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Invalid scheme GUID.");
        var brokerRes = actionResults.FirstOrDefault();
        bool brokerOk = brokerRes is { Outcome: PowerBrokerOutcome.Applied };
        uint actualVal = ReadCoreParkingAcValue(prepared[0].Action.TargetSchemeGuid);
        bool success = brokerOk && actualVal == 100;
        item.RecordObservedValue(actualVal.ToString(), success);
        string fallback = string.IsNullOrWhiteSpace(brokerRes?.Message) ? "Failed to unpark cores" : brokerRes.Message;
        return RegistryDwordChange.Result(this, success ? OptimizerStatus.Success : OptimizerStatus.Failed,
            success ? "All CPU cores unparked (100% active)" : fallback, before: $"{item.BeforeValue}%", target: "100%", actual: $"{actualVal}%");
    }

    private static PowerBrokerActionItem BuildBrokerAction(string snapshotId, Guid schemeGuid, int targetPct, int expectedPct, bool isRestore) => new()
    { ActionType = PowerBrokerActionType.SetPowerScheme, SnapshotId = snapshotId, OptimizerId = "CoreParking", TargetSchemeGuid = schemeGuid, CoreParkingMinCoresPercent = targetPct, ExpectedCoreParkingPercent = expectedPct, IsRestore = isRestore };

    private static bool TryReadActiveMinCores(out Guid activeGuid, out uint value)
    {
        activeGuid = GetActiveSchemeGuidSafe(); value = 100;
        if (activeGuid == Guid.Empty) return false;
        Guid sub = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP, setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
        return NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref sub, ref setting, out value) == 0;
    }

    private static Guid GetActiveSchemeGuidSafe()
    {
        if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero) return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(ptr); } finally { NativeMethods.LocalFree(ptr); }
    }

    private static uint ReadCoreParkingAcValue(Guid schemeGuid)
    {
        Guid sub = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP, setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
        uint res = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref sub, ref setting, out uint val);
        return res == 0 ? val : throw new InvalidOperationException($"PowerReadACValueIndex failed with code {res}");
    }

    private static void WriteCoreParkingAcValue(Guid schemeGuid, uint targetVal)
    {
        Guid sub = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP, setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
        uint writeRes = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref sub, ref setting, targetVal);
        if (writeRes != 0) throw new InvalidOperationException($"PowerWriteACValueIndex failed with code {writeRes}.");
        if (GetActiveSchemeGuidSafe() == schemeGuid && NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid) is var setRes && setRes != 0)
            throw new InvalidOperationException($"PowerSetActiveScheme failed with code {setRes}");
    }
}
