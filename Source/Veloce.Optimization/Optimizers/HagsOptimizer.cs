using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers
{
    public class HagsOptimizer : IOptimizer
    {
        public string Id => "HAGS";
        public string Name => LocalizationManager.Instance["Opt_HAGS"];
        public string Description => LocalizationManager.Instance["Opt_HAGS_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public bool RequiresReboot => true;

        public bool IsSupported()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", false);
                return key?.GetValue("HwSchMode") != null;
            }
            catch
            {
                return false;
            }
        }

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", false);
                object? val = key?.GetValue("HwSchMode");
                if (val != null)
                {
                    int mode = Convert.ToInt32(val);
                    return Task.FromResult(mode == 2 ? "HAGS: Enabled (Hardware Active)" : "HAGS: Disabled");
                }
            }
            catch { }
            return Task.FromResult("HAGS: Driver Default / Unsupported");
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            bool supported = IsSupported();
            string statusStr = supported ? "HAGS Supported (WDDM 2.7+)" : "Unsupported GPU Driver";

            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = supported ? OptimizerStatus.Success : OptimizerStatus.Unsupported,
                BeforeValue = "Query Status",
                TargetValue = "Hardware Audit",
                ActualValue = statusStr,
                Message = supported ? "HAGS hardware capability verified (Driver active)" : "HAGS not supported by current display driver",
                Duration = sw.Elapsed
            });
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            return Task.FromResult(new OptimizationResult 
            { 
                OptimizerName = Name, 
                Status = OptimizerStatus.Skipped, 
                Message = "HAGS is driver managed; no restoration required", 
                Duration = TimeSpan.Zero 
            });
        }
    }
}
