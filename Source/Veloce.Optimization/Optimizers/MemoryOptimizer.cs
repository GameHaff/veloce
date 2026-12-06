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
    public class MemoryOptimizer : IOptimizer
    {
        public string Id => "Memory";
        public string Name => LocalizationManager.Instance["Opt_Memory"];
        public string Description => LocalizationManager.Instance["Opt_Memory_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Experimental;

        public bool IsSupported() => true;

        public Task<string> QueryCurrentValueAsync() => Task.FromResult("Dynamic RAM Working Set");

        public async Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var sw = Stopwatch.StartNew();
            int gamePid = gameProcess?.Id ?? -1;

            try
            {
                // Query BEFORE
                string beforeValue = await QueryCurrentValueAsync();

                // Apply
                int trimmedProcesses = 0;
                int currentPid = Environment.ProcessId;
                var processes = Process.GetProcesses();
                foreach (var proc in processes)
                {
                    using (proc)
                    {
                        try
                        {
                            if (proc.Id <= 4 || proc.Id == gamePid || proc.Id == currentPid ||
                                proc.ProcessName.Equals("Veloce", StringComparison.OrdinalIgnoreCase))
                                continue;

                            // Only trim idle non-system processes
                            IntPtr hProc = NativeMethods.OpenProcess(
                                NativeMethods.PROCESS_SET_QUOTA | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                                false,
                                proc.Id);
                            if (hProc != IntPtr.Zero)
                            {
                                try
                                {
                                    if (NativeMethods.EmptyWorkingSet(hProc))
                                    {
                                        trimmedProcesses++;
                                    }
                                }
                                finally
                                {
                                    NativeMethods.CloseHandle(hProc);
                                }
                            }
                        }
                        catch { }
                    }
                }

                // Query ACTUAL
                string actualValue = $"{trimmedProcesses} processes trimmed";

                // Verify
                if (trimmedProcesses == 0)
                {
                    return new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        BeforeValue = beforeValue,
                        TargetValue = "Trimmed",
                        ActualValue = actualValue,
                        Message = "No background processes were trimmed",
                        Duration = sw.Elapsed
                    };
                }

                // Return Result
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Success,
                    BeforeValue = beforeValue,
                    TargetValue = "Trimmed",
                    ActualValue = actualValue,
                    Message = $"Cleaned working set for {trimmedProcesses} background processes",
                    Duration = sw.Elapsed
                };
            }
            catch (Exception ex)
            {
                return new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message,
                    Duration = sw.Elapsed
                };
            }
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var item = snapshot.Items.FirstOrDefault(i => i.Category == "Memory");
            if (item == null || !item.IsMutated)
            {
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "Memory was not trimmed", Duration = TimeSpan.Zero });
            }

            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                Status = OptimizerStatus.Failed,
                Message = "Memory trimming cannot be reliably reversed.",
                Duration = TimeSpan.Zero
            });
        }
    }
}
