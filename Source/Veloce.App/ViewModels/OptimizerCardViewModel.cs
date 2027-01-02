using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Optimization;

namespace Veloce.App.ViewModels;

public sealed class OptimizerCardViewModel : ViewModelBase
{
    public IOptimizer? Optimizer { get; }
    public ISystemAudit? Audit { get; }
    public bool IsAudit => Audit != null;
    public bool IsOptimizer => !IsAudit;
    public string Id { get; }
    public OptimizationRiskLevel RiskLevel { get; }
    public OptimizationScope Scope { get; }
    public string CategoryKey { get; }
    public bool RequiresElevation { get; }
    public bool RequiresReboot { get; }
    public string TechnicalTarget { get; }

    public OptimizerCardViewModel(IOptimizer optimizer)
    {
        Optimizer = optimizer ?? throw new ArgumentNullException(nameof(optimizer));
        (Id, RiskLevel, Scope, CategoryKey, RequiresElevation, RequiresReboot, TechnicalTarget, IsSupported) =
            (optimizer.Id, optimizer.RiskLevel, optimizer.Scope, optimizer.CategoryKey, optimizer.RequiresElevation, optimizer.RequiresReboot, optimizer.TechnicalTarget, optimizer.IsSupported());
    }

    public OptimizerCardViewModel(ISystemAudit audit)
    {
        Audit = audit ?? throw new ArgumentNullException(nameof(audit));
        (Id, RiskLevel, Scope, CategoryKey, RequiresElevation, RequiresReboot, TechnicalTarget, IsSupported) =
            (audit.Id, audit.RiskLevel, OptimizationScope.Persistent, audit.CategoryKey, false, audit.RequiresReboot, audit.TechnicalTarget, audit.IsSupported());
    }

    public string Name => Optimizer?.Name ?? Audit?.Name ?? Id;
    public string Description => Optimizer?.Description ?? Audit?.Description ?? string.Empty;
    public string TargetValueDisplay => Optimizer?.TargetValueDisplay ?? LocalizationManager.Instance["Opt_AuditReadOnlyBadge"];
    public string ScopeDisplay => LocalizationManager.Instance[Scope == OptimizationScope.Session ? "Opt_ScopeSession" : "Opt_ScopePersistent"];
    public string RiskLevelDisplay => LocalizationManager.Instance[RiskLevel switch
    {
        OptimizationRiskLevel.Safe => "Opt_Risk_Safe",
        OptimizationRiskLevel.Advanced => "Opt_Risk_Advanced",
        OptimizationRiskLevel.Experimental => "Opt_Risk_Experimental",
        _ => "Opt_LiveStatus_Unknown"
    }];

    public bool IsSupported { get; private set { if (SetProperty(ref field, value)) Notify(nameof(CanApply), nameof(CanSelectForBatch)); } }
    public OptimizerLiveStatus LiveStatus { get; private set { if (SetProperty(ref field, value)) Notify(nameof(LiveStatusDisplay), nameof(IsOptimizedState)); } } = OptimizerLiveStatus.Unknown;
    public string CurrentValueDisplay { get; private set => SetProperty(ref field, value); } = string.Empty;
    public string LastAuditMessage { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(HasAuditMessage)); } } = string.Empty;
    public bool HasAuditMessage => !string.IsNullOrWhiteSpace(LastAuditMessage);
    public bool HasRestorableSnapshot { get; private set { if (SetProperty(ref field, value)) Notify(nameof(CanRestore), nameof(ShowNoRestoreNotice), nameof(RestoreUnavailableNotice), nameof(LiveStatusDisplay)); } }
    public bool IsSelectedForBatch { get; set => SetProperty(ref field, value); }

    public string LiveStatusDisplay => LocalizationManager.Instance[LiveStatus switch
    {
        OptimizerLiveStatus.Optimized => Scope == OptimizationScope.Session && !HasRestorableSnapshot
            ? "Opt_LiveStatus_AlreadyMet"
            : "Opt_LiveStatus_Optimized",
        OptimizerLiveStatus.Default => "Opt_LiveStatus_Default",
        OptimizerLiveStatus.Custom => "Opt_LiveStatus_Custom",
        OptimizerLiveStatus.Unsupported => "Opt_LiveStatus_Unsupported",
        _ => "Opt_LiveStatus_Unknown"
    }];

    public bool IsOptimizedState => LiveStatus == OptimizerLiveStatus.Optimized;
    public bool CanSelectForBatch => !IsAudit && Scope == OptimizationScope.Persistent && IsSupported;
    public bool CanApply => !IsAudit && IsSupported;
    public bool CanRestore => !IsAudit && HasRestorableSnapshot;
    public bool ShowNoRestoreNotice => !IsAudit && !HasRestorableSnapshot;
    public string RestoreUnavailableNotice => LocalizationManager.Instance["Opt_NoSnapshotRestore"];

    public async Task RefreshLiveStateAsync(IReadOnlyCollection<SnapshotRecord> snapshots)
    {
        bool supported;
        bool restorable = !IsAudit && snapshots != null &&
            snapshots.Any(s => s is { CanRetry: true, Items: not null } &&
                s.Items.Any(i => i is { NeedsRestore: true } && string.Equals(i.Category, Id, StringComparison.OrdinalIgnoreCase)));
        OptimizerLiveState state;
        try
        {
            if (Optimizer != null) { supported = Optimizer.IsSupported(); state = await Optimizer.QueryLiveStateAsync().ConfigureAwait(false); }
            else if (Audit != null) { supported = Audit.IsSupported(); state = await Audit.QueryLiveStateAsync().ConfigureAwait(false); }
            else { supported = false; state = new(OptimizerLiveStatus.Unknown, "Unknown"); }
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to query live state for optimizer '{Id}': {ex.Message}", "OptimizerCardVM");
            supported = IsSupported;
            state = new(OptimizerLiveStatus.Unknown, "Unknown");
        }

        RunOnUI(() =>
        {
            IsSupported = supported; LiveStatus = state.Status; CurrentValueDisplay = state.CurrentValueDisplay; HasRestorableSnapshot = restorable;
            NotifyLocalizedProperties();
        });
    }

    public void NotifyLocalizedProperties() =>
        Notify(nameof(Name), nameof(Description), nameof(TargetValueDisplay), nameof(ScopeDisplay), nameof(RiskLevelDisplay), nameof(LiveStatusDisplay), nameof(RestoreUnavailableNotice));
}
