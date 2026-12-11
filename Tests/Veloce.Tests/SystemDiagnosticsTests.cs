using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.App.ViewModels;
using Veloce.Cleaner;
using Veloce.Core.Localization;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>
    /// Pure-logic tests for the Task 2 diagnostics: check isolation,
    /// cancellation, severity ordering, threshold boundaries (15% / 20 GB /
    /// 1 GB / 10 startup items) and batch-fix filtering. No Windows-only
    /// calls are made: every external source is injected through the
    /// engine's internal delegate constructor.
    /// </summary>
    public class SystemDiagnosticsTests
    {
        private const long Gb = 1024L * 1024L * 1024L;

        private static SystemDiagnosticsEngine HealthyEngine(
            Func<CancellationToken, Task<List<DetectedSecurityModule>>>? security = null,
            Func<CancellationToken, Task<List<CleanerCategoryResult>>>? cleaner = null,
            Func<CancellationToken, Task<List<StartupItem>>>? startup = null,
            Func<CancellationToken, Task<DiskFreeInfo>>? disk = null,
            Func<CancellationToken, Task<GamingOptimizationState>>? gaming = null) =>
            new(
                security ?? (_ => Task.FromResult(new List<DetectedSecurityModule>())),
                cleaner ?? (_ => Task.FromResult(new List<CleanerCategoryResult>())),
                startup ?? (_ => Task.FromResult(Enumerable.Range(0, 3)
                    .Select(i => new StartupItem { Name = "App" + i, IsEnabled = true }).ToList())),
                disk ?? (_ => Task.FromResult(new DiskFreeInfo(50, 100, 50, "C:\\"))),
                gaming ?? (_ => Task.FromResult(new GamingOptimizationState
                {
                    IsPowerPlanOptimal = true,
                    PowerPlanName = "High performance",
                    IsGameModeOn = true,
                    IsHagsSupported = false
                })));

        private static CleanerCategoryResult TempResult(long bytes, bool selected = true, bool explicitSelection = false) =>
            new() { CategoryName = "Temp" + bytes, BytesTotal = bytes, IsSelected = selected, RequiresExplicitSelection = explicitSelection };

        [Fact]
        public async Task HealthySystem_ReportsFiveOkIssues()
        {
            var report = await HealthyEngine().RunAllAsync();

            Assert.True(report.HasScanned);
            Assert.False(report.IsCancelled);
            Assert.Empty(report.CheckErrors);
            Assert.Equal(5, report.Issues.Count);
            Assert.Equal(5, report.OkCount);
            Assert.Equal(0, report.WarningCount);
            Assert.Equal(0, report.ActionRecommendedCount);
            Assert.Equal("Diag_Summary_Ok", report.SummaryStateKey);
        }

        [Fact]
        public async Task Issues_AreSorted_ActionRecommended_Then_Warning_Then_Ok()
        {
            var engine = HealthyEngine(
                security: _ => Task.FromResult(new List<DetectedSecurityModule>
                    { new() { Name = "AhnLab Safe Transaction", IsRunning = true } }),
                cleaner: _ => Task.FromResult(new List<CleanerCategoryResult> { TempResult(2 * Gb) }),
                disk: _ => Task.FromResult(new DiskFreeInfo(4, 100, 4, "C:\\")));
            var report = await engine.RunAllAsync();

            Assert.Equal(DiagnosticSeverity.ActionRecommended, report.Issues[0].Severity);
            Assert.Equal(DiagnosticSeverity.ActionRecommended, report.Issues[1].Severity);
            Assert.Equal(DiagnosticSeverity.Warning, report.Issues[2].Severity);
            Assert.Equal(DiagnosticSeverity.Ok, report.Issues[^1].Severity);
            Assert.Equal(2, report.ActionRecommendedCount);
            Assert.Equal(1, report.WarningCount);
        }

        [Theory]
        [InlineData(14.9, 100, DiagnosticSeverity.Warning)]
        [InlineData(15.0, 100, DiagnosticSeverity.Ok)] // exactly 15% is not "below 15%"
        [InlineData(50.0, 19.9, DiagnosticSeverity.Warning)] // below 20 GB
        [InlineData(50.0, 20.0, DiagnosticSeverity.Ok)] // exactly 20 GB is not "below 20 GB"
        [InlineData(4.9, 100, DiagnosticSeverity.ActionRecommended)]
        [InlineData(50.0, 4.9, DiagnosticSeverity.ActionRecommended)]
        [InlineData(5.0, 100, DiagnosticSeverity.Warning)] // exactly 5% is critical-boundary-exclusive
        public async Task DiskFree_BoundaryValues(double freePercent, double freeGb, DiagnosticSeverity expected)
        {
            var engine = HealthyEngine(disk: _ => Task.FromResult(new DiskFreeInfo(freeGb, 100, freePercent, "C:\\")));
            var report = await engine.RunAllAsync();

            var diskIssue = report.Issues.Single(i => i.Category == DiagnosticCategory.Storage);
            Assert.Equal(expected, diskIssue.Severity);
            if (expected != DiagnosticSeverity.Ok)
            {
                Assert.Equal("Diag_Disk_Title", diskIssue.TitleKey);
                Assert.Equal("Cleaner", diskIssue.TargetView);
            }
        }

        [Theory]
        [InlineData(Gb - 1, DiagnosticSeverity.Ok)]
        [InlineData(Gb, DiagnosticSeverity.Warning)] // exactly 1 GB counts as accumulated
        [InlineData(2 * Gb, DiagnosticSeverity.Warning)]
        public async Task TempFiles_Threshold_IsOneGb(long bytes, DiagnosticSeverity expected)
        {
            var engine = HealthyEngine(cleaner: _ => Task.FromResult(new List<CleanerCategoryResult> { TempResult(bytes) }));
            var report = await engine.RunAllAsync();

            var issue = report.Issues.Single(i => i.Category == DiagnosticCategory.TempFiles);
            Assert.Equal(expected, issue.Severity);
            if (expected == DiagnosticSeverity.Warning)
            {
                Assert.True(issue.IsSafeForBatchFix);
                Assert.Equal("CleanTempFiles", issue.FixActionId);
            }
        }

        [Fact]
        public async Task TempFiles_ExcludesExplicitSelectionAndUnselectedModules()
        {
            // 10 GB in the Recycle Bin (explicit selection) and 10 GB in an
            // unselected module must not count toward the 1 GB threshold.
            var engine = HealthyEngine(cleaner: _ => Task.FromResult(new List<CleanerCategoryResult>
            {
                new() { CategoryName = "RecycleBin", BytesTotal = 10 * Gb, IsSelected = true, RequiresExplicitSelection = true },
                new() { CategoryName = "Shader", BytesTotal = 10 * Gb, IsSelected = false },
                TempResult(100)
            }));
            var report = await engine.RunAllAsync();

            var issue = report.Issues.Single(i => i.Category == DiagnosticCategory.TempFiles);
            Assert.Equal(DiagnosticSeverity.Ok, issue.Severity);
        }

        [Theory]
        [InlineData(10, DiagnosticSeverity.Ok)] // exactly 10 is not "over 10"
        [InlineData(11, DiagnosticSeverity.Warning)]
        public async Task Startup_Threshold_IsTenEnabledItems(int enabledCount, DiagnosticSeverity expected)
        {
            var engine = HealthyEngine(startup: _ => Task.FromResult(Enumerable.Range(0, enabledCount)
                .Select(i => new StartupItem { Name = "App" + i, IsEnabled = true }).ToList()));
            var report = await engine.RunAllAsync();

            var issue = report.Issues.Single(i => i.Category == DiagnosticCategory.Startup);
            Assert.Equal(expected, issue.Severity);
            Assert.Equal(SystemDiagnosticsEngine.StartupItemWarningThreshold, 10);
        }

        [Fact]
        public async Task OneFailingCheck_DoesNotAbortOtherChecks()
        {
            var engine = HealthyEngine(
                security: _ => throw new InvalidOperationException("scanner broke"));
            var report = await engine.RunAllAsync();

            Assert.True(report.HasScanned);
            Assert.Single(report.CheckErrors);
            Assert.Equal(SystemDiagnosticsEngine.CheckSecurity, report.CheckErrors[0].CheckId);
            // The other four checks still produced their Ok issues.
            Assert.Equal(4, report.OkCount);
            Assert.DoesNotContain(report.Issues, i => i.Category == DiagnosticCategory.Security);
        }

        [Fact]
        public async Task CancelledScan_IsNotAnError()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var engine = HealthyEngine(
                security: async ct => { await Task.Delay(5000, ct); return new List<DetectedSecurityModule>(); });
            var report = await engine.RunAllAsync(cts.Token);

            Assert.True(report.IsCancelled);
            Assert.Empty(report.CheckErrors);
        }

        [Fact]
        public async Task DuplicateRun_ReturnsSameInFlightTask()
        {
            var gate = new TaskCompletionSource<List<DetectedSecurityModule>>();
            var engine = HealthyEngine(security: _ => gate.Task);
            var first = engine.RunAllAsync();
            Assert.True(engine.IsScanning);
            var second = engine.RunAllAsync();

            Assert.Same(first, second);
            gate.SetResult(new List<DetectedSecurityModule>());
            await first;
            Assert.False(engine.IsScanning);
        }

        [Fact]
        public async Task Security_RunningModule_IsActionRecommended_AndNeverBatchSafe()
        {
            var engine = HealthyEngine(security: _ => Task.FromResult(new List<DetectedSecurityModule>
                { new() { Name = "Veraport", IsRunning = true } }));
            var report = await engine.RunAllAsync();

            var issue = report.Issues.Single(i => i.Category == DiagnosticCategory.Security);
            Assert.Equal(DiagnosticSeverity.ActionRecommended, issue.Severity);
            Assert.Equal("RunOfficialUninstaller", issue.FixActionId);
            Assert.True(issue.CanAutoFix);
            Assert.False(issue.IsSafeForBatchFix);
        }

        [Fact]
        public async Task Security_DetectedButNotRunning_IsNotAnIssue()
        {
            var engine = HealthyEngine(security: _ => Task.FromResult(new List<DetectedSecurityModule>
                { new() { Name = "Veraport", IsRunning = false } }));
            var report = await engine.RunAllAsync();

            Assert.Equal(DiagnosticSeverity.Ok, report.Issues.Single(i => i.Category == DiagnosticCategory.Security).Severity);
        }

        [Fact]
        public async Task Gaming_CoreParking_IsDetectionOnly_NeverAFixTarget()
        {
            var engine = HealthyEngine(gaming: _ => Task.FromResult(new GamingOptimizationState
            {
                IsPowerPlanOptimal = true,
                IsGameModeOn = true,
                IsHagsSupported = false,
                CoreParkingKnown = true,
                CoreParkingMinCoresPercent = 50
            }));
            var report = await engine.RunAllAsync();

            var issue = report.Issues.Single(i => i.Id == "Gaming_CoreParking");
            Assert.Equal(DiagnosticSeverity.Warning, issue.Severity);
            Assert.Null(issue.FixActionId);
            Assert.False(issue.CanAutoFix);
            Assert.False(issue.IsSafeForBatchFix);
        }

        [Fact]
        public async Task Gaming_PowerPlanAndGameMode_AreBatchSafe_WithinSafePreset()
        {
            var engine = HealthyEngine(gaming: _ => Task.FromResult(new GamingOptimizationState
            {
                IsPowerPlanOptimal = false,
                PowerPlanName = "Balanced",
                IsGameModeOn = false,
                IsHagsSupported = false
            }));
            var report = await engine.RunAllAsync();

            var gaming = report.Issues.Where(i => i.Category == DiagnosticCategory.GamingOptimization).ToList();
            Assert.Equal(2, gaming.Count);
            Assert.All(gaming, i =>
            {
                Assert.True(i.IsSafeForBatchFix);
                Assert.Equal("ApplySafeGamingPreset", i.FixActionId);
                Assert.DoesNotContain("CoreParking", i.FixTargetIds);
            });
        }

        [Fact]
        public async Task FixAll_OnlyRunsBatchSafeFixes_AndDeduplicatesSharedPresetFix()
        {
            var engine = HealthyEngine(
                security: _ => Task.FromResult(new List<DetectedSecurityModule>
                    { new() { Name = "Veraport", IsRunning = true } }),
                cleaner: _ => Task.FromResult(new List<CleanerCategoryResult> { TempResult(2 * Gb) }),
                startup: _ => Task.FromResult(Enumerable.Range(0, 11)
                    .Select(i => new StartupItem { Name = "App" + i, IsEnabled = true }).ToList()),
                gaming: _ => Task.FromResult(new GamingOptimizationState
                {
                    IsPowerPlanOptimal = false,
                    PowerPlanName = "Balanced",
                    IsGameModeOn = false,
                    IsHagsSupported = false
                }));

            var fixedActions = new List<string>();
            var vm = new DiagnosticsViewModel(engine,
                issue =>
                {
                    fixedActions.Add(issue.FixActionId ?? "");
                    return Task.FromResult(new DiagnosticFixOutcome { Success = true });
                },
                navigate: _ => { });

            await vm.ScanAsync();
            Assert.Equal(5, vm.ActionCount + vm.WarningCount); // security action(1) + temp/startup/gaming warnings(4)
            var results = await vm.FixAllAsync();

            // Only temp files + the shared preset fix ran (gaming's two issues
            // share one ApplySafeGamingPreset execution).
            Assert.Equal(new[] { "ApplySafeGamingPreset", "CleanTempFiles" }, fixedActions.OrderBy(a => a).ToArray());
            Assert.Equal(3, results.Count); // temp + 2 gaming issues sharing one execution
            Assert.All(results, r => Assert.True(r.Success));
        }

        [Fact]
        public async Task FixAll_WithNoSafeItems_ReportsNothingToFix()
        {
            var vm = new DiagnosticsViewModel(HealthyEngine(),
                _ => Task.FromResult(new DiagnosticFixOutcome { Success = true }),
                navigate: _ => { });
            await vm.ScanAsync();

            var results = await vm.FixAllAsync();
            Assert.Empty(results);
            // FixAllResultText holds the localized message, not the resource key.
            Assert.Equal(LocalizationManager.Instance["Diag_Batch_NoSafe"], vm.FixAllResultText);
        }
    }
}
