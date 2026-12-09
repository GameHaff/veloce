using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Cleaner;
using Veloce.Core.Localization;

namespace Veloce.App.ViewModels;

public class CleanerViewModel : ViewModelBase
{
    private readonly CleanerEngine _cleanerEngine = new();
    public LocalizationManager Loc => LocalizationManager.Instance;
    public ObservableCollection<CleanerCategoryResult> CleanerResults { get; } = [];
    public CleanerStage CleanerStage { get; set => SetProperty(ref field, value); } = CleanerStage.ReadyToScan;
    public string CleanableBytesFormatted { get; set => SetProperty(ref field, value); } = "0 MB";
    public string FreedBytesFormatted { get; set => SetProperty(ref field, value); } = "0 MB";
    public string CleanerLastUpdated { get; set => SetProperty(ref field, value); } = "-";
    public Action<bool, string> SetBusyAction { get; set; } = delegate { };

    public ICommand ScanCleanerCommand => field ??= new RelayCommand(async _ => await ScanCleanerAsync());
    public ICommand ExecuteCleanCommand => field ??= new RelayCommand(async _ => await CleanStorageAsync());
    public ICommand SelectAllCleanerCommand => field ??= new RelayCommand(_ => SetAllCleanerSelected(true));
    public ICommand DeselectAllCleanerCommand => field ??= new RelayCommand(_ => SetAllCleanerSelected(false));
    public ICommand ToggleCleanerItemCommand => field ??= new RelayCommand(_ => UpdateCleanableTotal());

    public async Task ScanCleanerAsync()
    {
        SetBusyAction(true, Loc["Cleaner_Title"]);
        CleanerStage = CleanerStage.Scanning;
        try
        {
            var results = await _cleanerEngine.ScanAllAsync();
            RunOnUI(() =>
            {
                CleanerResults.Clear();
                foreach (var r in results) CleanerResults.Add(r);
                UpdateCleanableTotal();
                CleanerStage = CleanerStage.CleanableSummary;
                CleanerLastUpdated = DateTime.Now.ToString("HH:mm");
            });
        }
        finally { SetBusyAction(false, string.Empty); }
    }

    public async Task CleanStorageAsync()
    {
        var targets = CleanerResults.Where(r => r.IsSelected).ToList();
        if (targets.Count == 0) return;
        SetBusyAction(true, Loc["Cleaner_Btn_Clean"]);
        try
        {
            var report = await _cleanerEngine.CleanSelectedAsync(targets.Select(t => t.CategoryName));
            RunOnUI(() =>
            {
                CleanerResults.Clear();
                FreedBytesFormatted = FormatBytes(report.DeletedBytes);
                CleanableBytesFormatted = "0 MB";
                CleanerStage = CleanerStage.CleanCompleted;
            });
        }
        finally { SetBusyAction(false, string.Empty); }
    }

    private void SetAllCleanerSelected(bool isSelected)
    {
        foreach (var item in CleanerResults) item.IsSelected = isSelected && !item.RequiresExplicitSelection;
        UpdateCleanableTotal();
    }

    private void UpdateCleanableTotal() => CleanableBytesFormatted = FormatBytes(CleanerResults.Where(r => r.IsSelected).Sum(r => r.BytesTotal));

    private static string FormatBytes(long bytes) => bytes switch
    {
        0 => "0 MB",
        < 1024 * 1024 => "< 1 MB",
        _ => (bytes / 1048576.0) is var mb && mb < 1000 ? $"{mb:F1} MB" : $"{bytes / (1048576.0 * 1024.0):F2} GB"
    };
}
