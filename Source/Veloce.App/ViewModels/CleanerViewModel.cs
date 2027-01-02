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
    private int _isOperating;
    public CleanerViewModel()
    {
        CleanerResults.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsCleanerEmpty));
    }

    public LocalizationManager Loc => LocalizationManager.Instance;
    public ObservableCollection<CleanerCategoryResult> CleanerResults { get; } = [];
    internal bool IsOperating => System.Threading.Volatile.Read(ref _isOperating) != 0;
    public CleanerStage CleanerStage
    {
        get => field;
        set
        {
            if (!SetProperty(ref field, value)) return;
            OnPropertyChanged(nameof(CleanerFreedSummary));
            OnPropertyChanged(nameof(IsCleanerReadyToScan));
            OnPropertyChanged(nameof(IsCleanerScanning));
            OnPropertyChanged(nameof(IsCleanerEmpty));
        }
    } = CleanerStage.ReadyToScan;
    public bool IsCleanerReadyToScan => CleanerStage == CleanerStage.ReadyToScan;
    public bool IsCleanerScanning => CleanerStage == CleanerStage.Scanning;
    public bool IsCleanerEmpty => CleanerStage == CleanerStage.CleanableSummary && CleanerResults.Count == 0;
    public string CleanableBytesFormatted { get; set => SetProperty(ref field, value); } = "0 MB";
    public string FreedBytesFormatted { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(CleanerFreedSummary)); } } = "0 MB";
    public long SkippedFilesCount { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(CleanerFreedSummary)); } }
    public string CleanerFreedSummary => SkippedFilesCount > 0
        ? string.Format(Loc["Cleaner_FreedSummaryWithSkipped"], FreedBytesFormatted, SkippedFilesCount)
        : string.Format(Loc["Cleaner_FreedSummary"], FreedBytesFormatted);
    public string CleanerLastUpdated { get; set => SetProperty(ref field, value); } = "-";
    public Action<bool, string> SetBusyAction { get; set; } = delegate { };

    public ICommand ScanCleanerCommand => field ??= new RelayCommand(async _ => await ScanCleanerAsync(), _ => !IsOperating);
    public ICommand ExecuteCleanCommand => field ??= new RelayCommand(async _ => await CleanStorageAsync(), _ => !IsOperating && CleanerResults.Any(r => r.IsSelected));
    public ICommand SelectAllCleanerCommand => field ??= new RelayCommand(_ => SetAllCleanerSelected(true));
    public ICommand DeselectAllCleanerCommand => field ??= new RelayCommand(_ => SetAllCleanerSelected(false));
    public ICommand ToggleCleanerItemCommand => field ??= new RelayCommand(_ => UpdateCleanableTotal());

    public async Task ScanCleanerAsync()
    {
        if (System.Threading.Interlocked.CompareExchange(ref _isOperating, 1, 0) != 0) return;
        RunOnUI(CommandManager.InvalidateRequerySuggested);
        SetBusyAction(true, Loc["Cleaner_Title"]);
        SkippedFilesCount = 0;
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
        finally
        {
            if (CleanerStage == CleanerStage.Scanning) CleanerStage = CleanerStage.ReadyToScan;
            System.Threading.Interlocked.Exchange(ref _isOperating, 0);
            SetBusyAction(false, string.Empty);
            RunOnUI(CommandManager.InvalidateRequerySuggested);
        }
    }

    public async Task CleanStorageAsync()
    {
        var targets = CleanerResults.Where(r => r.IsSelected).ToList();
        if (targets.Count == 0) return;
        if (System.Threading.Interlocked.CompareExchange(ref _isOperating, 1, 0) != 0) return;
        RunOnUI(CommandManager.InvalidateRequerySuggested);
        SetBusyAction(true, Loc["Cleaner_Cleaning"]);
        try
        {
            var report = await _cleanerEngine.CleanSelectedAsync(targets.Select(t => t.CategoryName));
            RunOnUI(() =>
            {
                CleanerResults.Clear();
                SkippedFilesCount = report.FailedFiles;
                FreedBytesFormatted = FormatBytes(report.DeletedBytes);
                CleanableBytesFormatted = "0 MB";
                CleanerStage = CleanerStage.CleanCompleted;
            });
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _isOperating, 0);
            SetBusyAction(false, string.Empty);
            RunOnUI(CommandManager.InvalidateRequerySuggested);
        }
    }

    private void SetAllCleanerSelected(bool isSelected)
    {
        foreach (var item in CleanerResults) item.IsSelected = isSelected && !item.RequiresExplicitSelection;
        UpdateCleanableTotal();
    }

    private void UpdateCleanableTotal()
    {
        CleanableBytesFormatted = FormatBytes(CleanerResults.Where(r => r.IsSelected).Sum(r => r.BytesTotal));
        RunOnUI(CommandManager.InvalidateRequerySuggested);
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        <= 0 => "0 MB",
        < 1024 * 1024 => "< 1 MB",
        _ => (bytes / 1048576.0) is var mb && mb < 1000 ? $"{mb:F1} MB" : $"{bytes / (1048576.0 * 1024.0):F2} GB"
    };
}
