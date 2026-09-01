using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public class TimerOptimizer : IOptimizer
    {
        public string Id => "TimerResolution";
        public string Name => LocalizationManager.Instance["Opt_Timer"];
        public string Description => LocalizationManager.Instance["Opt_Timer_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                if (NativeMethods.NtQueryTimerResolution(out uint min, out uint max, out uint cur) == 0)
                {
                    double curMs = (double)cur / 10000.0;
                    return Task.FromResult($"Timer: {curMs:0.00}ms");
                }
            }
            catch { }
            return Task.FromResult("Timer: Default");
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            if (profile != PerformanceProfileType.Experimental && profile != PerformanceProfileType.Aggressive)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "Experimental timer optimization is disabled by default",
                    Duration = sw.Elapsed
                });
            }

            try
            {
                NativeMethods.NtQueryTimerResolution(out uint min, out uint max, out uint beforeCur);
                // 5000 units = 0.5ms
                int status = NativeMethods.NtSetTimerResolution(5000, true, out uint afterCur);
                bool success = (status == 0);

                double beforeMs = (double)beforeCur / 10000.0;
                double afterMs = (double)afterCur / 10000.0;

                snapshot.Items.Add(new SnapshotItem
                {
                    Category = "Timer",
                    TargetName = "TimerResolution",
                    BeforeValue = beforeCur.ToString(),
                    TargetValue = "5000",
                    AfterActualValue = afterCur.ToString(),
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    IsRestorable = true
                });

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    BeforeValue = $"{beforeMs:0.00}ms",
                    TargetValue = "0.50ms",
                    ActualValue = $"{afterMs:0.00}ms",
                    Message = success ? $"Timer resolution set to {afterMs:0.00}ms" : "Failed to set timer resolution",
                    Duration = sw.Elapsed
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed });
            }
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                NativeMethods.NtSetTimerResolution(156250, false, out uint cur); // Reset to default
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Success,
                    Message = "Restored Windows timer resolution to baseline",
                    Duration = sw.Elapsed
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed });
            }
        }
    }
}
