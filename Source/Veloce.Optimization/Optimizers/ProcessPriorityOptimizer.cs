using Veloce.Core.Localization;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Logging;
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

                        snapshot.Items.Add(new SnapshotItem
                        {
                            Category = "ProcessPriority",
                            TargetName = gameProcess.ProcessName,
                            BeforeValue = beforeStr,
                            TargetValue = targetStr,
                            AfterActualValue = afterStr,
                            Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed,
                            IsRestorable = true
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
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = "Could not open process with required permissions",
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
            if (item == null)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No snapshot item", Duration = sw.Elapsed });
            }

            try
            {
                var processes = Process.GetProcessesByName(item.TargetName);
                if (processes.Length > 0 && !processes[0].HasExited)
                {
                    uint originalPriority = StringToPriority(item.BeforeValue);
                    IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_SET_INFORMATION, false, processes[0].Id);
                    if (hProc != IntPtr.Zero)
                    {
                        try
                        {
                            NativeMethods.SetPriorityClass(hProc, originalPriority);
                        }
                        finally
                        {
                            NativeMethods.CloseHandle(hProc);
                        }
                    }
                }

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    Status = OptimizerStatus.Success,
                    Message = $"Restored priority to {item.BeforeValue}",
                    Duration = sw.Elapsed
                });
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
