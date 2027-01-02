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

namespace Veloce.Optimization;

public class BoostEngine
{
    private readonly SnapshotEngine _snapshotEngine;
    private readonly List<IOptimizer> _optimizers = [];
    private readonly List<ISystemAudit> _systemAudits = [];
    private readonly PowerBrokerClient _brokerClient;

    public IReadOnlyList<IOptimizer> Optimizers => _optimizers;
    public IReadOnlyList<ISystemAudit> SystemAudits => _systemAudits;
    public bool SupportsProcessOnlyBoost => _optimizers.Any(o => o.Id == "ProcessPriority");

    public BoostEngine(SnapshotEngine snapshotEngine) : this(snapshotEngine, CreateDefaultOptimizers(), CreateDefaultAudits(), new PowerBrokerClient()) { }
    public BoostEngine(SnapshotEngine snapshotEngine, IEnumerable<IOptimizer> optimizers) : this(snapshotEngine, optimizers, Array.Empty<ISystemAudit>(), new PowerBrokerClient()) { }

    internal BoostEngine(SnapshotEngine snapshotEngine, IEnumerable<IOptimizer> optimizers, IEnumerable<ISystemAudit> audits, PowerBrokerClient brokerClient)
    {
        _snapshotEngine = snapshotEngine;
        _optimizers.AddRange(optimizers);
        _systemAudits.AddRange(audits);
        _brokerClient = brokerClient;
    }

    private static readonly IOptimizer[] LegacyRestoreOptimizers = [new NetworkDnsOptimizer()];

    private static IOptimizer[] CreateDefaultOptimizers() =>
    [
        new PowerPlanOptimizer(new BrokerPowerSchemeSetter()), new ProcessPriorityOptimizer(), new TimerResolutionOptimizer(),
        new ProcessEcoQosOptimizer(), new MouseAccelerationOptimizer(), new GameModeOptimizer(), new RegistryOptimizer(),
        new CoreParkingOptimizer(), new GameDvrOptimizer(), new WindowedGameFlipOptimizer(), new WindowsCopilotOptimizer(),
        new WindowsRecallOptimizer(), new WindowsWidgetsOptimizer(), new BuiltInAppAiOptimizer(),
        new WindowsUpdateDriverPolicyOptimizer(), new WindowsUpdateNoAutoRebootOptimizer(),
        new OsTelemetryPolicyOptimizer(), new NvidiaTelemetryOptimizer()
    ];

    private static ISystemAudit[] CreateDefaultAudits() =>
        [new HagsOptimizer(), new HpetQueryOptimizer(), new BcdQueryOptimizer(), new VbsHvciQueryAudit()];

    public async Task<BoostSummary> BoostAsync(
        string gameName, string processName, PerformanceProfileType profile,
        Process? gameProcess = null, GameSessionRecord? session = null, GameProfile? requestedProfile = null,
        bool processOnly = false, PowerPlanApproval? approvedPowerPlan = null,
        OptimizationScope? scopeFilter = null, IReadOnlyCollection<string>? selectedOptimizerIds = null)
    {
        var summary = new BoostSummary { SessionId = session?.Id ?? Guid.NewGuid().ToString("N"), GameName = gameName, Profile = profile, Timestamp = DateTime.UtcNow };
        var config = ConfigurationManager.Current;
        Logger.Info($"=== Initiating Veloce Boost for '{gameName}' ({profile} Profile) ===", "BoostEngine");

        if (!processOnly && approvedPowerPlan == null && scopeFilter != OptimizationScope.Session && selectedOptimizerIds == null)
        {
            foreach (var audit in _systemAudits.Where(a => a.Id != "HAGS" || config.EnableHagsOptimization))
            {
                try
                {
                    var r = await audit.AuditAsync().ConfigureAwait(false);
                    summary.Results.Add(r);
                    Logger.Info($"[🔍 AUDIT] {audit.Name}: {r.Message}", "BoostEngine");
                }
                catch (Exception ex) { Logger.Error($"Exception during audit {audit.Name}: {ex.Message}", "BoostEngine"); }
            }
        }

        var snapshot = _snapshotEngine.CreateSnapshot(gameName, processName, profile);
        snapshot.GameSession = session;
        snapshot.RequestedProfile = requestedProfile;
        snapshot.IsPowerPlanExperiment = approvedPowerPlan != null;
        snapshot.IsPersistent = scopeFilter == OptimizationScope.Persistent;
        snapshot.ApprovedPowerPlan = approvedPowerPlan;
        summary.Snapshot = snapshot;

        if (!_snapshotEngine.SaveSnapshot(snapshot))
        {
            Logger.Error("Failed to persist initial snapshot. Aborting optimization to maintain safety.", "BoostEngine");
            summary.FailedCount++;
            summary.Results.Add(new OptimizationResult { Status = OptimizerStatus.Failed, MessageKey = "Opt_Fail_SnapshotInitial", Message = "Initial Snapshot Persistence Failed" });
            summary.PersistenceFailed = true;
            snapshot.IsPersisted = snapshot.IsActive = false;
            snapshot.ApplyFailed = true;
            return summary;
        }

        var candidates = _optimizers.Where(opt =>
            approvedPowerPlan != null ? opt.Id == "PowerPlan" :
            processOnly ? opt.Id == "ProcessPriority" :
            (!scopeFilter.HasValue || opt.Scope == scopeFilter.Value) && (selectedOptimizerIds == null || selectedOptimizerIds.Contains(opt.Id, StringComparer.OrdinalIgnoreCase))).ToArray();

        var handledByBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (scopeFilter == OptimizationScope.Persistent && !_brokerClient.IsElevatedInstance)
        {
            var batchCandidates = candidates.Where(o => o.RequiresElevation && o is IBatchBrokerCapableOptimizer && o.IsSupported() && (selectedOptimizerIds != null || BoostPolicy.IsOptimizerEnabledInConfig(o.Id, config, requestedProfile))).ToArray();
            if (batchCandidates.Length >= 2)
                await ExecuteElevatedBatchAsync(batchCandidates, snapshot, profile, summary, handledByBatch).ConfigureAwait(false);
        }

        foreach (var opt in candidates)
        {
            if (handledByBatch.Contains(opt.Id) || summary.FailedCount > 0) continue;
            try
            {
                bool enabled = selectedOptimizerIds != null || approvedPowerPlan != null || BoostPolicy.IsOptimizerEnabledInConfig(opt.Id, config, requestedProfile);
                OptimizationResult res = !opt.IsSupported()
                    ? new OptimizationResult { OptimizerName = opt.Name, RiskLevel = opt.RiskLevel, Status = OptimizerStatus.Unsupported, MessageKey = "Opt_Fail_NotSupported", Message = "Not supported on this Windows build or hardware." }
                    : !enabled
                        ? new OptimizationResult { OptimizerName = opt.Name, RiskLevel = opt.RiskLevel, Status = OptimizerStatus.Skipped, MessageKey = "Opt_DisabledInSettings", Message = LocalizationManager.Instance["Opt_DisabledInSettings"] }
                        : await opt.ApplyAsync(snapshot, profile, gameProcess).ConfigureAwait(false);

                RecordApplyResult(summary, snapshot, opt, res);
                if (res.Status == OptimizerStatus.Success && !_snapshotEngine.SaveSnapshot(snapshot))
                {
                    Logger.Error($"Critical: Failed to persist snapshot after {opt.Name}. Halting further optimizations.", "BoostEngine");
                    summary.FailedCount++;
                    summary.PersistenceFailed = true;
                    summary.Results.Add(new OptimizationResult { OptimizerName = opt.Name, RiskLevel = opt.RiskLevel, Status = OptimizerStatus.Failed, MessageKey = "Opt_Fail_SnapshotPost", Message = "Snapshot persistence failed after optimization." });
                    await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                    break;
                }
                if (res.Status == OptimizerStatus.Failed)
                {
                    if (approvedPowerPlan != null && snapshot.Items.Any(i => i.NeedsRestore && i.AfterActualValue == null)) snapshot.RecoveryRequired = true;
                    else
                    {
                        if (snapshot.Items.Any(i => i.Category == opt.Id && i.IsMutated))
                            _snapshotEngine.SaveSnapshot(snapshot);
                        await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                    }
                    break;
                }
            }
            catch (Exception ex)
            {
                summary.FailedCount++;
                summary.Results.Add(new OptimizationResult { OptimizerName = opt.Name, RiskLevel = opt.RiskLevel, Status = OptimizerStatus.Failed, Message = ex.Message });
                Logger.Error($"Critical exception in {opt.Name}: {ex.Message}. Halting further optimizations.", "BoostEngine");
                _snapshotEngine.SaveSnapshot(snapshot);
                await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                break;
            }
        }

        snapshot.ApplyFailed = summary.FailedCount != 0;
        if (!snapshot.Items.Any(i => i.IsMutated)) snapshot.IsActive = false;
        if (!_snapshotEngine.SaveSnapshot(snapshot))
        {
            Logger.Error("Critical: Final snapshot persistence failed. Snapshot state is memory-only and may require recovery.", "BoostEngine");
            snapshot.IsPersisted = false;
            summary.PersistenceFailed = true;
        }
        Logger.Info($"Boost completed: {summary.AppliedCount} applied, {summary.SkippedCount} skipped, {summary.FailedCount} failed", "BoostEngine");
        return summary;
    }

    public Task<BoostSummary> ApplyPersistentTweaksAsync(IReadOnlyCollection<string> optimizerIds, PerformanceProfileType profile = PerformanceProfileType.Gaming) =>
        BoostAsync("System Tweaks", "System", profile, scopeFilter: OptimizationScope.Persistent, selectedOptimizerIds: optimizerIds);

    private static void RecordApplyResult(BoostSummary summary, SnapshotRecord snapshot, IOptimizer opt, OptimizationResult result)
    {
        summary.Results.Add(result);
        if (result.Status == OptimizerStatus.Success) { summary.AppliedCount++; Logger.Info($"[✓ SUCCESS] {opt.Name}: {result.Message}", "BoostEngine"); }
        else if (result.Status is OptimizerStatus.Skipped or OptimizerStatus.Unsupported)
        {
            summary.SkippedCount++;
            snapshot.SkippedOptimizations.Add(new(opt.Name, result.Message, result.MessageKey));
            Logger.Info($"[○ SKIPPED] {opt.Name}: {result.Message}", "BoostEngine");
        }
        else { summary.FailedCount++; Logger.Warning($"[✕ FAILED] {opt.Name}: {result.Message}. Halting further optimizations.", "BoostEngine"); }
    }

    private async Task ExecuteElevatedBatchAsync(IReadOnlyList<IOptimizer> batchCandidates, SnapshotRecord snapshot, PerformanceProfileType profile, BoostSummary summary, HashSet<string> handledByBatch)
    {
        var perOptimizer = new List<(IOptimizer Optimizer, IBatchBrokerCapableOptimizer Capable, IReadOnlyList<PreparedBrokerChange> Prepared)>();
        var allActions = new List<PowerBrokerActionItem>();
        foreach (var opt in batchCandidates)
        {
            if (opt is not IBatchBrokerCapableOptimizer capable) continue;
            try
            {
                var prepared = capable.PrepareApplyBatch(snapshot, profile);
                if (prepared.Count == 0)
                {
                    if (capable.HasPendingLocalChanges()) continue;
                    handledByBatch.Add(opt.Id);
                    RecordApplyResult(summary, snapshot, opt, RegistryDwordChange.Result(opt, OptimizerStatus.Skipped, "The setting already has the selected value."));
                    continue;
                }
                perOptimizer.Add((opt, capable, prepared));
                allActions.AddRange(prepared.Select(p => p.Action));
            }
            catch (Exception ex)
            {
                handledByBatch.Add(opt.Id);
                foreach (var (_, _, alreadyPrepared) in perOptimizer)
                    foreach (var p in alreadyPrepared)
                        p.SnapshotItem.RecordObservedValue(p.SnapshotItem.BeforeValue, false);
                summary.FailedCount++;
                summary.Results.Add(RegistryDwordChange.Result(opt, OptimizerStatus.Failed, ex.Message));
                _snapshotEngine.SaveSnapshot(snapshot);
                await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
                return;
            }
        }
        if (allActions.Count == 0) return;
        PowerBrokerResult batchResult;
        try { batchResult = await _brokerClient.ExecuteBatchAsync(allActions).ConfigureAwait(false); }
        catch (OperationCanceledException ex)
        {
            foreach (var (opt, _, prepared) in perOptimizer)
            {
                handledByBatch.Add(opt.Id);
                foreach (var p in prepared) p.SnapshotItem.RecordObservedValue(p.SnapshotItem.BeforeValue, false);
                summary.FailedCount++;
                summary.Results.Add(RegistryDwordChange.Result(opt, OptimizerStatus.Failed, ex.Message));
            }
            _snapshotEngine.SaveSnapshot(snapshot);
            await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            foreach (var (opt, capable, prepared) in perOptimizer)
            {
                handledByBatch.Add(opt.Id);
                var failSlice = prepared.Select((p, idx) => new PowerBrokerActionResult { Index = idx, ActionType = p.Action.ActionType, Outcome = PowerBrokerOutcome.Failed, Message = ex.Message }).ToArray();
                try { RecordApplyResult(summary, snapshot, opt, capable.FinalizeBatchApply(snapshot, prepared, failSlice)); }
                catch (Exception finEx)
                {
                    summary.FailedCount++;
                    summary.Results.Add(RegistryDwordChange.Result(opt, OptimizerStatus.Failed, finEx.Message));
                }
            }
            _snapshotEngine.SaveSnapshot(snapshot);
            await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
            return;
        }
        int offset = 0;
        foreach (var (opt, capable, prepared) in perOptimizer)
        {
            handledByBatch.Add(opt.Id);
            var slice = batchResult.ActionResults.Skip(offset).Take(prepared.Count).ToArray();
            if (slice.Length == 0 && batchResult.Outcome != PowerBrokerOutcome.Applied)
                slice = prepared.Select((p, idx) => new PowerBrokerActionResult { Index = idx, ActionType = p.Action.ActionType, Outcome = batchResult.Outcome, Message = batchResult.Message }).ToArray();
            try
            {
                RecordApplyResult(summary, snapshot, opt, capable.FinalizeBatchApply(snapshot, prepared, slice));
            }
            catch (Exception finEx)
            {
                summary.FailedCount++;
                summary.Results.Add(RegistryDwordChange.Result(opt, OptimizerStatus.Failed, finEx.Message));
            }
            offset += prepared.Count;
        }
        if (summary.FailedCount > 0)
        {
            _snapshotEngine.SaveSnapshot(snapshot);
            await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
        }
        else if (!_snapshotEngine.SaveSnapshot(snapshot))
        {
            summary.FailedCount++;
            summary.PersistenceFailed = true;
            summary.Results.Add(new OptimizationResult { Status = OptimizerStatus.Failed, MessageKey = "Opt_Fail_SnapshotBatch", Message = "Snapshot persistence failed after batch optimization." });
            await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
        }
    }

    public async Task<bool> RestoreSnapshotAsync(SnapshotRecord snapshot)
    {
        var result = await RestoreWithResultAsync(snapshot).ConfigureAwait(false);
        return result.SettingsRestored && result.Saved;
    }

    public async Task<SnapshotRestoreResult?> ResolveRestoreConflictAsync(SnapshotRecord snapshot, int itemIndex, string expectedCurrentValue, bool keepCurrentValue)
    {
        if (snapshot.IsRestored || itemIndex < 0 || itemIndex >= snapshot.Items.Count) return null;
        var item = snapshot.Items[itemIndex];
        if (!item.HasRestoreConflict || !string.Equals(item.RestoreConflictValue, expectedCurrentValue, StringComparison.OrdinalIgnoreCase) ||
            (_optimizers.FirstOrDefault(c => c.Id == item.Category) ?? LegacyRestoreOptimizers.FirstOrDefault(c => c.Id == item.Category)) is not { } optimizer) return null;
        var previous = item.LastConflictDecision;
        item.LastConflictDecision = new(expectedCurrentValue, keepCurrentValue, DateTime.UtcNow);
        if (!_snapshotEngine.SaveSnapshot(snapshot)) { item.LastConflictDecision = previous; return new SnapshotRestoreResult(false, false); }
        item.AuthorizeConflictDecision = true;
        try { return await RestoreWithResultAsync(snapshot, optimizer, item).ConfigureAwait(false); }
        finally { item.AuthorizeConflictDecision = false; }
    }

    public async Task<SnapshotRestoreResult> RestoreWithResultAsync(SnapshotRecord snapshot, IOptimizer? only = null, SnapshotItem? targetItem = null)
    {
        if (!snapshot.IsRestored)
        {
            Logger.Info($"Restoring snapshot {snapshot.Id} for {snapshot.GameName}", "BoostEngine");
            var restoreOrder = only == null
                ? _optimizers.AsEnumerable().Reverse().Concat(LegacyRestoreOptimizers)
                : [only];
            foreach (var opt in restoreOrder)
            {
                var items = snapshot.Items.Where(i => i.Category == opt.Id && i.NeedsRestore && (targetItem == null || ReferenceEquals(i, targetItem))).ToArray();
                if (items.Length == 0) continue;
                if (targetItem != null || items.Length > 1)
                {
                    foreach (var item in items)
                    {
                        try { ApplyRestoreOutcome(item, await opt.RestoreItemAsync(snapshot, item).ConfigureAwait(false)); }
                        catch (Exception ex)
                        {
                            item.RestoreStatus = OptimizerStatus.Failed;
                            item.RestoreError = ex.Message;
                            Logger.Error($"Exception restoring {opt.Name} ({item.TargetName}): {ex.Message}", "BoostEngine");
                        }
                    }
                }
                else
                {
                    try { ApplyRestoreOutcome(items[0], await opt.RestoreAsync(snapshot).ConfigureAwait(false)); }
                    catch (Exception ex)
                    {
                        items[0].RestoreStatus = OptimizerStatus.Failed;
                        items[0].RestoreError = ex.Message;
                        Logger.Error($"Exception restoring {opt.Name}: {ex.Message}", "BoostEngine");
                    }
                }
            }
            bool failed = snapshot.Items.Any(i => i.NeedsRestore);
            snapshot.IsRestored = !failed && !snapshot.Items.Any(i => i.ExternalValueKept);
            snapshot.RestoredAt = snapshot.IsRestored ? DateTime.UtcNow : null;
            snapshot.IsActive = failed;
            snapshot.RecoveryRequired = failed && (only == null || snapshot.Items.Any(i => i.NeedsRestore && (i.Category == only.Id || i.RestoreStatus == OptimizerStatus.Failed)));
        }
        bool saved = _snapshotEngine.SaveSnapshot(snapshot);
        if (!saved) snapshot.IsPersisted = false;
        bool satisfied = targetItem != null ? !targetItem.NeedsRestore : !snapshot.Items.Any(i => (only == null || i.Category == only.Id) && i.NeedsRestore);
        return new SnapshotRestoreResult(satisfied, saved);
    }

    private static void ApplyRestoreOutcome(SnapshotItem item, OptimizationResult result)
    {
        item.RestoreStatus = result.RestoreAlreadySatisfied ? OptimizerStatus.Success : result.Status;
        item.ExternalValueKept = result.RestoreExternalValueKept;
        if (item.RestoreStatus == OptimizerStatus.Success || result.RestoreExternalValueKept) { item.RestoreError = null; item.RestoreConflictValue = null; }
        else { item.RestoreError = result.Message; item.RestoreConflictValue = result.RestoreConflictValue ?? item.RestoreConflictValue; }
    }
}
