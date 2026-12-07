using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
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
        public string TargetValueDisplay => "High / AboveNormal (per-game session)";

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync() => Task.FromResult("Dynamic per game process");

        public Task<OptimizerLiveState> QueryLiveStateAsync() =>
            Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Default, "Dynamic per game process", "Session"));

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            if (snapshot.RequestedProfile?.Priority == ProcessPriorityLevel.Unchanged)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name, Status = OptimizerStatus.Skipped,
                    Message = LocalizationManager.Instance["Games_ProfileKeepCurrent"]
                });
            }
            if (gameProcess == null || gameProcess.HasExited)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No active game process target found",
                    Duration = sw.Elapsed
                });
            }

            int originalItemCount = snapshot.Items.Count;
            try
            {
                uint beforePriorityClass = NativeMethods.NORMAL_PRIORITY_CLASS;
                IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, gameProcess.Id);
                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        beforePriorityClass = NativeMethods.GetPriorityClass(hProc);
                        if (beforePriorityClass == 0 || PriorityToString(beforePriorityClass) == "Unknown")
                            throw new InvalidOperationException("The original process priority could not be restored safely.");
                        uint targetPriorityClass = snapshot.RequestedProfile?.Priority switch
                        {
                            ProcessPriorityLevel.High => NativeMethods.HIGH_PRIORITY_CLASS,
                            ProcessPriorityLevel.AboveNormal => NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
                            ProcessPriorityLevel.Normal => NativeMethods.NORMAL_PRIORITY_CLASS,
                            _ => profile switch
                            {
                                PerformanceProfileType.Aggressive => NativeMethods.HIGH_PRIORITY_CLASS,
                                PerformanceProfileType.Gaming => NativeMethods.HIGH_PRIORITY_CLASS,
                                PerformanceProfileType.Balanced => NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
                                _ => NativeMethods.NORMAL_PRIORITY_CLASS
                            }
                        };

                        if (targetPriorityClass != NativeMethods.NORMAL_PRIORITY_CLASS &&
                            ConfigurationManager.Current.KeepNormalPriorityOnBattery &&
                            NativeMethods.GetSystemPowerStatus(out var power) && power.AcLineStatus == 0)
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel,
                                Status = OptimizerStatus.Skipped, Message = LocalizationManager.Instance["Opt_PriorityBatterySkip"] });
                        }

                        string beforeStr = PriorityToString(beforePriorityClass);
                        string targetStr = PriorityToString(targetPriorityClass);

                        if (beforePriorityClass == targetPriorityClass)
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name,
                                Status = OptimizerStatus.Skipped, Message = "Process priority is already at the selected value." });
                        string? execPath = gameProcess.MainModule?.FileName;
                        var start = GetProcessStartTimeSafe(gameProcess);
                        if (execPath == null || start == null || !IsSameProcess(hProc, start.Value))
                            throw new InvalidOperationException("Could not verify the target process identity.");

                        var item = snapshot.RecordPendingChange(new SnapshotItem
                        {
                            Category = Id,
                            TargetName = gameProcess.ProcessName,
                            TargetProcessId = gameProcess.Id,
                            TargetStartTime = start,
                            TargetExecutablePath = execPath,
                            BeforeValue = beforeStr,
                            TargetValue = targetStr
                        });
                        bool set = NativeMethods.SetPriorityClass(hProc, targetPriorityClass);
                        uint afterPriority = NativeMethods.GetPriorityClass(hProc);
                        if (afterPriority == 0) throw new InvalidOperationException("Could not verify process priority.");
                        string afterStr = PriorityToString(afterPriority);
                        bool success = set && afterPriority == targetPriorityClass;
                        if (afterStr != "Unknown") item.RecordObservedValue(afterStr, success);

                        return Task.FromResult(new OptimizationResult
                        {
                            OptimizerName = Name,
                            RiskLevel = RiskLevel,
                            Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                            BeforeValue = beforeStr,
                            TargetValue = targetStr,
                            ActualValue = afterStr,
                            Message = success ? $"Process priority set to {afterStr}" : "Failed to adjust priority",
                            Duration = sw.Elapsed
                        });
                    }
                    finally
                    {
                        NativeMethods.CloseHandle(hProc);
                    }
                }
                else
                {
                    int error = Marshal.GetLastWin32Error();
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = error == 5 ? OptimizerStatus.Skipped : OptimizerStatus.Failed,
                        MessageKey = error == 5 ? "Opt_PriorityAccessDenied" : null,
                        Message = error == 5 ? LocalizationManager.Instance["Opt_PriorityAccessDenied"] :
                            "Could not open process with required permissions",
                        Duration = sw.Elapsed
                    });
                }
            }
            catch (Exception ex)
            {
                bool accessDeniedBeforeWrite = IsAccessDeniedBeforeWrite(ex, snapshot.Items.Count != originalItemCount);
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = accessDeniedBeforeWrite ? OptimizerStatus.Skipped : OptimizerStatus.Failed,
                    MessageKey = accessDeniedBeforeWrite ? "Opt_PriorityAccessDenied" : null,
                    Message = accessDeniedBeforeWrite ? LocalizationManager.Instance["Opt_PriorityAccessDenied"] : ex.Message,
                    Duration = sw.Elapsed
                });
            }
        }

        internal static bool IsAccessDeniedBeforeWrite(Exception exception, bool journaled) =>
            !journaled && (exception is Win32Exception { NativeErrorCode: 5 } or UnauthorizedAccessException);

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "ProcessPriority");
            if (item == null || !item.IsRestorable || !item.IsMutated)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No restorable priority modification found", Duration = sw.Elapsed });
            }

            if (item.TargetStartTime == null)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Missing target start time for verification.", Duration = sw.Elapsed });
            }

            try
            {
                if (item.TargetProcessId.HasValue)
                {
                    try
                    {
                        using var targetProc = Process.GetProcessById(item.TargetProcessId.Value);
                        if (targetProc.HasExited)
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, RestoreAlreadySatisfied = true, Message = "Process has already exited naturally.", Duration = sw.Elapsed });
                        }

                        var startTime = GetProcessStartTimeSafe(targetProc);
                        if (startTime == null || item.TargetStartTime.Value != startTime.Value)
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Process start time mismatch.", Duration = sw.Elapsed });
                        }
                        
                        string? mainModulePath = null;
                        try
                        {
                            mainModulePath = targetProc.MainModule?.FileName;
                        }
                        catch { }

                        if (!string.Equals(mainModulePath, item.TargetExecutablePath, StringComparison.OrdinalIgnoreCase))
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Process executable path mismatch.", Duration = sw.Elapsed });
                        }

                        uint originalPriority = StringToPriority(item.BeforeValue);
                        if (originalPriority == 0)
                            throw new InvalidOperationException("The snapshot does not contain a supported original priority.");
                        IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, targetProc.Id);
                        if (hProc != IntPtr.Zero)
                        {
                            try
                            {
                                if (!IsSameProcess(hProc, item.TargetStartTime.Value))
                                    throw new InvalidOperationException("The opened process no longer matches the snapshot.");
                                uint current = NativeMethods.GetPriorityClass(hProc);
                                if (current == originalPriority)
                                    return Task.FromResult(new OptimizationResult { OptimizerName = Name,
                                        Status = OptimizerStatus.Skipped, RestoreAlreadySatisfied = true,
                                        Message = "Original process priority is already active.",
                                        Duration = sw.Elapsed });
                                string observed = PriorityToString(current);
                                if (observed == "Unknown")
                                    throw new InvalidOperationException("Could not verify a supported current process priority.");
                                if (RestoreValueGuard.Check(this, item, observed) is { } guarded)
                                    return Task.FromResult(guarded);
                                bool success = NativeMethods.SetPriorityClass(hProc, originalPriority);
                                if (!success)
                                {
                                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Failed to restore priority.", Duration = sw.Elapsed });
                                }
                                
                                uint afterPriority = NativeMethods.GetPriorityClass(hProc);
                                if (afterPriority != originalPriority)
                                {
                                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Restored priority mismatch.", Duration = sw.Elapsed });
                                }

                                return Task.FromResult(new OptimizationResult
                                {
                                    OptimizerName = Name,
                                    Status = OptimizerStatus.Success,
                                    Message = $"Restored priority to {item.BeforeValue}",
                                    Duration = sw.Elapsed
                                });
                            }
                            finally
                            {
                                NativeMethods.CloseHandle(hProc);
                            }
                        }
                        else
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Could not open process with required permissions.", Duration = sw.Elapsed });
                        }
                    }
                    catch (ArgumentException)
                    {
                        return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, RestoreAlreadySatisfied = true, Message = "Process ID not found, it naturally exited.", Duration = sw.Elapsed });
                    }
                }

                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "No target process ID.", Duration = sw.Elapsed });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message,
                    Duration = sw.Elapsed
                });
            }
        }

        private DateTime? GetProcessStartTimeSafe(Process proc)
        {
            try
            {
                return proc.StartTime;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsSameProcess(IntPtr handle, DateTime startTime) =>
            NativeMethods.GetProcessTimes(handle, out long creationTime, out _, out _, out _) &&
            DateTime.FromFileTimeUtc(creationTime) == startTime.ToUniversalTime();

        private static string PriorityToString(uint p) => p switch
        {
            NativeMethods.HIGH_PRIORITY_CLASS => "High",
            NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS => "Above Normal",
            NativeMethods.NORMAL_PRIORITY_CLASS => "Normal",
            NativeMethods.BELOW_NORMAL_PRIORITY_CLASS => "Below Normal",
            NativeMethods.IDLE_PRIORITY_CLASS => "Idle",
            _ => "Unknown"
        };

        private static uint StringToPriority(string s) => s switch
        {
            "High" => NativeMethods.HIGH_PRIORITY_CLASS,
            "Above Normal" => NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
            "Below Normal" => NativeMethods.BELOW_NORMAL_PRIORITY_CLASS,
            "Idle" => NativeMethods.IDLE_PRIORITY_CLASS,
            "Normal" => NativeMethods.NORMAL_PRIORITY_CLASS,
            _ => 0
        };
    }
}
