using System;
using System.Collections.Generic;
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
            set
            {
                if (SetProperty(ref _cleanerStage, value))
                    OnPropertyChanged(nameof(IsCleanCompleted));
            }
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

        private long _cleanedFileCount;
        public long CleanedFileCount
        {
            get => _cleanedFileCount;
            set => SetProperty(ref _cleanedFileCount, value);
        }

        private long _skippedFileCount;
        public long SkippedFileCount
        {
            get => _skippedFileCount;
            set => SetProperty(ref _skippedFileCount, value);
        }

        private string _completionSummary = string.Empty;
        public string CompletionSummary
        {
            get => _completionSummary;
            set => SetProperty(ref _completionSummary, value);
        }

        private string _skippedReasonSummary = string.Empty;
        public string SkippedReasonSummary
        {
            get => _skippedReasonSummary;
            set
            {
                if (SetProperty(ref _skippedReasonSummary, value))
                    OnPropertyChanged(nameof(HasSkippedNotice));
            }
        }

        public bool HasSkippedNotice => !string.IsNullOrWhiteSpace(_skippedReasonSummary);

        public bool IsCleanCompleted => _cleanerStage == CleanerStage.CleanCompleted;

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
            ToggleCleanerItemCommand = new RelayCommand(_ => UpdateCleanableTotal());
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
                    foreach (var r in results)
                    {
                        CleanerResults.Add(r);
                    }
                    UpdateCleanableTotal();
                    CleanedFileCount = 0;
                    SkippedFileCount = 0;
                    CompletionSummary = string.Empty;
                    SkippedReasonSummary = string.Empty;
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
                    CleanedFileCount = report.DeletedFiles;
                    // Q9: skipped = no-attempt skips + lock / access-denied failures.
                    SkippedFileCount = report.SkippedFileCount;
                    CompletionSummary = FormatCompletionSummary(Loc, FreedBytesFormatted, CleanedFileCount, SkippedFileCount);
                    SkippedReasonSummary = BuildSkippedReasonSummary(Loc, report);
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
                item.IsSelected = isSelected && !item.RequiresExplicitSelection;
            }
            UpdateCleanableTotal();
        }

        private void UpdateCleanableTotal()
        {
            long total = CleanerResults.Where(r => r.IsSelected).Sum(r => r.BytesTotal);
            CleanableBytesFormatted = FormatBytes(total);
        }

        // "총 {0} 확보 완료 (삭제 {1}개 / 사용 중 스킵 {2}개)" — the {0} slot takes the
        // already-formatted freed size. Pure (no dispatcher) so it is unit-testable.
        public static string FormatCompletionSummary(LocalizationManager loc, string freedBytesFormatted, long cleanedFileCount, long skippedFileCount)
        {
            string template = loc["Cleaner_CompletedSummary"];
            return string.Format(template, freedBytesFormatted, cleanedFileCount, skippedFileCount);
        }

        // Builds the per-reason skip guidance shown under the completion card:
        // one localized "reason: count" segment per reason, plus the browser
        // close notice when a browser cache was skipped while running.
        // Returns string.Empty when nothing was skipped.
        public static string BuildSkippedReasonSummary(LocalizationManager loc, CleanerCleanSummary report)
        {
            if (report == null || report.SkippedFileCount == 0)
                return string.Empty;

            var parts = new List<string>();
            foreach (var pair in report.SkippedByReason)
            {
                if (pair.Value <= 0)
                    continue;
                string key = pair.Key switch
                {
                    CleanerCleanSummary.ReasonLocked => "Cleaner_SkipReason_Locked",
                    CleanerCleanSummary.ReasonAccessDenied => "Cleaner_SkipReason_AccessDenied",
                    CleanerCleanSummary.ReasonBrowserRunning => "Cleaner_SkipReason_BrowserRunning",
                    _ => "Cleaner_SkipReason_Other"
                };
                parts.Add(string.Format(loc[key], pair.Value));
            }

            // Delete attempts that failed without a recorded reason (for example
            // a module that reports FailedFiles directly) are shown under "Other"
            // so the banner never claims a reason it did not observe.
            if (parts.Count == 0)
                parts.Add(string.Format(loc["Cleaner_SkipReason_Other"], report.SkippedFileCount));

            if (report.SkippedByReason.TryGetValue(CleanerCleanSummary.ReasonBrowserRunning, out long browserSkipped) && browserSkipped > 0)
                parts.Add(loc["Cleaner_BrowserRunningNotice"]);

            return string.Join(" · ", parts);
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
