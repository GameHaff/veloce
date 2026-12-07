using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers
{
    public class BcdQueryOptimizer : ISystemAudit
    {
        public string Id => "BCD";
        public string Name => LocalizationManager.Instance["Opt_BCD"];
        public string Description => LocalizationManager.Instance["Opt_BCD_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;
        public string CategoryKey => "Audit";
        public string TechnicalTarget => "bcdedit.exe /enum {current} (Read-Only)";

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            return Task.Run(async () =>
            {
                try
                {
                    string systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
                    string bcdPath = string.IsNullOrWhiteSpace(systemDir) ? "bcdedit.exe" : System.IO.Path.Combine(systemDir, "bcdedit.exe");
                    var psi = new ProcessStartInfo
                    {
                        FileName = bcdPath,
                        Arguments = "/enum {current}",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
                        var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
                        var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
                        try
                        {
                            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                            string output = await outTask.ConfigureAwait(false);
                            _ = await errTask.ConfigureAwait(false);
                            if (output.Contains("useplatformclock", StringComparison.OrdinalIgnoreCase))
                            {
                                return "BCD: useplatformclock present";
                            }
                            if (output.Contains("disabledynamictick", StringComparison.OrdinalIgnoreCase))
                            {
                                return "BCD: disabledynamictick present";
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            try { proc.Kill(entireProcessTree: true); } catch { }
                        }
                    }
                }
                catch { }
                return "BCD: Windows Standard Clock Configuration";
            });
        }

        public async Task<OptimizationResult> AuditAsync()
        {
            var sw = Stopwatch.StartNew();
            string bcdState = await QueryCurrentValueAsync();
            return new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Success,
                BeforeValue = "Audited",
                TargetValue = "Safe Baseline",
                ActualValue = bcdState,
                Message = $"BCD State: {bcdState} (Safety Policy: Read-Only)",
                Duration = sw.Elapsed
            };
        }
    }
}
