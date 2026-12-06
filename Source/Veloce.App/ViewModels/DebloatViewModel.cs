using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Input;
using Veloce.Core.Localization;
using Veloce.Management;
using Veloce.Core.Logging;

namespace Veloce.App.ViewModels
{
    public class DebloatViewModel : ViewModelBase
    {
        private readonly DebloatManager _debloatManager;
        public LocalizationManager Loc => LocalizationManager.Instance;

        public ObservableCollection<AppxPackageItem> DebloatPackages { get; } = new ObservableCollection<AppxPackageItem>();
        public ICollectionView DebloatItemsView { get; }

        private string _debloatLastUpdated = "-";
        public string DebloatLastUpdated
        {
            get => _debloatLastUpdated;
            set => SetProperty(ref _debloatLastUpdated, value);
        }

        private string _debloatSearchQuery = string.Empty;
        public string DebloatSearchQuery
        {
            get => _debloatSearchQuery;
            set
            {
                if (SetProperty(ref _debloatSearchQuery, value))
                {
                    DebloatItemsView.Refresh();
                    UpdateDebloatSearchResultText();
                }
            }
        }

        private string _debloatSearchResultText = string.Empty;
        public string DebloatSearchResultText
        {
            get => _debloatSearchResultText;
            set => SetProperty(ref _debloatSearchResultText, value);
        }

        private string _currentDebloatFilter = "All";

        public ICommand RefreshDebloatCommand { get; }
        public ICommand SetDebloatFilterCommand { get; }

        public Action<bool, string> SetBusyAction { get; set; } = delegate { };

        public DebloatViewModel()
        {
            _debloatManager = new DebloatManager();
            DebloatItemsView = CollectionViewSource.GetDefaultView(DebloatPackages);
            DebloatItemsView.Filter = FilterDebloatItem;

            RefreshDebloatCommand = new RelayCommand(async _ => await RefreshDebloatAsync());
            SetDebloatFilterCommand = new RelayCommand(param =>
            {
                if (param is string filter)
                {
                    _currentDebloatFilter = filter;
                    DebloatItemsView.Refresh();
                    UpdateDebloatSearchResultText();
                }
            });
        }

        private bool FilterDebloatItem(object obj)
        {
            if (obj is not AppxPackageItem item) return false;
            
            bool matchFilter = _currentDebloatFilter switch
            {
                "All" => true,
                "Consider Removal" => item.RecommendationCode == "Remove" || item.RecommendationCode == "RemoveConsidered",
                "Keep Recommended" => item.RecommendationCode == "Keep" || item.RecommendationCode == "Protected",
                "Protected" => item.IsProtected || item.RecommendationCode == "Protected",
                "Optional" => item.RecommendationCode == "Optional",
                "Needs Review" => item.RecommendationCode == "NeedsReview" || item.RecommendationCode == "Unknown",
                _ => true
            };

            if (!matchFilter) return false;

            if (string.IsNullOrWhiteSpace(DebloatSearchQuery)) return true;

            string q = DebloatSearchQuery.ToLowerInvariant();
            return item.Name.ToLowerInvariant().Contains(q) || 
                   item.Category.ToLowerInvariant().Contains(q) || 
                   item.Publisher.ToLowerInvariant().Contains(q);
        }

        private void UpdateDebloatSearchResultText()
        {
            int count = 0;
            foreach (var item in DebloatItemsView) count++;
            DebloatSearchResultText = $"{count}개 항목";
        }

        public async Task RefreshDebloatAsync()
        {
            SetBusyAction(true, Loc["Debloat_Title"]);
            try
            {
                var result = await _debloatManager.ScanPackagesAsync();
                App.Current.Dispatcher.Invoke(() =>
                {
                    DebloatPackages.Clear();
                    if (result.State == DebloatScanState.ScanSucceeded)
                    {
                        foreach (var p in result.Packages) DebloatPackages.Add(p);
                    }
                    else if (result.State == DebloatScanState.ScanFailed)
                    {
                        Logger.Error($"Debloat scan failed: {result.ErrorMessage}", "DebloatVM");
                    }
                    DebloatItemsView.Refresh();
                    UpdateDebloatSearchResultText();
                    DebloatLastUpdated = DateTime.Now.ToString("HH:mm");
                });
            }
            finally 
            { 
                SetBusyAction(false, string.Empty);
            }
        }

        public async Task RemoveDebloatPackageAsync(AppxPackageItem package)
        {
            if (package == null || !package.IsRemovable) return;
            
            SetBusyAction(true, $"제거 중: {package.Name}...");
            try
            {
                var state = await _debloatManager.RemovePackageAsync(package);
                App.Current.Dispatcher.Invoke(() =>
                {
                    if (state == DebloatRemovalState.RemoveVerified)
                    {
                        DebloatPackages.Remove(package);
                    }
                    DebloatItemsView.Refresh();
                    UpdateDebloatSearchResultText();
                });
            }
            finally
            {
                SetBusyAction(false, string.Empty);
            }
        }
    }
}
