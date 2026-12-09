using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Veloce.Cleaner;

public class CleanerCategoryResult : INotifyPropertyChanged
{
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
        get => field;
        set
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    } = true;

    public string SizeDisplay => RequiresExplicitSelection ? $"{FormatBytes(BytesTotal)} · {FileCount:N0}" : FormatBytes(BytesTotal);

    internal static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.0} MB",
        _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB"
    };
}

public class CleanerCleanSummary
{
    public long DeletedBytes { get; set; }
    public long DeletedFiles { get; set; }
    public long FailedFiles { get; set; }
    public string SizeDisplay => CleanerCategoryResult.FormatBytes(DeletedBytes);
}

public interface ICleanerModule
{
    string Name { get; }
    string Description { get; }
    Task<CleanerCategoryResult> ScanAsync();
    Task<CleanerCleanSummary> CleanAsync();
}
