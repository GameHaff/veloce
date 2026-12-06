using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json.Serialization;
using Veloce.Core.Localization;

namespace Veloce.Core.Models
{
    public sealed record PowerPlanApproval(Guid Before, Guid Target);

    public sealed record SnapshotConflictDecision(string ExpectedCurrentValue, bool KeepCurrentValue, DateTime RequestedAt);
    public sealed record SkippedOptimization(string Name, string Reason, string? ReasonKey)
    {
        [JsonIgnore]
        public string Display => $"{Name} · {(ReasonKey == null ? Reason : LocalizationManager.Instance[ReasonKey])}";
    }

    public sealed class GameSessionRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string ProfileId { get; set; } = string.Empty;
        public DateTime DetectedAt { get; set; }
        public DateTime? EndedAt { get; set; }
    }

    public class SnapshotItem
    {
        public string Category { get; set; } = string.Empty;
        public string TargetName { get; set; } = string.Empty;
        public int? TargetProcessId { get; set; }
        public DateTime? TargetStartTime { get; set; }
        public string? TargetExecutablePath { get; set; }
        public string BeforeValue { get; set; } = string.Empty;
        public string TargetValue { get; set; } = string.Empty;
        public string? AfterActualValue { get; set; }
        public OptimizerStatus Status { get; set; } = OptimizerStatus.Success;
        public string? ErrorMessage { get; set; }
        public bool IsRestorable { get; set; } = true;
        public bool IsMutated { get; set; } = false;
        public OptimizerStatus? RestoreStatus { get; set; }
        public string? RestoreError { get; set; }
        public string? RestoreConflictValue { get; set; }
        public bool ExternalValueKept { get; set; }
        public SnapshotConflictDecision? LastConflictDecision { get; set; }
        [JsonIgnore]
        public bool AuthorizeConflictDecision { get; set; }

        public bool MatchesAppliedValue(string current) =>
            string.Equals(current, AfterActualValue ?? TargetValue, StringComparison.OrdinalIgnoreCase);

        public void RecordObservedValue(string value, bool success)
        {
            AfterActualValue = value;
            Status = success ? OptimizerStatus.Success : OptimizerStatus.Failed;
            IsMutated = !string.Equals(BeforeValue, value, StringComparison.OrdinalIgnoreCase);
        }
        [JsonIgnore]
        public string RestoreDisplay => LocalizationManager.Instance[!IsRestorable ? "Session_NotRestorable" :
            ExternalValueKept ? "Conflict_Kept" :
            HasRestoreConflict ? "Conflict_Title" :
            RestoreStatus == OptimizerStatus.Success ? "Session_ItemRestored" :
            RestoreStatus == OptimizerStatus.Failed ? "Session_ItemFailed" : "Session_Unknown"];
        [JsonIgnore]
        public string AppliedValueDisplay => AfterActualValue ?? LocalizationManager.Instance["Session_Unknown"];
        [JsonIgnore]
        public bool NeedsRestore => IsMutated && IsRestorable && !ExternalValueKept && RestoreStatus != OptimizerStatus.Success;
        [JsonIgnore]
        public bool HasRestoreConflict => NeedsRestore && RestoreConflictValue != null;
    }

    public class SnapshotRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string GameName { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public PerformanceProfileType ProfileType { get; set; } = PerformanceProfileType.Gaming;
        public List<SnapshotItem> Items { get; set; } = new();
        public List<SkippedOptimization> SkippedOptimizations { get; set; } = new();
        public bool IsRestored { get; set; } = false;
        public DateTime? RestoredAt { get; set; }
        public bool IsActive { get; set; } = true;
        public bool RecoveryRequired { get; set; } = false;
        public bool IsPersisted { get; set; } = false;
        public GameSessionRecord? GameSession { get; set; }
        public bool IsPowerPlanExperiment { get; set; }
        [JsonIgnore]
        public PowerPlanApproval? ApprovedPowerPlan { get; set; }
        internal Func<SnapshotRecord, bool>? PersistBeforeChange { get; init; }
        [JsonIgnore]
        public GameProfile? RequestedProfile { get; set; }

        public SnapshotItem RecordPendingChange(SnapshotItem item)
        {
            item.Status = OptimizerStatus.Running;
            // A process can terminate after the system call and before verification.
            item.IsMutated = true;
            Items.Add(item);
            if (PersistBeforeChange?.Invoke(this) == true) return item;
            Items.Remove(item);
            throw new IOException($"Could not save the original value of {item.TargetName} before applying changes.");
        }

        public bool ApplyFailed { get; set; }
        public bool BoostBlocked { get; set; }
        [JsonIgnore]
        public string CreatedAtLocal => CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        [JsonIgnore]
        public int ChangedCount => ConfirmedChanges.Count();
        [JsonIgnore]
        public bool HasRestoreConflict => Items.Any(item => item.HasRestoreConflict);
        [JsonIgnore]
        public IEnumerable<SnapshotItem> ChangedItems => Items.Where(item => item.IsMutated &&
            (item.AfterActualValue == null || !string.Equals(item.AfterActualValue, item.BeforeValue, StringComparison.OrdinalIgnoreCase)));
        private IEnumerable<SnapshotItem> ConfirmedChanges => Items.Where(item => item.IsMutated &&
            (item.AfterActualValue != null && !string.Equals(item.AfterActualValue, item.BeforeValue, StringComparison.OrdinalIgnoreCase)));
        [JsonIgnore]
        public string ResultDisplay
        {
            get
            {
                var loc = LocalizationManager.Instance;
                var key = RecoveryRequired ? "Session_Recovery" :
                    Items.Any(item => item.ExternalValueKept) && !Items.Any(item => item.NeedsRestore) ? "Conflict_Resolved" :
                    BoostBlocked ? "Session_Blocked" :
                    ApplyFailed && IsRestored && ChangedItems.Any() ? "Session_RolledBack" :
                    ApplyFailed ? "Session_ApplyFailed" :
                    IsRestored && ChangedItems.Any() ? "Session_Restored" :
                    !ChangedItems.Any() ? "Session_NoChanges" :
                    IsActive && GameSession is { EndedAt: null } ? "Session_Active" :
                    IsActive ? "Session_Pending" : "Session_Unknown";
                return IsPersisted ? loc[key] : string.Format(loc["Session_SaveFailed"], loc[key]);
            }
        }
        [JsonIgnore]
        public bool CanRetry => RecoveryRequired || (IsActive && !IsRestored) || !IsPersisted;
    }
}
