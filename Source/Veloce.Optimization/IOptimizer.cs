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
        Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null);
        Task<OptimizationResult> ApplyAsync(OptimizationPreparation preparation);
        Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot);
    }

    // Opt-in contract for optimizers that can write more than one target in a snapshot.
    // The engine refuses duplicate items without this contract instead of silently restoring one.
    public interface IItemRestoreOptimizer
    {
        Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item);
    }

    public sealed class OptimizationPreparation
    {
        private OptimizationPreparation(string optimizerId, SnapshotRecord snapshot, SnapshotItem? item, OptimizationResult result)
        {
            OptimizerId = optimizerId;
            Snapshot = snapshot;
            Item = item;
            Result = result;
        }

        public string OptimizerId { get; }
        public SnapshotRecord Snapshot { get; }
        public SnapshotItem? Item { get; }
        public OptimizationResult Result { get; }
        public bool IsReady => Result.Status == OptimizerStatus.Running && Item != null;
        public bool IsDurable { get; private set; }

        public static OptimizationPreparation Ready(string optimizerId, SnapshotRecord snapshot, SnapshotItem item, OptimizationResult? result = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(optimizerId);
            ArgumentNullException.ThrowIfNull(snapshot);
            ArgumentNullException.ThrowIfNull(item);
            if (!snapshot.Items.Contains(item)) throw new InvalidOperationException("Prepared item must belong to the snapshot.");
            item.BeforeValueCaptured = true;
            item.MutationMayHaveOccurred = true;
            item.Status = OptimizerStatus.Running;
            item.IsMutated = false;
            return new OptimizationPreparation(optimizerId, snapshot, item, result ?? new OptimizationResult
            {
                OptimizerName = optimizerId,
                Status = OptimizerStatus.Running,
                BeforeValue = item.BeforeValue,
                TargetValue = item.TargetValue,
                Message = "BeforeValue captured; awaiting durable persistence"
            });
        }

        public static OptimizationPreparation Complete(string optimizerId, SnapshotRecord snapshot, OptimizationResult result)
            => new(optimizerId, snapshot, null, result);

        internal void MarkDurable() => IsDurable = true;

        public SnapshotItem RequireDurableItem(string optimizerId)
        {
            if (!IsReady || !IsDurable || !string.Equals(OptimizerId, optimizerId, StringComparison.Ordinal) || Item == null)
                throw new InvalidOperationException("Mutation requires a matching durably persisted preparation.");
            return Item;
        }
    }
}
