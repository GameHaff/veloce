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
            _snapshotEngine = snapshotEngine;

            // Register modular optimizers in priority order
            _optimizers.Add(new PowerPlanOptimizer());
            _optimizers.Add(new ProcessPriorityOptimizer());
            _optimizers.Add(new GameModeOptimizer());
            _optimizers.Add(new RegistryOptimizer());
            _optimizers.Add(new CoreParkingOptimizer());
            _optimizers.Add(new TimerResolutionOptimizer());
            
            // Register System Audits
            _systemAudits.Add(new HagsOptimizer());
            _systemAudits.Add(new HpetQueryOptimizer());
            _systemAudits.Add(new BcdQueryOptimizer());
        }

        public BoostEngine(SnapshotEngine snapshotEngine, IEnumerable<IOptimizer> optimizers)
        {
            _snapshotEngine = snapshotEngine;
            _optimizers.AddRange(optimizers);
        }

        public async Task<BoostSummary> BoostAsync(string gameName, string processName, PerformanceProfileType profile, Process? gameProcess = null)
        {
            var summary = new BoostSummary
            {
                SessionId = Guid.NewGuid().ToString("N"),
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
            
            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                Logger.Error("Failed to persist initial snapshot. Aborting optimization to maintain safety.", "BoostEngine");
                summary.FailedCount++;
                summary.Results.Add(new OptimizationResult { Status = OptimizerStatus.Failed, Message = "Initial Snapshot Persistence Failed" });
                return summary;
            }

            // 2. Execute Optimizers sequentially with config and risk filtering
            foreach (var optimizer in _optimizers)
            {
                try
                {
                    // Evaluate Config and Policy
                    bool shouldSkip = false;
                    string skipReason = "";

                    if (optimizer.Id == "CoreParking" && !config.EnableCoreParkingOptimization && profile != PerformanceProfileType.Aggressive)
                    {
                        shouldSkip = true;
                        skipReason = "Core parking optimization is disabled in Settings";
                    }
                    else if (optimizer.Id == "TimerResolution" && !config.EnableTimerResolutionOptimization && profile != PerformanceProfileType.Aggressive)
                    {
                        shouldSkip = true;
                        skipReason = "Timer resolution optimization is disabled in Settings";
                    }
                    else if (optimizer.Id == "MemoryWorkingSet" && !config.EnableWorkingSetOptimization)
                    {
                        shouldSkip = true;
                        skipReason = "Working set trimming is disabled by default for gaming stability";
                    }
                    else if (optimizer.Id == "GameMode" && !config.EnableGameModeOptimization)
                    {
                        shouldSkip = true;
                        skipReason = "Game Mode optimizer is disabled in Settings";
                    }
                    else if (optimizer.Id == "ProcessPriority" && !config.EnableProcessPriorityOptimization)
                    {
                        shouldSkip = true;
                        skipReason = "Process priority adjustment is disabled in Settings";
                    }
                    else if (optimizer.Id == "RegistryGamingTweaks" && !config.EnableRegistryOptimization)
                    {
                        shouldSkip = true;
                        skipReason = "Registry optimization is disabled in Settings";
                    }

                    if (shouldSkip)
                    {
                        var skippedResult = new OptimizationResult
                        {
                            OptimizerName = optimizer.Name,
                            RiskLevel = optimizer.RiskLevel,
                            Status = OptimizerStatus.Skipped,
                            Message = skipReason,
                            Duration = TimeSpan.Zero
                        };
                        summary.Results.Add(skippedResult);
                        summary.SkippedCount++;
                        Logger.Info($"[○ SKIPPED] {optimizer.Name}: {skipReason}", "BoostEngine");
                        continue;
                    }

                    var result = await optimizer.ApplyAsync(snapshot, profile, gameProcess);
                    summary.Results.Add(result);

                    if (result.Status == OptimizerStatus.Success)
                    {
                        summary.AppliedCount++;
                        Logger.Info($"[✓ SUCCESS] {optimizer.Name}: {result.Message}", "BoostEngine");
                        
                        // Atomically persist after successful mutation
                        if (!_snapshotEngine.SaveSnapshot(snapshot))
                        {
                            Logger.Error($"Critical: Failed to persist snapshot after {optimizer.Name}. Halting further optimizations.", "BoostEngine");
                            bool restored = await RestoreSnapshotAsync(snapshot);
                            if (!restored) snapshot.RecoveryRequired = true;
                            break; // Stop further mutations
                        }
                    }
                    else if (result.Status == OptimizerStatus.Skipped || result.Status == OptimizerStatus.Unsupported)
                    {
                        summary.SkippedCount++;
                        Logger.Info($"[○ SKIPPED] {optimizer.Name}: {result.Message}", "BoostEngine");
                    }
                    else if (result.Status == OptimizerStatus.Failed)
                    {
                        summary.FailedCount++;
                        Logger.Warning($"[✕ FAILED] {optimizer.Name}: {result.Message}. Halting further optimizations.", "BoostEngine");
                        
                        // Stop and initiate rollback on mutation failure
                        bool restored = await RestoreSnapshotAsync(snapshot);
                        if (!restored) snapshot.RecoveryRequired = true;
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
                    bool restored = await RestoreSnapshotAsync(snapshot);
                    if (!restored) snapshot.RecoveryRequired = true;
                    break;
                }
            }

            // 3. Final persist to record all statuses
            summary.Snapshot = snapshot;
            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                Logger.Error($"Critical: Final snapshot persistence failed. Snapshot state is memory-only and may require recovery.", "BoostEngine");
                snapshot.RecoveryRequired = true;
                summary.PersistenceFailed = true;
            }

            Logger.Info($"Boost completed: {summary.AppliedCount} applied, {summary.SkippedCount} skipped, {summary.FailedCount} failed", "BoostEngine");
            return summary;
        }

        public async Task<bool> RestoreSnapshotAsync(SnapshotRecord snapshot)
        {
            Logger.Info($"=== Restoring Snapshot [{snapshot.Id}] for '{snapshot.GameName}' ===", "BoostEngine");
            bool allSuccessful = true;

            foreach (var optimizer in _optimizers.AsEnumerable().Reverse())
            {
                try
                {
                    var res = await optimizer.RestoreAsync(snapshot);
                    if (res.Status == OptimizerStatus.Failed)
                    {
                        allSuccessful = false;
                        Logger.Warning($"Failed to restore {optimizer.Name}: {res.Message}", "BoostEngine");
                    }
                    else if (res.Status == OptimizerStatus.Success)
                    {
                        Logger.Info($"Restored {optimizer.Name}: {res.Message}", "BoostEngine");
                    }
                }
                catch (Exception ex)
                {
                    allSuccessful = false;
                    Logger.Error($"Exception restoring {optimizer.Name}: {ex.Message}", "BoostEngine");
                }
            }

            if (allSuccessful)
            {
                snapshot.IsRestored = true;
                snapshot.RestoredAt = DateTime.UtcNow;
                snapshot.IsActive = false;
                snapshot.RecoveryRequired = false;
            }
            else
            {
                snapshot.IsRestored = false;
                snapshot.IsActive = true;
                snapshot.RecoveryRequired = true;
            }

            if (!_snapshotEngine.SaveSnapshot(snapshot))
            {
                Logger.Error($"Critical: Failed to persist snapshot state during restore. Snapshot memory state marked as requiring recovery.", "BoostEngine");
                snapshot.RecoveryRequired = true;
                return false;
            }

            Logger.Info($"Restore completed for snapshot [{snapshot.Id}]. Success: {allSuccessful}", "BoostEngine");
            return allSuccessful;
        }
    }
}
