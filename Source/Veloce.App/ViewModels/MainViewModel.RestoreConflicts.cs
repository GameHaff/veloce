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
            .Select(row => DescribeConflict(snapshot.Id, row.index, row.item)).ToArray() : [];

    public ICommand KeepRestoreConflictValueCommand => field ??= new RelayCommand<RestoreConflictRow>(r => { if (r != null) _ = ResolveRestoreConflictAsync(r, keepCurrentValue: true); });
    public ICommand RestoreConflictOriginalValueCommand => field ??= new RelayCommand<RestoreConflictRow>(r => { if (r != null) _ = ResolveRestoreConflictAsync(r, keepCurrentValue: false); });

    private RestoreConflictRow DescribeConflict(string snapshotId, int index, SnapshotItem item)
    {
        string target = _boostEngine?.Optimizers.FirstOrDefault(c => c.Id == item.Category)?.Name ?? item.TargetName;
        string original = ConflictValueDisplay(item.Category, item.BeforeValue), observed = ConflictValueDisplay(item.Category, item.RestoreConflictValue);
        return new(snapshotId, index, target, item.Category, item.RestoreConflictValue ?? string.Empty, original,
            ConflictValueDisplay(item.Category, item.AfterActualValue), observed,
            string.Format(Loc["Conflict_RestorePrompt"], target, observed, original), string.Format(Loc["Conflict_KeepPrompt"], target, observed));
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
        var snapshot = snapshots.FirstOrDefault(c => c.Id == row.SnapshotId);
        if (snapshot == null || row.ItemIndex < 0 || row.ItemIndex >= snapshot.Items.Count || snapshot.Items[row.ItemIndex].Category != row.Category) return;

        bool hasActiveSession;
        lock (_sessionStateLock)
            hasActiveSession = _gameSessions.Values.Any(g => !g.Ended);

        if (hasActiveSession || (!keepCurrentValue && snapshots.Any(o => o.Id != snapshot.Id && o.IsActive && o.Items.Any(i => i.NeedsRestore && i.Category == row.Category))))
        { ShowLocalizedError("Conflict_Title", Loc["Conflict_Title"], "Conflict_Blocked", Loc["Conflict_Blocked"], null, string.Empty); return; }

        await RunBusyAsync(async () =>
        {
            _stateMachine.TransitionTo(OptimizationState.Restoring);
            var result = await _boostEngine.ResolveRestoreConflictAsync(snapshot, row.ItemIndex, row.ExpectedValue, keepCurrentValue);
            if (result != null)
            {
                TrackSave(snapshot, result.Saved);
                UpdateRestoreState([result]);
                var changed = snapshot.Items[row.ItemIndex];
                if (!result.Saved) ShowLocalizedError("Conflict_Title", Loc["Conflict_Title"], "Conflict_SaveFailed", Loc["Conflict_SaveFailed"], null, string.Empty);
                else if (!result.SettingsRestored) ShowLocalizedError("Conflict_Title", Loc["Conflict_Title"], "Conflict_Review", Loc["Conflict_Review"], null, changed.RestoreError ?? string.Empty);
                AddLog($"[{snapshot.Id}] {row.Target} · {changed.RestoreDisplay}");
            }
            else ShowLocalizedError("Conflict_Title", Loc["Conflict_Title"], "Conflict_Review", Loc["Conflict_Review"], null, string.Empty);

            HasUnfinishedSessions = ReadSnapshots().Any(i => i.RecoveryRequired || i.IsActive);
            if (HasUnfinishedSessions && result?.Saved != false) _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
            else if (result == null) _stateMachine.TransitionTo(OptimizationState.Idle);
            ReloadSnapshots();
        }, Loc["State_Restoring"]);
    });
}
