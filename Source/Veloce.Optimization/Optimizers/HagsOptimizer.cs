using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers;

public class HagsOptimizer : ISystemAudit
{
    public string Id => "HAGS";
    public string Name => LocalizationManager.Instance["Opt_HAGS"];
    public string Description => LocalizationManager.Instance["Opt_HAGS_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public string CategoryKey => "Audit";
    public string TechnicalTarget => @"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode (Read-Only)";
    public bool RequiresReboot => true;

    public bool IsSupported()
    {
        try { using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", false); return key?.GetValue("HwSchMode") != null; }
        catch { return false; }
    }

    public Task<string> QueryCurrentValueAsync()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", false);
            if (key?.GetValue("HwSchMode") is { } val)
                return Task.FromResult(Convert.ToInt32(val) == 2 ? "HAGS: Enabled (Hardware Active)" : "HAGS: Disabled");
        }
        catch { }
        return Task.FromResult("HAGS: Driver Default / Unsupported");
    }

    public Task<OptimizationResult> AuditAsync()
    {
        var sw = Stopwatch.StartNew();
        bool supported = IsSupported();
        int? mode = null;
        if (supported)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", false);
                if (key?.GetValue("HwSchMode") is { } val) mode = Convert.ToInt32(val);
            }
            catch { }
        }
        string actual = !supported ? "Unsupported GPU Driver" : mode == 2 ? "HAGS Enabled (HwSchMode=2)" : $"HAGS Disabled (HwSchMode={mode?.ToString() ?? "Unknown"})";
        string message = !supported ? "HAGS not supported by current display driver" : mode == 2 ? "HAGS hardware scheduling is enabled (Read-Only audit)" : "HAGS is supported by the driver but currently disabled (Read-Only audit)";
        return Task.FromResult(new OptimizationResult
        {
            OptimizerName = Name, RiskLevel = RiskLevel,
            Status = supported ? OptimizerStatus.Success : OptimizerStatus.Unsupported,
            BeforeValue = "Query Status", TargetValue = "Hardware Audit",
            ActualValue = actual, Message = message, Duration = sw.Elapsed
        });
    }
}
