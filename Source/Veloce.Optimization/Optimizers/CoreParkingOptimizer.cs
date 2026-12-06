using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public class CoreParkingOptimizer : IOptimizer
    {
        public string Id => "CoreParking";
        public string Name => LocalizationManager.Instance["Opt_CoreParking"];
        public string Description => LocalizationManager.Instance["Opt_CoreParking_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Advanced;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                uint res = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr guidPtr);
                if (res == 0 && guidPtr != IntPtr.Zero)
                {
                    try
                    {
                        Guid activeGuid = Marshal.PtrToStructure<Guid>(guidPtr);
                        Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
                        Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
                        if (NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, out uint val) == 0)
                        {
                            return Task.FromResult($"Min Cores: {val}%");
                        }
                    }
                    finally
                    {
                        NativeMethods.LocalFree(guidPtr);
                    }
                }
            }
            catch { }
            return Task.FromResult("Dynamic Core Parking");
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                uint res = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr guidPtr);
                if (res != 0)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"PowerGetActiveScheme failed with code {res}", Duration = sw.Elapsed });
                }
                if (guidPtr == IntPtr.Zero)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Active scheme inaccessible", Duration = sw.Elapsed });
                }

                Guid activeGuid;
                try
                {
                    activeGuid = Marshal.PtrToStructure<Guid>(guidPtr);
                }
                finally
                {
                    NativeMethods.LocalFree(guidPtr);
                }
                if (activeGuid == Guid.Empty)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Active scheme inaccessible", Duration = sw.Elapsed });
                }

                Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
                Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;

                // Query BEFORE
                uint beforeVal = 100;
                uint readRes = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, out beforeVal);
                if (readRes != 0)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"PowerReadACValueIndex failed with code {readRes}", Duration = sw.Elapsed });
                }

                uint targetVal = 100;

                if (beforeVal == targetVal)
                {
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        BeforeValue = $"{beforeVal}%",
                        TargetValue = $"{targetVal}%",
                        ActualValue = $"{beforeVal}%",
                        Message = "Core parking is already at target value",
                        Duration = sw.Elapsed
                    });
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
                    uint writeRes = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, targetVal);
                    if (writeRes != 0)
                        throw new InvalidOperationException($"PowerWriteACValueIndex failed with code {writeRes}.");

                    uint setRes = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref activeGuid);
                    if (setRes != 0)
                        throw new InvalidOperationException($"PowerSetActiveScheme failed with code {setRes}");

                    // Query ACTUAL
                    uint actualVal = beforeVal;
                    uint readActualRes = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, out actualVal);
                    if (readActualRes != 0)
                        throw new InvalidOperationException($"PowerReadACValueIndex failed with code {readActualRes}");

                    // Verify
                    bool isMutated = (actualVal != beforeVal);
                    bool success = (actualVal == targetVal);
                    OptimizerStatus status = success ? OptimizerStatus.Success : (isMutated ? OptimizerStatus.Failed : OptimizerStatus.Skipped);

                    item.RecordObservedValue(actualVal.ToString(), success);

                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = status,
                        BeforeValue = $"{beforeVal}%",
                        TargetValue = $"{targetVal}%",
                        ActualValue = $"{actualVal}%",
                        Message = success ? "All CPU cores unparked (100% active)" : (isMutated ? "Failed to fully unpark cores" : "Could not modify core parking"),
                        Duration = sw.Elapsed
                    });
                }
                catch (Exception ex)
                {
                    if (NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, out uint observedVal) == 0)
                        item.RecordObservedValue(observedVal.ToString(), false);
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed });
                }
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed });
            }
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "CoreParking");
            if (item == null || !uint.TryParse(item.BeforeValue, out uint origVal) || origVal > 100)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No core parking snapshot", Duration = sw.Elapsed });
            }

            if (!item.IsMutated)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Core parking was not mutated", Duration = sw.Elapsed });
            }

            try
            {
                Guid schemeGuid;
                if (item.TargetName.StartsWith("MinCores_") && Guid.TryParse(item.TargetName.Substring("MinCores_".Length), out Guid parsedGuid))
                {
                    schemeGuid = parsedGuid;
                }
                else if (item.TargetName == "MinCores")
                {
                    // Fallback to active scheme for old snapshots
                    uint res = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr guidPtr);
                    if (res != 0)
                    {
                        return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"PowerGetActiveScheme failed with code {res}", Duration = sw.Elapsed });
                    }
                    if (guidPtr != IntPtr.Zero)
                    {
                        try
                        {
                            schemeGuid = Marshal.PtrToStructure<Guid>(guidPtr);
                        }
                        finally
                        {
                            NativeMethods.LocalFree(guidPtr);
                        }
                    }
                    else
                    {
                        return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Cannot determine active scheme GUID for restore", Duration = sw.Elapsed });
                    }
                }
                else
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Snapshot does not contain valid scheme GUID", Duration = sw.Elapsed });
                }

                Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
                Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;

                // Query BEFORE
                uint currentVal = 100;
                uint readBeforeRes = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, out currentVal);
                if (readBeforeRes != 0)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"PowerReadACValueIndex failed with code {readBeforeRes}", Duration = sw.Elapsed });
                }
                if (currentVal > 100)
                    throw new InvalidOperationException("Could not verify a valid core parking percentage.");

                if (currentVal == origVal)
                {
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        Message = $"Core parking is already at original value ({origVal}%)",
                        Duration = sw.Elapsed
                    });
                }

                if (RestoreValueGuard.Check(this, item, currentVal.ToString()) is { } guarded)
                {
                    // Legacy snapshots use the active plan as a fallback and cannot authorize overwriting a conflict.
                    if (item.TargetName == "MinCores") guarded.RestoreConflictValue = null;
                    return Task.FromResult(guarded);
                }

                // Apply
                uint writeRes = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, origVal);
                if (writeRes != 0)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"PowerWriteACValueIndex failed with code {writeRes}", Duration = sw.Elapsed });
                }

                // Refresh if active
                uint getActiveRes = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr activeGuidPtr);
                if (getActiveRes != 0)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"PowerGetActiveScheme failed with code {getActiveRes}", Duration = sw.Elapsed });
                }
                
                if (activeGuidPtr != IntPtr.Zero)
                {
                    try
                    {
                        Guid activeGuid = Marshal.PtrToStructure<Guid>(activeGuidPtr);
                        if (activeGuid == schemeGuid)
                        {
                            uint setSchemeRes = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
                            if (setSchemeRes != 0)
                            {
                                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"PowerSetActiveScheme failed with code {setSchemeRes}", Duration = sw.Elapsed });
                            }
                        }
                    }
                    finally
                    {
                        NativeMethods.LocalFree(activeGuidPtr);
                    }
                }

                // Query ACTUAL
                uint actualVal = currentVal;
                uint readActualRes = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, out actualVal);
                if (readActualRes != 0)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"PowerReadACValueIndex failed with code {readActualRes}", Duration = sw.Elapsed });
                }

                // Verify
                bool isRestored = (actualVal == origVal);
                OptimizerStatus status = isRestored ? OptimizerStatus.Success : OptimizerStatus.Failed;

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = status,
                    Message = isRestored ? $"Restored core parking to {origVal}%" : $"Failed to restore core parking to {origVal}%",
                    Duration = sw.Elapsed
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed });
            }
        }
    }
}
