using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Core.Models;
using Veloce.Optimization.Optimizers;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    public sealed record RestoreConflictRow(string SnapshotId, int ItemIndex, string Target, string Category,
        string ExpectedValue, string Original, string Applied, string Observed, string RestorePrompt, string KeepPrompt);

    public IReadOnlyList<RestoreConflictRow> RestoreConflicts => SessionDetails is { HasRestoreConflict: true } snapshot
        ? snapshot.Items.Select((item, index) => (item, index)).Where(row => row.item.HasRestoreConflict)
            .Select(row => DescribeConflict(snapshot.Id, row.index, row.item)).ToArray()
        : [];

    private ICommand? _keepRestoreConflictValueCommand;
    public ICommand KeepRestoreConflictValueCommand => _keepRestoreConflictValueCommand ??= new RelayCommand<RestoreConflictRow>(row =>
    {
        if (row != null) _ = ResolveRestoreConflictAsync(row, keepCurrentValue: true);
    });

    private ICommand? _restoreConflictOriginalValueCommand;
    public ICommand RestoreConflictOriginalValueCommand => _restoreConflictOriginalValueCommand ??= new RelayCommand<RestoreConflictRow>(row =>
    {
        if (row != null) _ = ResolveRestoreConflictAsync(row, keepCurrentValue: false);
    });

    private RestoreConflictRow DescribeConflict(string snapshotId, int index, SnapshotItem item)
    {
        string target = _boostEngine?.Optimizers.FirstOrDefault(candidate => candidate.Id == item.Category)?.Name ?? item.TargetName;
        string original = ConflictValueDisplay(item.Category, item.BeforeValue);
        string observed = ConflictValueDisplay(item.Category, item.RestoreConflictValue);
        return new(snapshotId, index, target, item.Category, item.RestoreConflictValue!, original,
            ConflictValueDisplay(item.Category, item.AfterActualValue), observed,
            string.Format(Loc["Conflict_RestorePrompt"], target, observed, original),
            string.Format(Loc["Conflict_KeepPrompt"], target, observed));
    }

    private string ConflictValueDisplay(string category, string? value) => value switch
    {
        null => Loc["Session_Unknown"],
        "" => Loc["Conflict_ValueAbsent"],
        _ when category == "PowerPlan" && Guid.TryParse(value, out var plan) => PowerPlanOptimizer.GetPlanFriendlyName(plan),
        _ => value
    };

    private Task ResolveRestoreConflictAsync(RestoreConflictRow row, bool keepCurrentValue) => RunOptimizationAsync(async () =>
    {
        if (_boostEngine == null || _snapshotEngine == null) return;
        var snapshots = ReadSnapshots().ToArray();
        var snapshot = snapshots.FirstOrDefault(candidate => candidate.Id == row.SnapshotId);
        if (snapshot == null || row.ItemIndex < 0 || row.ItemIndex >= snapshot.Items.Count ||
            snapshot.Items[row.ItemIndex].Category != row.Category)
            return;

        if (_gameSessions.Values.Any(game => !game.Ended) || (!keepCurrentValue && snapshots.Any(other =>
            other.Id != snapshot.Id && other.IsActive && other.Items.Any(item => item.NeedsRestore && item.Category == row.Category))))
        {
            ShowError(Loc["Conflict_Title"], Loc["Conflict_Blocked"], string.Empty);
            return;
        }

        BeginBusy(Loc["State_Restoring"]);
        try
        {
            _stateMachine.TransitionTo(OptimizationState.Restoring);
            var result = await _boostEngine.ResolveRestoreConflictAsync(snapshot, row.ItemIndex, row.ExpectedValue, keepCurrentValue);
            if (result != null)
            {
                TrackSave(snapshot, result.Saved);
                UpdateRestoreState([result]);
                var changed = snapshot.Items[row.ItemIndex];
                if (!result.Saved)
                    ShowError(Loc["Conflict_Title"], Loc["Conflict_SaveFailed"], string.Empty);
                else if (!result.SettingsRestored)
                    ShowError(Loc["Conflict_Title"], Loc["Conflict_Review"], changed.RestoreError ?? string.Empty);
                AddLog($"[{snapshot.Id}] {row.Target} · {changed.RestoreDisplay}");
            }
            else ShowError(Loc["Conflict_Title"], Loc["Conflict_Review"], string.Empty);
            HasUnfinishedSessions = ReadSnapshots().Any(item => item.RecoveryRequired || item.IsActive);
            if (HasUnfinishedSessions && result?.Saved != false)
                _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
            else if (result == null)
                _stateMachine.TransitionTo(OptimizationState.Idle);
            ReloadSnapshots();
        }
        finally { EndBusy(); }
    });
}
