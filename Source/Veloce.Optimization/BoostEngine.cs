using Veloce.Core.Localization;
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
        public bool SupportsProcessOnlyBoost => _optimizers.Any(optimizer => optimizer.Id == "ProcessPriority");

        public BoostEngine(SnapshotEngine snapshotEngine)
        {
            _snapshotEngine = snapshotEngine;

            // Register modular optimizers in priority order
            _optimizers.Add(new PowerPlanOptimizer(new BrokerPowerSchemeSetter()));
            _optimizers.Add(new ProcessPriorityOptimizer());
            _optimizers.Add(new GameModeOptimizer());
            _optimizers.Add(new RegistryOptimizer());
            _optimizers.Add(new CoreParkingOptimizer());
            _optimizers.Add(new TimerResolutionOptimizer());
            _optimizers.Add(new GameDvrOptimizer());
            _optimizers.Add(new WindowedGameFlipOptimizer());
            _optimizers.Add(new MouseAccelerationOptimizer());
            _optimizers.Add(new ProcessEcoQosOptimizer());
            _optimizers.Add(new NetworkDnsOptimizer());
            
            // Register System Audits
            _systemAudits.Add(new HagsOptimizer());
            _systemAudits.Add(new HpetQueryOptimizer());
            _systemAudits.Add(new BcdQueryOptimizer());
            _systemAudits.Add(new VbsHvciQueryAudit());
        }

        public BoostEngine(SnapshotEngine snapshotEngine, IEnumerable<IOptimizer> optimizers)
        {
            _snapshotEngine = snapshotEngine;
            _optimizers.AddRange(optimizers);
        }

        public async Task<BoostSummary> BoostAsync(string gameName, string processName, PerformanceProfileType profile,
            Process? gameProcess = null, GameSessionRecord? session = null, GameProfile? requestedProfile = null,
            bool processOnly = false, PowerPlanApproval? approvedPowerPlan = null)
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

            // 1. Run System Audits
            foreach (var audit in _systemAudits)
            {
                try
                {
                    if (processOnly || approvedPowerPlan != null) break;
                    if (audit.Id == "HAGS" && !config.EnableHagsOptimization) continue;

                    var auditResult = await audit.AuditAsync();
                    summary.Results.Add(auditResult);
                    Logger.Info($"[🔍 AUDIT] {audit.Name}: {auditResult.Message}", "BoostEngine");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Exception during audit {audit.Name}: {ex.Message}", "BoostEngine");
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

            // 2. Execute Optimizers sequentially with config and risk filtering
            foreach (var optimizer in _optimizers)
            {
                if (approvedPowerPlan != null && optimizer.Id != "PowerPlan") continue;
                if (processOnly && optimizer.Id != "ProcessPriority") continue;
                try
                {
                    bool enabled = optimizer.Id switch
                    {
                        "CoreParking" => config.EnableCoreParkingOptimization,
                        "TimerResolution" => config.EnableTimerResolutionOptimization,
                        "Memory" => config.EnableWorkingSetOptimization,
                        "GameMode" => config.EnableGameModeOptimization,
                        "ProcessPriority" => config.EnableProcessPriorityOptimization,
                        "Registry" => config.EnableRegistryOptimization,
                        "GameDvr" => config.EnableGameDvrOptimization,
                        "WindowedGameFlip" => config.EnableWindowedGameOptimization,
                        "MouseAcceleration" => config.EnableMouseAccelerationOptimization,
                        "ProcessEcoQos" => config.EnableProcessEcoQosOptimization,
                        "NetworkDns" => config.EnableNetworkDnsOptimization,
                        _ => true
                    };
                    var result = enabled ? await optimizer.ApplyAsync(snapshot, profile, gameProcess) :
                        new OptimizationResult
                        {
                            OptimizerName = optimizer.Name,
                            RiskLevel = optimizer.RiskLevel,
                            Status = OptimizerStatus.Skipped,
                            MessageKey = "Opt_DisabledInSettings",
                            Message = LocalizationManager.Instance["Opt_DisabledInSettings"]
                        };
                    summary.Results.Add(result);

                    if (result.Status == OptimizerStatus.Success)
                    {
                        summary.AppliedCount++;
                        Logger.Info($"[✓ SUCCESS] {optimizer.Name}: {result.Message}", "BoostEngine");
                        
                        // Atomically persist after successful mutation
                        if (!_snapshotEngine.SaveSnapshot(snapshot))
                        {
                            Logger.Error($"Critical: Failed to persist snapshot after {optimizer.Name}. Halting further optimizations.", "BoostEngine");
                            summary.FailedCount++;
                            await RestoreWithResultAsync(snapshot);
                            break; // Stop further mutations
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
                        
                        // Stop and initiate rollback on mutation failure
                        if (approvedPowerPlan != null && snapshot.Items.Any(item => item.NeedsRestore && item.AfterActualValue == null))
                            snapshot.RecoveryRequired = true;
                        else
                            await RestoreWithResultAsync(snapshot);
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
                    await RestoreWithResultAsync(snapshot);
                    break;
                }
            }

            // 3. Final persist to record all statuses
            snapshot.ApplyFailed = summary.FailedCount != 0;
            if (!snapshot.Items.Any(item => item.IsMutated))
            {
                snapshot.IsActive = false;
            }

            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                Logger.Error($"Critical: Final snapshot persistence failed. Snapshot state is memory-only and may require recovery.", "BoostEngine");
                snapshot.IsPersisted = false;
                summary.PersistenceFailed = true;
            }

            Logger.Info($"Boost completed: {summary.AppliedCount} applied, {summary.SkippedCount} skipped, {summary.FailedCount} failed", "BoostEngine");
            return summary;
        }

        public async Task<bool> RestoreSnapshotAsync(SnapshotRecord snapshot)
        {
            var result = await RestoreWithResultAsync(snapshot);
            return result.SettingsRestored && result.Saved;
        }

        public async Task<SnapshotRestoreResult?> ResolveRestoreConflictAsync(SnapshotRecord snapshot, int itemIndex,
            string expectedCurrentValue, bool keepCurrentValue)
        {
            if (snapshot.IsRestored || itemIndex < 0 || itemIndex >= snapshot.Items.Count) return null;
            var item = snapshot.Items[itemIndex];
            if (!item.HasRestoreConflict ||
                !string.Equals(item.RestoreConflictValue, expectedCurrentValue, StringComparison.OrdinalIgnoreCase) ||
                snapshot.Items.Count(candidate => candidate.Category == item.Category) != 1 ||
                _optimizers.FirstOrDefault(candidate => candidate.Id == item.Category) is not { } optimizer)
                return null;

            var previousDecision = item.LastConflictDecision;
            item.LastConflictDecision = new(expectedCurrentValue, keepCurrentValue, DateTime.UtcNow);
            // Preserve intent before a potential system write. Authorization only lives for this call.
            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                item.LastConflictDecision = previousDecision;
                return new SnapshotRestoreResult(false, false);
            }

            item.AuthorizeConflictDecision = true;
            try { return await RestoreWithResultAsync(snapshot, optimizer); }
            finally { item.AuthorizeConflictDecision = false; }
        }

        public async Task<SnapshotRestoreResult> RestoreWithResultAsync(SnapshotRecord snapshot, IOptimizer? only = null)
        {
            if (!snapshot.IsRestored)
            {
                Logger.Info($"Restoring snapshot {snapshot.Id} for {snapshot.GameName}", "BoostEngine");

                var optimizers = only == null ? _optimizers.AsEnumerable().Reverse() : new[] { only }.AsEnumerable();
                foreach (var optimizer in optimizers)
                {
                    var items = snapshot.Items.Where(item => item.Category == optimizer.Id && item.NeedsRestore).ToArray();
                    if (items.Length == 0) continue;

                    try
                    {
                        var result = await optimizer.RestoreAsync(snapshot);
                        foreach (var item in items)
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
            return new SnapshotRestoreResult(!snapshot.Items.Any(item => (only == null || item.Category == only.Id) &&
                item.NeedsRestore), saved);
        }
    }
}
