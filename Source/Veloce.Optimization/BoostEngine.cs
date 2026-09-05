using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Configuration;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization.Optimizers;

namespace Veloce.Optimization
{
    public class BoostEngine
    {
        private readonly SnapshotEngine _snapshotEngine;
        private readonly List<IOptimizer> _optimizers = new();
        private readonly List<ISystemAudit> _systemAudits = new();
        public IReadOnlyList<IOptimizer> Optimizers => _optimizers;
        public IReadOnlyList<ISystemAudit> SystemAudits => _systemAudits;

        public BoostEngine(SnapshotEngine snapshotEngine)
        {
            _snapshotEngine = snapshotEngine ?? throw new ArgumentNullException(nameof(snapshotEngine));
            _optimizers.Add(new PowerPlanOptimizer());
            _optimizers.Add(new ProcessPriorityOptimizer());
            _optimizers.Add(new GameModeOptimizer());
            _optimizers.Add(new RegistryOptimizer());
            _optimizers.Add(new CoreParkingOptimizer());
            _optimizers.Add(new TimerResolutionOptimizer());
            _systemAudits.Add(new HagsOptimizer());
            _systemAudits.Add(new HpetQueryOptimizer());
            _systemAudits.Add(new BcdQueryOptimizer());
        }

        public BoostEngine(SnapshotEngine snapshotEngine, IEnumerable<IOptimizer> optimizers)
        {
            _snapshotEngine = snapshotEngine ?? throw new ArgumentNullException(nameof(snapshotEngine));
            ArgumentNullException.ThrowIfNull(optimizers);
            _optimizers.AddRange(optimizers);
        }

        public Task<BoostSummary> BoostAsync(string gameName, string processName, PerformanceProfileType profile, Process? gameProcess = null)
            => ExecuteAsync(gameName, processName, profile, gameProcess, applyPolicy: true);

        public Task<BoostSummary> ExecuteSingleAsync(IOptimizer optimizer, PerformanceProfileType profile = PerformanceProfileType.Gaming, Process? gameProcess = null)
        {
            ArgumentNullException.ThrowIfNull(optimizer);
            return new BoostEngine(_snapshotEngine, new[] { optimizer }).ExecuteAsync("ManualApply", optimizer.Id, profile, gameProcess, applyPolicy: false);
        }

        private async Task<BoostSummary> ExecuteAsync(string gameName, string processName, PerformanceProfileType profile, Process? gameProcess, bool applyPolicy)
        {
            var summary = new BoostSummary { SessionId = Guid.NewGuid().ToString("N"), GameName = gameName, Profile = profile, Timestamp = DateTime.UtcNow };
            var config = ConfigurationManager.Current;
            Logger.Info($"=== Initiating Veloce Boost for '{gameName}' ({profile} Profile) ===", "BoostEngine");

            foreach (var audit in _systemAudits)
            {
                try
                {
                    if (audit.Id == "HAGS" && !config.EnableHagsOptimization) continue;
                    var auditResult = await audit.AuditAsync(); summary.Results.Add(auditResult);
                    Logger.Info($"[AUDIT] {audit.Name}: {auditResult.Message}", "BoostEngine");
                }
                catch (Exception ex) { Logger.Error($"Exception during audit {audit.Name}: {ex.Message}", "BoostEngine"); }
            }

            var snapshot = _snapshotEngine.CreateSnapshot(gameName, processName, profile);
            summary.Snapshot = snapshot;
            if (!Persist(snapshot))
            {
                summary.PersistenceFailed = true; summary.FailedCount++;
                snapshot.IsActive = false; snapshot.IsRestored = true;
                summary.Results.Add(Failed("Snapshot", "Initial snapshot persistence failed; no mutation was attempted"));
                return summary;
            }

            var applied = new List<IOptimizer>();
            foreach (var optimizer in _optimizers)
            {
                if (applyPolicy && TryGetSkipReason(optimizer, profile, config, out string reason))
                {
                    AddResult(summary, new OptimizationResult { OptimizerName = optimizer.Name, RiskLevel = optimizer.RiskLevel, Status = OptimizerStatus.Skipped, Message = reason });
                    continue;
                }

                OptimizationPreparation preparation;
                try { preparation = await optimizer.PrepareAsync(snapshot, profile, gameProcess); }
                catch (Exception ex) { preparation = OptimizationPreparation.Complete(optimizer.Id, snapshot, Failed(optimizer.Name, $"BeforeValue query failed: {ex.Message}")); }

                if (!preparation.IsReady)
                {
                    AddResult(summary, preparation.Result);
                    if (preparation.Result.Status == OptimizerStatus.Failed)
                    {
                        await RollbackAsync(snapshot, applied, summary);
                        return summary;
                    }
                    continue;
                }

                var item = preparation.Item!;
                if (!item.BeforeValueCaptured || item.IsMutated || !item.IsRestorable ||
                    !ReferenceEquals(preparation.Snapshot, snapshot) ||
                    !string.Equals(preparation.OptimizerId, optimizer.Id, StringComparison.Ordinal) ||
                    !string.Equals(item.Category, optimizer.Id, StringComparison.Ordinal))
                {
                    AddResult(summary, Failed(optimizer.Name, "Optimizer returned an invalid BeforeValue preparation"));
                    await RollbackAsync(snapshot, applied, summary);
                    return summary;
                }

                item.ResourceIdentity ??= SnapshotEngine.BuildResourceIdentity(item);
                if (!Persist(snapshot))
                {
                    summary.PersistenceFailed = true;
                    AddResult(summary, Failed(optimizer.Name, "BeforeValue persistence failed; mutation was not attempted"));
                    await RollbackAsync(snapshot, applied, summary);
                    return summary;
                }
                preparation.MarkDurable();

                OptimizationResult result;
                bool applyThrew = false;
                try { result = await optimizer.ApplyAsync(preparation); }
                catch (Exception ex) { applyThrew = true; result = Failed(optimizer.Name, ex.Message); }
                if (item.IsMutated || applyThrew) applied.Add(optimizer);
                if (result.Status == OptimizerStatus.Success && !item.IsMutated)
                    result = Failed(optimizer.Name, "Optimizer reported success without recording the mutation");
                AddResult(summary, result);

                if (!Persist(snapshot))
                {
                    summary.PersistenceFailed = true;
                    Logger.Error($"Post-mutation persistence failed after {optimizer.Name}; rolling back applied changes.", "BoostEngine");
                    await RollbackAsync(snapshot, applied, summary);
                    return summary;
                }

                if (result.Status == OptimizerStatus.Failed)
                {
                    await RollbackAsync(snapshot, applied, summary);
                    return summary;
                }
            }

            if (!Persist(snapshot))
            {
                summary.PersistenceFailed = true;
                Logger.Error("Final snapshot persistence failed; last durable per-optimizer state remains on disk.", "BoostEngine");
            }
            Logger.Info($"Boost completed: {summary.AppliedCount} applied, {summary.SkippedCount} skipped, {summary.FailedCount} failed", "BoostEngine");
            return summary;
        }

        public async Task<bool> RestoreSnapshotAsync(SnapshotRecord snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            if (snapshot.IsRestored && !snapshot.RecoveryRequired)
                return Persist(snapshot); // Retry only the failed save; never repeat a verified system restore.
            var mutated = snapshot.Items.Where(i => i.IsMutated || i.MutationMayHaveOccurred).ToList();
            if (mutated.Any(i => string.IsNullOrWhiteSpace(i.ResourceIdentity)))
            {
                snapshot.RecoveryReasons |= RecoveryReason.LegacyUnknown | RecoveryReason.IncompleteMutationJournal;
                snapshot.RecoveryRequired = true;
                Persist(snapshot);
                Logger.Error($"Snapshot '{snapshot.Id}' has no resource identity and cannot be restored safely.", "BoostEngine");
                return false;
            }

            var conflicts = _snapshotEngine.GetNewerActiveResourceConflicts(snapshot);
            if (conflicts.Count != 0)
            {
                snapshot.RecoveryReasons |= RecoveryReason.SupersededResource;
                snapshot.RecoveryRequired = true;
                Persist(snapshot);
                Logger.Warning($"Restore for snapshot '{snapshot.Id}' was blocked by newer active snapshot(s): {string.Join(", ", conflicts.Select(s => s.Id))}.", "BoostEngine");
                return false;
            }
            var order = new List<RestoreTarget>();
            bool allTargetsResolved = !(snapshot.RecoveryReasons.HasFlag(RecoveryReason.LegacyUnknown) &&
                (mutated.Count == 0 || snapshot.RecoveryReasons.HasFlag(RecoveryReason.IncompleteMutationJournal)));
            if (!allTargetsResolved) snapshot.RecoveryReasons |= RecoveryReason.IncompleteMutationJournal;
            foreach (var item in mutated)
            {
                if (!item.IsRestorable || !item.BeforeValueCaptured)
                {
                    allTargetsResolved = false;
                    snapshot.RecoveryReasons |= RecoveryReason.IncompleteMutationJournal;
                    continue;
                }
                var optimizer = _optimizers.FirstOrDefault(o => string.Equals(o.Id, item.Category, StringComparison.Ordinal));
                if (optimizer == null)
                {
                    allTargetsResolved = false;
                    snapshot.RecoveryReasons |= RecoveryReason.MissingOptimizer;
                    Logger.Error($"No optimizer is registered to restore snapshot category '{item.Category}'.", "BoostEngine");
                }
                else order.Add(new RestoreTarget(optimizer, item));
            }

            if (order.GroupBy(target => target.Optimizer).Any(group => group.Count() > 1 && group.Key is not IItemRestoreOptimizer))
            {
                snapshot.RecoveryReasons |= RecoveryReason.IncompleteMutationJournal;
                snapshot.RecoveryRequired = true;
                Persist(snapshot);
                Logger.Error($"Snapshot '{snapshot.Id}' contains multiple targets for an optimizer without item-level restore support.", "BoostEngine");
                return false;
            }

            var outcome = await RestoreItemsInReverseAsync(snapshot, order, allTargetsResolved);
            return outcome.SystemRestored && outcome.PersistenceSucceeded;
        }

        private sealed record RestoreTarget(IOptimizer Optimizer, SnapshotItem Item);

        private async Task<(bool SystemRestored, bool PersistenceSucceeded)> RestoreItemsInReverseAsync(SnapshotRecord snapshot, IReadOnlyList<RestoreTarget> targets, bool allTargetsResolved)
        {
            bool restored = allTargetsResolved;
            foreach (var target in targets.Reverse())
            {
                try
                {
                    var result = target.Optimizer is IItemRestoreOptimizer itemRestore
                        ? await itemRestore.RestoreItemAsync(snapshot, target.Item)
                        : await target.Optimizer.RestoreAsync(snapshot);
                    if (result.Status == OptimizerStatus.Failed) restored = false;
                }
                catch (Exception ex) { restored = false; Logger.Error($"Exception restoring {target.Optimizer.Name}: {ex.Message}", "BoostEngine"); }
            }
            return FinalizeRestore(snapshot, restored, RecoveryReason.RestoreFailed);
        }

        private async Task RollbackAsync(SnapshotRecord snapshot, IReadOnlyList<IOptimizer> applied, BoostSummary summary)
        {
            if (summary.FailedCount > 0) snapshot.RecoveryReasons |= RecoveryReason.ApplyFailed;
            var outcome = await RestoreInReverseAsync(snapshot, applied, failureReason: RecoveryReason.RollbackFailed);
            if (!outcome.PersistenceSucceeded) summary.PersistenceFailed = true;
        }

        private async Task<(bool SystemRestored, bool PersistenceSucceeded)> RestoreInReverseAsync(SnapshotRecord snapshot, IReadOnlyList<IOptimizer> applied, bool allTargetsResolved = true, RecoveryReason failureReason = RecoveryReason.RestoreFailed)
        {
            bool restored = allTargetsResolved;
            foreach (var optimizer in applied.Reverse())
            {
                try
                {
                    var result = await optimizer.RestoreAsync(snapshot);
                    if (result.Status == OptimizerStatus.Failed) restored = false;
                }
                catch (Exception ex) { restored = false; Logger.Error($"Exception restoring {optimizer.Name}: {ex.Message}", "BoostEngine"); }
            }
            return FinalizeRestore(snapshot, restored, failureReason);
        }

        private (bool SystemRestored, bool PersistenceSucceeded) FinalizeRestore(SnapshotRecord snapshot, bool restored, RecoveryReason failureReason)
        {
            if (restored) snapshot.RecoveryReasons = RecoveryReason.None;
            else snapshot.RecoveryReasons |= failureReason;
            snapshot.IsRestored = restored;
            snapshot.RestoredAt = restored ? DateTime.UtcNow : null;
            snapshot.IsActive = !restored;
            snapshot.RecoveryRequired = !restored;
            bool persisted = Persist(snapshot);
            if (!persisted)
            {
                Logger.Error("Failed to persist restore/recovery state; in-memory recovery state retained.", "BoostEngine");
            }
            return (restored, persisted);
        }

        private bool Persist(SnapshotRecord snapshot)
        {
            snapshot.PersistenceFailed = false;
            snapshot.RecoveryReasons &= ~RecoveryReason.PersistenceFailed;
            if (_snapshotEngine.SaveSnapshot(snapshot))
            {
                _snapshotEngine.ForgetPersistenceFailure(snapshot.Id);
                return true;
            }
            _snapshotEngine.RememberPersistenceFailure(snapshot);
            return false;
        }

        private static void AddResult(BoostSummary summary, OptimizationResult result)
        {
            summary.Results.Add(result);
            if (result.Status == OptimizerStatus.Success) summary.AppliedCount++;
            else if (result.Status is OptimizerStatus.Skipped or OptimizerStatus.Unsupported) summary.SkippedCount++;
            else if (result.Status == OptimizerStatus.Failed) summary.FailedCount++;
        }

        private static OptimizationResult Failed(string optimizer, string message) => new() { OptimizerName = optimizer, Status = OptimizerStatus.Failed, Message = message };

        private static bool TryGetSkipReason(IOptimizer optimizer, PerformanceProfileType profile, AppConfig config, out string reason)
        {
            reason = string.Empty;
            if (optimizer.Id == "CoreParking" && !config.EnableCoreParkingOptimization && profile != PerformanceProfileType.Aggressive) reason = "Core parking optimization is disabled in Settings";
            else if (optimizer.Id == "TimerResolution" && !config.EnableTimerResolutionOptimization && profile != PerformanceProfileType.Aggressive) reason = "Timer resolution optimization is disabled in Settings";
            else if (optimizer.Id == "Memory" && !config.EnableWorkingSetOptimization) reason = "Working set trimming is disabled";
            else if (optimizer.Id == "GameMode" && !config.EnableGameModeOptimization) reason = "Game Mode optimizer is disabled in Settings";
            else if (optimizer.Id == "ProcessPriority" && !config.EnableProcessPriorityOptimization) reason = "Process priority adjustment is disabled in Settings";
            else if (optimizer.Id == "Registry" && !config.EnableRegistryOptimization) reason = "Registry optimization is disabled in Settings";
            return reason.Length != 0;
        }
    }
}
