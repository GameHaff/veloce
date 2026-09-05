using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public class TimerResolutionOptimizer : IOptimizer
    {
        public string Id => "TimerResolution";
        public string Name => LocalizationManager.Instance["Opt_TimerResolution"];
        public string Description => LocalizationManager.Instance["Opt_TimerResolution_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync()
        {
            try
            {
                if (NativeMethods.NtQueryTimerResolution(out uint min, out uint max, out uint cur) == 0)
                {
                    double curMs = (double)cur / 10000.0;
                    return Task.FromResult($"{curMs:0.00}ms (Min: {min / 10000.0:0.00}ms, Max: {max / 10000.0:0.00}ms)");
                }
            }
            catch { }
            return Task.FromResult("Default (15.6ms)");
        }

        public Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (profile != PerformanceProfileType.Experimental && profile != PerformanceProfileType.Aggressive)
                return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, Message = "Experimental timer resolution is disabled by default in Safe/Gaming profiles" }));
            try
            {
                int status = NativeMethods.NtQueryTimerResolution(out _, out _, out uint before);
                if (status != 0) return Task.FromResult(FailedPreparation(snapshot, $"NtQueryTimerResolution failed with NTSTATUS {status}"));
                var item = new SnapshotItem { Category = Id, TargetName = "NtSetTimerResolution", BeforeValue = before.ToString(), TargetValue = "5000", IsRestorable = true };
                snapshot.Items.Add(item); return Task.FromResult(OptimizationPreparation.Ready(Id, snapshot, item));
            }
            catch (Exception ex) { return Task.FromResult(FailedPreparation(snapshot, ex.Message)); }
        }
        public Task<OptimizationResult> ApplyAsync(OptimizationPreparation preparation)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var item = preparation.RequireDurableItem(Id); if (!uint.TryParse(item.TargetValue, out uint target)) throw new InvalidOperationException("Prepared timer target is invalid.");
                int status = NativeMethods.NtSetTimerResolution(target, true, out uint actual); item.IsMutated = status == 0; item.AfterActualValue = actual.ToString(); item.Status = item.IsMutated ? OptimizerStatus.Success : OptimizerStatus.Failed;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = item.Status, BeforeValue = $"{uint.Parse(item.BeforeValue) / 10000.0:0.00}ms", TargetValue = $"{target / 10000.0:0.00}ms", ActualValue = $"{actual / 10000.0:0.00}ms", Message = item.IsMutated ? $"Timer resolution adjusted to {actual / 10000.0:0.00}ms" : $"NtSetTimerResolution failed with NTSTATUS {status}", Duration = sw.Elapsed });
            }
            catch (Exception ex) { return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed }); }
        }
        private OptimizationPreparation FailedPreparation(SnapshotRecord snapshot, string message) => OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = message });

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var item = snapshot.Items.FirstOrDefault(i => i.Category == "TimerResolution");
                if (item == null || !item.IsRestorable || (!item.IsMutated && !item.MutationMayHaveOccurred))
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No timer modification found in snapshot", Duration = sw.Elapsed });
                }

                uint requestedRes = 5000;
                if (uint.TryParse(item.TargetValue, out uint parsed))
                {
                    requestedRes = parsed;
                }

                // Call NtSetTimerResolution with SetResolution=false to REVOKE our specific request.
                // Note: Timer resolution is a global system state. We are only releasing our specific request,
                // so the actual resolution might remain lower if another application requested it.
                // Do NOT set a hardcoded 15.6ms baseline globally.
                int status = NativeMethods.NtSetTimerResolution(requestedRes, false, out uint cur); 
                if (status < 0)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"NtSetTimerResolution failed with NTSTATUS {status}", Duration = sw.Elapsed });
                }
                
                double restoredMs = (double)cur / 10000.0;
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Success,
                    Message = $"Revoked timer resolution request. Current active resolution: {restoredMs:0.00}ms",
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
