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
    private readonly Dictionary<string, SnapshotRecord> _unsavedSnapshots = new();
    private ActiveGameSession? _activeGameSession;
    private string? _sessionDetailsId;

    public SnapshotRecord? LastGameSession => Snapshots
        .Where(snapshot => snapshot.GameSession?.EndedAt != null)
        .MaxBy(snapshot => snapshot.GameSession!.EndedAt);
    public SnapshotRecord? SessionDetails => Snapshots.FirstOrDefault(snapshot => snapshot.Id == _sessionDetailsId);
    public bool IsShowingSession => SessionDetails != null;
    public bool IsShowingSnapshotList => !IsShowingSession;
    public bool HasLastGameSession => LastGameSession != null;
    public string LastGameSessionText => DescribeSession(LastGameSession);
    public string SessionDetailsText => DescribeSession(SessionDetails);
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
        RefreshGameSessionDisplay();
    }

    private void RefreshGameSessionDisplay()
    {
        OnPropertyChanged(nameof(LastGameSession));
        OnPropertyChanged(nameof(LastGameSessionText));
        OnPropertyChanged(nameof(HasLastGameSession));
        OnPropertyChanged(nameof(SessionDetails));
        OnPropertyChanged(nameof(SessionDetailsText));
        OnPropertyChanged(nameof(IsShowingSession));
        OnPropertyChanged(nameof(IsShowingSnapshotList));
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

    internal async Task OnGameStartedAsync(GameProfile profile, Process process, GameSessionRecord session)
    {
        if (_snapshotEngine == null || App.IsSafeMode) return;
        var active = new ActiveGameSession(session);
        _activeGameSession = active;
        AddLog(string.Format(Loc["Session_Detected"], profile.Name));

        // The detector disposes its own Process when it observes exit.
        using var target = OpenDetectedProcess(process);
        await RunOptimizationAsync(async () =>
        {
            if (!active.Ended && Config.EnableAutoBoost && profile.AutoBoost && profile.IsEnabled)
            {
                active.Snapshot = await ApplyBoostAsync(profile, target, session);
                RefreshDashboardState();
            }
        });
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
        if (_snapshotEngine == null || _activeGameSession is not { } active ||
            active.Session.Id != session.Id || active.Ended) return;

        active.Ended = true;
        _activeGameSession = null;
        await RunOptimizationAsync(async () =>
        {
            var snapshot = active.Snapshot is { } original
                ? ReadSnapshots().FirstOrDefault(saved => saved.Id == original.Id) ?? original
                : _snapshotEngine.CreateSnapshot(profile.Name, profile.ProcessName, profile.ProfileType);
            if (active.Snapshot == null) snapshot.IsActive = false;
            snapshot.GameSession = session;

            if (snapshot.IsActive && !snapshot.IsRestored && Config.EnableAutoRestore && profile.AutoRestore &&
                !snapshot.RecoveryRequired && !App.IsSafeMode && _boostEngine != null)
            {
                _stateMachine.TransitionTo(OptimizationState.Restoring, profile.Name);
                var result = await _boostEngine.RestoreWithResultAsync(snapshot);
                TrackSave(snapshot, result.Saved);
                UpdateRestoreState(new[] { result });
            }
            else
            {
                TrackSave(snapshot, _snapshotEngine.SaveSnapshot(snapshot));
                if (!snapshot.IsPersisted) _stateMachine.TransitionTo(OptimizationState.Error, profile.Name);
            }

            ReloadSnapshots();
            AddLog($"[{session.Id}] {DescribeSession(snapshot)}");
        });
    }

    private async Task<SnapshotRecord?> ApplyBoostAsync(GameProfile profile, Process? process = null,
        GameSessionRecord? session = null)
    {
        if (_boostEngine == null || _snapshotEngine == null || App.IsSafeMode) return null;
        if (ReadSnapshots().Any(snapshot => snapshot.IsActive && snapshot.Items.Any(item => item.IsMutated)))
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

        IsBusy = true;
        BusyMessage = Loc["State_Boosting"];
        try
        {
            _stateMachine.TransitionTo(OptimizationState.Idle);
            _stateMachine.TransitionTo(OptimizationState.Snapshotting, profile.Name);
            _stateMachine.TransitionTo(OptimizationState.Boosting, profile.Name);
            var summary = await _boostEngine.BoostAsync(profile.Name, profile.ProcessName, profile.ProfileType, process, session);
            var snapshot = summary.Snapshot!;
            TrackSave(snapshot, !summary.PersistenceFailed);
            LastBoostResults.Clear();
            foreach (var result in summary.Results) LastBoostResults.Add(result);

            var state = snapshot.RecoveryRequired ? OptimizationState.RecoveryRequired :
                snapshot.ApplyFailed || summary.PersistenceFailed ? OptimizationState.Error :
                snapshot.IsActive ? OptimizationState.BoostActive : OptimizationState.Idle;
            _stateMachine.TransitionTo(state, profile.Name);
            ReloadSnapshots();
            AddLog($"[{snapshot.Id}] {profile.Name} · {snapshot.ResultDisplay}");
            return snapshot;
        }
        finally { IsBusy = false; }
    }

    private Task RestoreSnapshotsAsync(string? id = null, IOptimizer? optimizer = null) => RunOptimizationAsync(async () =>
    {
        if (_boostEngine == null || _snapshotEngine == null || App.IsSafeMode) return;
        IsBusy = true;
        BusyMessage = Loc["State_Restoring"];
        try
        {
            _stateMachine.TransitionTo(OptimizationState.Restoring);
            var snapshots = ReadSnapshots().Where(snapshot => snapshot.CanRetry && (id == null || snapshot.Id == id) &&
                    (optimizer == null || snapshot.Items.Any(item => item.Category == optimizer.Id && item.NeedsRestore)))
                .OrderByDescending(snapshot => snapshot.CreatedAt).ToArray();
            var results = new List<SnapshotRestoreResult>();
            foreach (var snapshot in snapshots)
            {
                // A failed write can be retried independently of finished or unnecessary restoration.
                var result = snapshot.IsActive || snapshot.RecoveryRequired
                    ? await _boostEngine.RestoreWithResultAsync(snapshot, optimizer)
                    : new SnapshotRestoreResult(true, _snapshotEngine.SaveSnapshot(snapshot));
                TrackSave(snapshot, result.Saved);
                results.Add(result);
                AddLog($"[{snapshot.Id}] {snapshot.GameName} · {snapshot.ResultDisplay}");
            }

            if (results.Count == 0) AddLog(Loc["Session_NoChanges"]);
            UpdateRestoreState(results);
            HasUnfinishedSessions = ReadSnapshots().Any(snapshot => snapshot.RecoveryRequired ||
                (snapshot.IsActive && snapshot.Id != _activeGameSession?.Snapshot?.Id));
            ReloadSnapshots();
        }
        finally { IsBusy = false; }
    });

    private void UpdateRestoreState(IReadOnlyCollection<SnapshotRestoreResult> results)
    {
        if (results.Any(result => !result.SettingsRestored))
            _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
        else if (results.Any(result => !result.Saved))
            _stateMachine.TransitionTo(OptimizationState.Error);
        else
        {
            _stateMachine.TransitionTo(OptimizationState.Idle);
        }
    }
}
