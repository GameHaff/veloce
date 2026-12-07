using Veloce.Core.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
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
            try
            {
                if (TryReadActiveMinCores(out _, out uint val))
                    return Task.FromResult($"Min Cores: {val}%");
            }
            catch { }
            return Task.FromResult("Dynamic Core Parking");
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            try
            {
                if (TryReadActiveMinCores(out _, out uint val))
                {
                    var status = val == 100 ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default;
                    return Task.FromResult(new OptimizerLiveState(status, $"Min Cores: {val}%", val.ToString()));
                }
            }
            catch { }
            return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
        }

        public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (!TryReadActiveMinCores(out Guid activeGuid, out uint beforeVal))
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        Message = "Active scheme inaccessible",
                        Duration = sw.Elapsed
                    };
                }

                const uint targetVal = 100;
                if (beforeVal == targetVal)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        BeforeValue = $"{beforeVal}%",
                        TargetValue = $"{targetVal}%",
                        ActualValue = $"{beforeVal}%",
                        Message = "Core parking is already at target value",
                        Duration = sw.Elapsed
                    };
                }

                var item = snapshot.RecordPendingChange(new SnapshotItem
                {
                    Category = Id,
                    TargetName = $"MinCores_{activeGuid:D}",
                    BeforeValue = beforeVal.ToString(),
                    TargetValue = targetVal.ToString()
                });

                try
                {
                    if (!PowerBrokerClient.IsElevated())
                    {
                        var client = new PowerBrokerClient();
                        var action = BuildBrokerAction(snapshot.Id, activeGuid, (int)targetVal, (int)beforeVal, isRestore: false);
                        var brokerResult = await client.ExecuteBatchAsync(new[] { action }).ConfigureAwait(false);
                        if (brokerResult.Outcome != PowerBrokerOutcome.Applied)
                            throw new InvalidOperationException(brokerResult.Message);
                    }
                    else
                    {
                        WriteCoreParkingAcValue(activeGuid, targetVal);
                    }

                    uint actualVal = ReadCoreParkingAcValue(activeGuid);
                    bool isMutated = actualVal != beforeVal;
                    bool success = actualVal == targetVal;
                    OptimizerStatus status = success ? OptimizerStatus.Success : (isMutated ? OptimizerStatus.Failed : OptimizerStatus.Skipped);

                    item.RecordObservedValue(actualVal.ToString(), success);

                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = status,
                        BeforeValue = $"{beforeVal}%",
                        TargetValue = $"{targetVal}%",
                        ActualValue = $"{actualVal}%",
                        Message = success ? "All CPU cores unparked (100% active)" : (isMutated ? "Failed to fully unpark cores" : "Could not modify core parking"),
                        Duration = sw.Elapsed
                    };
                }
                catch (Exception ex)
                {
                    try { item.RecordObservedValue(ReadCoreParkingAcValue(activeGuid).ToString(), false); } catch { }
                    return new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed };
                }
            }
            catch (Exception ex)
            {
                return new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed };
            }
        }

        public async Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == Id);
            if (item == null || !uint.TryParse(item.BeforeValue, out uint origVal) || origVal > 100)
                return new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No core parking snapshot", Duration = sw.Elapsed };

            if (!item.IsMutated)
                return new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Core parking was not mutated", Duration = sw.Elapsed };

            try
            {
                Guid schemeGuid;
                if (item.TargetName.StartsWith("MinCores_") && Guid.TryParse(item.TargetName.Substring("MinCores_".Length), out Guid parsedGuid))
                {
                    schemeGuid = parsedGuid;
                }
                else if (item.TargetName == "MinCores")
                {
                    schemeGuid = GetActiveSchemeGuidSafe();
                    if (schemeGuid == Guid.Empty)
                        return new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Cannot determine active scheme GUID for restore", Duration = sw.Elapsed };
                }
                else
                {
                    return new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Snapshot does not contain valid scheme GUID", Duration = sw.Elapsed };
                }

                uint currentVal = ReadCoreParkingAcValue(schemeGuid);
                if (currentVal > 100)
                    throw new InvalidOperationException("Could not verify a valid core parking percentage.");

                if (currentVal == origVal)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        Message = $"Core parking is already at original value ({origVal}%)",
                        Duration = sw.Elapsed
                    };
                }

                if (RestoreValueGuard.Check(this, item, currentVal.ToString()) is { } guarded)
                {
                    if (item.TargetName == "MinCores") guarded.RestoreConflictValue = null;
                    return guarded;
                }

                if (!PowerBrokerClient.IsElevated())
                {
                    var client = new PowerBrokerClient();
                    var action = BuildBrokerAction(snapshot.Id, schemeGuid, (int)origVal, (int)currentVal, isRestore: true);
                    var brokerResult = await client.ExecuteBatchAsync(new[] { action }).ConfigureAwait(false);
                    if (brokerResult.Outcome != PowerBrokerOutcome.Applied)
                        return new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = brokerResult.Message, Duration = sw.Elapsed };
                }
                else
                {
                    WriteCoreParkingAcValue(schemeGuid, origVal);
                }

                uint actualVal = ReadCoreParkingAcValue(schemeGuid);
                bool isRestored = actualVal == origVal;
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = isRestored ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    Message = isRestored ? $"Restored core parking to {origVal}%" : $"Failed to restore core parking to {origVal}%",
                    Duration = sw.Elapsed
                };
            }
            catch (Exception ex)
            {
                return new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed };
            }
        }

        public IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile)
        {
            if (!TryReadActiveMinCores(out Guid activeGuid, out uint beforeVal) || beforeVal == 100)
                return Array.Empty<PreparedBrokerChange>();

            var item = snapshot.RecordPendingChange(new SnapshotItem
            {
                Category = Id,
                TargetName = $"MinCores_{activeGuid:D}",
                BeforeValue = beforeVal.ToString(),
                TargetValue = "100"
            });

            var action = BuildBrokerAction(snapshot.Id, activeGuid, 100, (int)beforeVal, isRestore: false);
            return new[] { new PreparedBrokerChange(this, item, action) };
        }

        public OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults)
        {
            if (prepared.Count == 0)
                return new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, Message = "Core parking is already at target value" };

            var item = prepared[0].SnapshotItem;
            if (prepared[0].Action.TargetSchemeGuid == Guid.Empty)
                return new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = "Invalid scheme GUID." };

            uint actualVal = ReadCoreParkingAcValue(prepared[0].Action.TargetSchemeGuid);
            bool success = actualVal == 100;
            item.RecordObservedValue(actualVal.ToString(), success);
            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                BeforeValue = $"{item.BeforeValue}%",
                TargetValue = "100%",
                ActualValue = $"{actualVal}%",
                Message = success ? "All CPU cores unparked (100% active)" : (actionResults.FirstOrDefault()?.Message ?? "Failed to unpark cores")
            };
        }

        private static PowerBrokerActionItem BuildBrokerAction(string snapshotId, Guid schemeGuid, int targetPct, int expectedPct, bool isRestore) => new()
        {
            ActionType = PowerBrokerActionType.SetPowerScheme,
            SnapshotId = snapshotId,
            OptimizerId = "CoreParking",
            TargetSchemeGuid = schemeGuid,
            CoreParkingMinCoresPercent = targetPct,
            ExpectedCoreParkingPercent = expectedPct,
            IsRestore = isRestore
        };

        private static bool TryReadActiveMinCores(out Guid activeGuid, out uint value)
        {
            activeGuid = GetActiveSchemeGuidSafe();
            value = 100;
            if (activeGuid == Guid.Empty) return false;
            Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
            Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
            return NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, out value) == 0;
        }

        private static Guid GetActiveSchemeGuidSafe()
        {
            uint res = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr guidPtr);
            if (res != 0 || guidPtr == IntPtr.Zero) return Guid.Empty;
            try { return Marshal.PtrToStructure<Guid>(guidPtr); }
            finally { NativeMethods.LocalFree(guidPtr); }
        }

        private static uint ReadCoreParkingAcValue(Guid schemeGuid)
        {
            Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
            Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
            uint res = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, out uint val);
            if (res != 0) throw new InvalidOperationException($"PowerReadACValueIndex failed with code {res}");
            return val;
        }

        private static void WriteCoreParkingAcValue(Guid schemeGuid, uint targetVal)
        {
            Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
            Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
            uint writeRes = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, targetVal);
            if (writeRes != 0) throw new InvalidOperationException($"PowerWriteACValueIndex failed with code {writeRes}.");

            if (GetActiveSchemeGuidSafe() == schemeGuid)
            {
                uint setRes = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
                if (setRes != 0) throw new InvalidOperationException($"PowerSetActiveScheme failed with code {setRes}");
            }
        }
    }
}
