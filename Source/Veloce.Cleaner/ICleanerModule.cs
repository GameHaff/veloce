using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Veloce.Cleaner
{
    public class CleanerCategoryResult : INotifyPropertyChanged
    {
        private bool _isSelected = true;

        public event PropertyChangedEventHandler? PropertyChanged;

        public string CategoryName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string RoleDescription { get; set; } = string.Empty;
        public string ImpactDescription { get; set; } = string.Empty;
        public string Recommendation { get; set; } = "안전 정리 권장";
        public string RiskLevel { get; set; } = "안전";
        public long BytesTotal { get; set; }
        public bool RequiresExplicitSelection { get; init; }
        public long FileCount { get; set; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        public string SizeDisplay => RequiresExplicitSelection
            ? $"{FormatBytes(BytesTotal)} · {FileCount:N0}"
            : FormatBytes(BytesTotal);

        private void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
        }
    }

    public class CleanerCleanSummary
    {
        // Skip-reason keys stored in SkippedByReason. The ViewModel maps each key to a
        // localized label (Cleaner_SkipReason_<Reason>) for per-reason guidance.
        public const string ReasonLocked = "Locked";
        public const string ReasonAccessDenied = "AccessDenied";
        public const string ReasonBrowserRunning = "BrowserRunning";
        public const string ReasonOther = "Other";

        public long DeletedBytes { get; set; }
        public long DeletedFiles { get; set; }
        public long FailedFiles { get; set; }

        // Files skipped without a delete attempt (for example a browser cache skipped
        // because the browser is running). Delete attempts that fail because the file
        // is locked or access is denied are counted in FailedFiles instead.
        public long SkippedFiles { get; set; }

        // Per-reason skip counts, keyed by the Reason* constants above.
        public Dictionary<string, long> SkippedByReason { get; } = new(StringComparer.Ordinal);

        // Q9 definition: the skipped count shown in the completion banner is the
        // no-attempt skips plus the lock / access-denied delete failures.
        public long SkippedFileCount => SkippedFiles + FailedFiles;

        public string SizeDisplay => FormatBytes(DeletedBytes);

        // Adds another module's summary into this one (used when aggregating
        // per-module results in CleanerEngine and in multi-directory modules).
        public void Add(CleanerCleanSummary other)
        {
            if (other == null) return;
            DeletedBytes += other.DeletedBytes;
            DeletedFiles += other.DeletedFiles;
            FailedFiles += other.FailedFiles;
            SkippedFiles += other.SkippedFiles;
            foreach (var pair in other.SkippedByReason)
            {
                SkippedByReason.TryGetValue(pair.Key, out long existing);
                SkippedByReason[pair.Key] = existing + pair.Value;
            }
        }

        public void AddSkipped(string reason, long count = 1)
        {
            if (count <= 0) return;
            SkippedByReason.TryGetValue(reason, out long existing);
            SkippedByReason[reason] = existing + count;
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
        }
    }

    public interface ICleanerModule
    {
        string Name { get; }
        string Description { get; }
        Task<CleanerCategoryResult> ScanAsync();
        Task<CleanerCleanSummary> CleanAsync();
    }
}
