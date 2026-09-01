using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers
{
    public class RegistryOptimizer : IOptimizer
    {
        public string Id => "Registry";
        public string Name => LocalizationManager.Instance["Opt_Registry"];
        public string Description => LocalizationManager.Instance["Opt_Registry_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Advanced;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile");
                object? val = key?.GetValue("SystemResponsiveness");
                return Task.FromResult($"SystemResponsiveness: {val ?? "Default (20)"}");
            }
            catch
            {
                return Task.FromResult("Default (Requires Admin for query)");
            }
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                // SystemResponsiveness
                object? beforeSysResp = 20;
                try
                {
                    using var readKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", false);
                    if (readKey != null) beforeSysResp = readKey.GetValue("SystemResponsiveness", 20);
                }
                catch { }

                bool written = false;
                try
                {
                    using var writeKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", true);
                    if (writeKey != null)
                    {
                        writeKey.SetValue("SystemResponsiveness", 0, RegistryValueKind.DWord);
                        written = true;
                    }
                }
                catch { }

                snapshot.Items.Add(new SnapshotItem
                {
                    Category = "Registry",
                    TargetName = "SystemResponsiveness",
                    BeforeValue = beforeSysResp?.ToString() ?? "20",
                    TargetValue = "0",
                    AfterActualValue = written ? "0" : beforeSysResp?.ToString(),
                    Status = written ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                    ErrorMessage = written ? null : "Requires Administrator Privileges",
                    IsRestorable = written
                });

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = written ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                    BeforeValue = beforeSysResp?.ToString() ?? "20",
                    TargetValue = "0",
                    ActualValue = written ? "0" : (beforeSysResp?.ToString() ?? "20"),
                    Message = written ? "SystemResponsiveness set to 0 (Gaming priority)" : "Skipped (Requires Admin rights)",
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
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "Registry" && i.TargetName == "SystemResponsiveness");
            if (item == null || !item.IsRestorable)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No restorable registry item", Duration = sw.Elapsed });
            }

            try
            {
                if (int.TryParse(item.BeforeValue, out int origVal))
                {
                    using var writeKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", true);
                    writeKey?.SetValue("SystemResponsiveness", origVal, RegistryValueKind.DWord);
                }

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Success,
                    Message = $"Restored SystemResponsiveness to {item.BeforeValue}",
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
    }
}
