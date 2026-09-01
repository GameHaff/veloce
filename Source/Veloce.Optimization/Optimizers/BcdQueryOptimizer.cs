using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers
{
    public class BcdQueryOptimizer : IOptimizer
    {
        public string Id => "BCD";
        public string Name => LocalizationManager.Instance["Opt_BCD"];
        public string Description => LocalizationManager.Instance["Opt_BCD_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "bcdedit.exe",
                        Arguments = "/enum {current}",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string output = proc.StandardOutput.ReadToEnd();
                        proc.WaitForExit(3000);
                        if (output.Contains("useplatformclock", StringComparison.OrdinalIgnoreCase))
                        {
                            return "BCD: useplatformclock present";
                        }
                        if (output.Contains("disabledynamictick", StringComparison.OrdinalIgnoreCase))
                        {
                            return "BCD: disabledynamictick present";
                        }
                    }
                }
                catch { }
                return "BCD: Windows Standard Clock Configuration";
            });
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            string bcdState = QueryCurrentValueAsync().GetAwaiter().GetResult();
            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Success,
                BeforeValue = "Audited",
                TargetValue = "Safe Baseline",
                ActualValue = bcdState,
                Message = $"BCD State: {bcdState} (Safety Policy: Read-Only)",
                Duration = sw.Elapsed
            });
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "BCD is strictly protected from mutation", Duration = TimeSpan.Zero });
        }
    }
}
