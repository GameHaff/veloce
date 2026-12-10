using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Optimization;

namespace Veloce.App.ViewModels
{
    /// <summary>
    /// One entry of the one-click preset picker. Display strings are read live
    /// from <see cref="LocalizationManager"/> so a language change only needs
    /// <see cref="Refresh"/>; the item count always comes from the single-source
    /// <see cref="BoostPresetDefinition.OptimizerIds"/> — never a hardcoded number.
    /// </summary>
    public sealed class BoostPresetOption : ViewModelBase
    {
        public BoostPresetOption(BoostPresetDefinition definition)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        }

        public BoostPresetDefinition Definition { get; }
        public BoostPresetId Id => Definition.Id;
        public int ItemCount => Definition.OptimizerIds.Count;
        public string Name => LocalizationManager.Instance[Definition.NameKey];
        public string Description => LocalizationManager.Instance[Definition.DescriptionKey];

        public string Caution => string.IsNullOrEmpty(Definition.CautionKey)
            ? ""
            : LocalizationManager.Instance[Definition.CautionKey];

        public void Refresh()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(Caution));
        }
    }

    public partial class MainViewModel
    {
        private readonly object _optimizerCardsLock = new();

        /// <summary>Per-optimizer cards shown by OptimizerView (wraps <see cref="Optimizers"/>).</summary>
        public ObservableCollection<OptimizerCardViewModel> OptimizerCards { get; } = new();

        /// <summary>Preset picker options, built from the single-source <see cref="BoostPresets"/> registry.</summary>
        public ObservableCollection<BoostPresetOption> BoostPresetOptions { get; } = BuildBoostPresetOptions();

        private static ObservableCollection<BoostPresetOption> BuildBoostPresetOptions()
        {
            var options = new ObservableCollection<BoostPresetOption>();
            foreach (var definition in BoostPresets.All)
                options.Add(new BoostPresetOption(definition));
            return options;
        }

        private BoostPresetOption? _selectedBoostPresetOption;

        /// <summary>Currently selected one-click preset (default: Safe Gaming Recommended).</summary>
        public BoostPresetOption? SelectedBoostPresetOption
        {
            get => _selectedBoostPresetOption
                ??= BoostPresetOptions.FirstOrDefault(option => option.Id == BoostPresetId.SafeGamingRecommended)
                ?? BoostPresetOptions.FirstOrDefault();
            set
            {
                if (SetProperty(ref _selectedBoostPresetOption, value))
                {
                    OnPropertyChanged(nameof(SelectedPresetDefinition));
                    OnPropertyChanged(nameof(SelectedPresetItemCount));
                    OnPropertyChanged(nameof(SelectedPresetItemCountText));
                    OnPropertyChanged(nameof(SelectedPresetCaution));
                    OnPropertyChanged(nameof(HasSelectedPresetCaution));
                }
            }
        }

        public BoostPresetDefinition SelectedPresetDefinition =>
            SelectedBoostPresetOption?.Definition ?? BoostPresets.Get(BoostPresetId.SafeGamingRecommended);

        /// <summary>Planned item count of the selected preset (dynamic binding source).</summary>
        public int SelectedPresetItemCount => SelectedPresetDefinition.OptimizerIds.Count;

        public string SelectedPresetItemCountText =>
            string.Format(Loc["Boost_Preset_ApplyCount"], SelectedPresetItemCount);

        public string SelectedPresetCaution => SelectedBoostPresetOption?.Caution ?? "";

        public bool HasSelectedPresetCaution => !string.IsNullOrEmpty(SelectedPresetCaution);

        private ICommand? _applySingleOptimizerCommand;

        /// <summary>Applies one optimizer through the existing BoostEngine/snapshot pipeline.</summary>
        public ICommand ApplySingleOptimizerCommand => _applySingleOptimizerCommand ??=
            new RelayCommand<IOptimizer>(async optimizer => await ApplySingleOptimizerAsync(optimizer));

        private void RebuildBoostPresetOptions()
        {
            var selectedId = SelectedBoostPresetOption?.Id ?? BoostPresetId.SafeGamingRecommended;
            BoostPresetOptions.Clear();
            foreach (var definition in BoostPresets.All)
                BoostPresetOptions.Add(new BoostPresetOption(definition));
            SelectedBoostPresetOption = BoostPresetOptions.FirstOrDefault(option => option.Id == selectedId)
                ?? BoostPresetOptions.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedPresetItemCountText));
            OnPropertyChanged(nameof(SelectedPresetCaution));
            OnPropertyChanged(nameof(HasSelectedPresetCaution));
        }

        private void RefreshOptimizerCardsLocalized()
        {
            foreach (var option in BoostPresetOptions)
                option.Refresh();
            foreach (var card in OptimizerCards)
                card.RefreshLocalized();
        }

        /// <summary>
        /// Re-queries every optimizer's live value and recomputes its
        /// applied/default badge from the active snapshots. Called after any
        /// apply or restore so the badges update immediately.
        /// </summary>
        public async Task RefreshOptimizerStatusesAsync()
        {
            if (_boostEngine == null) return;
            var snapshots = _snapshotEngine == null
                ? Array.Empty<SnapshotRecord>()
                : ReadSnapshots().ToArray();
            foreach (var card in OptimizerCards.ToArray())
            {
                card.RefreshStatus(snapshots);
                await card.RefreshCurrentValueAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Applies a single optimizer via a scoped <see cref="BoostEngine"/>
        /// holding only that optimizer — the same snapshot-first pipeline as
        /// <see cref="ApplySafeGamingPresetAsync"/> (snapshot persisted before
        /// any change, restore through
        /// <see cref="BoostEngine.RestoreWithResultAsync"/>). No new apply
        /// path is created and no registry/service/power setting is touched
        /// directly by the UI process.
        ///
        /// The profile is the selected preset's profile when the optimizer is
        /// in that preset; otherwise Aggressive, so the profile-gated
        /// TimerResolution can actually apply when chosen individually.
        /// CoreParking stays out of every preset by definition, but its card
        /// can still be applied individually through this same engine path.
        ///
        /// Blocked while another boost is unrestored (same guard as the
        /// game-session boost): a second snapshot on top of an active one
        /// would make restore ownership ambiguous.
        /// </summary>
        public Task ApplySingleOptimizerAsync(IOptimizer? optimizer) =>
            RunOptimizationAsync(async () =>
            {
                if (optimizer == null || _snapshotEngine == null || _boostEngine == null) return;
                if (ReadSnapshots().Any(snapshot => snapshot.CanRetry &&
                        snapshot.Items.Any(item => item.NeedsRestore)))
                {
                    AddLog($"[Optimizer] {optimizer.Name}: skipped — an unrestored boost is active.");
                    await RefreshOptimizerStatusesAsync().ConfigureAwait(false);
                    return;
                }

                BeginBusy(Loc["State_Boosting"]);
                try
                {
                    var preset = SelectedPresetDefinition;
                    var profile = preset.ContainsOptimizer(optimizer.Id)
                        ? preset.ProfileType
                        : PerformanceProfileType.Aggressive;
                    var scopedEngine = new BoostEngine(_snapshotEngine, new[] { optimizer });
                    var summary = await scopedEngine.BoostAsync("Optimizer", "", profile).ConfigureAwait(false);
                    RunOnUI(() =>
                    {
                        LastBoostResults.Clear();
                        foreach (var result in summary.Results)
                            LastBoostResults.Add(result);
                    });
                    ReloadSnapshots();
                    AddLog($"[{summary.Snapshot?.Id}] {optimizer.Name} · {summary.Snapshot?.ResultDisplay}");
                    await RefreshOptimizerStatusesAsync().ConfigureAwait(false);
                }
                finally
                {
                    EndBusy();
                }
            });
    }
}
