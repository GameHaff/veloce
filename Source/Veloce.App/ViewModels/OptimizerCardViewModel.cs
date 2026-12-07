using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Optimization;

namespace Veloce.App.ViewModels
{
    public sealed class OptimizerCardViewModel : ViewModelBase
    {
        private OptimizerLiveStatus _liveStatus = OptimizerLiveStatus.Unknown;
        private string _currentValueDisplay = string.Empty;
        private bool _isSupported = true;
        private bool _isSelectedForBatch;
        private bool _hasRestorableSnapshot;
        private string _lastAuditMessage = string.Empty;

        public IOptimizer? Optimizer { get; }
        public ISystemAudit? Audit { get; }
        public bool IsAudit => Audit != null;
        public bool IsOptimizer => !IsAudit;

        public OptimizerCardViewModel(IOptimizer optimizer)
        {
            Optimizer = optimizer ?? throw new ArgumentNullException(nameof(optimizer));
            Id = optimizer.Id;
            RiskLevel = optimizer.RiskLevel;
            Scope = optimizer.Scope;
            CategoryKey = optimizer.CategoryKey;
            RequiresElevation = optimizer.RequiresElevation;
            RequiresReboot = optimizer.RequiresReboot;
            TechnicalTarget = optimizer.TechnicalTarget;
            _isSupported = optimizer.IsSupported();
        }

        public OptimizerCardViewModel(ISystemAudit audit)
        {
            Audit = audit ?? throw new ArgumentNullException(nameof(audit));
            Id = audit.Id;
            RiskLevel = audit.RiskLevel;
            Scope = OptimizationScope.Persistent;
            CategoryKey = audit.CategoryKey;
            RequiresElevation = false;
            RequiresReboot = audit.RequiresReboot;
            TechnicalTarget = audit.TechnicalTarget;
            _isSupported = audit.IsSupported();
        }

        public string Id { get; }
        public OptimizationRiskLevel RiskLevel { get; }
        public OptimizationScope Scope { get; }
        public string CategoryKey { get; }
        public bool RequiresElevation { get; }
        public bool RequiresReboot { get; }
        public string TechnicalTarget { get; }

        public string Name => Optimizer?.Name ?? Audit?.Name ?? Id;
        public string Description => Optimizer?.Description ?? Audit?.Description ?? string.Empty;
        public string TargetValueDisplay => Optimizer?.TargetValueDisplay ?? LocalizationManager.Instance["Opt_AuditReadOnlyBadge"];
        public string ScopeDisplay => Scope == OptimizationScope.Session
            ? LocalizationManager.Instance["Opt_ScopeSession"]
            : LocalizationManager.Instance["Opt_ScopePersistent"];

        public bool IsSupported
        {
            get => _isSupported;
            private set
            {
                if (SetProperty(ref _isSupported, value))
                {
                    OnPropertyChanged(nameof(CanApply));
                    OnPropertyChanged(nameof(CanSelectForBatch));
                }
            }
        }

        public OptimizerLiveStatus LiveStatus
        {
            get => _liveStatus;
            private set
            {
                if (SetProperty(ref _liveStatus, value))
                {
                    OnPropertyChanged(nameof(LiveStatusDisplay));
                    OnPropertyChanged(nameof(IsOptimizedState));
                }
            }
        }

        public string CurrentValueDisplay
        {
            get => _currentValueDisplay;
            private set => SetProperty(ref _currentValueDisplay, value);
        }

        public string LastAuditMessage
        {
            get => _lastAuditMessage;
            set
            {
                if (SetProperty(ref _lastAuditMessage, value))
                    OnPropertyChanged(nameof(HasAuditMessage));
            }
        }

        public bool HasAuditMessage => !string.IsNullOrWhiteSpace(_lastAuditMessage);

        public string LiveStatusDisplay => LiveStatus switch
        {
            OptimizerLiveStatus.Optimized => LocalizationManager.Instance["Opt_LiveStatus_Optimized"],
            OptimizerLiveStatus.Default => LocalizationManager.Instance["Opt_LiveStatus_Default"],
            OptimizerLiveStatus.Custom => LocalizationManager.Instance["Opt_LiveStatus_Custom"],
            OptimizerLiveStatus.Unsupported => LocalizationManager.Instance["Opt_LiveStatus_Unsupported"],
            _ => LocalizationManager.Instance["Opt_LiveStatus_Unknown"]
        };

        public bool IsOptimizedState => LiveStatus == OptimizerLiveStatus.Optimized;

        public bool HasRestorableSnapshot
        {
            get => _hasRestorableSnapshot;
            private set
            {
                if (SetProperty(ref _hasRestorableSnapshot, value))
                {
                    OnPropertyChanged(nameof(CanRestore));
                    OnPropertyChanged(nameof(ShowNoRestoreNotice));
                    OnPropertyChanged(nameof(RestoreUnavailableNotice));
                }
            }
        }

        public bool IsSelectedForBatch
        {
            get => _isSelectedForBatch;
            set => SetProperty(ref _isSelectedForBatch, value);
        }

        public bool CanSelectForBatch => !IsAudit && Scope == OptimizationScope.Persistent && IsSupported;
        public bool CanApply => !IsAudit && IsSupported;
        public bool CanRestore => !IsAudit && HasRestorableSnapshot;
        public bool ShowNoRestoreNotice => !IsAudit && !HasRestorableSnapshot;
        public string RestoreUnavailableNotice => LocalizationManager.Instance["Opt_NoSnapshotRestore"];

        public async Task RefreshLiveStateAsync(IReadOnlyCollection<SnapshotRecord> snapshots)
        {
            bool supported;
            OptimizerLiveState state;
            bool restorable = !IsAudit && snapshots.Any(s =>
                s.CanRetry && s.Items.Any(i => string.Equals(i.Category, Id, StringComparison.OrdinalIgnoreCase) && i.NeedsRestore));

            try
            {
                if (Optimizer != null)
                {
                    supported = Optimizer.IsSupported();
                    state = await Optimizer.QueryLiveStateAsync().ConfigureAwait(false);
                }
                else if (Audit != null)
                {
                    supported = Audit.IsSupported();
                    state = await Audit.QueryLiveStateAsync().ConfigureAwait(false);
                }
                else
                {
                    supported = false;
                    state = new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown");
                }
            }
            catch
            {
                supported = IsSupported;
                state = new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown");
            }

            RunOnUI(() =>
            {
                IsSupported = supported;
                LiveStatus = state.Status;
                CurrentValueDisplay = state.CurrentValueDisplay;
                HasRestorableSnapshot = restorable;
                NotifyLocalizedProperties();
            });
        }

        public void NotifyLocalizedProperties()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(TargetValueDisplay));
            OnPropertyChanged(nameof(ScopeDisplay));
            OnPropertyChanged(nameof(LiveStatusDisplay));
            OnPropertyChanged(nameof(RestoreUnavailableNotice));
        }
    }
}
