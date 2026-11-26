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
    public class GameModeOptimizer : IOptimizer
    {
        public string Id => "GameMode";
        public string Name => LocalizationManager.Instance["Opt_GameMode"];
        public string Description => LocalizationManager.Instance["Opt_GameMode_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar");
                int val = (int)(key?.GetValue("AllowAutoGameMode", 1) ?? 1);
                return Task.FromResult(val == 1 ? "Game Mode: ON" : "Game Mode: OFF");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                // 1. Query BEFORE
                int beforeAutoGameMode = 1;
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false))
                {
                    if (key != null) beforeAutoGameMode = Convert.ToInt32(key.GetValue("AllowAutoGameMode", 1));
                }

                // 2. Apply
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar"))
                {
                    key.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
                }

                // 3. Query ACTUAL
                int actualAutoGameMode = 1;
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false))
                {
                    if (key != null) actualAutoGameMode = Convert.ToInt32(key.GetValue("AllowAutoGameMode", 1));
                }

                // 4. Verify
                bool success = actualAutoGameMode == 1;
                bool changed = actualAutoGameMode != beforeAutoGameMode;

                snapshot.Items.Add(new SnapshotItem
                {
                    Category = "GameMode",
                    TargetName = "AllowAutoGameMode",
                    BeforeValue = beforeAutoGameMode.ToString(),
                    TargetValue = "1",
                    AfterActualValue = actualAutoGameMode.ToString(),
                    Status = success ? OptimizerStatus.Success : changed ? OptimizerStatus.Failed : OptimizerStatus.Skipped,
                    IsRestorable = changed,
                    IsMutated = changed
                });

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = success ? OptimizerStatus.Success : changed ? OptimizerStatus.Failed : OptimizerStatus.Skipped,
                    BeforeValue = beforeAutoGameMode == 1 ? "Enabled" : "Disabled",
                    TargetValue = "Enabled",
                    ActualValue = actualAutoGameMode == 1 ? "Enabled" : "Disabled",
                    Message = success ? "Windows Game Mode verified & active" : "Failed to verify Windows Game Mode",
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
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "GameMode");
            if (item == null || !item.IsRestorable || !item.IsMutated)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No GameMode snapshot", Duration = sw.Elapsed });
            }

            try
            {
                if (int.TryParse(item.BeforeValue, out int origVal))
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar"))
                    {
                        key.SetValue("AllowAutoGameMode", origVal, RegistryValueKind.DWord);
                    }
                    
                    int actualAutoGameMode = -1;
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false))
                    {
                        if (key != null) actualAutoGameMode = Convert.ToInt32(key.GetValue("AllowAutoGameMode", 1));
                    }
                    
                    if (actualAutoGameMode != origVal)
                    {
                        return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Failed to verify restoration of GameMode setting", Duration = sw.Elapsed });
                    }
                }

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Success,
                    Message = "Restored Windows Game Mode settings",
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
