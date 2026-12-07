using Veloce.Core.Localization;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers
{
    public class GameModeOptimizer : IOptimizer
    {
        private const string RegistryPath = @"Software\Microsoft\GameBar";
        private const string ValueName = "AllowAutoGameMode";

        public string Id => "GameMode";
        public string Name => LocalizationManager.Instance["Opt_GameMode"];
        public string Description => LocalizationManager.Instance["Opt_GameMode_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Persistent;
        public string CategoryKey => "Gaming";
        public bool RequiresElevation => false;
        public bool RequiresReboot => false;
        public string TechnicalTarget => $@"HKCU\{RegistryPath}\{ValueName} (REG_DWORD)";
        public string TargetValueDisplay => "1 (Game Mode ON)";

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
                int val = (int)(key?.GetValue(ValueName, 1) ?? 1);
                return Task.FromResult(val == 1 ? "Game Mode: ON" : "Game Mode: OFF");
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
                using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
                object? raw = key?.GetValue(ValueName);
                int val = raw is int num ? num : 1;
                string display = val == 1 ? "Game Mode: ON" : "Game Mode: OFF";
                var status = raw is int numVal && numVal == 1
                    ? OptimizerLiveStatus.Optimized
                    : val == 1 ? OptimizerLiveStatus.Default : OptimizerLiveStatus.Custom;
                return Task.FromResult(new OptimizerLiveState(status, display, raw?.ToString() ?? string.Empty));
            }
            catch
            {
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
            }
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile,
            Process? gameProcess = null) => Task.FromResult(
                RegistryDwordChange.Apply(this, snapshot, Registry.CurrentUser, RegistryPath, ValueName, 1));

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) => Task.FromResult(
            RegistryDwordChange.Restore(this, snapshot, Registry.CurrentUser, RegistryPath, ValueName));
    }
}
