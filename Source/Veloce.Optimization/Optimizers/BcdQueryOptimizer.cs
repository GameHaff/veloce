using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.Optimization.Optimizers;

public class BcdQueryOptimizer : ISystemAudit
{
    public string Id => "BCD";
    public string Name => LocalizationManager.Instance["Opt_BCD"];
    public string Description => LocalizationManager.Instance["Opt_BCD_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;
    public string CategoryKey => "Audit";
    public string TechnicalTarget => "bcdedit.exe /enum {current} (Read-Only)";
    public bool IsSupported() => true;

    public Task<string> QueryCurrentValueAsync() => Task.Run(async () =>
    {
        try
        {
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var psi = new ProcessStartInfo { FileName = string.IsNullOrWhiteSpace(sys) ? "bcdedit.exe" : Path.Combine(sys, "bcdedit.exe"), Arguments = "/enum {current}", RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
                var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
                try
                {
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                    string output = await outTask.ConfigureAwait(false);
                    _ = await errTask.ConfigureAwait(false);
                    if (proc.ExitCode != 0) return "BCD: Elevation required (Read-Only)";
                    if (HasEnabledBcdFlag(output, "useplatformclock")) return "BCD: useplatformclock enabled (Yes)";
                    if (HasEnabledBcdFlag(output, "disabledynamictick")) return "BCD: disabledynamictick enabled (Yes)";
                }
                catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } }
            }
        }
        catch { }
        return "BCD: Windows Standard Clock Configuration";
    });

    private static bool HasEnabledBcdFlag(string output, string key) =>
        output.Split('\n').Any(line =>
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith(key, StringComparison.OrdinalIgnoreCase)) return false;
            var parts = trimmed.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 && (parts[^1].Equals("Yes", StringComparison.OrdinalIgnoreCase) || parts[^1].Equals("True", StringComparison.OrdinalIgnoreCase));
        });

    public async Task<OptimizationResult> AuditAsync()
    {
        var sw = Stopwatch.StartNew();
        string bcdState = await QueryCurrentValueAsync();
        return new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Success, BeforeValue = "Audited", TargetValue = "Safe Baseline", ActualValue = bcdState, Message = $"BCD State: {bcdState} (Safety Policy: Read-Only)", Duration = sw.Elapsed };
    }
}
