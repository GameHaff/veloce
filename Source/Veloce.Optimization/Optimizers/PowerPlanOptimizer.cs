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

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                Guid currentSchemeGuid = GetActiveSchemeGuid();
                if (currentSchemeGuid == Guid.Empty)
                {
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = "Failed to query current power scheme",
                        Duration = sw.Elapsed
                    });
                }

                string beforeStr = GetPlanFriendlyName(currentSchemeGuid);
                Guid targetScheme = GetBestHighPerformanceScheme();
                string targetStr = GetPlanFriendlyName(targetScheme);

                // Set new power scheme via Win32 Native API
                uint setRes = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref targetScheme);
                bool success = (setRes == 0);

                // Verify actual state in kernel
                Guid actualGuid = GetActiveSchemeGuid();
                string actualStr = GetPlanFriendlyName(actualGuid);

                snapshot.Items.Add(new SnapshotItem
                {
                    Category = "PowerPlan",
                    TargetName = "ActivePowerScheme",
                    BeforeValue = currentSchemeGuid.ToString(),
                    TargetValue = targetScheme.ToString(),
                    AfterActualValue = actualGuid.ToString(),
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    IsRestorable = true
                });

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    BeforeValue = beforeStr,
                    TargetValue = targetStr,
                    ActualValue = actualStr,
                    Message = success ? $"Power plan set to {actualStr}" : "Failed to set power scheme",
                    Duration = sw.Elapsed
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message,
                    Duration = sw.Elapsed
                });
            }
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "PowerPlan");
            if (item == null || !Guid.TryParse(item.BeforeValue, out Guid originalGuid))
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No power plan snapshot", Duration = sw.Elapsed });
            }

            try
            {
                uint res = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref originalGuid);
                bool success = (res == 0);

                Guid actualGuid = GetActiveSchemeGuid();
                string restoredName = GetPlanFriendlyName(actualGuid);

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    Message = success ? $"Restored power plan to {restoredName}" : "Failed to restore original power plan",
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

            return GUID_OEM_HIGH_PERFORMANCE_1;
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

            if (list.Count == 0)
            {
                list.Add((NativeMethods.GUID_TYPICAL_POWER_SAVINGS, "Balanced"));
                list.Add((GUID_OEM_HIGH_PERFORMANCE_1, "High Performance (OEM)"));
            }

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
