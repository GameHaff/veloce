using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Veloce.Cleaner;
using Veloce.Core.Localization;
using Veloce.Management;

namespace Veloce.App.ViewModels
{
    public sealed class DiagnosticFixOutcome
    {
        public bool Success { get; init; }
        public string? Message { get; init; }
    }

    public sealed class DiagnosticFixResult
    {
        public string IssueId { get; init; } = "";
        public bool Success { get; init; }
        public string? Message { get; init; }
    }

    /// <summary>Display wrapper for one <see cref="DiagnosticIssue"/>; the
    /// localized title/cause/impact are resolved once per scan.</summary>
    public sealed class DiagnosticIssueItem : ViewModelBase
    {
        public DiagnosticIssueItem(DiagnosticIssue issue)
        {
            Issue = issue;
            Title = issue.Title;
            Cause = issue.Cause;
            Impact = issue.Impact;
            SeverityLabel = LocalizationManager.Instance[issue.Severity switch
            {
                DiagnosticSeverity.ActionRecommended => "Diag_Severity_Action",
                DiagnosticSeverity.Warning => "Diag_Severity_Warning",
                _ => "Diag_Severity_Ok"
            }];
            CategoryLabel = LocalizationManager.Instance[issue.Category switch
            {
                DiagnosticCategory.Security => "Diag_Category_Security",
                DiagnosticCategory.Storage => "Diag_Category_Storage",
                DiagnosticCategory.TempFiles => "Diag_Category_TempFiles",
                DiagnosticCategory.Startup => "Diag_Category_Startup",
                _ => "Diag_Category_GamingOptimization"
            }];
            FixButtonLabel = LocalizationManager.Instance[issue.CanAutoFix ? "Diag_FixBtn" : "Diag_OpenBtn"];
            IsFixable = issue.CanAutoFix || issue.TargetView != null;
        }

        public DiagnosticIssue Issue { get; }
        public string Title { get; }
        public string Cause { get; }
        public string Impact { get; }
        public string SeverityLabel { get; }
        public string CategoryLabel { get; }
        public string FixButtonLabel { get; }
        public bool IsFixable { get; }

        private string _fixResult = "";
        public string FixResult
        {
            get => _fixResult;
            set => SetProperty(ref _fixResult, value);
        }
    }

    /// <summary>
    /// Diagnostics screen ViewModel. The engine only reads state; fixes run
    /// through the existing paths (CleanerEngine for temp files, the official
    /// vendor uninstaller for security modules, a preset-scoped BoostEngine
    /// for gaming settings via <see cref="ApplySafePresetFunc"/>). Navigation
    /// fixes only move to the owning screen.
    /// </summary>
    public class DiagnosticsViewModel : ViewModelBase
    {
        private readonly SystemDiagnosticsEngine _engine;
        private readonly CleanerEngine _cleanerEngine;
        private readonly SecurityScanner _securityScanner;
        private readonly Func<DiagnosticIssue, Task<DiagnosticFixOutcome>>? _fixExecutor;
        private CancellationTokenSource? _scanCts;

        public LocalizationManager Loc => LocalizationManager.Instance;

        public ObservableCollection<DiagnosticIssueItem> Issues { get; } = new();
        public List<DiagnosticFixResult> LastFixResults { get; private set; } = new();

        /// <summary>Set by MainViewModel: applies the "Safe Gaming Recommended"
        /// preset through a BoostEngine scoped to that preset's optimizer ids
        /// (snapshot + PowerBroker flow, CoreParking excluded).</summary>
        public Func<Task<bool>>? ApplySafePresetFunc { get; set; }

        /// <summary>Set by MainViewModel: navigates to another screen.</summary>
        public Action<string>? NavigateAction { get; set; }

        public event Action<DiagnosticReport>? ReportUpdated;

        private bool _isScanning;
        public bool IsScanning
        {
            get => _isScanning;
            private set => SetProperty(ref _isScanning, value);
        }

        private string _progressText = "";
        public string ProgressText
        {
            get => _progressText;
            private set => SetProperty(ref _progressText, value);
        }

        private string _summaryText = "";
        public string SummaryText
        {
            get => _summaryText;
            private set => SetProperty(ref _summaryText, value);
        }

        private string _lastCheckedText = "-";
        public string LastCheckedText
        {
            get => _lastCheckedText;
            private set => SetProperty(ref _lastCheckedText, value);
        }

        private bool _hasScanned;
        public bool HasScanned
        {
            get => _hasScanned;
            private set => SetProperty(ref _hasScanned, value);
        }

        private int _actionCount;
        public int ActionCount
        {
            get => _actionCount;
            private set => SetProperty(ref _actionCount, value);
        }

        private int _warningCount;
        public int WarningCount
        {
            get => _warningCount;
            private set => SetProperty(ref _warningCount, value);
        }

        private string _checkErrorsText = "";
        public string CheckErrorsText
        {
            get => _checkErrorsText;
            private set => SetProperty(ref _checkErrorsText, value);
        }

        private string _fixAllResultText = "";
        public string FixAllResultText
        {
            get => _fixAllResultText;
            private set => SetProperty(ref _fixAllResultText, value);
        }

        private bool _isFixing;
        public bool IsFixing
        {
            get => _isFixing;
            private set => SetProperty(ref _isFixing, value);
        }

        public bool CanFixAll => Issues.Any(i => i.Issue.IsSafeForBatchFix) && !IsFixing && !IsScanning;

        public ICommand ScanCommand { get; }
        public ICommand FixIssueCommand { get; }
        public ICommand FixAllCommand { get; }
        public ICommand CancelScanCommand { get; }

        public DiagnosticsViewModel()
            : this(new SystemDiagnosticsEngine(), null, null)
        {
        }

        public DiagnosticsViewModel(
            SystemDiagnosticsEngine engine,
            Func<DiagnosticIssue, Task<DiagnosticFixOutcome>>? fixExecutor,
            Action<string>? navigate)
        {
            _engine = engine;
            _fixExecutor = fixExecutor;
            NavigateAction = navigate;
            _cleanerEngine = new CleanerEngine();
            _securityScanner = new SecurityScanner();
            SummaryText = Loc["Diag_Summary_NotScanned"];

            ScanCommand = new RelayCommand(async _ => await ScanAsync());
            FixIssueCommand = new RelayCommand<DiagnosticIssueItem>(async item => await FixIssueAsync(item));
            FixAllCommand = new RelayCommand(async _ => await FixAllAsync());
            CancelScanCommand = new RelayCommand(_ => _scanCts?.Cancel());
        }

        public async Task<DiagnosticReport?> ScanAsync()
        {
            if (IsScanning) return null;
            _scanCts?.Dispose();
            _scanCts = new CancellationTokenSource();
            IsScanning = true;
            ProgressText = Loc["Diag_Scanning"];
            try
            {
                var report = await _engine.RunAllAsync(_scanCts.Token).ConfigureAwait(false);
                ApplyReport(report);
                return report;
            }
            catch (OperationCanceledException)
            {
                ProgressText = string.Empty;
                return null;
            }
            finally
            {
                IsScanning = false;
                OnPropertyChanged(nameof(CanFixAll));
            }
        }

        internal void ApplyReport(DiagnosticReport report)
        {
            RunOnUI(() =>
            {
                Issues.Clear();
                foreach (var issue in report.Issues)
                    Issues.Add(new DiagnosticIssueItem(issue));
                HasScanned = report.HasScanned;
                ActionCount = report.ActionRecommendedCount;
                WarningCount = report.WarningCount;
                SummaryText = report.SummaryState;
                LastCheckedText = report.CheckedAt.ToString("HH:mm");
                ProgressText = string.Empty;
                CheckErrorsText = report.CheckErrors.Count == 0
                    ? string.Empty
                    : string.Join(Environment.NewLine, report.CheckErrors.Select(e =>
                        string.Format(Loc["Diag_CheckFailed"], e.CheckId)));
                OnPropertyChanged(nameof(CanFixAll));
            });
            ReportUpdated?.Invoke(report);
        }

        public async Task<DiagnosticFixResult?> FixIssueAsync(DiagnosticIssueItem? item)
        {
            if (item == null || IsFixing) return null;
            IsFixing = true;
            try
            {
                var result = await ExecuteFixAsync(item.Issue).ConfigureAwait(false);
                RunOnUI(() => item.FixResult = result.Success ? Loc["Diag_Fix_Success"] : Loc["Diag_Fix_Failed"]);
                // Re-run the diagnosis so the fixed state is reflected immediately.
                await ScanAsync().ConfigureAwait(false);
                return result;
            }
            finally
            {
                IsFixing = false;
                OnPropertyChanged(nameof(CanFixAll));
            }
        }

        /// <summary>
        /// Fixes only <see cref="DiagnosticIssue.IsSafeForBatchFix"/> items,
        /// sequentially, one failure never blocking the rest. Issues sharing
        /// the same fix action (e.g. two gaming issues fixed by one preset
        /// boost) run the fix once and share its result.
        /// </summary>
        public async Task<IReadOnlyList<DiagnosticFixResult>> FixAllAsync()
        {
            var safe = Issues.Where(i => i.Issue.IsSafeForBatchFix).ToList();
            if (safe.Count == 0 || IsFixing)
            {
                FixAllResultText = Loc["Diag_Batch_NoSafe"];
                return Array.Empty<DiagnosticFixResult>();
            }

            IsFixing = true;
            var results = new List<DiagnosticFixResult>();
            try
            {
                var byAction = new Dictionary<string, DiagnosticFixResult>(StringComparer.Ordinal);
                foreach (var item in safe)
                {
                    string actionKey = item.Issue.FixActionId ?? item.Issue.Id;
                    if (byAction.TryGetValue(actionKey, out var shared))
                    {
                        results.Add(new DiagnosticFixResult { IssueId = item.Issue.Id, Success = shared.Success, Message = shared.Message });
                        RunOnUI(() => item.FixResult = shared.Success ? Loc["Diag_Fix_Success"] : Loc["Diag_Fix_Failed"]);
                        continue;
                    }

                    DiagnosticFixResult result;
                    try
                    {
                        var outcome = await ExecuteFixAsync(item.Issue).ConfigureAwait(false);
                        result = new DiagnosticFixResult { IssueId = item.Issue.Id, Success = outcome.Success, Message = outcome.Message };
                    }
                    catch (Exception ex)
                    {
                        result = new DiagnosticFixResult { IssueId = item.Issue.Id, Success = false, Message = ex.Message };
                    }
                    byAction[actionKey] = result;
                    results.Add(result);
                    RunOnUI(() => item.FixResult = result.Success ? Loc["Diag_Fix_Success"] : Loc["Diag_Fix_Failed"]);
                }

                LastFixResults = results;
                int succeeded = results.Count(r => r.Success);
                FixAllResultText = string.Format(Loc["Diag_Batch_Done"], results.Count, succeeded);
            }
            finally
            {
                IsFixing = false;
                OnPropertyChanged(nameof(CanFixAll));
            }

            await ScanAsync().ConfigureAwait(false);
            return results;
        }

        private async Task<DiagnosticFixResult> ExecuteFixAsync(DiagnosticIssue issue)
        {
            try
            {
                var outcome = _fixExecutor != null
                    ? await _fixExecutor(issue).ConfigureAwait(false)
                    : await ExecuteDefaultFixAsync(issue).ConfigureAwait(false);
                return new DiagnosticFixResult { IssueId = issue.Id, Success = outcome.Success, Message = outcome.Message };
            }
            catch (Exception ex)
            {
                return new DiagnosticFixResult { IssueId = issue.Id, Success = false, Message = ex.Message };
            }
        }

        private async Task<DiagnosticFixOutcome> ExecuteDefaultFixAsync(DiagnosticIssue issue)
        {
            switch (issue.FixActionId)
            {
                case "RunOfficialUninstaller":
                {
                    string name = issue.FixTargetIds.FirstOrDefault() ?? "";
                    var modules = await _securityScanner.ScanModulesAsync().ConfigureAwait(false);
                    var module = modules.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (module == null) return new DiagnosticFixOutcome { Success = false, Message = name };
                    return new DiagnosticFixOutcome { Success = _securityScanner.LaunchOfficialUninstaller(module) };
                }
                case "CleanTempFiles":
                    await _cleanerEngine.CleanSelectedAsync(issue.FixTargetIds).ConfigureAwait(false);
                    return new DiagnosticFixOutcome { Success = true };
                case "ApplySafeGamingPreset":
                    if (ApplySafePresetFunc == null) return new DiagnosticFixOutcome { Success = false };
                    return new DiagnosticFixOutcome { Success = await ApplySafePresetFunc().ConfigureAwait(false) };
                case "OpenCleaner":
                case "OpenStartup":
                case "OpenSecurity":
                case "OpenOptimizer":
                    if (issue.TargetView != null) NavigateAction?.Invoke(issue.TargetView);
                    return new DiagnosticFixOutcome { Success = true };
                default:
                    if (issue.TargetView != null)
                    {
                        NavigateAction?.Invoke(issue.TargetView);
                        return new DiagnosticFixOutcome { Success = true };
                    }
                    return new DiagnosticFixOutcome { Success = false };
            }
        }
    }
}
