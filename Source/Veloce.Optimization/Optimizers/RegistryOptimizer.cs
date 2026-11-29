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

        private const string RegistryPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
        private const string ValueName = "SystemResponsiveness";

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile,
            Process? gameProcess = null) => Task.FromResult(
                RegistryDwordChange.Apply(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName, 0));

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) => Task.FromResult(
            RegistryDwordChange.Restore(this, snapshot, Registry.LocalMachine, RegistryPath, ValueName));
    }
}
