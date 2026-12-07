using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers
{
    public class GameDvrOptimizer : IOptimizer
    {
        internal const string GameConfigStorePath = @"System\GameConfigStore";
        internal const string GameDvrEnabledValue = "GameDVR_Enabled";
        internal const string GameDvrPolicyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
        internal const string AppCaptureEnabledValue = "AppCaptureEnabled";

        public string Id => "GameDvr";
        public string Name => LocalizationManager.Instance["Opt_GameDvr"];
        public string Description => LocalizationManager.Instance["Opt_GameDvr_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "Gaming";
        public bool RequiresElevation => false;
        public bool RequiresReboot => false;
        public string TechnicalTarget => $@"HKCU\{GameConfigStorePath}\{GameDvrEnabledValue}, HKCU\{GameDvrPolicyPath}\{AppCaptureEnabledValue} (REG_DWORD)";
        public string TargetValueDisplay => "0 (Game DVR Disabled)";

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                string dvr = RegistryDwordChange.Read(Registry.CurrentUser, GameConfigStorePath, GameDvrEnabledValue);
                string cap = RegistryDwordChange.Read(Registry.CurrentUser, GameDvrPolicyPath, AppCaptureEnabledValue);
                return Task.FromResult(dvr == "0" && cap == "0"
                    ? "Game DVR: OFF (Disabled)"
                    : $"Game DVR: {(dvr == "0" ? "0" : "Default/1")}, AppCapture: {(cap == "0" ? "0" : "Default/1")}");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            try
            {
                string dvr = RegistryDwordChange.Read(Registry.CurrentUser, GameConfigStorePath, GameDvrEnabledValue);
                string cap = RegistryDwordChange.Read(Registry.CurrentUser, GameDvrPolicyPath, AppCaptureEnabledValue);

                if (dvr == "0" && cap == "0")
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Optimized, "Game DVR: OFF", "0,0"));

                if ((string.IsNullOrEmpty(dvr) || dvr == "1") && (string.IsNullOrEmpty(cap) || cap == "1"))
                    return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, "Game DVR: ON (Default)", $"{dvr},{cap}"));

                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Custom, $"GameDVR={dvr}, AppCapture={cap}", $"{dvr},{cap}"));
            }
            catch
            {
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
            }
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var r1 = RegistryDwordChange.Apply(this, snapshot, Registry.CurrentUser, GameConfigStorePath, GameDvrEnabledValue, 0);
            if (r1.Status == OptimizerStatus.Failed)
                return Task.FromResult(r1);

            var r2 = RegistryDwordChange.Apply(this, snapshot, Registry.CurrentUser, GameDvrPolicyPath, AppCaptureEnabledValue, 0);
            if (r2.Status == OptimizerStatus.Failed)
                return Task.FromResult(r2);

            if (r1.Status == OptimizerStatus.Skipped && r2.Status == OptimizerStatus.Skipped)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "Game DVR background recording is already disabled."
                });
            }

            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Success,
                BeforeValue = $"{r1.BeforeValue ?? "-"}/{r2.BeforeValue ?? "-"}",
                TargetValue = "0/0",
                ActualValue = "0/0",
                Message = "Disabled Xbox Game DVR background capture safely."
            });
        }

        public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            if (string.Equals(item.TargetName, GameDvrEnabledValue, StringComparison.OrdinalIgnoreCase))
            {
                return RegistryDwordChange.RestoreItemAsync(
                    this, snapshot, Registry.CurrentUser, GameConfigStorePath, GameDvrEnabledValue, item);
            }

            if (string.Equals(item.TargetName, AppCaptureEnabledValue, StringComparison.OrdinalIgnoreCase))
            {
                return RegistryDwordChange.RestoreItemAsync(
                    this, snapshot, Registry.CurrentUser, GameDvrPolicyPath, AppCaptureEnabledValue, item);
            }

            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Failed,
                Message = $"Unknown GameDVR snapshot target '{item.TargetName}'."
            });
        }

        public async Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var items = snapshot.Items.Where(i => i.Category == Id && i.NeedsRestore).ToArray();
            if (items.Length == 0)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No Game DVR changes require restoration."
                };
            }

            bool anySuccess = false;
            bool allAlreadySatisfied = true;
            foreach (var item in items)
            {
                var res = await RestoreItemAsync(snapshot, item).ConfigureAwait(false);
                if (res.Status == OptimizerStatus.Failed)
                    return res;
                if (res.Status == OptimizerStatus.Success)
                    anySuccess = true;
                if (!res.RestoreAlreadySatisfied)
                    allAlreadySatisfied = false;
            }

            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = anySuccess ? OptimizerStatus.Success : OptimizerStatus.Skipped,
                RestoreAlreadySatisfied = !anySuccess && allAlreadySatisfied,
                Message = anySuccess ? "Restored Game DVR registry settings." : "Original Game DVR settings already present."
            };
        }
    }
}
