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

        public Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false);
                if (key == null) return Task.FromResult(FailedPreparation(snapshot, "GameBar registry key is inaccessible"));
                object? value = key.GetValue("AllowAutoGameMode", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value != null && value is not int) return Task.FromResult(FailedPreparation(snapshot, "AllowAutoGameMode has an unsupported value type"));
                bool exists = value != null; int before = value is int i ? i : 0;
                if (exists && before == 1) return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, BeforeValue = "Enabled", TargetValue = "Enabled", ActualValue = "Enabled", Message = "Windows Game Mode is already enabled" }));
                var item = new SnapshotItem { Category = Id, TargetName = "AllowAutoGameMode", BeforeValue = exists ? before.ToString() : "<missing>", BeforeValueExists = exists, BeforeValueKind = exists ? key.GetValueKind("AllowAutoGameMode").ToString() : null, TargetValue = "1", IsRestorable = true };
                snapshot.Items.Add(item); return Task.FromResult(OptimizationPreparation.Ready(Id, snapshot, item));
            }
            catch (Exception ex) { return Task.FromResult(FailedPreparation(snapshot, ex.Message)); }
        }
        public Task<OptimizationResult> ApplyAsync(OptimizationPreparation preparation)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var item = preparation.RequireDurableItem(Id);
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", true))
                {
                    if (key == null) throw new InvalidOperationException("GameBar registry key is not writable");
                    key.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
                    item.IsMutated = true;
                }
                using var verify = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false); object? actual = verify?.GetValue("AllowAutoGameMode", null);
                item.AfterActualValue = actual?.ToString() ?? "<missing>"; bool success = actual is int i && i == 1; item.Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = item.Status, BeforeValue = item.BeforeValue, TargetValue = "1", ActualValue = item.AfterActualValue, Message = success ? "Windows Game Mode verified & active" : "Failed to verify Windows Game Mode", Duration = sw.Elapsed });
            }
            catch (Exception ex) { return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed }); }
        }
        private OptimizationPreparation FailedPreparation(SnapshotRecord snapshot, string message) => OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = message });
        private static RegistryValueKind ParseValueKind(string? value) => Enum.TryParse(value, out RegistryValueKind kind) ? kind : RegistryValueKind.DWord;

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew(); var item = snapshot.Items.FirstOrDefault(i => i.Category == Id && i.TargetName == "AllowAutoGameMode");
            if (item == null || !item.IsRestorable || (!item.IsMutated && !item.MutationMayHaveOccurred)) return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No GameMode snapshot", Duration = sw.Elapsed });
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", true))
                {
                    if (key == null) throw new InvalidOperationException("GameBar registry key is not writable");
                    if (item.BeforeValueExists == false) key.DeleteValue("AllowAutoGameMode", false);
                    else if (int.TryParse(item.BeforeValue, out int before)) key.SetValue("AllowAutoGameMode", before, ParseValueKind(item.BeforeValueKind));
                    else throw new InvalidOperationException("Snapshot has an invalid GameMode BeforeValue");
                }
                using var verify = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false); object? actual = verify?.GetValue("AllowAutoGameMode", null);
                bool restored = item.BeforeValueExists == false ? actual == null : actual is int i && i.ToString() == item.BeforeValue;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = restored ? OptimizerStatus.Success : OptimizerStatus.Failed, Message = restored ? "Restored Windows Game Mode settings" : "Failed to verify restoration of GameMode setting", Duration = sw.Elapsed });
            }
            catch (Exception ex) { return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed }); }
        }
    }
}
