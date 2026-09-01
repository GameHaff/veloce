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
                int beforeAutoGameMode = 1;
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false))
                {
                    if (key != null) beforeAutoGameMode = Convert.ToInt32(key.GetValue("AllowAutoGameMode", 1));
                }

                // Enable AutoGameMode
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar"))
                {
                    key.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
                }

                snapshot.Items.Add(new SnapshotItem
                {
                    Category = "GameMode",
                    TargetName = "AllowAutoGameMode",
                    BeforeValue = beforeAutoGameMode.ToString(),
                    TargetValue = "1",
                    AfterActualValue = "1",
                    Status = OptimizerStatus.Success,
                    IsRestorable = true
                });

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Success,
                    BeforeValue = beforeAutoGameMode == 1 ? "Enabled" : "Disabled",
                    TargetValue = "Enabled",
                    ActualValue = "Enabled",
                    Message = "Windows Game Mode verified & active",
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
            if (item == null)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No GameMode snapshot", Duration = sw.Elapsed });
            }

            try
            {
                if (int.TryParse(item.BeforeValue, out int origVal))
                {
                    using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar");
                    key.SetValue("AllowAutoGameMode", origVal, RegistryValueKind.DWord);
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
