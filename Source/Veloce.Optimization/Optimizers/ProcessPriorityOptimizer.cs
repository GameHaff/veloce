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
        private readonly IProcessPriorityBackend _backend;
        public ProcessPriorityOptimizer() : this(new WindowsProcessPriorityBackend()) { }
        public ProcessPriorityOptimizer(IProcessPriorityBackend backend)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        }

        public string Id => "ProcessPriority";
        public string Name => LocalizationManager.Instance["Opt_ProcessPriority"];
        public string Description => LocalizationManager.Instance["Opt_ProcessPriority_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync() => Task.FromResult("Dynamic per game process");

        public Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (gameProcess == null || gameProcess.HasExited) return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, Message = "No active game process target found" }));
            IntPtr handle = IntPtr.Zero;
            try
            {
                DateTime? start = GetProcessStartTimeSafe(gameProcess); string? path = null;
                try { path = gameProcess.MainModule?.FileName; } catch { }
                if (start == null || string.IsNullOrWhiteSpace(path)) return Task.FromResult(FailedPreparation(snapshot, "Process identity could not be captured before mutation"));
                handle = _backend.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, gameProcess.Id);
                if (handle == IntPtr.Zero) return Task.FromResult(FailedPreparation(snapshot, "Could not open process to query original priority"));
                uint before = _backend.GetPriorityClass(handle); if (before == 0) return Task.FromResult(FailedPreparation(snapshot, "Could not query original process priority"));
                uint target = profile is PerformanceProfileType.Aggressive or PerformanceProfileType.Gaming ? NativeMethods.HIGH_PRIORITY_CLASS : profile == PerformanceProfileType.Balanced ? NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS : NativeMethods.NORMAL_PRIORITY_CLASS;
                if (before == target) return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Skipped, BeforeValue = PriorityToString(before), TargetValue = PriorityToString(target), ActualValue = PriorityToString(before), Message = "Process priority is already at target" }));
                var item = new SnapshotItem { Category = Id, TargetName = gameProcess.ProcessName, TargetProcessId = gameProcess.Id, TargetStartTime = start, TargetExecutablePath = path, BeforeValue = PriorityToString(before), TargetValue = PriorityToString(target), IsRestorable = true };
                snapshot.Items.Add(item); return Task.FromResult(OptimizationPreparation.Ready(Id, snapshot, item));
            }
            catch (Exception ex) { return Task.FromResult(FailedPreparation(snapshot, ex.Message)); }
            finally { if (handle != IntPtr.Zero) _backend.CloseHandle(handle); }
        }
        public Task<OptimizationResult> ApplyAsync(OptimizationPreparation preparation)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var item = preparation.RequireDurableItem(Id);
                if (!item.TargetProcessId.HasValue || item.TargetStartTime == null || string.IsNullOrWhiteSpace(item.TargetExecutablePath)) throw new InvalidOperationException("Prepared process identity is incomplete.");
                using var target = _backend.FindProcess(item.TargetProcessId.Value);
                if (target.HasExited || target.StartTime != item.TargetStartTime || !string.Equals(target.ExecutablePath, item.TargetExecutablePath, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Prepared process identity no longer matches.");
                IntPtr handle = _backend.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, target.Id);
                if (handle == IntPtr.Zero) throw new InvalidOperationException("Could not open prepared process for mutation.");
                try
                {
                    uint targetPriority = StringToPriority(item.TargetValue); bool set = _backend.SetPriorityClass(handle, targetPriority); item.IsMutated = set;
                    uint actual = _backend.GetPriorityClass(handle); item.AfterActualValue = PriorityToString(actual); bool success = set && actual == targetPriority; item.Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = item.Status, BeforeValue = item.BeforeValue, TargetValue = item.TargetValue, ActualValue = item.AfterActualValue, Message = success ? $"Process priority set to {item.AfterActualValue}" : "Failed to adjust or verify priority", Duration = sw.Elapsed });
                }
                finally { _backend.CloseHandle(handle); }
            }
            catch (Exception ex) { return Task.FromResult(new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message, Duration = sw.Elapsed }); }
        }
        private OptimizationPreparation FailedPreparation(SnapshotRecord snapshot, string message) => OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult { OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed, Message = message });

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var sw = Stopwatch.StartNew();
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "ProcessPriority");
            if (item == null || !item.IsRestorable || (!item.IsMutated && !item.MutationMayHaveOccurred))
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
                        using var targetProc = _backend.FindProcess(item.TargetProcessId.Value);
                        if (targetProc.HasExited)
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Process has already exited naturally.", Duration = sw.Elapsed });
                        }

                        var startTime = targetProc.StartTime;
                        if (startTime == null || item.TargetStartTime.Value != startTime.Value)
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Process start time mismatch.", Duration = sw.Elapsed });
                        }
                        
                        string? mainModulePath = null;
                        try
                        {
                            mainModulePath = targetProc.ExecutablePath;
                        }
                        catch { }

                        if (!string.Equals(mainModulePath, item.TargetExecutablePath, StringComparison.OrdinalIgnoreCase))
                        {
                            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Process executable path mismatch.", Duration = sw.Elapsed });
                        }

                        uint originalPriority = StringToPriority(item.BeforeValue);
                        IntPtr hProc = _backend.OpenProcess(NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, targetProc.Id);
                        if (hProc != IntPtr.Zero)
                        {
                            try
                            {
                                bool success = _backend.SetPriorityClass(hProc, originalPriority);
                                if (!success)
                                {
                                    return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Failed to restore priority.", Duration = sw.Elapsed });
                                }
                                
                                uint afterPriority = _backend.GetPriorityClass(hProc);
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
                                _backend.CloseHandle(hProc);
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
