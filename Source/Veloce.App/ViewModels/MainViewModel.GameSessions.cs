using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Optimization;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private sealed class ActiveGameSession(GameSessionRecord session)
    {
        public GameSessionRecord Session { get; } = session;
        public SnapshotRecord? Snapshot { get; set; }
        public bool Ended { get; set; }
    }

    private readonly SemaphoreSlim _optimizationGate = new(1);
    private readonly object _sessionStateLock = new();
    private long _optimizationOperationVersion;
    private readonly Dictionary<string, SnapshotRecord> _unsavedSnapshots = [];
    private readonly Dictionary<string, ActiveGameSession> _gameSessions = [];
    private readonly HashSet<string> _deferredRestores = [];
    private ActiveGameSession? _activeGameSession { get { lock (_sessionStateLock) return _gameSessions.Values.FirstOrDefault(); } }
    private string? _sessionDetailsId;

    public SnapshotRecord? LastGameSession
    {
        get { lock (_snapshotsLock) return Snapshots.Where(s => s.GameSession?.EndedAt != null).MaxBy(s => s.GameSession!.EndedAt); }
    }

    public SnapshotRecord? SessionDetails
    {
        get { lock (_snapshotsLock) return Snapshots.FirstOrDefault(s => s.Id == _sessionDetailsId); }
    }
    public bool IsShowingSession => SessionDetails != null;
    public bool IsShowingSnapshotList => !IsShowingSession;
    public bool HasLastGameSession => LastGameSession != null;
    public string LastGameSessionText => DescribeSession(LastGameSession);
    public string LastSessionSkippedText => LastGameSession?.SkippedOptimizations.Count is > 0 and int c ? string.Format(Loc["Session_SkippedCount"], c) : string.Empty;
    public string SessionDetailsText => SessionDetails is { GameSession: null } s ? $"{s.GameName} · {s.ResultDisplay}" : DescribeSession(SessionDetails);

    private string DescribeSession(SnapshotRecord? snapshot)
    {
        if (snapshot?.GameSession?.EndedAt is not DateTime end) return Loc["Session_Empty"];
        var elapsed = end - snapshot.GameSession.DetectedAt;
        string duration = elapsed < TimeSpan.Zero ? Loc["Session_Unknown"] : elapsed.TotalMinutes < 1 ? Loc["Session_UnderMinute"] : string.Format(Loc["Session_Minutes"], Math.Floor(elapsed.TotalMinutes));
        return string.Format(Loc["Session_Summary"], snapshot.GameName, duration, snapshot.ChangedCount, snapshot.ResultDisplay);
    }

    private void SetSessionDetails(string? id) { _sessionDetailsId = id; LoadSessionPerformance(SessionDetails?.GameSession?.Id); RefreshGameSessionDisplay(); }
    private void RefreshGameSessionDisplay() { Notify(nameof(LastGameSession), nameof(LastGameSessionText), nameof(LastSessionSkippedText), nameof(HasLastGameSession), nameof(SessionDetails), nameof(SessionDetailsText), nameof(IsShowingSession), nameof(IsShowingSnapshotList), nameof(RestoreConflicts)); RefreshSessionHistory(); }
    private IEnumerable<SnapshotRecord> ReadSnapshots()
    {
        Dictionary<string, SnapshotRecord> unsaved;
        lock (_sessionStateLock) unsaved = new(_unsavedSnapshots);
        return unsaved.Values.Concat(_snapshotEngine!.GetAllSnapshots().Where(s => !unsaved.ContainsKey(s.Id))).ToArray();
    }
    private void TrackSave(SnapshotRecord snapshot, bool saved)
    {
        snapshot.IsPersisted = saved;
        lock (_sessionStateLock) { if (saved) _unsavedSnapshots.Remove(snapshot.Id); else _unsavedSnapshots[snapshot.Id] = snapshot; }
    }

    private async Task RunOptimizationAsync(Func<Task> operation)
    {
        await _optimizationGate.WaitAsync().ConfigureAwait(false);
        Interlocked.Increment(ref _optimizationOperationVersion);
        try { await operation().ConfigureAwait(false); }
        catch (Exception ex) { _stateMachine.TransitionTo(OptimizationState.Error); ShowLocalizedError("State_Error", Loc["State_Error"], "State_Error", Loc["State_Error"], null, ex.Message); }
        finally { _optimizationGate.Release(); }
    }

    internal Task OnGameStartedAsync(GameProfile profile, Process process, GameSessionRecord session)
    {
        if (_snapshotEngine == null || App.IsSafeMode) return Task.CompletedTask;
        bool added;
        lock (_sessionStateLock) added = _gameSessions.TryAdd(session.Id, new ActiveGameSession(session));
        if (!added) return Task.CompletedTask;
        AddLog(string.Format(Loc["Session_Detected"], profile.Name));
        // Passive detection alone is never consent to mutate Windows.
        RefreshDashboardState();
        ScheduleAutoPerformanceCapture(profile, session);
        return Task.CompletedTask;
    }

    private static Process? OpenDetectedProcess(Process detected)
    {
        Process? target = null;
        try { target = Process.GetProcessById(detected.Id); if (target.StartTime == detected.StartTime) return target; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        target?.Dispose(); return null;
    }

    internal async Task OnGameExitedAsync(GameProfile profile, GameSessionRecord session)
    {
        if (_snapshotEngine == null) return;
        CancelAutoPerformanceCapture(session.Id);
        ActiveGameSession? active;
        lock (_sessionStateLock)
        {
            if (!_gameSessions.Remove(session.Id, out active)) return;
            active.Ended = true;
        }
        await RunOptimizationAsync(async () =>
        {
            var snapshot = active.Snapshot is { } orig ? ReadSnapshots().FirstOrDefault(s => s.Id == orig.Id) ?? orig : _snapshotEngine.CreateSnapshot(profile.Name, profile.ProcessName, profile.ProfileType);
            if (active.Snapshot == null) snapshot.IsActive = false;
            snapshot.GameSession = session;
            bool restoreProcessOnly = snapshot.ChangedItems.Any() && snapshot.ChangedItems.All(i => i.Category is "ProcessPriority" or "ProcessEcoQos");
            int remainingSessions;
            bool isDeferred;
            lock (_sessionStateLock)
            {
                if (snapshot.IsActive && !snapshot.IsRestored && (snapshot.IsPowerPlanExperiment || profile.AutoRestore) && !snapshot.RecoveryRequired)
                    _deferredRestores.Add(snapshot.Id);
                isDeferred = _deferredRestores.Contains(snapshot.Id);
                remainingSessions = _gameSessions.Count;
            }

            bool ready = (remainingSessions == 0 || restoreProcessOnly) && !App.IsSafeMode && _boostEngine != null;
            if (!ready || !isDeferred || (!Config.EnableAutoRestore && !snapshot.IsPowerPlanExperiment))
            { TrackSave(snapshot, _snapshotEngine.SaveSnapshot(snapshot)); if (!snapshot.IsPersisted) _stateMachine.TransitionTo(OptimizationState.Error, profile.Name); }

            if (ready)
            {
                HashSet<string> deferredSnap;
                lock (_sessionStateLock) { deferredSnap = new(_deferredRestores); remainingSessions = _gameSessions.Count; }
                var pending = ReadSnapshots().Where(i => (i.IsActive || i.Id == snapshot.Id) && deferredSnap.Contains(i.Id) && (Config.EnableAutoRestore || i.IsPowerPlanExperiment) && (remainingSessions == 0 || i.Id == snapshot.Id)).ToDictionary(i => i.Id);
                if (isDeferred && (Config.EnableAutoRestore || snapshot.IsPowerPlanExperiment)) pending[snapshot.Id] = snapshot;
                if (pending.Count > 0)
                {
                    _stateMachine.TransitionTo(OptimizationState.Restoring, profile.Name);
                    var results = new List<SnapshotRestoreResult>();
                    foreach (var item in pending.Values.OrderByDescending(i => i.CreatedAt))
                    {
                        var result = await _boostEngine!.RestoreWithResultAsync(item).ConfigureAwait(false);
                        TrackSave(item, result.Saved);
                        lock (_sessionStateLock) _deferredRestores.Remove(item.Id);
                        results.Add(result);
                        if (item.Id != snapshot.Id) AddLog($"[{item.Id}] {item.GameName} · {item.ResultDisplay}");
                    }
                    bool hasShared;
                    lock (_sessionStateLock)
                    {
                        hasShared = _gameSessions.Count > 0 && ReadSnapshots().Any(i => !i.IsPersistent && i.IsActive && !i.RecoveryRequired && (_deferredRestores.Contains(i.Id) || _gameSessions.Values.Any(g => g.Snapshot?.Id == i.Id)));
                    }
                    UpdateRestoreState(results, hasShared); NotifyIfEnabled("Veloce", $"{profile.Name} · {snapshot.ResultDisplay}");
                }
            }
            HashSet<string> currentDeferred;
            HashSet<string?> activeSnapIds;
            lock (_sessionStateLock)
            {
                if (_gameSessions.Count == 0) _deferredRestores.Clear();
                currentDeferred = new(_deferredRestores);
                activeSnapIds = _gameSessions.Values.Select(g => g.Snapshot?.Id).ToHashSet();
            }
            HasUnfinishedSessions = ReadSnapshots().Any(i => i.RecoveryRequired || (!i.IsPersistent && i.IsActive && !currentDeferred.Contains(i.Id) && !activeSnapIds.Contains(i.Id))) || _snapshotEngine.HasUnreadableSnapshots;
            ReloadSnapshots(); AddLog($"[{session.Id}] {DescribeSession(snapshot)}");
        });
    }

    internal Task<SnapshotRecord?> RunSessionBoostForProfileAsync(GameProfile profile) => RunSessionBoostForProfileAsync(profile, selectedOptimizerIds: null);

    internal async Task<SnapshotRecord?> RunSessionBoostForProfileAsync(GameProfile profile, IReadOnlyCollection<string>? selectedOptimizerIds)
    {
        if (_boostEngine == null || _snapshotEngine == null || App.IsSafeMode) return null;
        Process? target = null; GameSessionRecord? session = null;
        if (_gameDetectionEngine?.GetActiveTarget() is { } ag && (ag.Profile.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase) || ag.Profile.ProcessName.Equals(profile.ProcessName, StringComparison.OrdinalIgnoreCase)))
        {
            target = OpenDetectedProcess(ag.Process);
            lock (_sessionStateLock) { if (_gameSessions.TryGetValue(ag.SessionId, out var existing)) session = existing.Session; }
        }
        else
        {
            lock (_sessionStateLock)
            {
                if (_gameSessions.Values.FirstOrDefault(s => !s.Ended && s.Session.ProfileId.Equals(profile.Id, StringComparison.OrdinalIgnoreCase)) is { } matched)
                    session = matched.Session;
            }
            if (session != null && _gameDetectionEngine?.GetActiveTarget(session.Id) is { } dt) target = OpenDetectedProcess(dt.Process);
        }
        try
        {
            return await RunSessionBoostInternalAsync(profile, target, session, selectedOptimizerIds).ConfigureAwait(false);
        }
        finally { target?.Dispose(); }
    }

    private static void AssignSessionSnapshotIfApplicable(ActiveGameSession active, SnapshotRecord? candidate)
    {
        if (candidate == null || candidate.BoostBlocked || (active.Snapshot is { IsActive: true } && !candidate.IsActive)) return;
        active.Snapshot = candidate;
    }

    private Task<SnapshotRecord?> RunSessionBoostInternalAsync(GameProfile profile, Process? process, GameSessionRecord? session, IReadOnlyCollection<string>? selectedOptimizerIds = null)
    {
        var tcs = new TaskCompletionSource<SnapshotRecord?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = RunOptimizationAsync(async () =>
        {
            SnapshotRecord? snap = null;
            try
            {
                snap = await ApplyBoostAsync(profile, process, session, approvedPowerPlan: null, scopeFilter: OptimizationScope.Session, selectedOptimizerIds: selectedOptimizerIds).ConfigureAwait(false);
                if (session != null)
                {
                    lock (_sessionStateLock)
                    {
                        if (_gameSessions.TryGetValue(session.Id, out var active) && !active.Ended)
                            AssignSessionSnapshotIfApplicable(active, snap);
                    }
                }
            }
            finally { tcs.TrySetResult(snap); }
        }).ContinueWith(_ => tcs.TrySetResult(null));
        return tcs.Task;
    }

    internal Task OnGameRejoinedFromLobbyAsync(GameProfile profile, Process process, GameSessionRecord session)
    {
        if (_boostEngine == null || _snapshotEngine == null || App.IsSafeMode) return Task.CompletedTask;
        SnapshotRecord? existingSnap = null;
        lock (_sessionStateLock)
        {
            if (_gameSessions.TryGetValue(session.Id, out var active) && !active.Ended)
                existingSnap = active.Snapshot;
        }

        if (existingSnap is not { IsActive: true, RecoveryRequired: false }) return Task.CompletedTask;
        var processOptIds = existingSnap.Items
            .Where(i => i.Category is "ProcessPriority" or "ProcessEcoQos" && i.NeedsRestore)
            .Select(i => i.Category)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (processOptIds.Length == 0) return Task.CompletedTask;

        var target = OpenDetectedProcess(process);
        if (target == null) return Task.CompletedTask;

        return RunOptimizationAsync(async () =>
        {
            try
            {
                bool anyApplied = false;
                foreach (var opt in _boostEngine.Optimizers.Where(o => processOptIds.Contains(o.Id, StringComparer.OrdinalIgnoreCase) && o.IsSupported()))
                {
                    var res = await opt.ApplyAsync(existingSnap, profile.ProfileType, target).ConfigureAwait(false);
                    if (res.Status == OptimizerStatus.Success) anyApplied = true;
                }
                if (anyApplied)
                    TrackSave(existingSnap, _snapshotEngine.SaveSnapshot(existingSnap));
            }
            finally { target.Dispose(); }
        });
    }

    private async Task<SnapshotRecord?> ApplyBoostAsync(GameProfile profile, Process? process, GameSessionRecord? session, PowerPlanApproval? approvedPowerPlan, OptimizationScope? scopeFilter = null, IReadOnlyCollection<string>? selectedOptimizerIds = null)
    {
        if (_boostEngine == null || _snapshotEngine == null) return null;
        var currentSnapshots = ReadSnapshots().ToArray();
        bool hasTrueRecovery = _snapshotEngine.HasUnreadableSnapshots ||
            currentSnapshots.Any(s => s.RecoveryRequired && s.Items.Any(i => i.NeedsRestore));
        var activeRestorable = currentSnapshots
            .Where(s => !s.IsPersistent && s.CanRetry && s.Items.Any(i => i.NeedsRestore))
            .ToArray();
        bool isHealthyBoostAlreadyActive = !hasTrueRecovery && activeRestorable.Length > 0 &&
            (_stateMachine.CurrentState == OptimizationState.BoostActive ||
             (!HasUnfinishedSessions && activeRestorable.All(s => s.IsActive && !s.RecoveryRequired)));

        if (isHealthyBoostAlreadyActive)
        {
            var alreadyBlocked = new SnapshotRecord
            {
                GameName = profile.Name, ProcessName = profile.ProcessName, ProfileType = profile.ProfileType,
                GameSession = session, IsActive = false, BoostBlocked = true
            };
            AddLog(Loc["Session_AlreadyBoosted"]);
            return alreadyBlocked;
        }

        if (hasTrueRecovery || activeRestorable.Length > 0)
        {
            var blocked = new SnapshotRecord
            {
                GameName = profile.Name, ProcessName = profile.ProcessName, ProfileType = profile.ProfileType,
                GameSession = session, IsActive = false, BoostBlocked = true
            };
            _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
            Notify(nameof(RecoveryReasonText), nameof(HasRecoveryBanner));
            ReloadSnapshots();
            AddLog(blocked.ResultDisplay);
            return blocked;
        }
        BeginBusy(Loc["State_Boosting"]);
        try
        {
            if (_stateMachine.CurrentState != OptimizationState.BoostActive) _stateMachine.TransitionTo(OptimizationState.Idle);
            _stateMachine.TransitionTo(OptimizationState.Snapshotting, profile.Name);
            _stateMachine.TransitionTo(OptimizationState.Boosting, profile.Name);
            var summary = await _boostEngine.BoostAsync(profile.Name, profile.ProcessName, profile.ProfileType, process, session, profile, approvedPowerPlan: approvedPowerPlan, scopeFilter: scopeFilter, selectedOptimizerIds: selectedOptimizerIds).ConfigureAwait(false);
            var snapshot = summary.Snapshot!;
            TrackSave(snapshot, !summary.PersistenceFailed);
            ReplaceCollection(_boostResultsLock, LastBoostResults, summary.Results);
            _stateMachine.TransitionTo(snapshot.RecoveryRequired ? OptimizationState.RecoveryRequired : snapshot.ApplyFailed || summary.PersistenceFailed ? OptimizationState.Error :
                (!snapshot.IsPersistent && snapshot.IsActive) || ReadSnapshots().Any(i => !i.IsPersistent && i.IsActive && !i.RecoveryRequired) ? OptimizationState.BoostActive : OptimizationState.Idle, profile.Name);
            if (summary.FailedCount > 0)
            {
                var failed = summary.Results.FirstOrDefault(r => r.Status == OptimizerStatus.Failed);
                ShowLocalizedError(null, profile.Name, "Session_ApplyFailed", Loc["Session_ApplyFailed"], failed?.MessageKey, failed?.Message ?? string.Empty, failed?.MessageArgs);
            }
            Notify(nameof(RecoveryReasonText), nameof(HasRecoveryBanner));
            ReloadSnapshots(); AddLog($"[{snapshot.Id}] {profile.Name} · {snapshot.ResultDisplay}"); NotifyIfEnabled("Veloce", $"{profile.Name} · {snapshot.ResultDisplay}");
            return snapshot;
        }
        finally { EndBusy(); }
    }

    private Task RestoreSnapshotsAsync(string? id = null, IOptimizer? optimizer = null, bool forceShutdown = false) => RunOptimizationAsync(async () =>
    {
        if (_boostEngine == null || _snapshotEngine == null) return;
        BeginBusy(Loc["State_Restoring"]);
        try
        {
            _stateMachine.TransitionTo(OptimizationState.Restoring);
            var snapshots = ReadSnapshots().Where(s => s.CanRetry && (id == null || s.Id == id) && (optimizer == null || s.Items.Any(i => i.Category == optimizer.Id && i.NeedsRestore))).OrderByDescending(s => s.CreatedAt).ToArray();
            var results = new List<SnapshotRestoreResult>(); int blockedCount = 0;
            foreach (var snapshot in snapshots)
            {
                bool hasOtherActive;
                lock (_sessionStateLock)
                    hasOtherActive = !forceShutdown && _gameSessions.Values.Any(g => !g.Ended && !string.Equals(g.Session.Id, snapshot.GameSession?.Id, StringComparison.OrdinalIgnoreCase));
                if (hasOtherActive && snapshot.Items.Any(i => i.NeedsRestore && i.Category is not ("ProcessPriority" or "ProcessEcoQos")) && (optimizer == null || optimizer.Id is not ("ProcessPriority" or "ProcessEcoQos")))
                {
                    lock (_sessionStateLock) _deferredRestores.Add(snapshot.Id);
                    blockedCount++; AddLog(Loc["Conflict_Blocked"]); continue;
                }
                var result = snapshot.IsActive || snapshot.RecoveryRequired ? await _boostEngine.RestoreWithResultAsync(snapshot, optimizer).ConfigureAwait(false) : new SnapshotRestoreResult(true, _snapshotEngine.SaveSnapshot(snapshot));
                TrackSave(snapshot, result.Saved);
                if (result.SettingsRestored) lock (_sessionStateLock) _deferredRestores.Remove(snapshot.Id);
                results.Add(result);
                AddLog($"[{snapshot.Id}] {snapshot.GameName} · {snapshot.ResultDisplay}");
            }
            if (results.Count == 0 && blockedCount == 0) AddLog(Loc["Session_NoChanges"]);
            HashSet<string> deferredSnap;
            HashSet<string?> activeSnapIds;
            lock (_sessionStateLock)
            {
                deferredSnap = new(_deferredRestores);
                activeSnapIds = _gameSessions.Values.Select(g => g.Snapshot?.Id).ToHashSet();
            }
            bool sharedActive = ReadSnapshots().Any(s => !s.IsPersistent && s.IsActive && s.Items.Any(i => i.NeedsRestore) && (deferredSnap.Contains(s.Id) || activeSnapIds.Contains(s.Id)));
            UpdateRestoreState(results, sharedActive); if (results.Count > 0) NotifyIfEnabled("Veloce", Loc[results.All(r => r.SettingsRestored && r.Saved) ? "State_Restored" : "State_RecoveryRequired"]);
            HasUnfinishedSessions = ReadSnapshots().Any(s => s.RecoveryRequired || (!s.IsPersistent && s.IsActive && !activeSnapIds.Contains(s.Id))) || _snapshotEngine.HasUnreadableSnapshots;
            if (!sharedActive && (id == null || results.All(r => r.SettingsRestored))) _gameDetectionEngine?.EndLobbySessions();
            UpdateTrayTooltip();
            Notify(nameof(RecoveryReasonText), nameof(HasRecoveryBanner));
            ReloadSnapshots();
        }
        finally { EndBusy(); }
    });

    private void UpdateRestoreState(IReadOnlyCollection<SnapshotRestoreResult> results, bool otherBoostActive = false) =>
        _stateMachine.TransitionTo(results.Any(r => !r.SettingsRestored) ? OptimizationState.RecoveryRequired : results.Any(r => !r.Saved) ? OptimizationState.Error : otherBoostActive ? OptimizationState.BoostActive : OptimizationState.Idle);
}
