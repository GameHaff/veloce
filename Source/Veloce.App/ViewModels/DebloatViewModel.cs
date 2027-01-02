using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Management;

namespace Veloce.App.ViewModels;

public class DebloatViewModel : ViewModelBase
{
    private readonly DebloatManager _debloatManager = new();
    private string _currentDebloatFilter = "All";
    private int _isScanning;
    public LocalizationManager Loc => LocalizationManager.Instance;
    public ObservableCollection<AppxPackageItem> DebloatPackages { get; } = [];
    public ObservableCollection<DebloatHistoryRecord> DebloatHistory { get; } = [];
    public ICollectionView DebloatItemsView { get; }

    public string DebloatLastUpdated { get; set => SetProperty(ref field, value); } = "-";
    public string DebloatSearchQuery { get; set { if (SetProperty(ref field, value)) RunOnUI(() => { DebloatItemsView.Refresh(); UpdateDebloatSearchResultText(); OnPropertyChanged(nameof(IsDebloatPackagesEmpty)); }); } } = string.Empty;
    public string DebloatSearchResultText { get; set => SetProperty(ref field, value); } = string.Empty;
    public string CurrentDebloatFilter => _currentDebloatFilter;
    public bool IsShowingDebloatHistory => _currentDebloatFilter.Equals("History", StringComparison.OrdinalIgnoreCase);
    public bool IsShowingDebloatPackages => !IsShowingDebloatHistory;
    public bool IsDebloatScanning => System.Threading.Volatile.Read(ref _isScanning) != 0;
    public bool IsDebloatPackagesEmpty => IsShowingDebloatPackages && !IsDebloatScanning && DebloatItemsView.IsEmpty;
    public bool IsDebloatHistoryEmpty => DebloatHistory.Count == 0;
    public ICommand RefreshDebloatCommand { get; }
    public ICommand SetDebloatFilterCommand { get; }
    public Action<bool, string> SetBusyAction { get; set; } = delegate { };
    public Action<string, string, string> ShowErrorAction { get; set; } = delegate { };

    public DebloatViewModel()
    {
        DebloatItemsView = CollectionViewSource.GetDefaultView(DebloatPackages);
        DebloatItemsView.Filter = FilterDebloatItem;
        RefreshDebloatCommand = new RelayCommand(async _ => await RefreshDebloatAsync(), _ => !IsDebloatScanning);
        SetDebloatFilterCommand = new RelayCommand(param =>
        {
            if (param is not string filter) return;
            _currentDebloatFilter = filter;
            if (IsShowingDebloatHistory) RefreshHistory();
            RunOnUI(() =>
            {
                DebloatItemsView.Refresh();
                UpdateDebloatSearchResultText();
                Notify(nameof(CurrentDebloatFilter), nameof(IsShowingDebloatHistory), nameof(IsShowingDebloatPackages), nameof(IsDebloatPackagesEmpty), nameof(IsDebloatHistoryEmpty));
            });
        });
        RefreshHistory();
    }

    public void RefreshLocalizedText() => RunOnUI(UpdateDebloatSearchResultText);

    private bool FilterDebloatItem(object obj)
    {
        if (obj is not AppxPackageItem item) return false;
        bool matchFilter = _currentDebloatFilter switch
        {
            "Consider Removal" => item.RecommendationCode is "Remove" or "RemoveConsidered",
            "Keep Recommended" => item.RecommendationCode is "Keep" or "Protected",
            "Protected" => item.IsProtected || item.RecommendationCode == "Protected",
            "Optional" => item.RecommendationCode == "Optional",
            "Needs Review" => item.RecommendationCode is "NeedsReview" or "Unknown",
            "History" => false,
            _ => true
        };
        if (!matchFilter) return false;
        if (string.IsNullOrWhiteSpace(DebloatSearchQuery)) return true;
        string q = DebloatSearchQuery.Trim();
        return item.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) == true ||
               item.Category?.Contains(q, StringComparison.OrdinalIgnoreCase) == true ||
               item.Publisher?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
    }

    private void UpdateDebloatSearchResultText()
    {
        int count = IsShowingDebloatHistory ? DebloatHistory.Count : DebloatItemsView.Cast<object>().Count();
        DebloatSearchResultText = string.Format(Loc["Debloat_ItemCountFormat"], count);
    }

    public void RefreshHistory()
    {
        var records = _debloatManager.GetRemovalHistory();
        RunOnUI(() =>
        {
            DebloatHistory.Clear();
            foreach (var r in records) DebloatHistory.Add(r);
            OnPropertyChanged(nameof(IsDebloatHistoryEmpty));
            UpdateDebloatSearchResultText();
        });
    }

    public async Task RefreshDebloatAsync()
    {
        if (System.Threading.Interlocked.CompareExchange(ref _isScanning, 1, 0) != 0) return;
        RunOnUI(() => { Notify(nameof(IsDebloatScanning), nameof(IsDebloatPackagesEmpty)); CommandManager.InvalidateRequerySuggested(); });
        SetBusyAction(true, Loc["Debloat_Title"]);
        try
        {
            var result = await _debloatManager.ScanPackagesAsync();
            RunOnUI(() =>
            {
                DebloatPackages.Clear();
                if (result.State == DebloatScanState.ScanSucceeded) foreach (var p in result.Packages) DebloatPackages.Add(p);
                else if (result.State == DebloatScanState.ScanFailed)
                {
                    Logger.Error($"Debloat scan failed: {result.ErrorMessage}", "DebloatVM");
                    ShowErrorAction(Loc["Debloat_Title"], Loc["Common_Error"], result.ErrorMessage);
                }
                DebloatItemsView.Refresh(); RefreshHistory(); UpdateDebloatSearchResultText();
                DebloatLastUpdated = DateTime.Now.ToString("HH:mm");
                OnPropertyChanged(nameof(IsDebloatPackagesEmpty));
            });
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _isScanning, 0);
            SetBusyAction(false, string.Empty);
            RunOnUI(() => { Notify(nameof(IsDebloatScanning), nameof(IsDebloatPackagesEmpty)); CommandManager.InvalidateRequerySuggested(); });
        }
    }

    public Task<DebloatRemovalState> RemoveDebloatPackageAsync(AppxPackageItem package) => RemoveDebloatPackageCoreAsync(package, false);
    public Task<DebloatRemovalState> RemoveUnclassifiedPackageAsync(AppxPackageItem package) => RemoveDebloatPackageCoreAsync(package, true);

    private async Task<DebloatRemovalState> RemoveDebloatPackageCoreAsync(AppxPackageItem package, bool allowUnclassifiedConfirmed)
    {
        if (package == null || (!package.IsRemovable && !(allowUnclassifiedConfirmed && package.CanRemoveWithConsent)))
            return DebloatRemovalState.RemoveFailed;
        SetBusyAction(true, $"{Loc["Debloat_RemoveBtn"]}: {package.Name}");
        try
        {
            var state = await _debloatManager.RemovePackageAsync(package, allowUnclassifiedConfirmed);
            RunOnUI(() =>
            {
                if (state == DebloatRemovalState.RemoveVerified) DebloatPackages.Remove(package);
                else ShowErrorAction(Loc["Debloat_Title"], Loc["Common_Error"], package.Name);
                RefreshHistory(); DebloatItemsView.Refresh(); UpdateDebloatSearchResultText();
            });
            return state;
        }
        finally { SetBusyAction(false, string.Empty); }
    }

    public async Task<(bool Success, string Message)> ReRegisterPackageAsync(DebloatHistoryRecord record)
    {
        if (record == null) return (false, string.Empty);
        SetBusyAction(true, Loc["Debloat_Btn_ReRegister"]);
        try { var res = await _debloatManager.ReRegisterPackageAsync(record); RefreshHistory(); return res; }
        finally { SetBusyAction(false, string.Empty); }
    }

    public bool OpenStoreRecoveryPage(DebloatHistoryRecord record) => record != null && DebloatManager.OpenStoreRecoveryPage(record.PackageFamilyName);
}
