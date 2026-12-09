using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;

namespace Veloce.Optimization
{
    public sealed record OptimizerLiveState(
        OptimizerLiveStatus Status,
        string CurrentValueDisplay,
        string RawCurrentValue = "");

    public sealed record PreparedBrokerChange(
        IOptimizer Optimizer,
        SnapshotItem SnapshotItem,
        PowerBrokerActionItem Action);

    public interface IOptimizer
    {
        string Id { get; }
        string Name { get; }
        string Description { get; }
        OptimizationRiskLevel RiskLevel { get; }

        OptimizationScope Scope => OptimizationScope.Persistent;
        string CategoryKey => "Gaming";
        bool RequiresElevation => false;
        bool RequiresReboot => false;
        string TechnicalTarget => string.Empty;
        string TargetValueDisplay => string.Empty;

        bool IsSupported();
        Task<string> QueryCurrentValueAsync();

        async Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            if (!IsSupported())
                return new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Unsupported");
            string current = await QueryCurrentValueAsync().ConfigureAwait(false);
            return new OptimizerLiveState(OptimizerLiveStatus.Default, current, current);
        }

        Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null);
        Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot);

        Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item) =>
            RestoreAsync(snapshot);
    }

    /// <summary>
    /// Optional capability implemented by HKLM / CoreParking / DNS optimizers that can
    /// participate in a single-UAC v2 PowerBroker batch request.
    /// </summary>
    public interface IBatchBrokerCapableOptimizer
    {
        bool HasPendingLocalChanges() => false;

        IReadOnlyList<PreparedBrokerChange> PrepareApplyBatch(SnapshotRecord snapshot, PerformanceProfileType profile);

        OptimizationResult FinalizeBatchApply(SnapshotRecord snapshot, IReadOnlyList<PreparedBrokerChange> prepared,
            IReadOnlyList<PowerBrokerActionResult> actionResults);
    }
}
