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

namespace Veloce.Optimization.Optimizers
{
    internal enum EcoQosActionOutcome
    {
        Success,
        AccessDenied,
        ProcessExited,
        IdentityMismatch,
        Failed
    }

    internal interface IEcoQosBackend
    {
        EcoQosActionOutcome DisableEcoQos(int processId, DateTime expectedStartTimeUtc, string? expectedExecutablePath, out string message);
        EcoQosActionOutcome RestoreEcoQos(int processId, DateTime expectedStartTimeUtc, string? expectedExecutablePath, out string message);
    }

    internal sealed class WindowsEcoQosBackend : IEcoQosBackend
    {
        public EcoQosActionOutcome DisableEcoQos(int processId, DateTime expectedStartTimeUtc, string? expectedExecutablePath, out string message) =>
            ApplyThrottling(processId, expectedStartTimeUtc, expectedExecutablePath,
                controlMask: NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                stateMask: 0,
                out message);

        public EcoQosActionOutcome RestoreEcoQos(int processId, DateTime expectedStartTimeUtc, string? expectedExecutablePath, out string message) =>
            ApplyThrottling(processId, expectedStartTimeUtc, expectedExecutablePath,
                controlMask: 0,
                stateMask: 0,
                out message);

        private static EcoQosActionOutcome ApplyThrottling(
            int processId,
            DateTime expectedStartTimeUtc,
            string? expectedExecutablePath,
            uint controlMask,
            uint stateMask,
            out string message)
        {
            if (string.IsNullOrWhiteSpace(expectedExecutablePath))
            {
                message = "Missing target executable path for process identity verification.";
                return EcoQosActionOutcome.IdentityMismatch;
            }

            IntPtr hProc = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION,
                false,
                processId);

            if (hProc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 5)
                {
                    message = LocalizationManager.Instance["Opt_PriorityAccessDenied"];
                    return EcoQosActionOutcome.AccessDenied;
                }
                if (err == 87) // ERROR_INVALID_PARAMETER when PID does not exist
                {
                    message = "Process has already exited.";
                    return EcoQosActionOutcome.ProcessExited;
                }
                message = $"OpenProcess failed with Win32 error {err}.";
                return EcoQosActionOutcome.Failed;
            }

            try
            {
                if (!NativeMethods.GetProcessTimes(hProc, out long creationFileTime, out long exitTime, out _, out _))
                {
                    message = "Could not query process creation time.";
                    return EcoQosActionOutcome.IdentityMismatch;
                }

                if (exitTime != 0)
                {
                    message = "Process has already exited.";
                    return EcoQosActionOutcome.ProcessExited;
                }

                DateTime actualStartUtc = DateTime.FromFileTimeUtc(creationFileTime);
                if (actualStartUtc != expectedStartTimeUtc)
                {
                    message = "Process start time mismatch (PID reused).";
                    return EcoQosActionOutcome.IdentityMismatch;
                }

                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (!NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref len))
                {
                    message = "Could not verify process executable path.";
                    return EcoQosActionOutcome.IdentityMismatch;
                }

                string actualPath = sb.ToString(0, len);
                if (!string.Equals(actualPath, expectedExecutablePath, StringComparison.OrdinalIgnoreCase))
                {
                    message = "Process executable path mismatch.";
                    return EcoQosActionOutcome.IdentityMismatch;
                }

                var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
                {
                    Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                    ControlMask = controlMask,
                    StateMask = stateMask
                };

                bool ok = NativeMethods.SetProcessInformation(
                    hProc,
                    NativeMethods.PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                    ref state,
                    (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    message = err == 5
                        ? LocalizationManager.Instance["Opt_PriorityAccessDenied"]
                        : $"SetProcessInformation(ProcessPowerThrottling) failed ({err}).";
                    return err == 5 ? EcoQosActionOutcome.AccessDenied : EcoQosActionOutcome.Failed;
                }

                message = controlMask == 0
                    ? "Restored OS-managed EcoQoS power throttling policy."
                    : "Disabled EcoQoS power throttling on game process.";
                return EcoQosActionOutcome.Success;
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }
    }

    public class ProcessEcoQosOptimizer : IOptimizer
    {
        private readonly IEcoQosBackend _backend;

        public ProcessEcoQosOptimizer()
            : this(new WindowsEcoQosBackend())
        {
        }

        internal ProcessEcoQosOptimizer(IEcoQosBackend backend)
        {
            _backend = backend;
        }

        public string Id => "ProcessEcoQos";
        public string Name => LocalizationManager.Instance["Opt_ProcessEcoQos"];
        public string Description => LocalizationManager.Instance["Opt_ProcessEcoQos_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Session;
        public string CategoryKey => "Gaming";
        public bool RequiresElevation => false;
        public bool RequiresReboot => false;
        public string TechnicalTarget => "Kernel32!SetProcessInformation(ProcessPowerThrottling · EcoQoS OFF)";
        public string TargetValueDisplay => "EcoQoS Disabled (High Performance Scheduling)";

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync() => Task.FromResult("Dynamic per game process");

        public Task<OptimizerLiveState> QueryLiveStateAsync() =>
            Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, "Dynamic per game process", "Session"));

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (gameProcess == null || gameProcess.HasExited)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No active game process target found."
                });
            }

            try
            {
                string? execPath = gameProcess.MainModule?.FileName;
                DateTime startUtc = gameProcess.StartTime.ToUniversalTime();
                return ApplyCoreAsync(snapshot, gameProcess.Id, gameProcess.ProcessName, startUtc, execPath);
            }
            catch (Exception ex) when (ex is Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    MessageKey = "Opt_PriorityAccessDenied",
                    Message = LocalizationManager.Instance["Opt_PriorityAccessDenied"]
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message
                });
            }
        }

        internal Task<OptimizationResult> ApplyCoreAsync(
            SnapshotRecord snapshot,
            int processId,
            string processName,
            DateTime startTimeUtc,
            string? executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = "Could not verify the target process identity."
                });
            }

            var item = snapshot.RecordPendingChange(new SnapshotItem
            {
                Category = Id,
                TargetName = processName,
                TargetProcessId = processId,
                TargetStartTime = startTimeUtc,
                TargetExecutablePath = executablePath,
                BeforeValue = "OsManaged",
                TargetValue = "EcoQosDisabled"
            });

            var outcome = _backend.DisableEcoQos(processId, startTimeUtc, executablePath, out string message);
            if (outcome == EcoQosActionOutcome.Success)
            {
                item.RecordObservedValue("EcoQosDisabled", true);
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Success,
                    BeforeValue = "OsManaged",
                    TargetValue = "EcoQosDisabled",
                    ActualValue = "EcoQosDisabled",
                    Message = message
                });
            }

            item.RecordObservedValue("OsManaged", false);
            if (outcome == EcoQosActionOutcome.AccessDenied)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    MessageKey = "Opt_PriorityAccessDenied",
                    Message = message
                });
            }

            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                RiskLevel = RiskLevel,
                Status = OptimizerStatus.Failed,
                Message = message
            });
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var item = snapshot.Items.FirstOrDefault(i => i.Category == Id && i.NeedsRestore);
            if (item == null)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No restorable EcoQoS modification found."
                });
            }

            return RestoreItemAsync(snapshot, item);
        }

        public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            if (!item.NeedsRestore)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No restorable EcoQoS modification found."
                });
            }

            if (!item.TargetProcessId.HasValue || !item.TargetStartTime.HasValue)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = "Missing target process identity metadata for EcoQoS restoration."
                });
            }

            DateTime startUtc = item.TargetStartTime.Value.Kind == DateTimeKind.Utc
                ? item.TargetStartTime.Value
                : item.TargetStartTime.Value.ToUniversalTime();

            var outcome = _backend.RestoreEcoQos(item.TargetProcessId.Value, startUtc, item.TargetExecutablePath, out string message);
            return Task.FromResult(outcome switch
            {
                EcoQosActionOutcome.Success => new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Success,
                    Message = message
                },
                EcoQosActionOutcome.ProcessExited => new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    RestoreAlreadySatisfied = true,
                    Message = message
                },
                _ => new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = message
                }
            });
        }
    }
}
