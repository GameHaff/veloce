using Veloce.Core.Localization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public class PowerPlanOptimizer : IOptimizer
    {
        public string Id => "PowerPlan";
        public string Name => LocalizationManager.Instance["Opt_PowerPlan"];
        public string Description => LocalizationManager.Instance["Opt_PowerPlan_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;

        public static readonly Guid GUID_OEM_HIGH_PERFORMANCE_1 = new Guid("8d8b1b6a-966d-4bf1-825a-02142648e613");
        public static readonly Guid GUID_OEM_HIGH_PERFORMANCE_2 = new Guid("b1302cdd-e652-498a-a66c-d95f39192055");

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            Guid activeGuid = GetActiveSchemeGuid();
            return Task.FromResult(GetPlanFriendlyName(activeGuid));
        }

        public Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            try
            {
                Guid before = GetActiveSchemeGuid();
                if (before == Guid.Empty) return Task.FromResult(FailedPreparation(snapshot, "Failed to query current power scheme"));
                Guid target = GetBestHighPerformanceScheme();
                if (target == Guid.Empty) return Task.FromResult(FailedPreparation(snapshot, "Could not locate a valid high performance scheme"));
                if (before == target) return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult
                { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, BeforeValue = GetPlanFriendlyName(before), TargetValue = GetPlanFriendlyName(target), ActualValue = GetPlanFriendlyName(before), Message = "Power plan is already optimal" }));
                var item = new SnapshotItem { Category = Id, TargetName = "ActivePowerScheme", BeforeValue = before.ToString(), TargetValue = target.ToString(), IsRestorable = true };
                snapshot.Items.Add(item);
                return Task.FromResult(OptimizationPreparation.Ready(Id, snapshot, item, new OptimizationResult
                { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Running, BeforeValue = GetPlanFriendlyName(before), TargetValue = GetPlanFriendlyName(target) }));
            }
            catch (Exception ex) { return Task.FromResult(FailedPreparation(snapshot, ex.Message)); }
        }

        public Task<OptimizationResult> ApplyAsync(OptimizationPreparation preparation)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var item = preparation.RequireDurableItem(Id);
                if (!Guid.TryParse(item.TargetValue, out Guid target)) throw new InvalidOperationException("Prepared power plan target is invalid.");
                uint setResult = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target);
                item.IsMutated = setResult == 0;
                Guid actual = GetActiveSchemeGuid();
                item.AfterActualValue = actual.ToString();
                bool success = item.IsMutated && actual == target;
                item.Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = item.Status,
                    BeforeValue = GetPlanFriendlyName(Guid.Parse(item.BeforeValue)), TargetValue = GetPlanFriendlyName(target), ActualValue = GetPlanFriendlyName(actual),
                    Message = success ? $"Power plan set to {GetPlanFriendlyName(actual)}" : "Failed to set or verify power scheme", Duration = sw.Elapsed });
            }
            catch (Exception ex) { return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed }); }
        }

        private OptimizationPreparation FailedPreparation(SnapshotRecord snapshot, string message) => OptimizationPreparation.Complete(Id, snapshot,
            new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = message });

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "PowerPlan");
            if (item == null || !Guid.TryParse(item.BeforeValue, out Guid originalGuid))
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No power plan snapshot", Duration = sw.Elapsed });
            }

            // A failed verification may still follow a successful native mutation.
            if (!item.IsRestorable || (!item.IsMutated && !item.MutationMayHaveOccurred))
            {
                return Task.FromResult(new OptimizationResult 
                { 
                    OptimizerName = Name, 
                    Status = OptimizerStatus.Skipped, 
                    Message = "Optimization was not successfully applied previously, skipping restore.", 
                    Duration = sw.Elapsed 
                });
            }

            try
            {
                // 1. Query BEFORE
                Guid currentSchemeGuid = GetActiveSchemeGuid();
                string beforeStr = GetPlanFriendlyName(currentSchemeGuid);
                
                if (currentSchemeGuid == originalGuid)
                {
                    return Task.FromResult(new OptimizationResult 
                    { 
                        OptimizerName = Name, 
                        Status = OptimizerStatus.Skipped, 
                        BeforeValue = beforeStr,
                        TargetValue = GetPlanFriendlyName(originalGuid),
                        ActualValue = beforeStr,
                        Message = "Original power plan is already active", 
                        Duration = sw.Elapsed 
                    });
                }

                // 2. Apply
                uint res = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref originalGuid);
                
                // 3. Query ACTUAL
                Guid actualGuid = GetActiveSchemeGuid();
                string actualStr = GetPlanFriendlyName(actualGuid);
                
                // 4. Verify
                bool success = (res == 0) && (actualGuid == originalGuid);
                var finalStatus = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
                
                // 5. Return Result
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = finalStatus,
                    BeforeValue = beforeStr,
                    TargetValue = GetPlanFriendlyName(originalGuid),
                    ActualValue = actualStr,
                    Message = success ? $"Restored power plan to {actualStr}" : "Failed to restore original power plan",
                    Duration = sw.Elapsed
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message,
                    Duration = sw.Elapsed
                });
            }
        }

        public static Guid GetBestHighPerformanceScheme()
        {
            try
            {
                var schemes = EnumerateAllSchemes();
                
                // 1. Look for known OEM or Standard High Performance schemes
                foreach (var (guid, name) in schemes)
                {
                    if (guid == NativeMethods.GUID_MIN_POWER_SAVINGS ||
                        guid == GUID_OEM_HIGH_PERFORMANCE_1 ||
                        guid == GUID_OEM_HIGH_PERFORMANCE_2)
                    {
                        return guid;
                    }
                }

                // If only Balanced and non-balanced schemes exist, take the non-balanced one
                var nonBalanced = schemes.FirstOrDefault(s => s.Guid != NativeMethods.GUID_TYPICAL_POWER_SAVINGS && s.Guid != NativeMethods.GUID_MAX_POWER_SAVINGS);
                if (nonBalanced.Guid != Guid.Empty) return nonBalanced.Guid;
            }
            catch { }

            return Guid.Empty;
        }

        public static List<(Guid Guid, string Name)> EnumerateAllSchemes()
        {
            var list = new List<(Guid Guid, string Name)>();
            try
            {
                var psi = new ProcessStartInfo("powercfg", "/list")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();

                    foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.Contains("GUID:"))
                        {
                            var match = Regex.Match(line, @"([0-9a-fA-F\-]{36})");
                            if (match.Success && Guid.TryParse(match.Groups[1].Value, out Guid g))
                            {
                                list.Add((g, g.ToString()));
                            }
                        }
                    }
                }
            }
            catch { }


            return list;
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
