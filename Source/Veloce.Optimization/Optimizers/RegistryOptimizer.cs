using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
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
                // 1. Query BEFORE
                int beforeSysResp = 20;
                using (var readKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", false))
                {
                    if (readKey != null) beforeSysResp = Convert.ToInt32(readKey.GetValue("SystemResponsiveness", 20));
                }

                if (beforeSysResp == 0)
                {
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        BeforeValue = "0",
                        TargetValue = "0",
                        ActualValue = "0",
                        Message = "SystemResponsiveness is already 0",
                        Duration = sw.Elapsed
                    });
                }

                // 2. Apply
                using (var writeKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", true))
                {
                    if (writeKey != null)
                    {
                        writeKey.SetValue("SystemResponsiveness", 0, RegistryValueKind.DWord);
                    }
                }

                // 3. Query ACTUAL
                int actualSysResp = beforeSysResp;
                using (var actualReadKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", false))
                {
                    if (actualReadKey != null) actualSysResp = Convert.ToInt32(actualReadKey.GetValue("SystemResponsiveness", 20));
                }

                // 4. Verify
                bool success = actualSysResp == 0;

                snapshot.Items.Add(new SnapshotItem
                {
                    Category = "Registry",
                    TargetName = "SystemResponsiveness",
                    BeforeValue = beforeSysResp.ToString(),
                    TargetValue = "0",
                    AfterActualValue = actualSysResp.ToString(),
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                    ErrorMessage = success ? null : "Requires Administrator Privileges or verification failed",
                    IsRestorable = success,
                    IsMutated = success
                });

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                    BeforeValue = beforeSysResp.ToString(),
                    TargetValue = "0",
                    ActualValue = actualSysResp.ToString(),
                    Message = success ? "SystemResponsiveness set to 0 (Gaming priority)" : "Skipped (Requires Admin rights)",
                    Duration = sw.Elapsed
                });
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                // Not elevated: nothing was written, so skip instead of aborting the boost.
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "Skipped (Requires Admin rights)",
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
            if (item == null || !item.IsRestorable || !item.IsMutated)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No restorable registry item", Duration = sw.Elapsed });
            }

            try
            {
                if (int.TryParse(item.BeforeValue, out int origVal))
                {
                    using (var writeKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", true))
                    {
                        writeKey?.SetValue("SystemResponsiveness", origVal, RegistryValueKind.DWord);
                    }
                    
                    int actualSysResp = -1;
                    using (var readKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", false))
                    {
                        if (readKey != null) actualSysResp = Convert.ToInt32(readKey.GetValue("SystemResponsiveness", 20));
                    }
                    
                    if (actualSysResp != origVal)
                    {
                        return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Failed to verify restoration of SystemResponsiveness", Duration = sw.Elapsed });
                    }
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
