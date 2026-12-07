using System;
using System.Collections.Generic;

namespace Veloce.Core.Models
{
    public sealed class ServiceBackupRecord
    {
        public string ServiceName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string OriginalStartType { get; set; } = string.Empty;
        public string OriginalStatus { get; set; } = string.Empty;
        public string TargetStartType { get; set; } = "Manual";
        public string TargetStatus { get; set; } = "Stopped";
        public string? ObservedStartType { get; set; }
        public string? ObservedStatus { get; set; }
        public bool IsPendingOrApplied { get; set; }
        public DateTime ChangedAtUtc { get; set; } = DateTime.UtcNow;
        public SnapshotConflictDecision? LastConflictDecision { get; set; }
    }

    public sealed class DebloatHistoryRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string PackageFullName { get; set; } = string.Empty;
        public string PackageFamilyName { get; set; } = string.Empty;
        public string Publisher { get; set; } = string.Empty;
        public string InstallLocation { get; set; } = string.Empty;
        public DateTime RemovedAtUtc { get; set; } = DateTime.UtcNow;
        public string VerificationState { get; set; } = "Requested";
        public DateTime? RecoveredAtUtc { get; set; }
    }

    public sealed class StartupBackupRecord
    {
        public string Name { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
        public bool Use32BitView { get; set; }
        public string OriginalValueKind { get; set; } = "String";
        public string OriginalValue { get; set; } = string.Empty;
        public bool TargetEnabled { get; set; }
        public bool IsPendingOrApplied { get; set; }
        public DateTime ChangedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed record TaskBackupRecord(string Path, bool Enabled, string Xml);

    public sealed class TaskIntentRecord
    {
        public string Path { get; set; } = string.Empty;
        public bool TargetEnabled { get; set; }
        public bool IsRestore { get; set; }
        public DateTime RequestedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class RestorePointRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Description { get; set; } = string.Empty;
        public RestorePointOutcome Outcome { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class ChangeHistoryEntry
    {
        public string Id { get; set; } = string.Empty;
        public DateTime TimestampUtc { get; set; }
        public string TimestampLocal => TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string SourceCategory { get; set; } = string.Empty;
        public string TargetName { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string BeforeValue { get; set; } = string.Empty;
        public string AfterValue { get; set; } = string.Empty;
        public string StatusDisplay { get; set; } = string.Empty;
        public bool CanRestore { get; set; }
        public string? RestoreReferenceId { get; set; }
    }

    public sealed class LegacyBackupEntry
    {
        public string Id { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string BackupType { get; set; } = string.Empty; // LegacySnapshot | Quarantine
        public string Title { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; }
        public string CreatedAtLocal => CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public bool CanRestore { get; set; }
        public bool CanDelete { get; set; } = true;
    }
}
