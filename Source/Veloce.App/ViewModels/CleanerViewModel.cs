using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Cleaner;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.App.ViewModels
{
    public class CleanerViewModel : ViewModelBase
    {
        private readonly CleanerEngine _cleanerEngine;
        public LocalizationManager Loc => LocalizationManager.Instance;

        public ObservableCollection<CleanerCategoryResult> CleanerResults { get; } = new ObservableCollection<CleanerCategoryResult>();

        private CleanerStage _cleanerStage = CleanerStage.ReadyToScan;
        public CleanerStage CleanerStage
        {
            get => _cleanerStage;
            set => SetProperty(ref _cleanerStage, value);
        }

        private string _cleanableBytesFormatted = "0 MB";
        public string CleanableBytesFormatted
        {
            get => _cleanableBytesFormatted;
            set => SetProperty(ref _cleanableBytesFormatted, value);
        }

        private string _freedBytesFormatted = "0 MB";
        public string FreedBytesFormatted
        {
            get => _freedBytesFormatted;
            set => SetProperty(ref _freedBytesFormatted, value);
        }

        private string _cleanerLastUpdated = "-";
        public string CleanerLastUpdated
        {
            get => _cleanerLastUpdated;
            set => SetProperty(ref _cleanerLastUpdated, value);
        }

        public Action<bool, string> SetBusyAction { get; set; } = delegate { };

        public ICommand ScanCleanerCommand { get; }
        public ICommand ExecuteCleanCommand { get; }
        public ICommand SelectAllCleanerCommand { get; }
        public ICommand DeselectAllCleanerCommand { get; }
        public ICommand ToggleCleanerItemCommand { get; }

        public CleanerViewModel()
        {
            _cleanerEngine = new CleanerEngine();

            ScanCleanerCommand = new RelayCommand(async _ => await ScanCleanerAsync());
            ExecuteCleanCommand = new RelayCommand(async _ => await CleanStorageAsync());
            SelectAllCleanerCommand = new RelayCommand(_ => SetAllCleanerSelected(true));
            DeselectAllCleanerCommand = new RelayCommand(_ => SetAllCleanerSelected(false));
            ToggleCleanerItemCommand = new RelayCommand<CleanerCategoryResult>(item => ToggleCleanerItem(item));
        }

        public async Task ScanCleanerAsync()
        {
            SetBusyAction(true, Loc["Cleaner_Title"]);
            CleanerStage = CleanerStage.Scanning;
            try
            {
                var results = await _cleanerEngine.ScanAllAsync();
                App.Current.Dispatcher.Invoke(() =>
                {
                    CleanerResults.Clear();
                    long total = 0;
                    foreach (var r in results)
                    {
                        total += r.CleanableBytes;
                        CleanerResults.Add(r);
                    }
                    CleanableBytesFormatted = FormatBytes(total);
                    CleanerStage = CleanerStage.CleanableSummary;
                    CleanerLastUpdated = DateTime.Now.ToString("HH:mm");
                });
            }
            finally
            {
                SetBusyAction(false, string.Empty);
            }
        }

        public async Task CleanStorageAsync()
        {
            var targets = CleanerResults.Where(r => r.IsSelected).ToList();
            if (targets.Count == 0) return;

            SetBusyAction(true, Loc["Cleaner_Btn_Clean"]);
            try
            {
                var report = await _cleanerEngine.CleanSelectedAsync(targets.Select(t => t.CategoryName));
                App.Current.Dispatcher.Invoke(() =>
                {
                    CleanerResults.Clear();
                    FreedBytesFormatted = FormatBytes(report.DeletedBytes);
                    CleanableBytesFormatted = "0 MB";
                    CleanerStage = CleanerStage.CleanCompleted;
                });
            }
            finally
            {
                SetBusyAction(false, string.Empty);
            }
        }

        private void SetAllCleanerSelected(bool isSelected)
        {
            foreach (var item in CleanerResults)
            {
                item.IsSelected = isSelected;
            }
            UpdateCleanableTotal();
        }

        private void ToggleCleanerItem(CleanerCategoryResult? item)
        {
            if (item != null)
            {
                item.IsSelected = !item.IsSelected;
                UpdateCleanableTotal();
            }
        }

        private void UpdateCleanableTotal()
        {
            long total = CleanerResults.Where(r => r.IsSelected).Sum(r => r.CleanableBytes);
            CleanableBytesFormatted = FormatBytes(total);
        }

        private string FormatBytes(long bytes)
        {
            if (bytes == 0) return "0 MB";
            if (bytes < 1024 * 1024) return "< 1 MB";
            double mb = bytes / 1048576.0;
            if (mb < 1000) return $"{mb:F1} MB";
            double gb = mb / 1024.0;
            return $"{gb:F2} GB";
        }
    }
}
