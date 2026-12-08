using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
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
    private long _optimizationOperationVersion;
    private readonly Dictionary<string, SnapshotRecord> _unsavedSnapshots = new();
    private readonly Dictionary<string, ActiveGameSession> _gameSessions = new();
    private readonly HashSet<string> _deferredRestores = new();
    private ActiveGameSession? _activeGameSession => _gameSessions.Values.FirstOrDefault();
    private string? _sessionDetailsId;

    public SnapshotRecord? LastGameSession => Snapshots
        .Where(snapshot => snapshot.GameSession?.EndedAt != null)
        .MaxBy(snapshot => snapshot.GameSession!.EndedAt);
    public SnapshotRecord? SessionDetails => Snapshots.FirstOrDefault(snapshot => snapshot.Id == _sessionDetailsId);
    public bool IsShowingSession => SessionDetails != null;
    public bool IsShowingSnapshotList => !IsShowingSession;
    public bool HasLastGameSession => LastGameSession != null;
    public string LastGameSessionText => DescribeSession(LastGameSession);
    public string LastSessionSkippedText => LastGameSession?.SkippedOptimizations.Count is > 0 and int count
        ? string.Format(Loc["Session_SkippedCount"], count) : string.Empty;
    public string SessionDetailsText => SessionDetails is { GameSession: null } snapshot
        ? $"{snapshot.GameName} · {snapshot.ResultDisplay}" : DescribeSession(SessionDetails);
    public ICommand OpenLastSessionCommand { get; }
    public ICommand CloseSessionDetailsCommand { get; }

    private string DescribeSession(SnapshotRecord? snapshot)
    {
        if (snapshot?.GameSession?.EndedAt is not DateTime end) return Loc["Session_Empty"];
        var elapsed = end - snapshot.GameSession.DetectedAt;
        string duration = elapsed < TimeSpan.Zero ? Loc["Session_Unknown"] :
            elapsed.TotalMinutes < 1 ? Loc["Session_UnderMinute"] :
            string.Format(Loc["Session_Minutes"], Math.Floor(elapsed.TotalMinutes));
        return string.Format(Loc["Session_Summary"], snapshot.GameName, duration,
            snapshot.ChangedCount, snapshot.ResultDisplay);
    }

    private void SetSessionDetails(string? id)
    {
        _sessionDetailsId = id;
        LoadSessionPerformance(SessionDetails?.GameSession?.Id);
        RefreshGameSessionDisplay();
    }

    private void RefreshGameSessionDisplay()
    {
        OnPropertyChanged(nameof(LastGameSession));
        OnPropertyChanged(nameof(LastGameSessionText));
        OnPropertyChanged(nameof(LastSessionSkippedText));
        OnPropertyChanged(nameof(HasLastGameSession));
        OnPropertyChanged(nameof(SessionDetails));
        OnPropertyChanged(nameof(SessionDetailsText));
        OnPropertyChanged(nameof(IsShowingSession));
        OnPropertyChanged(nameof(IsShowingSnapshotList));
        OnPropertyChanged(nameof(RestoreConflicts));
        RefreshSessionHistory();
    }

    private IEnumerable<SnapshotRecord> ReadSnapshots() => _unsavedSnapshots.Values.Concat(
        _snapshotEngine!.GetAllSnapshots().Where(snapshot => !_unsavedSnapshots.ContainsKey(snapshot.Id)));

    private void TrackSave(SnapshotRecord snapshot, bool saved)
    {
        snapshot.IsPersisted = saved;
        if (saved) _unsavedSnapshots.Remove(snapshot.Id);
        else _unsavedSnapshots[snapshot.Id] = snapshot;
    }

    private async Task RunOptimizationAsync(Func<Task> operation)
    {
        await _optimizationGate.WaitAsync();
        Interlocked.Increment(ref _optimizationOperationVersion);
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            _stateMachine.TransitionTo(OptimizationState.Error);
            ShowError(Loc["State_Error"], Loc["State_Error"], ex.Message);
        }
        finally
        {
            _optimizationGate.Release();
        }
    }

    internal Task OnGameStartedAsync(GameProfile profile, Process process, GameSessionRecord session)
    {
        if (_snapshotEngine == null || App.IsSafeMode) return Task.CompletedTask;
        var active = new ActiveGameSession(session);
        if (!_gameSessions.TryAdd(session.Id, active)) return Task.CompletedTask;
        AddLog(string.Format(Loc["Session_Detected"], profile.Name));

        // Existing profile selections are retained, but passive game detection alone is never consent to mutate Windows.
        RefreshDashboardState();
        return Task.CompletedTask;
    }

    private static Process? OpenDetectedProcess(Process detected)
    {
        Process? target = null;
        try
        {
            target = Process.GetProcessById(detected.Id);
            if (target.StartTime == detected.StartTime) return target;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The target exited or could not be identified. Skip process-specific changes.
        }

        target?.Dispose();
        return null;
    }

    internal async Task OnGameExitedAsync(GameProfile profile, GameSessionRecord session)
    {
        if (_snapshotEngine == null || !_gameSessions.Remove(session.Id, out var active)) return;

        active.Ended = true;
        await RunOptimizationAsync(async () =>
        {
            var snapshot = active.Snapshot is { } original
                ? ReadSnapshots().FirstOrDefault(saved => saved.Id == original.Id) ?? original
                : _snapshotEngine.CreateSnapshot(profile.Name, profile.ProcessName, profile.ProfileType);
            if (active.Snapshot == null) snapshot.IsActive = false;
            snapshot.GameSession = session;

            var restoreProcessOnly = snapshot.ChangedItems.Any() &&
                snapshot.ChangedItems.All(item => item.Category is "ProcessPriority" or "ProcessEcoQos");
            if (snapshot.IsActive && !snapshot.IsRestored && (snapshot.IsPowerPlanExperiment || profile.AutoRestore) && !snapshot.RecoveryRequired)
                _deferredRestores.Add(snapshot.Id);

            var ready = (_gameSessions.Count == 0 || restoreProcessOnly) && !App.IsSafeMode && _boostEngine != null;
            if (!ready || !_deferredRestores.Contains(snapshot.Id) || (!Config.EnableAutoRestore && !snapshot.IsPowerPlanExperiment))
            {
                TrackSave(snapshot, _snapshotEngine.SaveSnapshot(snapshot));
                if (!snapshot.IsPersisted) _stateMachine.TransitionTo(OptimizationState.Error, profile.Name);
            }

            if (ready)
            {
                var pending = ReadSnapshots().Where(item => (item.IsActive || item.Id == snapshot.Id) &&
                    _deferredRestores.Contains(item.Id) && (Config.EnableAutoRestore || item.IsPowerPlanExperiment) &&
                    (_gameSessions.Count == 0 || item.Id == snapshot.Id))
                    .ToDictionary(item => item.Id);
                if (_deferredRestores.Contains(snapshot.Id) && (Config.EnableAutoRestore || snapshot.IsPowerPlanExperiment))
                    pending[snapshot.Id] = snapshot;

                if (pending.Count > 0)
                {
                    _stateMachine.TransitionTo(OptimizationState.Restoring, profile.Name);
                    var results = new List<SnapshotRestoreResult>();
                    foreach (var item in pending.Values.OrderByDescending(item => item.CreatedAt))
                    {
                        var result = await _boostEngine!.RestoreWithResultAsync(item);
                        TrackSave(item, result.Saved);
                        _deferredRestores.Remove(item.Id);
                        results.Add(result);
                        if (item.Id != snapshot.Id) AddLog($"[{item.Id}] {item.GameName} · {item.ResultDisplay}");
                    }
                    UpdateRestoreState(results, _gameSessions.Count > 0 &&
                        ReadSnapshots().Any(item => item.IsActive && !item.RecoveryRequired &&
                            (_deferredRestores.Contains(item.Id) || _gameSessions.Values.Any(game => game.Snapshot?.Id == item.Id))));
                }
            }
            if (_gameSessions.Count == 0) _deferredRestores.Clear();
            HasUnfinishedSessions = ReadSnapshots().Any(item => item.RecoveryRequired ||
                (item.IsActive && !_deferredRestores.Contains(item.Id) &&
                    !_gameSessions.Values.Any(game => game.Snapshot?.Id == item.Id)));

            ReloadSnapshots();
            AddLog($"[{session.Id}] {DescribeSession(snapshot)}");
        });
    }

    internal Task<SnapshotRecord?> RunSessionBoostForProfileAsync(GameProfile profile) =>
        RunSessionBoostForProfileAsync(profile, selectedOptimizerIds: null);

    internal async Task<SnapshotRecord?> RunSessionBoostForProfileAsync(
        GameProfile profile,
        IReadOnlyCollection<string>? selectedOptimizerIds)
    {
        if (_boostEngine == null || _snapshotEngine == null || App.IsSafeMode) return null;

        Process? target = null;
        GameSessionRecord? session = null;
        if (_gameDetectionEngine?.GetActiveTarget() is { } activeGame &&
            (string.Equals(activeGame.Profile.Id, profile.Id, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(activeGame.Profile.ProcessName, profile.ProcessName, StringComparison.OrdinalIgnoreCase)))
        {
            target = OpenDetectedProcess(activeGame.Process);
            if (_gameSessions.TryGetValue(activeGame.SessionId, out var existing))
                session = existing.Session;
        }
        else
        {
            var matchedSession = _gameSessions.Values.FirstOrDefault(s =>
                !s.Ended && string.Equals(s.Session.ProfileId, profile.Id, StringComparison.OrdinalIgnoreCase));
            if (matchedSession != null)
            {
                session = matchedSession.Session;
                if (_gameDetectionEngine?.GetActiveTarget(session.Id) is { } detectedTarget)
                    target = OpenDetectedProcess(detectedTarget.Process);
            }
        }

        try
        {
            var snapshot = await RunSessionBoostInternalAsync(profile, target, session, selectedOptimizerIds).ConfigureAwait(false);
            if (session != null && _gameSessions.TryGetValue(session.Id, out var active))
                AssignSessionSnapshotIfApplicable(active, snapshot);
            return snapshot;
        }
        finally
        {
            target?.Dispose();
        }
    }

    private static void AssignSessionSnapshotIfApplicable(ActiveGameSession active, SnapshotRecord? candidate)
    {
        if (candidate == null || candidate.BoostBlocked) return;
        if (active.Snapshot is { IsActive: true } && !candidate.IsActive) return;
        active.Snapshot = candidate;
    }

    private Task<SnapshotRecord?> RunSessionBoostInternalAsync(
        GameProfile profile,
        Process? process,
        GameSessionRecord? session,
        IReadOnlyCollection<string>? selectedOptimizerIds = null)
    {
        var tcs = new TaskCompletionSource<SnapshotRecord?>();
        _ = RunOptimizationAsync(async () =>
        {
            tcs.TrySetResult(await ApplyBoostAsync(
                profile,
                process,
                session,
                approvedPowerPlan: null,
                scopeFilter: OptimizationScope.Session,
                selectedOptimizerIds: selectedOptimizerIds));
        }).ContinueWith(t =>
        {
            if (t.IsFaulted && t.Exception != null) tcs.TrySetException(t.Exception);
            else if (t.IsCanceled) tcs.TrySetCanceled();
        });
        return tcs.Task;
    }

    private async Task<SnapshotRecord?> ApplyBoostAsync(GameProfile profile, Process? process,
        GameSessionRecord? session, PowerPlanApproval? approvedPowerPlan, OptimizationScope? scopeFilter = null,
        IReadOnlyCollection<string>? selectedOptimizerIds = null)
    {
        if (_boostEngine == null || _snapshotEngine == null) return null;
        if (ReadSnapshots().Any(snapshot => snapshot.CanRetry && snapshot.Items.Any(item => item.NeedsRestore)) ||
            _snapshotEngine.HasUnreadableSnapshots)
        {
            var blocked = _snapshotEngine.CreateSnapshot(profile.Name, profile.ProcessName, profile.ProfileType);
            blocked.GameSession = session;
            blocked.IsActive = false;
            blocked.BoostBlocked = true;
            TrackSave(blocked, _snapshotEngine.SaveSnapshot(blocked));
            _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
            ReloadSnapshots();
            AddLog(blocked.ResultDisplay);
            return blocked;
        }

        BeginBusy(Loc["State_Boosting"]);
        try
        {
            if (_stateMachine.CurrentState != OptimizationState.BoostActive)
                _stateMachine.TransitionTo(OptimizationState.Idle);
            _stateMachine.TransitionTo(OptimizationState.Snapshotting, profile.Name);
            _stateMachine.TransitionTo(OptimizationState.Boosting, profile.Name);
            var summary = await _boostEngine.BoostAsync(
                profile.Name,
                profile.ProcessName,
                profile.ProfileType,
                process,
                session,
                profile,
                approvedPowerPlan: approvedPowerPlan,
                scopeFilter: scopeFilter,
                selectedOptimizerIds: selectedOptimizerIds);
            var snapshot = summary.Snapshot!;
            TrackSave(snapshot, !summary.PersistenceFailed);
            RunOnUI(() =>
            {
                lock (_boostResultsLock)
                {
                    LastBoostResults.Clear();
                    foreach (var result in summary.Results) LastBoostResults.Add(result);
                }
            });

            var state = snapshot.RecoveryRequired ? OptimizationState.RecoveryRequired :
                snapshot.ApplyFailed || summary.PersistenceFailed ? OptimizationState.Error :
                snapshot.IsActive || ReadSnapshots().Any(item => item.IsActive && !item.RecoveryRequired)
                    ? OptimizationState.BoostActive : OptimizationState.Idle;
            _stateMachine.TransitionTo(state, profile.Name);
            ReloadSnapshots();
            AddLog($"[{snapshot.Id}] {profile.Name} · {snapshot.ResultDisplay}");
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
            var snapshots = ReadSnapshots().Where(snapshot => snapshot.CanRetry && (id == null || snapshot.Id == id) &&
                    (optimizer == null || snapshot.Items.Any(item => item.Category == optimizer.Id && item.NeedsRestore)))
                .OrderByDescending(snapshot => snapshot.CreatedAt).ToArray();
            var results = new List<SnapshotRestoreResult>();
            int blockedCount = 0;
            foreach (var snapshot in snapshots)
            {
                // A shared power plan belongs to all overlapping game sessions.
                bool hasOtherActiveGame = !forceShutdown &&
                    _gameSessions.Values.Any(game => !game.Ended &&
                        !string.Equals(game.Session.Id, snapshot.GameSession?.Id, StringComparison.OrdinalIgnoreCase));
                if (hasOtherActiveGame &&
                    snapshot.Items.Any(item => item.NeedsRestore && item.Category != "ProcessPriority") &&
                    (optimizer == null || optimizer.Id != "ProcessPriority"))
                {
                    _deferredRestores.Add(snapshot.Id);
                    blockedCount++;
                    AddLog(Loc["Conflict_Blocked"]);
                    continue;
                }

                // A failed write can be retried independently of finished or unnecessary restoration.
                var result = snapshot.IsActive || snapshot.RecoveryRequired
                    ? await _boostEngine.RestoreWithResultAsync(snapshot, optimizer)
                    : new SnapshotRestoreResult(true, _snapshotEngine.SaveSnapshot(snapshot));
                TrackSave(snapshot, result.Saved);
                if (result.SettingsRestored) _deferredRestores.Remove(snapshot.Id);
                results.Add(result);
                AddLog($"[{snapshot.Id}] {snapshot.GameName} · {snapshot.ResultDisplay}");
            }

            if (results.Count == 0 && blockedCount == 0) AddLog(Loc["Session_NoChanges"]);
            bool sharedSettingsActive = ReadSnapshots().Any(snapshot => snapshot.IsActive &&
                snapshot.Items.Any(item => item.NeedsRestore) &&
                (_deferredRestores.Contains(snapshot.Id) ||
                 _gameSessions.Values.Any(game => game.Snapshot?.Id == snapshot.Id)));
            UpdateRestoreState(results, sharedSettingsActive);
            HasUnfinishedSessions = ReadSnapshots().Any(snapshot => snapshot.RecoveryRequired ||
                (snapshot.IsActive && !_gameSessions.Values.Any(game => game.Snapshot?.Id == snapshot.Id)));
            ReloadSnapshots();
        }
        finally { EndBusy(); }
    });

    private void UpdateRestoreState(IReadOnlyCollection<SnapshotRestoreResult> results, bool otherBoostActive = false)
    {
        if (results.Any(result => !result.SettingsRestored))
            _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
        else if (results.Any(result => !result.Saved))
            _stateMachine.TransitionTo(OptimizationState.Error);
        else
        {
            _stateMachine.TransitionTo(otherBoostActive ? OptimizationState.BoostActive : OptimizationState.Idle);
        }
    }
}
