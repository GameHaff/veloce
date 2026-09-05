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

        public Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", false);
                if (key == null) return Task.FromResult(FailedPreparation(snapshot, "SystemProfile registry key is inaccessible"));
                object? value = key.GetValue("SystemResponsiveness", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value != null && value is not int) return Task.FromResult(FailedPreparation(snapshot, "SystemResponsiveness has an unsupported value type"));
                bool exists = value != null; int before = value is int i ? i : 0;
                if (exists && before == 0) return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, BeforeValue = "0", TargetValue = "0", ActualValue = "0", Message = "SystemResponsiveness is already optimized" }));
                var item = new SnapshotItem { Category = Id, TargetName = "SystemResponsiveness", BeforeValue = exists ? before.ToString() : "<missing>", BeforeValueExists = exists, BeforeValueKind = exists ? key.GetValueKind("SystemResponsiveness").ToString() : null, TargetValue = "0", IsRestorable = true };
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
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", true))
                { if (key == null) throw new InvalidOperationException("SystemProfile registry key is not writable"); key.SetValue("SystemResponsiveness", 0, RegistryValueKind.DWord); item.IsMutated = true; }
                using var actualKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", false);
                object? actualObject = actualKey?.GetValue("SystemResponsiveness", null); int? actual = actualObject as int?;
                item.AfterActualValue = actual?.ToString() ?? "<missing>"; bool success = actual == 0; item.Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = item.Status, BeforeValue = item.BeforeValue, TargetValue = "0", ActualValue = item.AfterActualValue, Message = success ? "SystemResponsiveness set to 0 (Gaming priority)" : "Failed to verify SystemResponsiveness", Duration = sw.Elapsed });
            }
            catch (Exception ex) { return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed }); }
        }
        private OptimizationPreparation FailedPreparation(SnapshotRecord snapshot, string message) => OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = message });
        private static RegistryValueKind ParseValueKind(string? value) => Enum.TryParse(value, out RegistryValueKind kind) ? kind : RegistryValueKind.DWord;

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == Id && i.TargetName == "SystemResponsiveness");
            if (item == null || !item.IsRestorable || (!item.IsMutated && !item.MutationMayHaveOccurred)) return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No restorable registry item", Duration = sw.Elapsed });
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", true))
                {
                    if (key == null) throw new InvalidOperationException("SystemProfile registry key is not writable");
                    if (item.BeforeValueExists == false) key.DeleteValue("SystemResponsiveness", false);
                    else if (int.TryParse(item.BeforeValue, out int before)) key.SetValue("SystemResponsiveness", before, ParseValueKind(item.BeforeValueKind));
                    else throw new InvalidOperationException("Snapshot has an invalid registry BeforeValue");
                }
                using var verify = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", false);
                object? actual = verify?.GetValue("SystemResponsiveness", null);
                bool restored = item.BeforeValueExists == false ? actual == null : actual is int i && i.ToString() == item.BeforeValue;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = restored ? OptimizerStatus.Success : OptimizerStatus.Failed, Message = restored ? $"Restored SystemResponsiveness to {item.BeforeValue}" : "Failed to verify restoration of SystemResponsiveness", Duration = sw.Elapsed });
            }
            catch (Exception ex) { return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed }); }
        }
    }
}
