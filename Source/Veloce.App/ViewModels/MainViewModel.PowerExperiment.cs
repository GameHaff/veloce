using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Core.Models;
using Veloce.Optimization.Optimizers;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    public sealed record ExperimentPowerPlan(Guid Id, string Label)
    {
        public override string ToString() => Label;
    }
    public ExperimentPowerPlan[] ExperimentPowerPlans { get; private set; } = [];
    public Guid? SelectedExperimentPowerPlan
    {
        get => field;
        set
        {
            if (SetProperty(ref field, value))
                PostToUI(CommandManager.InvalidateRequerySuggested);
        }
    }
    private string? _experimentPowerStatus;
    private (string SessionId, PowerPlanApproval Approval)? _experimentPreview;
    public bool CanConfirmExperiment => _experimentPreview.HasValue && !IsCapturingFrames && !IsBusy;
    public string ExperimentPowerStatus => _experimentPowerStatus ?? Loc["Experiment_Observe"];

    private void SetExperimentPreview((string SessionId, PowerPlanApproval Approval)? preview)
    {
        _experimentPreview = preview;
        OnPropertyChanged(nameof(CanConfirmExperiment));
        PostToUI(CommandManager.InvalidateRequerySuggested);
    }

    public ICommand LoadExperimentPowerPlansCommand => field ??= new RelayCommand(_ =>
    {
        ExperimentPowerPlans = PowerPlanOptimizer.EnumerateAllSchemes().Select(p => new ExperimentPowerPlan(p.Guid, p.Name)).ToArray();
        OnPropertyChanged(nameof(ExperimentPowerPlans));
        if (SelectedCaptureSessionId is { } sid && _gameDetectionEngine?.GetActiveTarget(sid) is { } target &&
            Guid.TryParse(target.Profile.PowerPlanGuid, out var pref) && ExperimentPowerPlans.Any(p => p.Id == pref))
        { SelectedExperimentPowerPlan = pref; }
        PostToUI(CommandManager.InvalidateRequerySuggested);
    });

    public ICommand ApplyExperimentPowerPlanCommand => field ??= new RelayCommand(_ => PreviewExperimentPowerPlan(),
        _ => !App.IsSafeMode && !IsCapturingFrames && !IsBusy && SelectedCaptureSessionId != null && SelectedExperimentPowerPlan.HasValue && ExperimentPowerPlans.Length > 0);

    public ICommand ConfirmExperimentPowerPlanCommand => field ??= new RelayCommand(async _ => await ConfirmExperimentPowerPlanAsync(), _ => CanConfirmExperiment);

    public ICommand RestoreExperimentPowerPlanCommand => field ??= new RelayCommand(async _ =>
    {
        SetExperimentPreview(null);
        TryIgnore(() => _captureCancellation?.Cancel());
        await RestoreExperimentPowerPlansAsync();
        bool hasDeferred;
        lock (_sessionStateLock) hasDeferred = _deferredRestores.Count > 0;
        UpdateExperimentStatus(Loc[hasDeferred ? "Conflict_Blocked" : HasUnfinishedSessions ? "Experiment_Review" : "Experiment_Stopped"]);
    });

    internal async Task RestoreExperimentPowerPlansAsync(bool forceShutdown = false)
    {
        if (_snapshotEngine == null) return;
        HashSet<string?> owned;
        lock (_sessionStateLock)
            owned = _gameSessions.Values.Select(g => g.Snapshot?.Id).Concat(_deferredRestores).ToHashSet();
        foreach (var id in ReadSnapshots().Where(s => s.IsPowerPlanExperiment && s.CanRetry && owned.Contains(s.Id)).Select(s => s.Id).ToArray())
            await RestoreSnapshotsAsync(id, forceShutdown: forceShutdown).ConfigureAwait(false);
    }

    private void UpdateExperimentStatus(string status) { _experimentPowerStatus = status; OnPropertyChanged(nameof(ExperimentPowerStatus)); }

    internal async Task<SnapshotRecord?> ApplyApprovedPowerPlanToSessionAsync(GameProfile profile, Process? target, GameSessionRecord session, PowerPlanApproval approval)
    {
        ActiveGameSession? active;
        lock (_sessionStateLock)
        {
            if (_gameSessions.Count != 1 || !_gameSessions.TryGetValue(session.Id, out active) || active.Ended) return null;
        }
        var applied = await ApplyBoostAsync(profile, target, session, approvedPowerPlan: approval).ConfigureAwait(false);
        lock (_sessionStateLock)
        {
            if (_gameSessions.TryGetValue(session.Id, out var current) && !current.Ended)
                AssignSessionSnapshotIfApplicable(current, applied);
        }
        return applied;
    }

    private void PreviewExperimentPowerPlan()
    {
        SetExperimentPreview(null);
        if (SelectedExperimentPowerPlan is not { } plan || SelectedCaptureSessionId is not { } sessionId) return;
        var before = PowerPlanOptimizer.GetActiveSchemeGuid();
        var schemes = PowerPlanOptimizer.EnumerateAllSchemes().ToDictionary(s => s.Guid, s => s.Name);
        using var identity = WindowsIdentity.GetCurrent();
        bool canApply = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) || BrokerPowerSchemeSetter.IsBrokerAvailable();
        bool supported = before != plan && schemes.ContainsKey(before) && schemes.ContainsKey(plan);
        UpdateExperimentStatus(string.Format(Loc["Experiment_Preview"], Loc[canApply ? "Experiment_Yes" : "Experiment_No"],
            Loc[supported ? "Experiment_Yes" : "Experiment_No"], $"{schemes.GetValueOrDefault(before) ?? Loc["Session_Unknown"]} ({before:D})",
            $"{schemes.GetValueOrDefault(plan) ?? Loc["Session_Unknown"]} ({plan:D})"));
        if (canApply && supported) SetExperimentPreview((sessionId, new(before, plan)));
    }

    private async Task ConfirmExperimentPowerPlanAsync()
    {
        if (_experimentPreview is not { } preview) return;
        SetExperimentPreview(null);
        var (sessionId, approval) = preview;
        await RunOptimizationAsync(async () =>
        {
            ActiveGameSession? active = null;
            bool sessionValid;
            lock (_sessionStateLock)
                sessionValid = _gameSessions.Count == 1 && _gameSessions.TryGetValue(sessionId, out active) && !active.Ended;
            if (App.IsSafeMode || IsCapturingFrames || SelectedCaptureSessionId != sessionId || SelectedExperimentPowerPlan != approval.Target ||
                _snapshotEngine == null || _boostEngine == null || !sessionValid || active == null ||
                _gameDetectionEngine?.GetActiveTarget(sessionId) is not { } game || PowerPlanOptimizer.GetActiveSchemeGuid() != approval.Before)
            { UpdateExperimentStatus(Loc["Experiment_Review"]); return; }
            using var target = OpenDetectedProcess(game.Process);
            if (target is not { HasExited: false }) { UpdateExperimentStatus(Loc["Experiment_Review"]); return; }
            var applied = await ApplyApprovedPowerPlanToSessionAsync(game.Profile, target, active.Session, approval).ConfigureAwait(false);
            UpdateExperimentStatus(Loc[applied is { IsPersisted: true, ApplyFailed: false, IsActive: true } ? "Experiment_Applied" : "Experiment_Review"]);
        });
    }
}
