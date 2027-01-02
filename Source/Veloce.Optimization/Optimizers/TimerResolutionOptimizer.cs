using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers;

public class TimerResolutionOptimizer : IOptimizer
{
    private static readonly object TimerLock = new();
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
        try { if (NativeMethods.NtQueryTimerResolution(out uint min, out uint max, out uint cur) == 0) return Task.FromResult($"{cur / 10000.0:0.00}ms (Min: {min / 10000.0:0.00}ms, Max: {max / 10000.0:0.00}ms)"); } catch { }
        return Task.FromResult("Default (15.6ms)");
    }

    public async Task<OptimizerLiveState> QueryLiveStateAsync()
    {
        string cur = await QueryCurrentValueAsync().ConfigureAwait(false);
        return new OptimizerLiveState(Volatile.Read(ref _activeRequestCount) > 0 ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default, cur, cur);
    }

    public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        var sw = Stopwatch.StartNew();
        if (profile != PerformanceProfileType.Experimental && profile != PerformanceProfileType.Aggressive)
            return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, LocalizationManager.Instance["Opt_TimerDisabledByProfile"], duration: sw.Elapsed));
        try
        {
            if (NativeMethods.NtQueryTimerResolution(out _, out _, out uint beforeCur) != 0) throw new InvalidOperationException("Could not read the original timer resolution.");
            using var owner = Process.GetCurrentProcess();
            var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = "NtSetTimerResolution", TargetProcessId = owner.Id, TargetStartTime = owner.StartTime.ToUniversalTime(), BeforeValue = beforeCur.ToString(), TargetValue = "5000" });
            int status = 0;
            uint afterCur = beforeCur;
            lock (TimerLock)
            {
                if (_activeRequestCount == 0)
                {
                    status = NativeMethods.NtSetTimerResolution(5000, true, out afterCur);
                    if (status == 0) _activeRequestCount = 1;
                }
                else
                {
                    if (NativeMethods.NtQueryTimerResolution(out _, out _, out uint cur) == 0) afterCur = cur;
                    _activeRequestCount++;
                }
            }
            bool success = status == 0;
            item.Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
            item.IsMutated = success;
            item.AfterActualValue = success ? afterCur.ToString() : beforeCur.ToString();
            return Task.FromResult(RegistryDwordChange.Result(this, item.Status,
                success ? $"Timer resolution adjusted to {afterCur / 10000.0:0.00}ms" : $"NtSetTimerResolution call failed with NTSTATUS 0x{status:X8}",
                before: $"{beforeCur / 10000.0:0.00}ms", target: "0.50ms", actual: $"{afterCur / 10000.0:0.00}ms", duration: sw.Elapsed,
                messageKey: success ? null : "Opt_Fail_TimerNtStatus", messageArgs: success ? null : [$"0x{status:X8}"]));
        }
        catch (Exception ex) { return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, duration: sw.Elapsed)); }
    }

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "TimerResolution");
            if (item == null || !item.IsRestorable || !item.IsMutated) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No timer modification found in snapshot", duration: sw.Elapsed));
            using var owner = Process.GetCurrentProcess();
            var ownerStartUtc = owner.StartTime.ToUniversalTime();
            var itemStartUtc = item.TargetStartTime?.Kind == DateTimeKind.Utc ? item.TargetStartTime.Value : item.TargetStartTime?.ToUniversalTime();
            if (item.TargetProcessId is int pid && (pid != owner.Id || itemStartUtc != ownerStartUtc))
                return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Windows released the timer request when the original Veloce process exited.", alreadySatisfied: true, duration: sw.Elapsed));
            int status = 0;
            uint cur = 0;
            bool revoked = false;
            lock (TimerLock)
            {
                if (_activeRequestCount <= 0)
                    return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No active timer resolution request is held by this process.", alreadySatisfied: true, duration: sw.Elapsed));
                if (_activeRequestCount > 1)
                {
                    _activeRequestCount--;
                }
                else
                {
                    uint req = uint.TryParse(item.TargetValue, out uint parsed) ? parsed : 5000;
                    status = NativeMethods.NtSetTimerResolution(req, false, out cur);
                    if (status == 0) { _activeRequestCount = 0; revoked = true; }
                }
            }
            return Task.FromResult(status != 0
                ? RegistryDwordChange.Result(this, OptimizerStatus.Failed, $"NtSetTimerResolution failed with NTSTATUS 0x{status:X8}", duration: sw.Elapsed, messageKey: "Opt_Fail_TimerNtStatus", messageArgs: [$"0x{status:X8}"])
                : RegistryDwordChange.Result(this, OptimizerStatus.Success,
                    revoked ? $"Revoked timer resolution request. Current active resolution: {cur / 10000.0:0.00}ms" : "Released shared timer resolution reference; another active session still holds it.", duration: sw.Elapsed));
        }
        catch (Exception ex) { return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, duration: sw.Elapsed)); }
    }
}
