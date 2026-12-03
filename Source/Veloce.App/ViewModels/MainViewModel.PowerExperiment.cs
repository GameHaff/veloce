using System;
using System.Linq;
using System.Collections.Generic;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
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
    public string ExperimentPowerStatus => _experimentPowerStatus ?? Loc["Experiment_Observe"];

    public ICommand LoadExperimentPowerPlansCommand => new RelayCommand(_ =>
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

    public ICommand ApplyExperimentPowerPlanCommand => new RelayCommand(async _ => await ConfirmExperimentPowerPlanAsync(),
        _ => !App.IsSafeMode && !IsCapturingFrames && !IsBusy &&
            SelectedCaptureSessionId != null && ExperimentPowerPlans.Length > 0);

    public ICommand RestoreExperimentPowerPlanCommand => new RelayCommand(async _ =>
    {
        _captureCancellation?.Cancel();
        await RestoreExperimentPowerPlansAsync();
        UpdateExperimentStatus(Loc[HasUnfinishedSessions ? "Experiment_Review" : "Experiment_Stopped"]);
    });

    internal async Task RestoreExperimentPowerPlansAsync()
    {
        if (_snapshotEngine == null) return;
        var owned = _gameSessions.Values.Select(game => game.Snapshot?.Id).Concat(_deferredRestores).ToHashSet();
        foreach (var id in ReadSnapshots().Where(snapshot => snapshot.IsPowerPlanExperiment && snapshot.CanRetry && owned.Contains(snapshot.Id))
            .Select(snapshot => snapshot.Id).ToArray())
            await RestoreSnapshotsAsync(id);
    }

    private void UpdateExperimentStatus(string status)
    {
        _experimentPowerStatus = status;
        OnPropertyChanged(nameof(ExperimentPowerStatus));
    }

    internal async Task ApplyApprovedPowerPlanToSessionAsync(GameProfile profile, System.Diagnostics.Process? target,
        GameSessionRecord session, PowerPlanApproval approval)
    {
        if (_gameSessions.Count == 1 && _gameSessions.GetValueOrDefault(session.Id) is { Ended: false } active)
            active.Snapshot = await ApplyBoostAsync(profile, target, session, approvedPowerPlan: approval);
    }

    private async Task ConfirmExperimentPowerPlanAsync()
    {
        if (SelectedExperimentPowerPlan is not { } plan || SelectedCaptureSessionId is not { } sessionId) return;
        var before = PowerPlanOptimizer.GetActiveSchemeGuid();
        var schemes = PowerPlanOptimizer.EnumerateAllSchemes().ToDictionary(scheme => scheme.Guid, scheme => scheme.Name);
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        bool supported = before != plan && schemes.ContainsKey(before) && schemes.ContainsKey(plan);
        string preview = string.Format(Loc["Experiment_Preview"], elevated ? Loc["Experiment_Yes"] : Loc["Experiment_No"],
            supported ? Loc["Experiment_Yes"] : Loc["Experiment_No"],
            $"{schemes.GetValueOrDefault(before) ?? Loc["Session_Unknown"]} ({before:D})",
            $"{schemes.GetValueOrDefault(plan) ?? Loc["Session_Unknown"]} ({plan:D})");
        UpdateExperimentStatus(preview);
        if (!elevated || !supported) return;

        if (MessageBox.Show(preview, Loc["Experiment_Apply"], MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        await RunOptimizationAsync(async () =>
        {
            if (IsCapturingFrames || _snapshotEngine == null || _boostEngine == null ||
                _gameSessions.Count != 1 || !_gameSessions.TryGetValue(sessionId, out var active) || active.Ended ||
                _gameDetectionEngine?.GetActiveTarget(sessionId) is not { } game ||
                PowerPlanOptimizer.GetActiveSchemeGuid() != before)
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
            await ApplyApprovedPowerPlanToSessionAsync(game.Profile, target, active.Session, new(before, plan));
            bool verified = active.Snapshot is { IsPersisted: true, ApplyFailed: false, IsActive: true };
            UpdateExperimentStatus(Loc[verified ? "Experiment_Applied" : "Experiment_Review"]);
        });
    }
}
