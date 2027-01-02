using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers;

internal enum EcoQosActionOutcome { Success, AccessDenied, ProcessExited, IdentityMismatch, Failed }

internal interface IEcoQosBackend
{
    EcoQosActionOutcome DisableEcoQos(int processId, DateTime expectedStartTimeUtc, string? expectedExecutablePath, out string message);
    EcoQosActionOutcome RestoreEcoQos(int processId, DateTime expectedStartTimeUtc, string? expectedExecutablePath, out string message);
}

internal sealed class WindowsEcoQosBackend : IEcoQosBackend
{
    public EcoQosActionOutcome DisableEcoQos(int pid, DateTime startUtc, string? exePath, out string msg) =>
        ApplyThrottling(pid, startUtc, exePath, NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED, 0, out msg);

    public EcoQosActionOutcome RestoreEcoQos(int pid, DateTime startUtc, string? exePath, out string msg) =>
        ApplyThrottling(pid, startUtc, exePath, 0, 0, out msg);

    private static EcoQosActionOutcome ApplyThrottling(int pid, DateTime expectedStartUtc, string? expectedExePath, uint controlMask, uint stateMask, out string msg)
    {
        if (string.IsNullOrWhiteSpace(expectedExePath)) { msg = "Missing target executable path for process identity verification."; return EcoQosActionOutcome.IdentityMismatch; }
        IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            msg = err == 5 ? LocalizationManager.Instance["Opt_PriorityAccessDenied"] : err == 87 ? "Process has already exited." : $"OpenProcess failed with Win32 error {err}.";
            return err == 5 ? EcoQosActionOutcome.AccessDenied : err == 87 ? EcoQosActionOutcome.ProcessExited : EcoQosActionOutcome.Failed;
        }
        try
        {
            if (!NativeMethods.GetProcessTimes(hProc, out long creationFt, out long exitTime, out _, out _)) { msg = "Could not query process creation time."; return EcoQosActionOutcome.IdentityMismatch; }
            if (exitTime != 0) { msg = "Process has already exited."; return EcoQosActionOutcome.ProcessExited; }
            if (DateTime.FromFileTimeUtc(creationFt) != expectedStartUtc) { msg = "Process start time mismatch (PID reused)."; return EcoQosActionOutcome.IdentityMismatch; }
            var sb = new StringBuilder(1024);
            int len = sb.Capacity;
            if (!NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref len)) { msg = "Could not verify process executable path."; return EcoQosActionOutcome.IdentityMismatch; }
            if (!string.Equals(sb.ToString(0, len), expectedExePath, StringComparison.OrdinalIgnoreCase)) { msg = "Process executable path mismatch."; return EcoQosActionOutcome.IdentityMismatch; }
            var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE { Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION, ControlMask = controlMask, StateMask = stateMask };
            if (!NativeMethods.SetProcessInformation(hProc, NativeMethods.PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>()))
            {
                int err = Marshal.GetLastWin32Error();
                msg = err == 5 ? LocalizationManager.Instance["Opt_PriorityAccessDenied"] : $"SetProcessInformation(ProcessPowerThrottling) failed ({err}).";
                return err == 5 ? EcoQosActionOutcome.AccessDenied : EcoQosActionOutcome.Failed;
            }
            msg = controlMask == 0 ? "Restored OS-managed EcoQoS power throttling policy." : "Disabled EcoQoS power throttling on game process.";
            return EcoQosActionOutcome.Success;
        }
        finally { NativeMethods.CloseHandle(hProc); }
    }
}

public class ProcessEcoQosOptimizer : IOptimizer
{
    private readonly IEcoQosBackend _backend;
    public ProcessEcoQosOptimizer() : this(new WindowsEcoQosBackend()) { }
    internal ProcessEcoQosOptimizer(IEcoQosBackend backend) => _backend = backend;

    public string Id => "ProcessEcoQos";
    public string Name => LocalizationManager.Instance["Opt_ProcessEcoQos"];
    public string Description => LocalizationManager.Instance["Opt_ProcessEcoQos_Desc"];
    public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
    public OptimizationScope Scope => OptimizationScope.Session;
    public string CategoryKey => "Gaming";
    public bool RequiresElevation => false;
    public bool RequiresReboot => false;
    public string TechnicalTarget => "Kernel32!SetProcessInformation(ProcessPowerThrottling · EcoQoS OFF)";
    public string TargetValueDisplay => LocalizationManager.Instance["Opt_EcoQosTargetDisplay"];
    public bool IsSupported() => true;
    public Task<string> QueryCurrentValueAsync() => Task.FromResult(LocalizationManager.Instance["Opt_SessionDynamic"]);
    public Task<OptimizerLiveState> QueryLiveStateAsync() => Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, LocalizationManager.Instance["Opt_SessionDynamic"], "Session"));

    public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
    {
        try
        {
            if (gameProcess == null || gameProcess.HasExited) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, LocalizationManager.Instance["Opt_NoActiveGameTarget"]));
            string? exePath = ProcessPriorityOptimizer.GetExecutablePathSafe(IntPtr.Zero, gameProcess);
            return ApplyCoreAsync(snapshot, gameProcess.Id, gameProcess.ProcessName, gameProcess.StartTime.ToUniversalTime(), exePath);
        }
        catch (Exception ex) when (ex is Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException)
        { return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, MessageKey = "Opt_PriorityAccessDenied", Message = LocalizationManager.Instance["Opt_PriorityAccessDenied"] }); }
        catch (Exception ex) { return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, ex.Message)); }
    }

    internal Task<OptimizationResult> ApplyCoreAsync(SnapshotRecord snapshot, int processId, string processName, DateTime startTimeUtc, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Could not verify the target process identity."));
        var item = snapshot.RecordPendingChange(new SnapshotItem { Category = Id, TargetName = processName, TargetProcessId = processId, TargetStartTime = startTimeUtc, TargetExecutablePath = executablePath, BeforeValue = "OsManaged", TargetValue = "EcoQosDisabled" });
        var outcome = _backend.DisableEcoQos(processId, startTimeUtc, executablePath, out string message);
        if (outcome == EcoQosActionOutcome.Success) { item.RecordObservedValue("EcoQosDisabled", true); return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Success, message, before: "OsManaged", target: "EcoQosDisabled", actual: "EcoQosDisabled")); }
        item.RecordObservedValue("OsManaged", false);
        return Task.FromResult(outcome == EcoQosActionOutcome.AccessDenied
            ? new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, MessageKey = "Opt_PriorityAccessDenied", Message = message }
            : RegistryDwordChange.Result(this, OptimizerStatus.Failed, message));
    }

    public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
        snapshot.Items.FirstOrDefault(i => i.Category == Id && i.NeedsRestore) is { } item ? RestoreItemAsync(snapshot, item) : Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No restorable EcoQoS modification found."));

    public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
    {
        if (!item.NeedsRestore) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Skipped, "No restorable EcoQoS modification found."));
        if (!item.TargetProcessId.HasValue || !item.TargetStartTime.HasValue) return Task.FromResult(RegistryDwordChange.Result(this, OptimizerStatus.Failed, "Missing target process identity metadata for EcoQoS restoration."));
        DateTime startUtc = item.TargetStartTime.Value.Kind == DateTimeKind.Utc ? item.TargetStartTime.Value : item.TargetStartTime.Value.ToUniversalTime();
        var outcome = _backend.RestoreEcoQos(item.TargetProcessId.Value, startUtc, item.TargetExecutablePath, out string message);
        return Task.FromResult(outcome switch
        {
            EcoQosActionOutcome.Success => RegistryDwordChange.Result(this, OptimizerStatus.Success, message),
            EcoQosActionOutcome.ProcessExited => RegistryDwordChange.Result(this, OptimizerStatus.Skipped, message, alreadySatisfied: true),
            _ => RegistryDwordChange.Result(this, OptimizerStatus.Failed, message)
        });
    }
}
