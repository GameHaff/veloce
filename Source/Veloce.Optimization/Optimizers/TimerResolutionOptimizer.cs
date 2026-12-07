using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    public class TimerResolutionOptimizer : IOptimizer
    {
        private static int _activeRequestCount;

        public string Id => "TimerResolution";
        public string Name => LocalizationManager.Instance["Opt_TimerResolution"];
        public string Description => LocalizationManager.Instance["Opt_TimerResolution_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;
        public OptimizationScope Scope => OptimizationScope.Session;
        public string CategoryKey => "Gaming";
        public bool RequiresElevation => false;
        public bool RequiresReboot => false;
        public string TechnicalTarget => "ntdll!NtSetTimerResolution (5000 = 0.50ms during game session)";
        public string TargetValueDisplay => "0.50ms";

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

        public async Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            string cur = await QueryCurrentValueAsync().ConfigureAwait(false);
            bool active = Volatile.Read(ref _activeRequestCount) > 0;
            return new OptimizerLiveState(active ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default, cur, cur);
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
                    Message = "Experimental timer resolution is disabled by default in Safe/Gaming profiles",
                    Duration = sw.Elapsed
                });
            }

            try
            {
                if (NativeMethods.NtQueryTimerResolution(out _, out _, out uint beforeCur) != 0)
                    throw new InvalidOperationException("Could not read the original timer resolution.");
                using var owner = Process.GetCurrentProcess();
                var item = snapshot.RecordPendingChange(new SnapshotItem
                {
                    Category = Id,
                    TargetName = "NtSetTimerResolution",
                    TargetProcessId = owner.Id,
                    TargetStartTime = owner.StartTime,
                    BeforeValue = beforeCur.ToString(),
                    TargetValue = "5000"
                });
                int status = NativeMethods.NtSetTimerResolution(5000, true, out uint afterCur);
                bool success = status == 0;
                if (success)
                    Interlocked.Increment(ref _activeRequestCount);

                item.Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
                item.IsMutated = success;
                item.AfterActualValue = success ? afterCur.ToString() : beforeCur.ToString();

                double beforeMs = beforeCur / 10000.0;
                double afterMs = afterCur / 10000.0;

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    BeforeValue = $"{beforeMs:0.00}ms",
                    TargetValue = "0.50ms",
                    ActualValue = $"{afterMs:0.00}ms",
                    Message = success ? $"Timer resolution adjusted to {afterMs:0.00}ms" : $"NtSetTimerResolution call failed with NTSTATUS 0x{status:X8}",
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
                var item = snapshot.Items.FirstOrDefault(i => i.Category == "TimerResolution");
                if (item == null || !item.IsRestorable || !item.IsMutated)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No timer modification found in snapshot", Duration = sw.Elapsed });
                }

                using var owner = Process.GetCurrentProcess();
                if (item.TargetProcessId is int pid &&
                    (pid != owner.Id || item.TargetStartTime != owner.StartTime))
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name,
                        Status = OptimizerStatus.Skipped, RestoreAlreadySatisfied = true,
                        Message = "Windows released the timer request when the original Veloce process exited.",
                        Duration = sw.Elapsed });

                if (!TryConsumeActiveRequest())
                {
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        Message = "No active timer resolution request is held by this process.",
                        Duration = sw.Elapsed
                    });
                }

                uint requestedRes = 5000;
                if (uint.TryParse(item.TargetValue, out uint parsed))
                {
                    requestedRes = parsed;
                }

                // Call NtSetTimerResolution with SetResolution=false to REVOKE our specific request.
                int status = NativeMethods.NtSetTimerResolution(requestedRes, false, out uint cur);
                if (status != 0)
                {
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = $"NtSetTimerResolution failed with NTSTATUS 0x{status:X8}", Duration = sw.Elapsed });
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

        private static bool TryConsumeActiveRequest()
        {
            while (true)
            {
                int current = Volatile.Read(ref _activeRequestCount);
                if (current <= 0)
                    return false;
                if (Interlocked.CompareExchange(ref _activeRequestCount, current - 1, current) == current)
                    return true;
            }
        }
    }
}
