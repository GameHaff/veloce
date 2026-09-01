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
                if (res != 0 || guidPtr == IntPtr.Zero)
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

                Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
                Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;

                // Query BEFORE
                uint beforeVal = 100;
                NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, out beforeVal);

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

                // Apply
                NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, targetVal);
                NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref activeGuid);

                // Query ACTUAL
                uint actualVal = beforeVal;
                NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, out actualVal);

                // Verify
                bool isMutated = (actualVal != beforeVal);
                bool success = (actualVal == targetVal);
                OptimizerStatus status = success ? OptimizerStatus.Success : (isMutated ? OptimizerStatus.Failed : OptimizerStatus.Skipped);

                snapshot.Items.Add(new SnapshotItem
                {
                    Category = "CoreParking",
                    TargetName = $"MinCores_{activeGuid:D}",
                    BeforeValue = beforeVal.ToString(),
                    TargetValue = targetVal.ToString(),
                    AfterActualValue = actualVal.ToString(),
                    Status = status,
                    IsRestorable = isMutated,
                    IsMutated = isMutated
                });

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
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed });
            }
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "CoreParking");
            if (item == null || !uint.TryParse(item.BeforeValue, out uint origVal))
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
                    if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr guidPtr) == 0 && guidPtr != IntPtr.Zero)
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
                NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, out currentVal);

                if (currentVal == origVal)
                {
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        Status = OptimizerStatus.Skipped,
                        Message = $"Core parking is already at original value ({origVal}%)",
                        Duration = sw.Elapsed
                    });
                }

                // Apply
                NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, origVal);

                // Refresh if active
                if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr activeGuidPtr) == 0 && activeGuidPtr != IntPtr.Zero)
                {
                    try
                    {
                        Guid activeGuid = Marshal.PtrToStructure<Guid>(activeGuidPtr);
                        if (activeGuid == schemeGuid)
                        {
                            NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
                        }
                    }
                    finally
                    {
                        NativeMethods.LocalFree(activeGuidPtr);
                    }
                }

                // Query ACTUAL
                uint actualVal = currentVal;
                NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, out actualVal);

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
