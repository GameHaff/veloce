using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Optimization;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private readonly object _optimizerCardsLock = new();

    public ObservableCollection<OptimizerCardViewModel> OptimizerCards { get; } = [];
    public ObservableCollection<OptimizerCardViewModel> FilteredOptimizerCards { get; } = [];
    public ObservableCollection<OptimizerCardViewModel> SessionOptimizerCards { get; } = [];
    public IReadOnlyList<string> AvailableDnsPresets { get; } = NetworkDnsPresets.All.Select(p => p.Id).ToArray();

    public string SelectedDnsPreset
    {
        get => Config.PreferredDnsPreset;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || Config.PreferredDnsPreset.Equals(value, StringComparison.OrdinalIgnoreCase)) return;
            Config.PreferredDnsPreset = value;
            ConfigurationManager.Save(Config);
            OnPropertyChanged(nameof(SelectedDnsPreset));
            _ = RefreshOptimizerStatesAsync();
        }
    }

    public string OptimizerCategoryFilter { get; set { if (SetProperty(ref field, value)) ApplyOptimizerCategoryFilter(); } } = "All";
    public GameProfile? SelectedBoostProfile { get => field ?? DetectedGame ?? Games.FirstOrDefault(g => g.IsExecutableFound) ?? Games.FirstOrDefault(); set => SetProperty(ref field, value); }
    public int SelectedBatchOptimizerCount { get { lock (_optimizerCardsLock) return FilteredOptimizerCards.Count(c => c.CanSelectForBatch && c.IsSelectedForBatch); } }
    public bool HasSelectedBatchOptimizers => SelectedBatchOptimizerCount > 0;
    public string BatchApplySummaryText => Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
        ? $"선택된 영구 트윅 {SelectedBatchOptimizerCount}개 (관리자 항목은 단일 UAC 승인으로 적용)"
        : $"{SelectedBatchOptimizerCount} persistent tweak(s) selected (elevated items run in a single UAC prompt)";

    public ICommand SetOptimizerCategoryFilterCommand => field ??= new RelayCommand(p => OptimizerCategoryFilter = p?.ToString() ?? "All");
    public ICommand RefreshOptimizerStatesCommand => field ??= new RelayCommand(async _ => await RefreshOptimizerStatesAsync());
    public ICommand SelectAllPersistentOptimizersCommand => field ??= new RelayCommand(_ => SetBatchSelection(true));
    public ICommand ClearPersistentOptimizersSelectionCommand => field ??= new RelayCommand(_ => SetBatchSelection(false));
    public ICommand ApplySelectedOptimizersCommand => field ??= new RelayCommand(async _ => await ApplySelectedPersistentOptimizersAsync(), _ => HasSelectedBatchOptimizers);
    public ICommand ApplySingleOptimizerCommand => field ??= new RelayCommand<OptimizerCardViewModel>(async c => await ApplySingleOptimizerCardAsync(c));
    public ICommand RestoreOptimizerCardCommand => field ??= new RelayCommand<OptimizerCardViewModel>(async c => await RestoreOptimizerCardAsync(c));
    public ICommand RunAuditCardCommand => field ??= new RelayCommand<OptimizerCardViewModel>(async c => await RunAuditCardAsync(c));
    public ICommand ToggleOptimizerBatchSelectionCommand => field ??= new RelayCommand(_ => NotifyBatchSelectionCounts());
    public ICommand ExecuteSelectedSessionBoostCommand => field ??= new RelayCommand(async _ => await ExecuteBoostForProfileAsync(SelectedBoostProfile));

    private void RebuildOptimizerCards()
    {
        if (_boostEngine == null) return;
        var cards = _boostEngine.Optimizers.Select(o => new OptimizerCardViewModel(o)).Concat(_boostEngine.SystemAudits.Select(a => new OptimizerCardViewModel(a))).ToList();
        RunOnUI(() =>
        {
            lock (_optimizerCardsLock) { OptimizerCards.Clear(); SessionOptimizerCards.Clear(); foreach (var c in cards) { OptimizerCards.Add(c); if (!c.IsAudit && c.Scope == OptimizationScope.Session) SessionOptimizerCards.Add(c); } }
            ApplyOptimizerCategoryFilter(); _ = RefreshOptimizerStatesAsync();
        });
    }

    private void ApplyOptimizerCategoryFilter() => RunOnUI(() =>
    {
        lock (_optimizerCardsLock)
        {
            FilteredOptimizerCards.Clear();
            var filtered = OptimizerCategoryFilter switch
            {
                "Gaming" or "Ai" or "UpdateTelemetry" or "Network" => OptimizerCards.Where(c => !c.IsAudit && c.CategoryKey == OptimizerCategoryFilter),
                "Audit" => OptimizerCards.Where(c => c.IsAudit || c.CategoryKey == "Audit"),
                _ => OptimizerCards
            };
            foreach (var c in filtered) FilteredOptimizerCards.Add(c);
        }
        NotifyBatchSelectionCounts();
    });

    public async Task RefreshOptimizerStatesAsync()
    {
        if (_boostEngine == null || _snapshotEngine == null) return;
        OptimizerCardViewModel[] cards; lock (_optimizerCardsLock) cards = [.. OptimizerCards];
        var snapshots = ReadSnapshots().ToArray();
        foreach (var card in cards) await card.RefreshLiveStateAsync(snapshots).ConfigureAwait(false);
        RunOnUI(NotifyBatchSelectionCounts);
    }

    private void SetBatchSelection(bool selected) => RunOnUI(() =>
    {
        lock (_optimizerCardsLock) foreach (var c in FilteredOptimizerCards) if (c.CanSelectForBatch) c.IsSelectedForBatch = selected;
        NotifyBatchSelectionCounts();
    });

    private void NotifyBatchSelectionCounts()
    {
        Notify(nameof(SelectedBatchOptimizerCount), nameof(HasSelectedBatchOptimizers), nameof(BatchApplySummaryText));
        RunOnUI(CommandManager.InvalidateRequerySuggested);
    }

    public Task ApplySelectedPersistentOptimizersAsync()
    {
        if (_boostEngine == null || _snapshotEngine == null) return Task.CompletedTask;
        string[] selectedIds; lock (_optimizerCardsLock) selectedIds = FilteredOptimizerCards.Where(c => c.CanSelectForBatch && c.IsSelectedForBatch).Select(c => c.Id).ToArray();
        return selectedIds.Length == 0 ? Task.CompletedTask : RunPersistentApplyAsync(selectedIds, Loc["Opt_Title"], summary =>
        {
            ReplaceCollection(_boostResultsLock, LastBoostResults, summary.Results, () => { lock (_optimizerCardsLock) foreach (var c in OptimizerCards) c.IsSelectedForBatch = false; });
            if (summary.FailedCount > 0) ShowError(Loc["Opt_Title"], Loc["Session_ApplyFailed"], summary.Results.FirstOrDefault(r => r.Status == OptimizerStatus.Failed)?.Message ?? string.Empty);
            AddLog($"[Optimizer Batch] Applied {summary.AppliedCount}, Skipped {summary.SkippedCount}, Failed {summary.FailedCount}");
        });
    }

    public async Task ApplySingleOptimizerCardAsync(OptimizerCardViewModel? card)
    {
        if (card?.Optimizer == null || _boostEngine == null) return;
        if (card.Scope == OptimizationScope.Session) { await ExecuteBoostForProfileAsync(SelectedBoostProfile, [card.Id]).ConfigureAwait(false); await RefreshOptimizerStatesAsync().ConfigureAwait(false); ReloadRecoveryLedgers(); return; }
        await RunPersistentApplyAsync([card.Id], card.Name, summary =>
        {
            var res = summary.Results.FirstOrDefault(r => string.Equals(r.OptimizerName, card.Name, StringComparison.OrdinalIgnoreCase)) ?? summary.Results.FirstOrDefault();
            if (res?.Status == OptimizerStatus.Failed) ShowError(card.Name, Loc["Session_ApplyFailed"], res.Message);
            AddLog($"[Optimizer] {card.Name}: {res?.Message ?? summary.AppliedCount.ToString()}");
        }).ConfigureAwait(false);
    }

    private Task RunPersistentApplyAsync(string[] ids, string errorTitle, Action<BoostSummary> onCompleted) => _boostEngine == null ? Task.CompletedTask : RunOptimizationAsync(() => RunBusyAsync(async () =>
    {
        try
        {
            var summary = await _boostEngine.ApplyPersistentTweaksAsync(ids);
            if (summary.Snapshot != null) TrackSave(summary.Snapshot, !summary.PersistenceFailed);
            onCompleted(summary);
            if (summary.AppliedCount > 0 || summary.FailedCount > 0) NotifyIfEnabled(errorTitle, summary.FailedCount > 0 ? Loc["Session_ApplyFailed"] : $"{Loc["State_BoostActive"]} ({summary.AppliedCount})");
            ReloadSnapshots(); await RefreshOptimizerStatesAsync(); ReloadRecoveryLedgers();
        }
        catch (Exception ex) { ShowError(errorTitle, Loc["Session_ApplyFailed"], ex.Message); }
    }, Loc["State_Boosting"]));

    public async Task RestoreOptimizerCardAsync(OptimizerCardViewModel? card) { if (card?.Optimizer != null) { await RestoreSingleOptimizerAsync(card.Optimizer).ConfigureAwait(false); await RefreshOptimizerStatesAsync().ConfigureAwait(false); ReloadRecoveryLedgers(); } }

    public Task RunAuditCardAsync(OptimizerCardViewModel? card) => card?.Audit == null ? Task.CompletedTask : RunBusyAsync(async () =>
    {
        try { var result = await card.Audit.AuditAsync().ConfigureAwait(false); RunOnUI(() => card.LastAuditMessage = result.Message); await RefreshOptimizerStatesAsync().ConfigureAwait(false); AddLog($"[Audit] {card.Name}: {result.Message}"); }
        catch (Exception ex) { ShowError(card.Name, Loc["Common_Error"], ex.Message); }
    }, card.Name);
}
