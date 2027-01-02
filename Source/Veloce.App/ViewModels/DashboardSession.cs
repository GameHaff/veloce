using System;
using System.Collections.Generic;
using System.Linq;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.App.ViewModels;

public sealed record DashboardSession(string Title, string NextStep, int HighlightedStep)
{
    public static DashboardSession Describe(LocalizationManager loc, OptimizationState state, bool safeMode,
        bool monitoring, bool autoBoost, bool autoRestore, string? game, DashboardRestore restore, bool isLobbyWaiting = false)
    {
        DashboardSession Show(string title, string next, int step = 0) => new(loc[title], loc[next], step);

        if (state is OptimizationState.Error or OptimizationState.RecoveryRequired)
            return Show(state == OptimizationState.Error ? "State_Error" : "State_RecoveryRequired", "Ui_FlowReview");
        if (state == OptimizationState.Restoring)
            return Show("State_Restoring", "Ui_FlowWait", 0);
        if (state is OptimizationState.Snapshotting or OptimizationState.Boosting)
            return Show(state == OptimizationState.Snapshotting ? "State_Snapshotting" : "State_Boosting", "Ui_FlowWait", 2);
        if (restore.ItemCount > 0 || restore.HasActiveChanges || state == OptimizationState.BoostActive)
        {
            if (isLobbyWaiting)
                return Show("Ui_FlowLobbyWaiting", "Ui_FlowLobbyWaitingNext", 2);
            var title = restore.HasActiveChanges ? "Ui_FlowApplied" : "Ui_FlowNoVerifiedChanges";
            var next = monitoring && autoRestore && !string.IsNullOrEmpty(game) && restore.CanAutoRestoreGame(game)
                ? "Ui_FlowEndGame" : "Ui_FlowReview";
            return Show(title, next, 2);
        }
        if (safeMode)
            return Show("App_SafeMode_Badge", "Ui_SafeModeDetail");
        if (isLobbyWaiting)
            return new DashboardSession(string.Format(loc["Ui_FlowLobbyDetected"], game ?? string.Empty),
                loc["Ui_FlowManual"], 1);
        if (!string.IsNullOrEmpty(game))
            return new DashboardSession(string.Format(loc["Ui_FlowGameRunning"], game),
                loc["Ui_FlowManual"], 1);
        if (restore.LatestWasRestored)
            return Show("Ui_FlowRestored", monitoring ? "Ui_FlowLaunch" : "Ui_FlowManual", 0);
        if (monitoring)
            return Show("Ui_FlowListening", autoBoost ? "Ui_FlowLaunch" : "Ui_FlowManual", 1);
        return Show("Ui_NotListening", "Ui_FlowManual");
    }
}

public sealed record DashboardRestore(int ItemCount, DateTime? SavedAt, bool HasSavedSnapshot,
    bool HasActiveChanges, bool LatestWasRestored, IReadOnlyList<string> EligibleGames)
{
    public bool HasItems => ItemCount > 0;

    public bool CanAutoRestoreGame(string game) => EligibleGames.Contains(game, StringComparer.Ordinal);

    public string GetStatus(LocalizationManager loc) => loc[HasItems ? "Ui_RestoreEligible" :
        HasActiveChanges ? "Ui_RestoreUnavailable" : LatestWasRestored ? "Ui_RestoreCompleteEmpty" :
        HasSavedSnapshot ? "Ui_NoRestoreEligible" : "Ui_RestoreFirstUse"];

    public static DashboardRestore From(IEnumerable<SnapshotRecord>? snapshots)
    {
        var saved = (snapshots ?? []).Where(s => s is { IsPersisted: true }).OrderByDescending(s => s.CreatedAt).ToArray();
        var active = saved.Where(s => s.IsActive && !s.IsRestored).ToArray();
        var eligible = active.Select(s => (Snapshot: s, Count: (s.Items ?? []).Count(i => i.NeedsRestore)))
            .Where(entry => entry.Count > 0).ToArray();
        var latest = saved.FirstOrDefault();
        return new DashboardRestore(
            eligible.Sum(entry => entry.Count),
            eligible.FirstOrDefault().Snapshot?.CreatedAt.ToLocalTime(),
            saved.Length != 0,
            active.Any(s => (s.Items ?? []).Any(i => i.IsMutated)),
            latest is { IsRestored: true, IsActive: false, RecoveryRequired: false, RestoredAt: not null } &&
                (latest.Items ?? []).Any(i => i.IsRestorable && i.IsMutated),
            active.Where(s => (s.Items ?? []).Any(i => i.NeedsRestore)).DistinctBy(s => s.GameName ?? string.Empty)
                .Select(s => s.GameName ?? string.Empty).ToArray());
    }
}
