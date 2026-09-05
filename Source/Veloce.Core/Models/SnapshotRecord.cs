using System;
using System.Collections.Generic;

namespace Veloce.Core.Models
{
    public class SnapshotItem
    {
        public string Category { get; set; } = string.Empty;
        public string TargetName { get; set; } = string.Empty;
        // Stable target-level key used to prevent an older snapshot from restoring over a newer active change.
        public string? ResourceIdentity { get; set; }
        public int? TargetProcessId { get; set; }
        public DateTime? TargetStartTime { get; set; }
        public string? TargetExecutablePath { get; set; }
        public string BeforeValue { get; set; } = string.Empty;
        public bool BeforeValueCaptured { get; set; }
        public bool MutationMayHaveOccurred { get; set; }
        public bool? BeforeValueExists { get; set; }
        public string? BeforeValueKind { get; set; }
        public string TargetValue { get; set; } = string.Empty;
        public string? AfterActualValue { get; set; }
        public OptimizerStatus Status { get; set; } = OptimizerStatus.Success;
        public string? ErrorMessage { get; set; }
        public bool IsRestorable { get; set; } = true;
        public bool IsMutated { get; set; } = false;
    }

    [Flags]
    public enum RecoveryReason
    {
        None = 0,
        OwnerEnded = 1,
        ApplyFailed = 2,
        RollbackFailed = 4,
        RestoreFailed = 8,
        PersistenceFailed = 16,
        MissingOptimizer = 32,
        IncompleteMutationJournal = 64,
        LegacyUnknown = 128,
        OwnerUnknown = 256,
        SupersededResource = 512
    }

    public class SnapshotRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string GameName { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public PerformanceProfileType ProfileType { get; set; } = PerformanceProfileType.Gaming;
        public List<SnapshotItem> Items { get; set; } = new();
        public bool IsRestored { get; set; } = false;
        public DateTime? RestoredAt { get; set; }
        public bool IsActive { get; set; } = true;
        public bool RecoveryRequired { get; set; } = false;
        public bool IsPersisted { get; set; } = false;
        public RecoveryReason RecoveryReasons { get; set; }
        public bool PersistenceFailed { get; set; }
        public int? OwnerProcessId { get; set; }
        public DateTime? OwnerStartTimeUtc { get; set; }
        public string? OwnerExecutablePath { get; set; }
    }
}
