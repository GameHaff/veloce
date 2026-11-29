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

        private const string RegistryPath = @"Software\Microsoft\GameBar";
        private const string ValueName = "AllowAutoGameMode";

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile,
            Process? gameProcess = null) => Task.FromResult(
                RegistryDwordChange.Apply(this, snapshot, Registry.CurrentUser, RegistryPath, ValueName, 1));

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) => Task.FromResult(
            RegistryDwordChange.Restore(this, snapshot, Registry.CurrentUser, RegistryPath, ValueName));
    }
}
