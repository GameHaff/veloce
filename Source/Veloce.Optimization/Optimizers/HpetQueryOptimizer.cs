using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Management;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public class HpetQueryOptimizer : ISystemAudit
    {
        public string Id => "HPET";
        public string Name => LocalizationManager.Instance["Opt_HPET"];
        public string Description => LocalizationManager.Instance["Opt_HPET_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;
        public string CategoryKey => "Audit";
        public string TechnicalTarget => @"WMI Win32_PnPEntity PNP0103 (Read-Only)";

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

        public async Task<OptimizationResult> AuditAsync()
        {
            var sw = Stopwatch.StartNew();
            string status = await QueryCurrentValueAsync();
            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Success,
                BeforeValue = "Queried",
                TargetValue = "Audited",
                ActualValue = status,
                Message = $"Hardware Timer Status: {status}",
                Duration = sw.Elapsed
            };
        }
    }
}
