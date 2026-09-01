using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Management;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public class HpetQueryOptimizer : IOptimizer
    {
        public string Id => "HPET";
        public string Name => LocalizationManager.Instance["Opt_HPET"];
        public string Description => LocalizationManager.Instance["Opt_HPET_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    using var searcher = new ManagementObjectSearcher("SELECT Name, DeviceID, Status FROM Win32_PnPEntity WHERE Name LIKE '%High precision event timer%' OR DeviceID LIKE '%PNP0103%'");
                    foreach (var obj in searcher.Get())
                    {
                        string status = obj["Status"]?.ToString() ?? "OK";
                        return $"HPET Device Detected ({status})";
                    }
                }
                catch { }
                return "HPET: Standard ACPI Timer active";
            });
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            string status = QueryCurrentValueAsync().GetAwaiter().GetResult();
            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Success,
                BeforeValue = "Queried",
                TargetValue = "Audited",
                ActualValue = status,
                Message = $"Hardware Timer Status: {status}",
                Duration = sw.Elapsed
            });
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "HPET is read-only audited", Duration = TimeSpan.Zero });
        }
    }
}
