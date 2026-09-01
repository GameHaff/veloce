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

                uint beforeVal = 100;
                NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, out beforeVal);

                uint writeRes = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref activeGuid, ref subGroup, ref setting, 100);
                NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref activeGuid);
                bool success = (writeRes == 0);

                snapshot.Items.Add(new SnapshotItem
                {
                    Category = "CoreParking",
                    TargetName = activeGuid.ToString(), // Store the EXACT scheme GUID we mutated
                    BeforeValue = beforeVal.ToString(),
                    TargetValue = "100",
                    AfterActualValue = "100",
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                    IsRestorable = success,
                    IsMutated = success
                });

                if (!success)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Failed to write core parking setting", Duration = sw.Elapsed });
                }

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Success,
                    BeforeValue = $"{beforeVal}%",
                    TargetValue = "100%",
                    ActualValue = "100%",
                    Message = "All CPU cores unparked (100% active)",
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
            if (item == null || !item.IsRestorable || !item.IsMutated || !uint.TryParse(item.BeforeValue, out uint origVal))
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No valid core parking snapshot", Duration = sw.Elapsed });
            }

            try
            {
                if (Guid.TryParse(item.TargetName, out Guid schemeGuid))
                {
                    Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
                    Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
                    
                    uint writeRes = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, origVal);
                    if (writeRes == 0)
                    {
                        // Check if this scheme is still active. If so, apply the change immediately.
                        if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr guidPtr) == 0 && guidPtr != IntPtr.Zero)
                        {
                            try
                            {
                                Guid activeGuid = Marshal.PtrToStructure<Guid>(guidPtr);
                                if (activeGuid == schemeGuid)
                                {
                                    NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
                                }
                            }
                            finally
                            {
                                NativeMethods.LocalFree(guidPtr);
                            }
                        }
                    }
                }

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Success,
                    Message = $"Restored core parking to {origVal}%",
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
