using System;
using System.Linq;
using System.Collections.Generic;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Core.Models;
using Veloce.Optimization.Optimizers;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    public sealed record ExperimentPowerPlan(Guid Id, string Label);
    public ExperimentPowerPlan[] ExperimentPowerPlans { get; private set; } = [];
    public Guid? SelectedExperimentPowerPlan { get; set; }
    private string? _experimentPowerStatus;
    private (string SessionId, PowerPlanApproval Approval)? _experimentPreview;
    public bool CanConfirmExperiment => _experimentPreview.HasValue && !IsCapturingFrames && !IsBusy;

    private void SetExperimentPreview((string SessionId, PowerPlanApproval Approval)? preview)
    {
        _experimentPreview = preview;
        OnPropertyChanged(nameof(CanConfirmExperiment));
        CommandManager.InvalidateRequerySuggested();
    }
    public string ExperimentPowerStatus => _experimentPowerStatus ?? Loc["Experiment_Observe"];

    private ICommand? _loadExperimentPowerPlansCommand;
    public ICommand LoadExperimentPowerPlansCommand => _loadExperimentPowerPlansCommand ??= new RelayCommand(_ =>
    {
        ExperimentPowerPlans = PowerPlanOptimizer.EnumerateAllSchemes()
            .Select(plan => new ExperimentPowerPlan(plan.Guid, plan.Name)).ToArray();
        OnPropertyChanged(nameof(ExperimentPowerPlans));
        if (SelectedCaptureSessionId is { } sessionId &&
            _gameDetectionEngine?.GetActiveTarget(sessionId) is { } target &&
            Guid.TryParse(target.Profile.PowerPlanGuid, out var preferred) &&
            ExperimentPowerPlans.Any(plan => plan.Id == preferred))
        {
            SelectedExperimentPowerPlan = preferred;
            OnPropertyChanged(nameof(SelectedExperimentPowerPlan));
        }

        CommandManager.InvalidateRequerySuggested();
    });

    private ICommand? _applyExperimentPowerPlanCommand;
    public ICommand ApplyExperimentPowerPlanCommand => _applyExperimentPowerPlanCommand ??= new RelayCommand(_ => PreviewExperimentPowerPlan(),
        _ => !App.IsSafeMode && !IsCapturingFrames && !IsBusy &&
            SelectedCaptureSessionId != null && ExperimentPowerPlans.Length > 0);

    private ICommand? _confirmExperimentPowerPlanCommand;
    public ICommand ConfirmExperimentPowerPlanCommand => _confirmExperimentPowerPlanCommand ??= new RelayCommand(async _ => await ConfirmExperimentPowerPlanAsync(),
        _ => CanConfirmExperiment);

    private ICommand? _restoreExperimentPowerPlanCommand;
    public ICommand RestoreExperimentPowerPlanCommand => _restoreExperimentPowerPlanCommand ??= new RelayCommand(async _ =>
    {
        SetExperimentPreview(null);
        _captureCancellation?.Cancel();
        await RestoreExperimentPowerPlansAsync();
        bool deferred = _deferredRestores.Count > 0;
        UpdateExperimentStatus(Loc[deferred ? "Conflict_Blocked" :
            HasUnfinishedSessions ? "Experiment_Review" : "Experiment_Stopped"]);
    });

    internal async Task RestoreExperimentPowerPlansAsync(bool forceShutdown = false)
    {
        if (_snapshotEngine == null) return;
        var owned = _gameSessions.Values.Select(game => game.Snapshot?.Id).Concat(_deferredRestores).ToHashSet();
        foreach (var id in ReadSnapshots().Where(snapshot => snapshot.IsPowerPlanExperiment && snapshot.CanRetry && owned.Contains(snapshot.Id))
            .Select(snapshot => snapshot.Id).ToArray())
            await RestoreSnapshotsAsync(id, forceShutdown: forceShutdown);
    }

    private void UpdateExperimentStatus(string status)
    {
        _experimentPowerStatus = status;
        OnPropertyChanged(nameof(ExperimentPowerStatus));
    }

    internal async Task<SnapshotRecord?> ApplyApprovedPowerPlanToSessionAsync(GameProfile profile, System.Diagnostics.Process? target,
        GameSessionRecord session, PowerPlanApproval approval)
    {
        if (_gameSessions.Count == 1 && _gameSessions.GetValueOrDefault(session.Id) is { Ended: false } active)
        {
            var applied = await ApplyBoostAsync(profile, target, session, approvedPowerPlan: approval);
            AssignSessionSnapshotIfApplicable(active, applied);
            return applied;
        }

        return null;
    }

    private void PreviewExperimentPowerPlan()
    {
        SetExperimentPreview(null);
        if (SelectedExperimentPowerPlan is not { } plan || SelectedCaptureSessionId is not { } sessionId) return;
        var before = PowerPlanOptimizer.GetActiveSchemeGuid();
        var schemes = PowerPlanOptimizer.EnumerateAllSchemes().ToDictionary(scheme => scheme.Guid, scheme => scheme.Name);
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        bool canApply = elevated || BrokerPowerSchemeSetter.IsBrokerAvailable();
        bool supported = before != plan && schemes.ContainsKey(before) && schemes.ContainsKey(plan);
        string preview = string.Format(Loc["Experiment_Preview"], canApply ? Loc["Experiment_Yes"] : Loc["Experiment_No"],
            supported ? Loc["Experiment_Yes"] : Loc["Experiment_No"],
            $"{schemes.GetValueOrDefault(before) ?? Loc["Session_Unknown"]} ({before:D})",
            $"{schemes.GetValueOrDefault(plan) ?? Loc["Session_Unknown"]} ({plan:D})");
        UpdateExperimentStatus(preview);
        if (canApply && supported)
            SetExperimentPreview((sessionId, new(before, plan)));
    }

    private async Task ConfirmExperimentPowerPlanAsync()
    {
        if (_experimentPreview is not { } preview) return;
        SetExperimentPreview(null);
        var (sessionId, approval) = preview;

        await RunOptimizationAsync(async () =>
        {
            if (App.IsSafeMode || IsCapturingFrames || SelectedCaptureSessionId != sessionId ||
                SelectedExperimentPowerPlan != approval.Target || _snapshotEngine == null || _boostEngine == null ||
                _gameSessions.Count != 1 || !_gameSessions.TryGetValue(sessionId, out var active) || active.Ended ||
                _gameDetectionEngine?.GetActiveTarget(sessionId) is not { } game ||
                PowerPlanOptimizer.GetActiveSchemeGuid() != approval.Before)
            {
                UpdateExperimentStatus(Loc["Experiment_Review"]);
                return;
            }

            using var target = OpenDetectedProcess(game.Process);
            if (target is not { HasExited: false })
            {
                UpdateExperimentStatus(Loc["Experiment_Review"]);
                return;
            }
            var applied = await ApplyApprovedPowerPlanToSessionAsync(game.Profile, target, active.Session, approval);
            bool verified = applied is { IsPersisted: true, ApplyFailed: false, IsActive: true };
            UpdateExperimentStatus(Loc[verified ? "Experiment_Applied" : "Experiment_Review"]);
        });
    }
}
