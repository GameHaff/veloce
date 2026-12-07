using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Snapshot;
using Veloce.Optimization.Optimizers;

namespace Veloce.Optimization
{
    public class BoostEngine
    {
        private readonly SnapshotEngine _snapshotEngine;
        private readonly List<IOptimizer> _optimizers = new();
        private readonly List<ISystemAudit> _systemAudits = new();
        private readonly PowerBrokerClient _brokerClient;

        public IReadOnlyList<IOptimizer> Optimizers => _optimizers;
        public IReadOnlyList<ISystemAudit> SystemAudits => _systemAudits;
        public bool SupportsProcessOnlyBoost => _optimizers.Any(optimizer => optimizer.Id == "ProcessPriority");

        public BoostEngine(SnapshotEngine snapshotEngine)
            : this(snapshotEngine, CreateDefaultOptimizers(), CreateDefaultAudits(), new PowerBrokerClient())
        {
        }

        public BoostEngine(SnapshotEngine snapshotEngine, IEnumerable<IOptimizer> optimizers)
            : this(snapshotEngine, optimizers, Array.Empty<ISystemAudit>(), new PowerBrokerClient())
        {
        }

        internal BoostEngine(
            SnapshotEngine snapshotEngine,
            IEnumerable<IOptimizer> optimizers,
            IEnumerable<ISystemAudit> audits,
            PowerBrokerClient brokerClient)
        {
            _snapshotEngine = snapshotEngine;
            _optimizers.AddRange(optimizers);
            _systemAudits.AddRange(audits);
            _brokerClient = brokerClient;
        }

        private static IEnumerable<IOptimizer> CreateDefaultOptimizers() => new IOptimizer[]
        {
            // Session-scoped game boosts
            new PowerPlanOptimizer(new BrokerPowerSchemeSetter()),
            new ProcessPriorityOptimizer(),
            new TimerResolutionOptimizer(),
            new ProcessEcoQosOptimizer(),
            new MouseAccelerationOptimizer(),

            // Persistent system & gaming tweaks
            new GameModeOptimizer(),
            new RegistryOptimizer(),
            new CoreParkingOptimizer(),
            new GameDvrOptimizer(),
            new WindowedGameFlipOptimizer(),
            new WindowsCopilotOptimizer(),
            new WindowsRecallOptimizer(),
            new WindowsWidgetsOptimizer(),
            new BuiltInAppAiOptimizer(),
            new WindowsUpdateDriverPolicyOptimizer(),
            new WindowsUpdateNoAutoRebootOptimizer(),
            new OsTelemetryPolicyOptimizer(),
            new NvidiaTelemetryOptimizer(),
            new NetworkDnsOptimizer()
        };

        private static IEnumerable<ISystemAudit> CreateDefaultAudits() => new ISystemAudit[]
        {
            new HagsOptimizer(),
            new HpetQueryOptimizer(),
            new BcdQueryOptimizer(),
            new VbsHvciQueryAudit()
        };

        public async Task<BoostSummary> BoostAsync(
            string gameName,
            string processName,
            PerformanceProfileType profile,
            Process? gameProcess = null,
            GameSessionRecord? session = null,
            GameProfile? requestedProfile = null,
            bool processOnly = false,
            PowerPlanApproval? approvedPowerPlan = null,
            OptimizationScope? scopeFilter = null,
            IReadOnlyCollection<string>? selectedOptimizerIds = null)
        {
            var summary = new BoostSummary
            {
                SessionId = session?.Id ?? Guid.NewGuid().ToString("N"),
                GameName = gameName,
                Profile = profile,
                Timestamp = DateTime.UtcNow
            };

            var config = ConfigurationManager.Current;
            Logger.Info($"=== Initiating Veloce Boost for '{gameName}' ({profile} Profile) ===", "BoostEngine");

            // 1. Run System Audits (skipped for process-only, power experiments, or session-only boost)
            if (!processOnly && approvedPowerPlan == null && scopeFilter != OptimizationScope.Session)
            {
                foreach (var audit in _systemAudits)
                {
                    try
                    {
                        if (audit.Id == "HAGS" && !config.EnableHagsOptimization) continue;
                        var auditResult = await audit.AuditAsync().ConfigureAwait(false);
                        summary.Results.Add(auditResult);
                        Logger.Info($"[🔍 AUDIT] {audit.Name}: {auditResult.Message}", "BoostEngine");
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Exception during audit {audit.Name}: {ex.Message}", "BoostEngine");
                    }
                }
            }

            // 2. Create Pre-Optimization Snapshot and Persist BEFORE any mutation
            var snapshot = _snapshotEngine.CreateSnapshot(gameName, processName, profile);
            snapshot.GameSession = session;
            snapshot.RequestedProfile = requestedProfile;
            snapshot.IsPowerPlanExperiment = approvedPowerPlan != null;
            snapshot.ApprovedPowerPlan = approvedPowerPlan;
            summary.Snapshot = snapshot;

            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                Logger.Error("Failed to persist initial snapshot. Aborting optimization to maintain safety.", "BoostEngine");
                summary.FailedCount++;
                summary.Results.Add(new OptimizationResult { Status = OptimizerStatus.Failed, Message = "Initial Snapshot Persistence Failed" });
                summary.PersistenceFailed = true;
                snapshot.IsPersisted = false;
                snapshot.IsActive = false;
                snapshot.ApplyFailed = true;
                return summary;
            }

            // 3. Filter candidate optimizers by experiment / processOnly / scope / explicit selection
            var candidates = _optimizers.Where(optimizer =>
            {
                if (approvedPowerPlan != null) return optimizer.Id == "PowerPlan";
                if (processOnly) return optimizer.Id == "ProcessPriority";
                if (scopeFilter.HasValue && optimizer.Scope != scopeFilter.Value) return false;
                if (selectedOptimizerIds != null && !selectedOptimizerIds.Contains(optimizer.Id, StringComparer.OrdinalIgnoreCase))
                    return false;
                return true;
            }).ToArray();

            var handledByBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Single-UAC batch path for unelevated multi-target persistent tweaks
            if (scopeFilter == OptimizationScope.Persistent && !_brokerClient.IsElevatedInstance)
            {
                var batchCandidates = candidates
                    .Where(opt => opt.RequiresElevation && opt is IBatchBrokerCapableOptimizer && opt.IsSupported())
                    .ToArray();

                if (batchCandidates.Length >= 2)
                {
                    await ExecuteElevatedBatchAsync(batchCandidates, snapshot, profile, summary, handledByBatch).ConfigureAwait(false);
                }
            }

            // 4. Execute remaining optimizers sequentially
            foreach (var optimizer in candidates)
            {
                if (handledByBatch.Contains(optimizer.Id)) continue;
                if (summary.FailedCount > 0) break;

                try
                {
                    bool enabled = selectedOptimizerIds != null || approvedPowerPlan != null || processOnly
                        ? true
                        : BoostPolicy.IsOptimizerEnabledInConfig(optimizer.Id, config, requestedProfile);

                    OptimizationResult result;
                    if (!optimizer.IsSupported())
                    {
                        result = new OptimizationResult
                        {
                            OptimizerName = optimizer.Name,
                            RiskLevel = optimizer.RiskLevel,
                            Status = OptimizerStatus.Unsupported,
                            Message = "Not supported on this Windows build or hardware."
                        };
                    }
                    else if (!enabled)
                    {
                        result = new OptimizationResult
                        {
                            OptimizerName = optimizer.Name,
                            RiskLevel = optimizer.RiskLevel,
                            Status = OptimizerStatus.Skipped,
                            MessageKey = "Opt_DisabledInSettings",
                            Message = LocalizationManager.Instance["Opt_DisabledInSettings"]
                        };
                    }
                    else
                    {
                        result = await optimizer.ApplyAsync(snapshot, profile, gameProcess).ConfigureAwait(false);
                    }

                    summary.Results.Add(result);

                    if (result.Status == OptimizerStatus.Success)
                    {
                        summary.AppliedCount++;
                        Logger.Info($"[✓ SUCCESS] {optimizer.Name}: {result.Message}", "BoostEngine");

                        if (!_snapshotEngine.SaveSnapshot(snapshot))
                        {
                            Logger.Error($"Critical: Failed to persist snapshot after {optimizer.Name}. Halting further optimizations.", "BoostEngine");
                            summary.FailedCount++;
                            await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                            break;
                        }
                    }
                    else if (result.Status == OptimizerStatus.Skipped || result.Status == OptimizerStatus.Unsupported)
                    {
                        summary.SkippedCount++;
                        snapshot.SkippedOptimizations.Add(new(optimizer.Name, result.Message, result.MessageKey));
                        Logger.Info($"[○ SKIPPED] {optimizer.Name}: {result.Message}", "BoostEngine");
                    }
                    else if (result.Status == OptimizerStatus.Failed)
                    {
                        summary.FailedCount++;
                        Logger.Warning($"[✕ FAILED] {optimizer.Name}: {result.Message}. Halting further optimizations.", "BoostEngine");

                        if (approvedPowerPlan != null && snapshot.Items.Any(item => item.NeedsRestore && item.AfterActualValue == null))
                            snapshot.RecoveryRequired = true;
                        else
                            await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                        break;
                    }
                }
                catch (Exception ex)
                {
                    summary.FailedCount++;
                    summary.Results.Add(new OptimizationResult
                    {
                        OptimizerName = optimizer.Name,
                        RiskLevel = optimizer.RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = ex.Message
                    });
                    Logger.Error($"Critical exception in {optimizer.Name}: {ex.Message}. Halting further optimizations.", "BoostEngine");
                    await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                    break;
                }
            }

            // 5. Final persist to record all statuses
            snapshot.ApplyFailed = summary.FailedCount != 0;
            if (!snapshot.Items.Any(item => item.IsMutated))
            {
                snapshot.IsActive = false;
            }

            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                Logger.Error("Critical: Final snapshot persistence failed. Snapshot state is memory-only and may require recovery.", "BoostEngine");
                snapshot.IsPersisted = false;
                summary.PersistenceFailed = true;
            }

            Logger.Info($"Boost completed: {summary.AppliedCount} applied, {summary.SkippedCount} skipped, {summary.FailedCount} failed", "BoostEngine");
            return summary;
        }

        public Task<BoostSummary> ApplyPersistentTweaksAsync(
            IReadOnlyCollection<string> optimizerIds,
            PerformanceProfileType profile = PerformanceProfileType.Gaming)
        {
            return BoostAsync(
                "System Tweaks",
                "System",
                profile,
                scopeFilter: OptimizationScope.Persistent,
                selectedOptimizerIds: optimizerIds);
        }

        private async Task ExecuteElevatedBatchAsync(
            IReadOnlyList<IOptimizer> batchCandidates,
            SnapshotRecord snapshot,
            PerformanceProfileType profile,
            BoostSummary summary,
            HashSet<string> handledByBatch)
        {
            var perOptimizer = new List<(IOptimizer Optimizer, IBatchBrokerCapableOptimizer Capable, IReadOnlyList<PreparedBrokerChange> Prepared)>();
            var allActions = new List<PowerBrokerActionItem>();

            foreach (var optimizer in batchCandidates)
            {
                if (optimizer is not IBatchBrokerCapableOptimizer capable) continue;
                try
                {
                    var prepared = capable.PrepareApplyBatch(snapshot, profile);
                    if (prepared.Count == 0)
                    {
                        if (capable.HasPendingLocalChanges())
                            continue;

                        handledByBatch.Add(optimizer.Id);
                        var skipped = new OptimizationResult
                        {
                            OptimizerName = optimizer.Name,
                            RiskLevel = optimizer.RiskLevel,
                            Status = OptimizerStatus.Skipped,
                            Message = "The setting already has the selected value."
                        };
                        summary.Results.Add(skipped);
                        summary.SkippedCount++;
                        snapshot.SkippedOptimizations.Add(new(optimizer.Name, skipped.Message, skipped.MessageKey));
                        continue;
                    }

                    perOptimizer.Add((optimizer, capable, prepared));
                    foreach (var p in prepared)
                        allActions.Add(p.Action);
                }
                catch (Exception ex)
                {
                    handledByBatch.Add(optimizer.Id);
                    summary.FailedCount++;
                    summary.Results.Add(new OptimizationResult
                    {
                        OptimizerName = optimizer.Name,
                        RiskLevel = optimizer.RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = ex.Message
                    });
                    await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                    return;
                }
            }

            if (allActions.Count == 0) return;

            PowerBrokerResult batchResult;
            try
            {
                batchResult = await _brokerClient.ExecuteBatchAsync(allActions).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                foreach (var (optimizer, _, prepared) in perOptimizer)
                {
                    handledByBatch.Add(optimizer.Id);
                    foreach (var p in prepared)
                        p.SnapshotItem.RecordObservedValue(p.SnapshotItem.BeforeValue, false);
                    summary.FailedCount++;
                    summary.Results.Add(new OptimizationResult
                    {
                        OptimizerName = optimizer.Name,
                        RiskLevel = optimizer.RiskLevel,
                        Status = OptimizerStatus.Failed,
                        Message = ex.Message
                    });
                }
                await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                return;
            }

            int offset = 0;
            foreach (var (optimizer, capable, prepared) in perOptimizer)
            {
                handledByBatch.Add(optimizer.Id);
                var slice = batchResult.ActionResults.Skip(offset).Take(prepared.Count).ToArray();
                offset += prepared.Count;

                var result = capable.FinalizeBatchApply(snapshot, prepared, slice);
                summary.Results.Add(result);
                if (result.Status == OptimizerStatus.Success)
                    summary.AppliedCount++;
                else if (result.Status is OptimizerStatus.Skipped or OptimizerStatus.Unsupported)
                {
                    summary.SkippedCount++;
                    snapshot.SkippedOptimizations.Add(new(optimizer.Name, result.Message, result.MessageKey));
                }
                else
                    summary.FailedCount++;
            }

            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                summary.FailedCount++;
                summary.PersistenceFailed = true;
            }
        }

        public async Task<bool> RestoreSnapshotAsync(SnapshotRecord snapshot)
        {
            var result = await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
            return result.SettingsRestored && result.Saved;
        }

        public async Task<SnapshotRestoreResult?> ResolveRestoreConflictAsync(
            SnapshotRecord snapshot,
            int itemIndex,
            string expectedCurrentValue,
            bool keepCurrentValue)
        {
            if (snapshot.IsRestored || itemIndex < 0 || itemIndex >= snapshot.Items.Count) return null;
            var item = snapshot.Items[itemIndex];
            if (!item.HasRestoreConflict ||
                !string.Equals(item.RestoreConflictValue, expectedCurrentValue, StringComparison.OrdinalIgnoreCase) ||
                _optimizers.FirstOrDefault(candidate => candidate.Id == item.Category) is not { } optimizer)
                return null;

            var previousDecision = item.LastConflictDecision;
            item.LastConflictDecision = new(expectedCurrentValue, keepCurrentValue, DateTime.UtcNow);
            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                item.LastConflictDecision = previousDecision;
                return new SnapshotRestoreResult(false, false);
            }

            item.AuthorizeConflictDecision = true;
            try { return await RestoreWithResultAsync(snapshot, optimizer, item).ConfigureAwait(false); }
            finally { item.AuthorizeConflictDecision = false; }
        }

        public async Task<SnapshotRestoreResult> RestoreWithResultAsync(
            SnapshotRecord snapshot,
            IOptimizer? only = null,
            SnapshotItem? targetItem = null)
        {
            if (!snapshot.IsRestored)
            {
                Logger.Info($"Restoring snapshot {snapshot.Id} for {snapshot.GameName}", "BoostEngine");

                var optimizers = only == null ? _optimizers.AsEnumerable().Reverse() : new[] { only }.AsEnumerable();
                foreach (var optimizer in optimizers)
                {
                    var items = snapshot.Items
                        .Where(item => item.Category == optimizer.Id && item.NeedsRestore &&
                                       (targetItem == null || ReferenceEquals(item, targetItem)))
                        .ToArray();
                    if (items.Length == 0) continue;

                    try
                    {
                        if (targetItem != null)
                        {
                            var result = await optimizer.RestoreItemAsync(snapshot, targetItem).ConfigureAwait(false);
                            ApplyRestoreOutcome(targetItem, result);
                        }
                        else if (items.Length > 1)
                        {
                            foreach (var item in items)
                            {
                                var result = await optimizer.RestoreItemAsync(snapshot, item).ConfigureAwait(false);
                                ApplyRestoreOutcome(item, result);
                            }
                        }
                        else
                        {
                            var result = await optimizer.RestoreAsync(snapshot).ConfigureAwait(false);
                            ApplyRestoreOutcome(items[0], result);
                        }
                    }
                    catch (Exception ex)
                    {
                        foreach (var item in items)
                        {
                            item.RestoreStatus = OptimizerStatus.Failed;
                            item.RestoreError = ex.Message;
                        }
                        Logger.Error($"Exception restoring {optimizer.Name}: {ex.Message}", "BoostEngine");
                    }
                }

                bool failed = snapshot.Items.Any(item => item.NeedsRestore);
                snapshot.IsRestored = !failed && !snapshot.Items.Any(item => item.ExternalValueKept);
                snapshot.RestoredAt = snapshot.IsRestored ? DateTime.UtcNow : null;
                snapshot.IsActive = failed;
                snapshot.RecoveryRequired = failed && (only == null ||
                    snapshot.Items.Any(item => item.NeedsRestore &&
                        (item.Category == only.Id || item.RestoreStatus == OptimizerStatus.Failed)));
            }

            bool saved = _snapshotEngine.SaveSnapshot(snapshot);
            if (!saved) snapshot.IsPersisted = false;
            bool targetSatisfied = targetItem != null
                ? !targetItem.NeedsRestore
                : !snapshot.Items.Any(item => (only == null || item.Category == only.Id) && item.NeedsRestore);
            return new SnapshotRestoreResult(targetSatisfied, saved);
        }

        private static void ApplyRestoreOutcome(SnapshotItem item, OptimizationResult result)
        {
            item.RestoreStatus = result.RestoreAlreadySatisfied ? OptimizerStatus.Success : result.Status;
            item.ExternalValueKept = result.RestoreExternalValueKept;
            if (item.RestoreStatus == OptimizerStatus.Success || result.RestoreExternalValueKept)
            {
                item.RestoreError = null;
                item.RestoreConflictValue = null;
            }
            else
            {
                item.RestoreError = result.Message;
                item.RestoreConflictValue = result.RestoreConflictValue ?? item.RestoreConflictValue;
            }
        }
    }
}
