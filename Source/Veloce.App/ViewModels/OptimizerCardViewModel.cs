using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Optimization;

namespace Veloce.App.ViewModels
{
    /// <summary>
    /// One optimizer card in OptimizerView. Wraps the <see cref="IOptimizer"/>
    /// (name, description and risk still come from the optimizer itself) and
    /// adds the two things the optimizer does not carry: a live applied/default
    /// status and a result-focused explanation from
    /// <see cref="ExplanationMetadataRepository"/>.
    ///
    /// Status source of truth: an optimizer counts as applied while the most
    /// recent snapshot holding a <see cref="SnapshotItem.NeedsRestore"/> item
    /// for it is active and unrestored. That is the same record the restore
    /// pipeline (<see cref="BoostEngine.RestoreWithResultAsync"/>) consumes,
    /// so the badge can only say "applied" for something restore can
    /// actually undo. A later restore supersedes an earlier apply, and a
    /// later re-apply supersedes an earlier restore.
    /// </summary>
    public sealed class OptimizerCardViewModel : ViewModelBase
    {
        public OptimizerCardViewModel(IOptimizer optimizer)
        {
            Optimizer = optimizer ?? throw new ArgumentNullException(nameof(optimizer));
            Explanation = ExplanationMetadataRepository.GetOptimizerExplanation(optimizer.Id);
        }

        public IOptimizer Optimizer { get; }

        public string Id => Optimizer.Id;
        public string Name => Optimizer.Name;
        public string Description => Optimizer.Description;
        public OptimizationRiskLevel RiskLevel => Optimizer.RiskLevel;

        /// <summary>Result-focused explanation (what the user will notice).</summary>
        public ItemExplanation Explanation { get; }

        /// <summary>
        /// The description shown on the card: the explanation's felt result
        /// when one is registered, the optimizer's own description otherwise.
        /// </summary>
        public string ResultExplanation =>
            string.IsNullOrWhiteSpace(Explanation.ImpactDescription) ? Description : Explanation.ImpactDescription;

        private bool _isApplied;
        public bool IsApplied
        {
            get => _isApplied;
            set
            {
                if (SetProperty(ref _isApplied, value))
                    OnPropertyChanged(nameof(StatusText));
            }
        }

        public string StatusText =>
            LocalizationManager.Instance[IsApplied ? "Opt_Status_Applied" : "Opt_Status_Default"];

        private string _currentValue = "";
        public string CurrentValue
        {
            get => _currentValue;
            set
            {
                if (SetProperty(ref _currentValue, value))
                    OnPropertyChanged(nameof(CurrentValueDisplay));
            }
        }

        public string CurrentValueDisplay => string.Format(
            LocalizationManager.Instance["Opt_Current_Value"],
            string.IsNullOrWhiteSpace(CurrentValue)
                ? LocalizationManager.Instance["Session_Unknown"]
                : CurrentValue);

        /// <summary>
        /// Pure status rule, unit-testable without Windows: applied exactly
        /// while the most recent snapshot holding a restorable item for this
        /// optimizer is active and unrestored. "Most recent" is decided by
        /// <see cref="SnapshotRecord.CreatedAt"/> (ties fall to the later
        /// record in the enumeration), so a later restore of the same
        /// optimizer supersedes an earlier apply, and a later re-apply
        /// supersedes an earlier restore. This matters because a restore
        /// mutates its own record, but a fresh apply creates a new record
        /// while the restored one is still in the history.
        /// </summary>
        public static bool ComputeIsApplied(string optimizerId, IEnumerable<SnapshotRecord> snapshots)
        {
            SnapshotRecord? latest = null;
            foreach (var snapshot in snapshots)
            {
                if (!snapshot.Items.Any(item => item.Category == optimizerId))
                    continue;
                if (latest == null || snapshot.CreatedAt >= latest.CreatedAt)
                    latest = snapshot;
            }

            return latest != null && latest.IsActive && !latest.IsRestored &&
                latest.Items.Any(item => item.Category == optimizerId && item.NeedsRestore);
        }

        public void RefreshStatus(IEnumerable<SnapshotRecord> snapshots) =>
            IsApplied = ComputeIsApplied(Id, snapshots);

        /// <summary>
        /// Live re-query of the optimizer's current value after an apply or a
        /// restore. A failing query leaves the previous value untouched instead
        /// of inventing one.
        /// </summary>
        public async Task RefreshCurrentValueAsync()
        {
            try
            {
                var value = await Optimizer.QueryCurrentValueAsync().ConfigureAwait(false);
                if (value != null)
                    CurrentValue = value;
            }
            catch
            {
                // Keep the last known value; the status badge (snapshot-based)
                // is the authority, not this display string.
            }
        }

        /// <summary>Re-reads every localized display string after a language change.</summary>
        public void RefreshLocalized()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(RiskLevel));
            OnPropertyChanged(nameof(ResultExplanation));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(CurrentValueDisplay));
        }
    }
}
