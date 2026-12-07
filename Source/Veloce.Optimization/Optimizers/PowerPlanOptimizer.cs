using Veloce.Core.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public class PowerPlanOptimizer : IOptimizer
    {
        private readonly Func<Guid> _readActive;
        private readonly Func<List<(Guid Guid, string Name)>> _readSchemes;
        private readonly IPowerSchemeSetter _setter;

        public PowerPlanOptimizer() : this(GetActiveSchemeGuid, EnumerateAllSchemes,
            new NativePowerSchemeSetter()) { }

        public PowerPlanOptimizer(IPowerSchemeSetter setter)
            : this(GetActiveSchemeGuid, EnumerateAllSchemes, setter) { }

        internal PowerPlanOptimizer(Func<Guid> readActive, Func<List<(Guid Guid, string Name)>> readSchemes,
            Func<Guid, uint> setActive)
            : this(readActive, readSchemes, new FuncPowerSchemeSetter(setActive)) { }

        private PowerPlanOptimizer(Func<Guid> readActive, Func<List<(Guid Guid, string Name)>> readSchemes,
            IPowerSchemeSetter setter)
        {
            _readActive = readActive;
            _readSchemes = readSchemes;
            _setter = setter;
        }

        private sealed class FuncPowerSchemeSetter : IPowerSchemeSetter
        {
            private readonly Func<Guid, uint> _setActive;
            public FuncPowerSchemeSetter(Func<Guid, uint> setActive) => _setActive = setActive;
            public uint SetActiveScheme(Guid schemeGuid, PowerSchemeSetContext context) => _setActive(schemeGuid);
        }

        public string Id => "PowerPlan";
        public string Name => LocalizationManager.Instance["Opt_PowerPlan"];
        public string Description => LocalizationManager.Instance["Opt_PowerPlan_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Session;
        public string CategoryKey => "Gaming";
        public bool RequiresElevation => true;
        public bool RequiresReboot => false;
        public string TechnicalTarget => @"PowrProf!PowerSetActiveScheme (GUID_MIN_POWER_SAVINGS / Profile Plan)";
        public string TargetValueDisplay => "High Performance (8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c)";

        public static readonly Guid GUID_OEM_HIGH_PERFORMANCE_1 = new Guid("8d8b1b6a-966d-4bf1-825a-02142648e613");
        public static readonly Guid GUID_OEM_HIGH_PERFORMANCE_2 = new Guid("b1302cdd-e652-498a-a66c-d95f39192055");

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            Guid activeGuid = GetActiveSchemeGuid();
            return Task.FromResult(GetPlanFriendlyName(activeGuid));
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            Guid activeGuid = GetActiveSchemeGuid();
            string friendly = GetPlanFriendlyName(activeGuid);
            bool isHighPerf = activeGuid == NativeMethods.GUID_MIN_POWER_SAVINGS ||
                              activeGuid == NativeMethods.GUID_ULTIMATE_PERFORMANCE ||
                              activeGuid == GUID_OEM_HIGH_PERFORMANCE_1 ||
                              activeGuid == GUID_OEM_HIGH_PERFORMANCE_2;
            var status = activeGuid == Guid.Empty
                ? OptimizerLiveStatus.Unknown
                : isHighPerf ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default;
            return Task.FromResult(new OptimizerLiveState(status, friendly, activeGuid.ToString("D")));
        }

        public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            if (snapshot.ApprovedPowerPlan == null && snapshot.RequestedProfile?.PowerPlanGuid == GameProfile.KeepCurrentPowerPlan)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name, Status = OptimizerStatus.Skipped,
                    Message = LocalizationManager.Instance["Games_ProfileKeepCurrent"]
                };
            }
            try
            {
                // 1. Query BEFORE
                Guid currentSchemeGuid = _readActive();
                if (currentSchemeGuid == Guid.Empty)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = "Failed to query current power scheme",
                        Duration = sw.Elapsed
                    };
                }

                string beforeStr = GetPlanFriendlyName(currentSchemeGuid);
                var schemes = _readSchemes();
                Guid targetScheme = SelectHighPerformanceScheme(schemes);
                if (snapshot.ApprovedPowerPlan is { } approval)
                {
                    if (currentSchemeGuid != approval.Before || approval.Before == approval.Target ||
                        !schemes.Any(plan => plan.Guid == approval.Before) || !schemes.Any(plan => plan.Guid == approval.Target))
                        throw new InvalidOperationException("The approved power plans changed. Review the preview again.");
                    targetScheme = approval.Target;
                }
                else if (snapshot.RequestedProfile is { } requested)
                {
                    if (!Guid.TryParse(requested.PowerPlanGuid, out var preferred))
                        throw new InvalidOperationException("The game profile has an invalid power plan GUID.");
                    if (schemes.Any(plan => plan.Guid == preferred))
                        targetScheme = preferred;
                    else if (preferred != NativeMethods.GUID_MIN_POWER_SAVINGS)
                        throw new InvalidOperationException("The selected game power plan is unavailable.");
                }
                if (targetScheme == Guid.Empty)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = "Could not locate a valid high performance scheme on this system.",
                        Duration = sw.Elapsed
                    };
                }
                string targetStr = GetPlanFriendlyName(targetScheme);

                if (currentSchemeGuid == targetScheme)
                {
                    snapshot.Items.Add(new SnapshotItem
                    {
                        Category = "PowerPlan",
                        TargetName = "ActivePowerScheme",
                        BeforeValue = currentSchemeGuid.ToString(),
                        TargetValue = targetScheme.ToString(),
                        AfterActualValue = currentSchemeGuid.ToString(),
                        Status = OptimizerStatus.Skipped,
                        IsRestorable = false,
                        IsMutated = false
                    });

                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        BeforeValue = beforeStr,
                        TargetValue = targetStr,
                        ActualValue = beforeStr,
                        Message = "Power plan is already optimal",
                        Duration = sw.Elapsed
                    };
                }

                var item = snapshot.RecordPendingChange(new SnapshotItem
                {
                    Category = Id,
                    TargetName = "ActivePowerScheme",
                    BeforeValue = currentSchemeGuid.ToString(),
                    TargetValue = targetScheme.ToString()
                });
                if (snapshot.ApprovedPowerPlan != null && _readActive() != currentSchemeGuid)
                {
                    item.IsMutated = false;
                    item.Status = OptimizerStatus.Failed;
                    throw new InvalidOperationException("The active power plan changed after approval. No change was made.");
                }

                uint result;
                try
                {
                    result = await _setter.SetActiveSchemeAsync(targetScheme, new PowerSchemeSetContext(snapshot.Id, currentSchemeGuid, false)).ConfigureAwait(false);
                }
                catch
                {
                    Guid afterException = _readActive();
                    if (afterException == currentSchemeGuid)
                        item.RecordObservedValue(afterException.ToString(), false);
                    else
                        item.Status = OptimizerStatus.Failed;
                    throw;
                }

                Guid actualGuid = _readActive();
                if (actualGuid == Guid.Empty)
                {
                    item.Status = OptimizerStatus.Failed;
                    throw new InvalidOperationException("Could not verify the active power plan.");
                }
                bool success = result == 0 && actualGuid == targetScheme;
                item.RecordObservedValue(actualGuid.ToString(), success);
                var finalStatus = item.Status;
                string actualStr = GetPlanFriendlyName(actualGuid);

                // 5. Return Result
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = finalStatus,
                    BeforeValue = beforeStr,
                    TargetValue = targetStr,
                    ActualValue = actualStr,
                    Message = success ? $"Power plan set to {actualStr}" : "Failed to set power scheme",
                    Duration = sw.Elapsed
                };
            }
            catch (Exception ex)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message,
                    Duration = sw.Elapsed
                };
            }
        }

        public async Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "PowerPlan");
            if (item == null || !Guid.TryParse(item.BeforeValue, out Guid originalGuid) || originalGuid == Guid.Empty)
            {
                return new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No power plan snapshot", Duration = sw.Elapsed };
            }

            // Check if the mutation actually occurred during ApplyAsync
            if (!item.IsRestorable || !item.IsMutated)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Skipped,
                    Message = "Optimization was not successfully applied previously, skipping restore.",
                    Duration = sw.Elapsed
                };
            }

            try
            {
                // 1. Query BEFORE
                Guid currentSchemeGuid = _readActive();
                if (currentSchemeGuid == Guid.Empty)
                    throw new InvalidOperationException("Could not verify the active Windows power plan.");
                string beforeStr = GetPlanFriendlyName(currentSchemeGuid);

                if (currentSchemeGuid == originalGuid)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        BeforeValue = beforeStr,
                        TargetValue = GetPlanFriendlyName(originalGuid),
                        ActualValue = beforeStr,
                        Message = "Original power plan is already active",
                        Duration = sw.Elapsed
                    };
                }

                if (RestoreValueGuard.Check(this, item, currentSchemeGuid.ToString(),
                    snapshot.IsPowerPlanExperiment ? item.TargetValue : null) is { } guarded)
                    return guarded;

                // 2. Apply
                uint res = await _setter.SetActiveSchemeAsync(originalGuid, new PowerSchemeSetContext(snapshot.Id, currentSchemeGuid, true)).ConfigureAwait(false);

                // 3. Query ACTUAL
                Guid actualGuid = _readActive();
                string actualStr = GetPlanFriendlyName(actualGuid);

                // 4. Verify
                bool success = (res == 0) && (actualGuid == originalGuid);
                var finalStatus = success ? OptimizerStatus.Success : OptimizerStatus.Failed;

                // 5. Return Result
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = finalStatus,
                    BeforeValue = beforeStr,
                    TargetValue = GetPlanFriendlyName(originalGuid),
                    ActualValue = actualStr,
                    Message = success ? $"Restored power plan to {actualStr}" : "Failed to restore original power plan",
                    Duration = sw.Elapsed
                };
            }
            catch (Exception ex)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message,
                    Duration = sw.Elapsed
                };
            }
        }

        public static Guid GetBestHighPerformanceScheme()
        {
            try { return SelectHighPerformanceScheme(EnumerateAllSchemes()); }
            catch { return Guid.Empty; }
        }

        private static Guid SelectHighPerformanceScheme(IReadOnlyList<(Guid Guid, string Name)> schemes)
        {
            var high = schemes.FirstOrDefault(scheme => scheme.Guid == NativeMethods.GUID_MIN_POWER_SAVINGS ||
                scheme.Guid == GUID_OEM_HIGH_PERFORMANCE_1 || scheme.Guid == GUID_OEM_HIGH_PERFORMANCE_2).Guid;
            return high != Guid.Empty ? high : schemes.FirstOrDefault(scheme =>
                scheme.Guid != NativeMethods.GUID_TYPICAL_POWER_SAVINGS && scheme.Guid != NativeMethods.GUID_MAX_POWER_SAVINGS).Guid;
        }

        public static List<(Guid Guid, string Name)> EnumerateAllSchemes()
        {
            var list = new List<(Guid Guid, string Name)>();
            const uint accessScheme = 16;
            const int guidSize = 16;
            IntPtr buffer = Marshal.AllocHGlobal(guidSize);
            try
            {
                for (uint index = 0; ; index++)
                {
                    uint size = guidSize;
                    if (NativeMethods.PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, accessScheme,
                        index, buffer, ref size) != 0 || size != guidSize) break;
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
            try
            {
                return NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref guid, IntPtr.Zero, IntPtr.Zero, buffer, ref bytes) == 0
                    ? Marshal.PtrToStringUni(buffer) : null;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public static Guid GetActiveSchemeGuid()
        {
            if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    return Marshal.PtrToStructure<Guid>(ptr);
                }
                finally
                {
                    NativeMethods.LocalFree(ptr);
                }
            }
            return Guid.Empty;
        }

        public static string GetPlanFriendlyName(Guid g)
        {
            if (g == NativeMethods.GUID_MIN_POWER_SAVINGS) return "High Performance";
            if (g == NativeMethods.GUID_TYPICAL_POWER_SAVINGS) return "Balanced";
            if (g == NativeMethods.GUID_MAX_POWER_SAVINGS) return "Power Saver";
            if (g == NativeMethods.GUID_ULTIMATE_PERFORMANCE) return "Ultimate Performance";
            if (g == GUID_OEM_HIGH_PERFORMANCE_1) return "High Performance (OEM)";
            if (g == GUID_OEM_HIGH_PERFORMANCE_2) return "High Performance (Laptop AC)";

            return $"Custom Scheme ({g.ToString().Substring(0, 8)}...)";
        }
    }
}
