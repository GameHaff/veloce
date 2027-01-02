using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers;

public class ProcessPriorityOptimizer : IOptimizer
{
    public string Id => "ProcessPriority";
    public string Name => LocalizationManager.Instance["Opt_ProcessPriority"];
    public string Description => LocalizationManager.Instance["Opt_ProcessPriority_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Session;
    public string CategoryKey => "Gaming";
    public bool RequiresElevation => false;
    public bool RequiresReboot => false;
    public string TechnicalTarget => "Kernel32!SetPriorityClass (PID + StartTime + ExecutablePath verified)";
    public string TargetValueDisplay => LocalizationManager.Instance["Opt_PriorityTargetDisplay"];
    public bool IsSupported() => true;
    public Task<string> QueryCurrentValueAsync() => Task.FromResult(LocalizationManager.Instance["Opt_SessionDynamic"]);
    public Task<OptimizerLiveState> QueryLiveStateAsync() => Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, LocalizationManager.Instance["Opt_SessionDynamic"], "Session"));

    public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        var sw = Stopwatch.StartNew();
        if (snapshot.RequestedProfile?.Priority == ProcessPriorityLevel.Unchanged)
            return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, LocalizationManager.Instance["Games_ProfileKeepCurrent"]));
        int originalCount = snapshot.Items.Count;
        try
        {
            if (gameProcess == null || gameProcess.HasExited)
                return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, LocalizationManager.Instance["Opt_NoActiveGameTarget"], duration: sw.Elapsed));
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, gameProcess.Id);
            if (hProc == IntPtr.Zero) return Task.FromResult(AccessResult(Marshal.GetLastWin32Error() == 5, "Could not open process with required permissions", sw.Elapsed));
            try
            {
                uint beforeClass = NativeMethods.GetPriorityClass(hProc);
                if (beforeClass == 0 || PriorityToString(beforeClass) == "Unknown") throw new InvalidOperationException("The original process priority could not be restored safely.");
                uint targetClass = snapshot.RequestedProfile?.Priority switch
                {
                    ProcessPriorityLevel.High => NativeMethods.HIGH_PRIORITY_CLASS,
                    ProcessPriorityLevel.AboveNormal => NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
                    ProcessPriorityLevel.Normal => NativeMethods.NORMAL_PRIORITY_CLASS,
                    _ => profile switch
                    {
                        PerformanceProfileType.Aggressive or PerformanceProfileType.Gaming => NativeMethods.HIGH_PRIORITY_CLASS,
                        PerformanceProfileType.Balanced => NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
                        _ => NativeMethods.NORMAL_PRIORITY_CLASS
                    }
                };
                if (targetClass != NativeMethods.NORMAL_PRIORITY_CLASS && ConfigurationManager.Current.KeepNormalPriorityOnBattery && NativeMethods.GetSystemPowerStatus(out var power) && power.AcLineStatus == 0)
                    return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, LocalizationManager.Instance["Opt_PriorityBatterySkip"]));

                string beforeStr = PriorityToString(beforeClass), targetStr = PriorityToString(targetClass);
                if (beforeClass == targetClass) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Process priority is already at the selected value."));

                string? execPath = GetExecutablePathSafe(hProc, gameProcess);
                var start = GetStartTimeUtcSafe(gameProcess);
                if (execPath == null || start == null || !IsSameProcess(hProc, start.Value)) throw new InvalidOperationException("Could not verify the target process identity.");

                var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = gameProcess.ProcessName, TargetProcessId = gameProcess.Id, TargetStartTime = start, TargetExecutablePath = execPath, BeforeValue = beforeStr, TargetValue = targetStr });
                bool set = NativeMethods.SetPriorityClass(hProc, targetClass);
                uint afterClass = NativeMethods.GetPriorityClass(hProc);
                if (afterClass == 0) throw new InvalidOperationException("Could not verify process priority.");
                string afterStr = PriorityToString(afterClass);
                bool success = set && afterClass == targetClass;
                if (afterStr != "Unknown") item.RecordObservedValue(afterStr, success);
                return Task.FromResult(RegistryDwordChange.Result(this, success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    success ? $"Process priority set to {afterStr}" : "Failed to adjust priority", before: beforeStr, target: targetStr, actual: afterStr, duration: sw.Elapsed));
            }
            finally { NativeMethods.CloseHandle(hProc); }
        }
        catch (Exception ex) { return Task.FromResult(AccessResult(IsAccessDeniedBeforeWrite(ex, snapshot.Items.Count != originalCount), ex.Message, sw.Elapsed)); }
    }

    private OptimizationResult AccessResult(bool denied, string fallbackMessage, TimeSpan duration) => new()
    {
        OptimizerName = Name, RiskLevel = RiskLevel, Status = denied ? OptimizerStatus.Skipped : OptimizerStatus.Failed,
        MessageKey = denied ? "Opt_PriorityAccessDenied" : null, Message = denied ? LocalizationManager.Instance["Opt_PriorityAccessDenied"] : fallbackMessage, Duration = duration
    };

    internal static bool IsAccessDeniedBeforeWrite(Exception exception, bool journaled) =>
        !journaled && (exception is Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException);

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
    {
        var sw = Stopwatch.StartNew();
        var item = snapshot.Items.FirstOrDefault(i => i.Category == "ProcessPriority");
        if (item == null || !item.IsRestorable || !item.IsMutated) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No restorable priority modification found", duration: sw.Elapsed));
        if (item.TargetStartTime == null) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Missing target start time for verification.", duration: sw.Elapsed));
        if (!item.TargetProcessId.HasValue) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "No target process ID.", duration: sw.Elapsed));
        try
        {
            try
            {
                using var targetProc = Process.GetProcessById(item.TargetProcessId.Value);
                if (targetProc.HasExited) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Process has already exited naturally.", alreadySatisfied: true, duration: sw.Elapsed));
                var startTimeUtc = GetStartTimeUtcSafe(targetProc);
                var expectedStartUtc = item.TargetStartTime.Value.Kind == DateTimeKind.Utc ? item.TargetStartTime.Value : item.TargetStartTime.Value.ToUniversalTime();
                if (startTimeUtc == null || expectedStartUtc != startTimeUtc.Value) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Process start time mismatch.", duration: sw.Elapsed));
                string? mainModule = GetExecutablePathSafe(IntPtr.Zero, targetProc);
                if (!string.Equals(mainModule, item.TargetExecutablePath, StringComparison.OrdinalIgnoreCase)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Process executable path mismatch.", duration: sw.Elapsed));

                uint origPriority = StringToPriority(item.BeforeValue);
                if (origPriority == 0) throw new InvalidOperationException("The snapshot does not contain a supported original priority.");
                IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, targetProc.Id);
                if (hProc == IntPtr.Zero) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Could not open process with required permissions.", duration: sw.Elapsed));
                try
                {
                    if (!IsSameProcess(hProc, expectedStartUtc)) throw new InvalidOperationException("The opened process no longer matches the snapshot.");
                    uint current = NativeMethods.GetPriorityClass(hProc);
                    if (current == origPriority) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Original process priority is already active.", alreadySatisfied: true, duration: sw.Elapsed));
                    string observed = PriorityToString(current);
                    if (observed == "Unknown") throw new InvalidOperationException("Could not verify a supported current process priority.");
                    if (RestoreValueGuard.Check(this, item, observed) is { } guarded) return Task.FromResult(guarded);
                    if (!NativeMethods.SetPriorityClass(hProc, origPriority)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Failed to restore priority.", duration: sw.Elapsed));
                    if (NativeMethods.GetPriorityClass(hProc) != origPriority) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Restored priority mismatch.", duration: sw.Elapsed));
                    return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Success, $"Restored priority to {item.BeforeValue}", duration: sw.Elapsed));
                }
                finally { NativeMethods.CloseHandle(hProc); }
            }
            catch (ArgumentException) { return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Process ID not found, it naturally exited.", alreadySatisfied: true, duration: sw.Elapsed)); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("has exited", StringComparison.OrdinalIgnoreCase))
            { return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "Process has already exited naturally.", alreadySatisfied: true, duration: sw.Elapsed)); }
        }
        catch (Exception ex) { return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message, duration: sw.Elapsed)); }
    }

    internal static string? GetExecutablePathSafe(IntPtr hProc, Process p)
    {
        bool close = false;
        IntPtr handle = hProc;
        try
        {
            if (handle == IntPtr.Zero)
            {
                handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                close = handle != IntPtr.Zero;
            }
            if (handle != IntPtr.Zero)
            {
                var sb = new System.Text.StringBuilder(1024);
                int len = sb.Capacity;
                if (NativeMethods.QueryFullProcessImageName(handle, 0, sb, ref len)) return sb.ToString(0, len);
            }
        }
        catch { }
        finally { if (close) NativeMethods.CloseHandle(handle); }
        try { return p.MainModule?.FileName; } catch { return null; }
    }

    private static DateTime? GetStartTimeUtcSafe(Process p) { try { return p.StartTime.ToUniversalTime(); } catch { return null; } }
    private static bool IsSameProcess(IntPtr handle, DateTime startUtc) => NativeMethods.GetProcessTimes(handle, out long creation, out _, out _, out _) && DateTime.FromFileTimeUtc(creation) == startUtc.ToUniversalTime();

    private static string PriorityToString(uint p) => p switch
    {
        NativeMethods.HIGH_PRIORITY_CLASS => "High", NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS => "Above Normal",
        NativeMethods.NORMAL_PRIORITY_CLASS => "Normal", NativeMethods.BELOW_NORMAL_PRIORITY_CLASS => "Below Normal",
        NativeMethods.IDLE_PRIORITY_CLASS => "Idle", _ => "Unknown"
    };

    private static uint StringToPriority(string s) => s switch
    {
        "High" => NativeMethods.HIGH_PRIORITY_CLASS, "Above Normal" => NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
        "Below Normal" => NativeMethods.BELOW_NORMAL_PRIORITY_CLASS, "Idle" => NativeMethods.IDLE_PRIORITY_CLASS,
        "Normal" => NativeMethods.NORMAL_PRIORITY_CLASS, _ => 0
    };
}
