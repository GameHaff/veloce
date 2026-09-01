using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.Optimization
{
    public interface IOptimizer
    {
        string Id { get; }
        string Name { get; }
        string Description { get; }
        OptimizationRiskLevel RiskLevel { get; }

        bool IsSupported();
        Task<string> QueryCurrentValueAsync();
        Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null);
        Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot);
    }
}
