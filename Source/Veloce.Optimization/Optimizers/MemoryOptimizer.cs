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

        public Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot, new OptimizationResult
            {
                OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Unsupported,
                Message = "Working-set trimming is not reversible and is disabled from transactional execution."
            }));
        }

        public Task<OptimizationResult> ApplyAsync(OptimizationPreparation preparation)
        {
            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name, RiskLevel = RiskLevel, Status = OptimizerStatus.Failed,
                Message = "No mutation is allowed without a reversible durable preparation."
            });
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
