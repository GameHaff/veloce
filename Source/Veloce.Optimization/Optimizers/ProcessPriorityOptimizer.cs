using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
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

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync() => Task.FromResult("Dynamic per game process");

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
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

            try
            {
                uint beforePriorityClass = NativeMethods.NORMAL_PRIORITY_CLASS;
                IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, gameProcess.Id);
                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        beforePriorityClass = NativeMethods.GetPriorityClass(hProc);
                        uint targetPriorityClass = profile switch
                        {
                            PerformanceProfileType.Aggressive => NativeMethods.HIGH_PRIORITY_CLASS,
                            PerformanceProfileType.Gaming => NativeMethods.HIGH_PRIORITY_CLASS,
                            PerformanceProfileType.Balanced => NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
                            _ => NativeMethods.NORMAL_PRIORITY_CLASS
                        };

                        string beforeStr = PriorityToString(beforePriorityClass);
                        string targetStr = PriorityToString(targetPriorityClass);

                        bool success = NativeMethods.SetPriorityClass(hProc, targetPriorityClass);
                        uint afterPriority = NativeMethods.GetPriorityClass(hProc);
                        string afterStr = PriorityToString(afterPriority);

                        string? execPath = null;
                        try { execPath = gameProcess.MainModule?.FileName; } catch { }

                        snapshot.Items.Add(new SnapshotItem
                        {
                            Category = "ProcessPriority",
                            TargetName = gameProcess.ProcessName,
                            TargetProcessId = gameProcess.Id,
                            TargetStartTime = GetProcessStartTimeSafe(gameProcess),
                            TargetExecutablePath = execPath,
                            BeforeValue = beforeStr,
                            TargetValue = targetStr,
                            AfterActualValue = afterStr,
                            Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                            IsRestorable = true,
                            IsMutated = success
                        });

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
                    // Typically an anti-cheat protected or elevated game process. Nothing was changed,
                    // so this must not abort (and roll back) the rest of the boost.
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        Message = "Game process is protected; priority left unchanged",
                        Duration = sw.Elapsed
                    });
                }
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message,
                    Duration = sw.Elapsed
                });
            }
        }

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
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Missing target start time; process identity cannot be verified, nothing restored.", Duration = sw.Elapsed });
            }

            try
            {
                if (item.TargetProcessId.HasValue)
                {
                    try
                    {
                        var targetProc = Process.GetProcessById(item.TargetProcessId.Value);
                        if (targetProc.HasExited)
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Process has already exited naturally.", Duration = sw.Elapsed });
                        }

                        var startTime = GetProcessStartTimeSafe(targetProc);
                        if (startTime == null || item.TargetStartTime.Value != startTime.Value)
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Process start time mismatch. Original process is gone, nothing to restore.", Duration = sw.Elapsed });
                        }
                        
                        string? mainModulePath = null;
                        try
                        {
                            mainModulePath = targetProc.MainModule?.FileName;
                        }
                        catch { }

                        if (mainModulePath != null && item.TargetExecutablePath != null &&
                            !string.Equals(mainModulePath, item.TargetExecutablePath, StringComparison.OrdinalIgnoreCase))
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Process executable path mismatch. Original process is gone, nothing to restore.", Duration = sw.Elapsed });
                        }

                        uint originalPriority = StringToPriority(item.BeforeValue);
                        IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, targetProc.Id);
                        if (hProc != IntPtr.Zero)
                        {
                            try
                            {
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
                        return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Process ID not found, it naturally exited.", Duration = sw.Elapsed });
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

        private static string PriorityToString(uint p) => p switch
        {
            NativeMethods.HIGH_PRIORITY_CLASS => "High",
            NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS => "Above Normal",
            NativeMethods.NORMAL_PRIORITY_CLASS => "Normal",
            NativeMethods.BELOW_NORMAL_PRIORITY_CLASS => "Below Normal",
            NativeMethods.IDLE_PRIORITY_CLASS => "Idle",
            _ => "Normal"
        };

        private static uint StringToPriority(string s) => s switch
        {
            "High" => NativeMethods.HIGH_PRIORITY_CLASS,
            "Above Normal" => NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
            "Below Normal" => NativeMethods.BELOW_NORMAL_PRIORITY_CLASS,
            "Idle" => NativeMethods.IDLE_PRIORITY_CLASS,
            _ => NativeMethods.NORMAL_PRIORITY_CLASS
        };
    }
}
