using System;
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
        public long DeletedBytes { get; set; }
        public long DeletedFiles { get; set; }
        public long FailedFiles { get; set; }
        public string SizeDisplay => FormatBytes(DeletedBytes);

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
