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

namespace Veloce.App.ViewModels
{
    public partial class MainViewModel
    {
        private readonly object _optimizerCardsLock = new();
        private string _optimizerCategoryFilter = "All";
        private GameProfile? _selectedBoostProfile;

        public ObservableCollection<OptimizerCardViewModel> OptimizerCards { get; } = new();
        public ObservableCollection<OptimizerCardViewModel> FilteredOptimizerCards { get; } = new();
        public ObservableCollection<OptimizerCardViewModel> SessionOptimizerCards { get; } = new();

        public IReadOnlyList<string> AvailableDnsPresets { get; } =
            NetworkDnsPresets.All.Select(p => p.Id).ToArray();

        public string SelectedDnsPreset
        {
            get => Config.PreferredDnsPreset;
            set
            {
                if (string.IsNullOrWhiteSpace(value) ||
                    string.Equals(Config.PreferredDnsPreset, value, StringComparison.OrdinalIgnoreCase))
                    return;

                Config.PreferredDnsPreset = value;
                ConfigurationManager.Save(Config);
                OnPropertyChanged(nameof(SelectedDnsPreset));
                _ = RefreshOptimizerStatesAsync();
            }
        }

        public string OptimizerCategoryFilter
        {
            get => _optimizerCategoryFilter;
            set
            {
                if (SetProperty(ref _optimizerCategoryFilter, value))
                {
                    ApplyOptimizerCategoryFilter();
                }
            }
        }

        public GameProfile? SelectedBoostProfile
        {
            get => _selectedBoostProfile ?? DetectedGame ?? Games.FirstOrDefault(g => g.IsExecutableFound) ?? Games.FirstOrDefault();
            set => SetProperty(ref _selectedBoostProfile, value);
        }

        public int SelectedBatchOptimizerCount => FilteredOptimizerCards.Count(c => c.CanSelectForBatch && c.IsSelectedForBatch);
        public bool HasSelectedBatchOptimizers => SelectedBatchOptimizerCount > 0;
        public string BatchApplySummaryText =>
            Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
                ? $"선택된 영구 트윅 {SelectedBatchOptimizerCount}개 (관리자 항목은 단일 UAC 승인으로 적용)"
                : $"{SelectedBatchOptimizerCount} persistent tweak(s) selected (elevated items run in a single UAC prompt)";

        private ICommand? _setOptimizerCategoryFilterCommand;
        public ICommand SetOptimizerCategoryFilterCommand => _setOptimizerCategoryFilterCommand ??=
            new RelayCommand(p => OptimizerCategoryFilter = p?.ToString() ?? "All");

        private ICommand? _refreshOptimizerStatesCommand;
        public ICommand RefreshOptimizerStatesCommand => _refreshOptimizerStatesCommand ??=
            new RelayCommand(async _ => await RefreshOptimizerStatesAsync());

        private ICommand? _selectAllPersistentOptimizersCommand;
        public ICommand SelectAllPersistentOptimizersCommand => _selectAllPersistentOptimizersCommand ??=
            new RelayCommand(_ => SetBatchSelection(true));

        private ICommand? _clearPersistentOptimizersSelectionCommand;
        public ICommand ClearPersistentOptimizersSelectionCommand => _clearPersistentOptimizersSelectionCommand ??=
            new RelayCommand(_ => SetBatchSelection(false));

        private ICommand? _applySelectedOptimizersCommand;
        public ICommand ApplySelectedOptimizersCommand => _applySelectedOptimizersCommand ??=
            new RelayCommand(async _ => await ApplySelectedPersistentOptimizersAsync(), _ => HasSelectedBatchOptimizers);

        private ICommand? _applySingleOptimizerCommand;
        public ICommand ApplySingleOptimizerCommand => _applySingleOptimizerCommand ??=
            new RelayCommand<OptimizerCardViewModel>(async c => await ApplySingleOptimizerCardAsync(c));

        private ICommand? _restoreOptimizerCardCommand;
        public ICommand RestoreOptimizerCardCommand => _restoreOptimizerCardCommand ??=
            new RelayCommand<OptimizerCardViewModel>(async c => await RestoreOptimizerCardAsync(c));

        private ICommand? _runAuditCardCommand;
        public ICommand RunAuditCardCommand => _runAuditCardCommand ??=
            new RelayCommand<OptimizerCardViewModel>(async c => await RunAuditCardAsync(c));

        private ICommand? _toggleOptimizerBatchSelectionCommand;
        public ICommand ToggleOptimizerBatchSelectionCommand => _toggleOptimizerBatchSelectionCommand ??=
            new RelayCommand(_ => NotifyBatchSelectionCounts());

        private ICommand? _executeSelectedSessionBoostCommand;
        public ICommand ExecuteSelectedSessionBoostCommand => _executeSelectedSessionBoostCommand ??=
            new RelayCommand(async _ => await ExecuteBoostForProfileAsync(SelectedBoostProfile));

        private void RebuildOptimizerCards()
        {
            if (_boostEngine == null) return;

            var cards = new List<OptimizerCardViewModel>();
            foreach (var opt in _boostEngine.Optimizers)
                cards.Add(new OptimizerCardViewModel(opt));
            foreach (var audit in _boostEngine.SystemAudits)
                cards.Add(new OptimizerCardViewModel(audit));

            RunOnUI(() =>
            {
                lock (_optimizerCardsLock)
                {
                    OptimizerCards.Clear();
                    SessionOptimizerCards.Clear();
                    foreach (var card in cards)
                    {
                        OptimizerCards.Add(card);
                        if (!card.IsAudit && card.Scope == OptimizationScope.Session)
                            SessionOptimizerCards.Add(card);
                    }
                }
                ApplyOptimizerCategoryFilter();
                _ = RefreshOptimizerStatesAsync();
            });
        }

        private void ApplyOptimizerCategoryFilter()
        {
            RunOnUI(() =>
            {
                lock (_optimizerCardsLock)
                {
                    FilteredOptimizerCards.Clear();
                    IEnumerable<OptimizerCardViewModel> query = OptimizerCards;
                    query = OptimizerCategoryFilter switch
                    {
                        "Gaming" => query.Where(c => !c.IsAudit && c.CategoryKey == "Gaming"),
                        "Ai" => query.Where(c => !c.IsAudit && c.CategoryKey == "Ai"),
                        "UpdateTelemetry" => query.Where(c => !c.IsAudit && c.CategoryKey == "UpdateTelemetry"),
                        "Network" => query.Where(c => !c.IsAudit && c.CategoryKey == "Network"),
                        "Audit" => query.Where(c => c.IsAudit || c.CategoryKey == "Audit"),
                        _ => query
                    };

                    foreach (var card in query)
                        FilteredOptimizerCards.Add(card);
                }
                NotifyBatchSelectionCounts();
            });
        }

        public async Task RefreshOptimizerStatesAsync()
        {
            if (_boostEngine == null || _snapshotEngine == null) return;

            OptimizerCardViewModel[] cards;
            lock (_optimizerCardsLock)
            {
                cards = OptimizerCards.ToArray();
            }

            var snapshots = ReadSnapshots().ToArray();
            foreach (var card in cards)
            {
                await card.RefreshLiveStateAsync(snapshots).ConfigureAwait(false);
            }
            RunOnUI(NotifyBatchSelectionCounts);
        }

        private void SetBatchSelection(bool selected)
        {
            lock (_optimizerCardsLock)
            {
                foreach (var card in FilteredOptimizerCards)
                {
                    if (card.CanSelectForBatch)
                        card.IsSelectedForBatch = selected;
                }
            }
            NotifyBatchSelectionCounts();
        }

        private void NotifyBatchSelectionCounts()
        {
            OnPropertyChanged(nameof(SelectedBatchOptimizerCount));
            OnPropertyChanged(nameof(HasSelectedBatchOptimizers));
            OnPropertyChanged(nameof(BatchApplySummaryText));
            CommandManager.InvalidateRequerySuggested();
        }

        public async Task ApplySelectedPersistentOptimizersAsync()
        {
            if (_boostEngine == null || _snapshotEngine == null) return;

            string[] selectedIds;
            lock (_optimizerCardsLock)
            {
                selectedIds = FilteredOptimizerCards
                    .Where(c => c.CanSelectForBatch && c.IsSelectedForBatch)
                    .Select(c => c.Id)
                    .ToArray();
            }

            if (selectedIds.Length == 0) return;

            BeginBusy(Loc["State_Boosting"]);
            try
            {
                var summary = await _boostEngine.ApplyPersistentTweaksAsync(selectedIds).ConfigureAwait(false);
                if (summary.Snapshot != null)
                    TrackSave(summary.Snapshot, !summary.PersistenceFailed);

                RunOnUI(() =>
                {
                    lock (_boostResultsLock)
                    {
                        LastBoostResults.Clear();
                        foreach (var r in summary.Results) LastBoostResults.Add(r);
                    }
                    lock (_optimizerCardsLock)
                    {
                        foreach (var card in OptimizerCards)
                            card.IsSelectedForBatch = false;
                    }
                });

                ReloadSnapshots();
                await RefreshOptimizerStatesAsync().ConfigureAwait(false);
                ReloadRecoveryLedgers();
                AddLog($"[Optimizer Batch] Applied {summary.AppliedCount}, Skipped {summary.SkippedCount}, Failed {summary.FailedCount}");
            }
            catch (Exception ex)
            {
                ShowError(Loc["Opt_Title"], Loc["Session_ApplyFailed"], ex.Message);
            }
            finally
            {
                EndBusy();
            }
        }

        public async Task ApplySingleOptimizerCardAsync(OptimizerCardViewModel? card)
        {
            if (card?.Optimizer == null || _boostEngine == null) return;

            if (card.Scope == OptimizationScope.Session)
            {
                await ExecuteBoostForProfileAsync(SelectedBoostProfile, new[] { card.Id }).ConfigureAwait(false);
                await RefreshOptimizerStatesAsync().ConfigureAwait(false);
                ReloadRecoveryLedgers();
                return;
            }

            BeginBusy(Loc["State_Boosting"]);
            try
            {
                var summary = await _boostEngine.ApplyPersistentTweaksAsync(new[] { card.Id }).ConfigureAwait(false);
                if (summary.Snapshot != null)
                    TrackSave(summary.Snapshot, !summary.PersistenceFailed);

                var res = summary.Results.FirstOrDefault();
                if (res?.Status == OptimizerStatus.Failed)
                    ShowError(card.Name, Loc["Session_ApplyFailed"], res.Message);

                ReloadSnapshots();
                await RefreshOptimizerStatesAsync().ConfigureAwait(false);
                ReloadRecoveryLedgers();
                AddLog($"[Optimizer] {card.Name}: {res?.Message ?? summary.AppliedCount.ToString()}");
            }
            catch (Exception ex)
            {
                ShowError(card.Name, Loc["Session_ApplyFailed"], ex.Message);
            }
            finally
            {
                EndBusy();
            }
        }

        public async Task RestoreOptimizerCardAsync(OptimizerCardViewModel? card)
        {
            if (card?.Optimizer == null) return;
            await RestoreSingleOptimizerAsync(card.Optimizer).ConfigureAwait(false);
            await RefreshOptimizerStatesAsync().ConfigureAwait(false);
            ReloadRecoveryLedgers();
        }

        public async Task RunAuditCardAsync(OptimizerCardViewModel? card)
        {
            if (card?.Audit == null) return;
            BeginBusy(card.Name);
            try
            {
                var result = await card.Audit.AuditAsync().ConfigureAwait(false);
                RunOnUI(() => card.LastAuditMessage = result.Message);
                await RefreshOptimizerStatesAsync().ConfigureAwait(false);
                AddLog($"[Audit] {card.Name}: {result.Message}");
            }
            catch (Exception ex)
            {
                ShowError(card.Name, Loc["Common_Error"], ex.Message);
            }
            finally
            {
                EndBusy();
            }
        }
    }
}
