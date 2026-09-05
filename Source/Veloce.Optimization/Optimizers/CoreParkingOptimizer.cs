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

        public Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                uint res = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr);
                if (res != 0 || ptr == IntPtr.Zero) return Task.FromResult(FailedPreparation(snapshot, $"PowerGetActiveScheme failed with code {res}"));
                Guid scheme;
                try { scheme = Marshal.PtrToStructure<Guid>(ptr); } finally { NativeMethods.LocalFree(ptr); }
                Guid subgroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
                Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
                uint read = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint before);
                if (read != 0) return Task.FromResult(FailedPreparation(snapshot, $"PowerReadACValueIndex failed with code {read}"));
                if (before == 100) return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult
                { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, BeforeValue = "100%", TargetValue = "100%", ActualValue = "100%", Message = "Core parking is already at target value", Duration = sw.Elapsed }));
                var item = new SnapshotItem { Category = Id, TargetName = $"MinCores_{scheme:D}", BeforeValue = before.ToString(), TargetValue = "100", IsRestorable = true };
                snapshot.Items.Add(item);
                return Task.FromResult(OptimizationPreparation.Ready(Id, snapshot, item));
            }
            catch (Exception ex) { return Task.FromResult(FailedPreparation(snapshot, ex.Message)); }
        }
        public Task<OptimizationResult> ApplyAsync(OptimizationPreparation preparation)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var item = preparation.RequireDurableItem(Id);
                if (!item.TargetName.StartsWith("MinCores_") || !Guid.TryParse(item.TargetName["MinCores_".Length..], out Guid scheme) || !uint.TryParse(item.TargetValue, out uint target)) throw new InvalidOperationException("Prepared core parking target is invalid.");
                Guid subgroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP; Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
                uint write = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, target);
                item.IsMutated = write == 0;
                if (write != 0) { item.Status = OptimizerStatus.Failed; return Task.FromResult(FailedResult($"PowerWriteACValueIndex failed with code {write}", sw)); }
                uint activate = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                if (activate != 0) { item.Status = OptimizerStatus.Failed; return Task.FromResult(FailedResult($"PowerSetActiveScheme failed with code {activate}", sw)); }
                uint read = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint actual);
                item.AfterActualValue = actual.ToString(); bool success = read == 0 && actual == target; item.Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = item.Status, BeforeValue = item.BeforeValue + "%", TargetValue = target + "%", ActualValue = actual + "%", Message = success ? "All CPU cores unparked (100% active)" : "Failed to verify core parking", Duration = sw.Elapsed });
            }
            catch (Exception ex) { return Task.FromResult(FailedResult(ex.Message, sw)); }
        }
        private OptimizationPreparation FailedPreparation(SnapshotRecord snapshot, string message) => OptimizationPreparation.Complete(Id, snapshot, FailedResult(message, Stopwatch.StartNew()));
        private OptimizationResult FailedResult(string message, Stopwatch sw) => new() { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = message, Duration = sw.Elapsed };

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "CoreParking");
            if (item == null || !uint.TryParse(item.BeforeValue, out uint origVal))
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No core parking snapshot", Duration = sw.Elapsed });
            }

            if (!item.IsMutated && !item.MutationMayHaveOccurred)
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
