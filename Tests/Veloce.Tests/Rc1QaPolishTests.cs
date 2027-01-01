using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Veloce.App;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Snapshot;
using Veloce.Core.SystemInfo;
using Veloce.Core.Updates;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests;

public sealed class Rc1QaPolishTests
{
    [Fact]
    public void WindowsVersionInfo_ReleaseLabel_PrefersRegistryDisplayVersionAndSupports26H2()
    {
        using (WindowsVersionInfo.OverrideForTesting(26300, displayVersion: "26H2"))
        {
            Assert.True(WindowsVersionInfo.IsWindows11_26H2OrLater);
            Assert.Equal("Windows 11 26H2", WindowsVersionInfo.ReleaseLabel);
        }

        using (WindowsVersionInfo.OverrideForTesting(26300, displayVersion: ""))
            Assert.Equal("Windows 11 26H2", WindowsVersionInfo.ReleaseLabel);

        using (WindowsVersionInfo.OverrideForTesting(26200, displayVersion: ""))
            Assert.Equal("Windows 11 25H2", WindowsVersionInfo.ReleaseLabel);

        using (WindowsVersionInfo.OverrideForTesting(26100, displayVersion: "24H2"))
            Assert.Equal("Windows 11 24H2", WindowsVersionInfo.ReleaseLabel);

        using (WindowsVersionInfo.OverrideForTesting(19045, displayVersion: "22H2"))
            Assert.Equal("Windows 10 22H2", WindowsVersionInfo.ReleaseLabel);

        using (WindowsVersionInfo.OverrideForTesting(26400, displayVersion: " 27H2 "))
            Assert.Equal("Windows 11 27H2", WindowsVersionInfo.ReleaseLabel);
    }

    [Fact]
    public void CaptureTargetAndExperimentPowerPlan_ToString_ReturnsHumanReadableLabel()
    {
        var target = new MainViewModel.CaptureTarget("session-123", "SANABI · SNB.exe");
        var plan = new MainViewModel.ExperimentPowerPlan(Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), "High Performance");

        Assert.Equal("SANABI · SNB.exe", target.ToString());
        Assert.DoesNotContain("CaptureTarget {", target.ToString(), StringComparison.Ordinal);
        Assert.Equal("High Performance", plan.ToString());
        Assert.DoesNotContain("ExperimentPowerPlan {", plan.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindow_ComputeMaximizedBounds_RespectsWorkAreaAndAutoHideTaskbar()
    {
        // Bottom taskbar (48px)
        var bottom = MainWindow.ComputeMaximizedBounds(0, 0, 1920, 1080, 0, 0, 1920, 1032, autoHideTaskbar: false);
        Assert.Equal((0, 0, 1920, 1032), bottom);

        // Top taskbar (40px)
        var top = MainWindow.ComputeMaximizedBounds(0, 0, 1920, 1080, 0, 40, 1920, 1080, autoHideTaskbar: false);
        Assert.Equal((0, 40, 1920, 1040), top);

        // Left taskbar (64px)
        var left = MainWindow.ComputeMaximizedBounds(0, 0, 1920, 1080, 64, 0, 1920, 1080, autoHideTaskbar: false);
        Assert.Equal((64, 0, 1856, 1080), left);

        // Secondary monitor with negative coordinates and bottom taskbar
        var secondary = MainWindow.ComputeMaximizedBounds(-1920, 0, 0, 1080, -1920, 0, 0, 1032, autoHideTaskbar: false);
        Assert.Equal((0, 0, 1920, 1032), secondary);

        // Auto-hide taskbar covering entire monitor reserves 1px so taskbar can still trigger
        var autoHide = MainWindow.ComputeMaximizedBounds(0, 0, 1920, 1080, 0, 0, 1920, 1080, autoHideTaskbar: true);
        Assert.Equal((0, 0, 1920, 1079), autoHide);
    }

    [Fact]
    public async Task MainWindow_MaximizedState_FitsWithinWorkAreaAndKeepsBottomStatusCardVisible()
    {
        await WpfTestHost.RunAsync(() =>
        {
            using var isolation = new TestDataIsolation("rc1-qa-maximize");
            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
            var mainWindow = new MainWindow(vm);
            try
            {
                mainWindow.Show();
                mainWindow.WindowState = WindowState.Maximized;
                mainWindow.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                mainWindow.UpdateLayout();

                var workArea = SystemParameters.WorkArea;
                Assert.True(mainWindow.ActualHeight <= workArea.Height + 2,
                    $"Expected maximized height ({mainWindow.ActualHeight:F1}) <= WorkArea.Height ({workArea.Height:F1}) + 2.");

                var statusCard = Assert.IsType<Border>(mainWindow.FindName("SidebarStatusCard"));
                var bottomPoint = statusCard.TranslatePoint(new Point(0, statusCard.ActualHeight), mainWindow);
                Assert.True(bottomPoint.Y <= mainWindow.ActualHeight + 0.5,
                    $"Expected SidebarStatusCard bottom ({bottomPoint.Y:F1}) <= MainWindow.ActualHeight ({mainWindow.ActualHeight:F1}).");
            }
            finally
            {
                mainWindow.Close();
            }
        });
    }

    [Fact]
    public async Task PerformanceView_FrameMetrics_RendersAtomicNonWrappingItems()
    {
        await WpfTestHost.RunAsync(() =>
        {
            using var isolation = new TestDataIsolation("rc1-qa-metrics");
            var loc = LocalizationManager.Instance;
            string prevLang = loc.CurrentLanguage;
            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
            var mainWindow = new MainWindow(vm);
            try
            {
                loc.CurrentLanguage = "ko-KR";
                var stats = new FrameStatistics(
                    Count: 1781,
                    AverageFps: 59.43,
                    OnePercentLow: 48.82,
                    PointOnePercentLow: 44.38,
                    P95Ms: 18.12,
                    P99Ms: 19.23,
                    P999Ms: 21.94,
                    LongFrameThresholdMs: 33.333,
                    LongFrameTimes: []);
                vm.SetFrameStatisticsForTesting(stats);

                Assert.True(vm.HasFrameStatistics);
                Assert.Contains("긴 프레임 0개", vm.SecondaryFrameMetrics);
                Assert.Equal(3, vm.PrimaryFrameMetrics.Count);
                Assert.Equal(4, vm.SecondaryFrameMetrics.Count);

                mainWindow.Show();
                vm.CurrentView = "Performance";
                mainWindow.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                mainWindow.UpdateLayout();

                var allMetricValues = vm.PrimaryFrameMetrics.Concat(vm.SecondaryFrameMetrics).ToHashSet(StringComparer.Ordinal);
                var matchedTextBlocks = Descendants(mainWindow)
                    .OfType<TextBlock>()
                    .Where(tb => allMetricValues.Contains(tb.Text))
                    .ToArray();

                Assert.Equal(allMetricValues.Count, matchedTextBlocks.Length);
                Assert.All(matchedTextBlocks, tb => Assert.Equal(TextWrapping.NoWrap, tb.TextWrapping));
            }
            finally
            {
                mainWindow.Close();
                loc.CurrentLanguage = prevLang;
            }
        });
    }

    [Fact]
    public async Task MainViewModel_CheckForUpdates_ManualCheck_UpdatesStatusAndWritesLogs()
    {
        using var isolation = new TestDataIsolation("rc1-qa-updates");
        var loc = LocalizationManager.Instance;
        string prevLang = loc.CurrentLanguage;
        MainViewModel? vm = null;
        MainWindow? mainWindow = null;
        try
        {
            await WpfTestHost.RunAsync(() =>
            {
                loc.CurrentLanguage = "ko-KR";
                vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
                mainWindow = new MainWindow(vm);
                mainWindow.Show();
                vm.CurrentView = "Settings";
                mainWindow.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                mainWindow.UpdateLayout();

                var statusEl = Descendants(mainWindow)
                    .OfType<FrameworkElement>()
                    .FirstOrDefault(fe => AutomationProperties.GetAutomationId(fe) == "Settings.UpdateStatus");
                Assert.NotNull(statusEl);
            });

            vm!.UpdateCheckerOverride = (_, _) => Task.FromResult(new UpdateCheckOutcome(UpdateCheckStatus.UpToDate));
            await vm.CheckForUpdatesAsync(userInitiated: true);
            Assert.True(vm.HasUpdateStatusMessage);
            Assert.Equal(string.Format(loc["Update_UpToDate"], vm.VersionDisplay), vm.UpdateStatusMessage);

            vm.UpdateCheckerOverride = (_, _) => Task.FromResult(new UpdateCheckOutcome(
                UpdateCheckStatus.UpdateAvailable,
                new UpdateCheckResult(vm.VersionDisplay, "v2.0.0-rc.2", "https://github.com/GameHaff/veloce/releases/tag/v2.0.0-rc.2", IsPrerelease: true)));
            await vm.CheckForUpdatesAsync(userInitiated: true);
            Assert.True(vm.HasUpdateAvailable);
            Assert.Contains("v2.0.0-rc.2", vm.UpdateStatusMessage, StringComparison.Ordinal);

            vm.UpdateCheckerOverride = (_, _) => Task.FromResult(new UpdateCheckOutcome(UpdateCheckStatus.Failed));
            await vm.CheckForUpdatesAsync(userInitiated: true);
            Assert.True(vm.HasUpdateStatusMessage);
            Assert.Equal(loc["Update_CheckFailed"], vm.UpdateStatusMessage);

            Logger.Flush(TimeSpan.FromSeconds(2));
            string logsDir = Path.Combine(isolation.RootDirectory, "Logs");
            Assert.True(Directory.Exists(logsDir));
            var logFiles = Directory.GetFiles(logsDir, "veloce_*.log");
            Assert.NotEmpty(logFiles);
            string logContent = string.Join(Environment.NewLine, logFiles.Select(File.ReadAllText));
            Assert.Contains("[Updates]", logContent, StringComparison.Ordinal);
            Assert.Contains("Checking for updates", logContent, StringComparison.Ordinal);
            Assert.Contains("up to date", logContent, StringComparison.Ordinal);
            Assert.Contains("Update available: v2.0.0-rc.2", logContent, StringComparison.Ordinal);
            Assert.Contains("Manual update check failed", logContent, StringComparison.Ordinal);
        }
        finally
        {
            await WpfTestHost.RunAsync(() =>
            {
                mainWindow?.Close();
                vm?.Dispose();
                loc.CurrentLanguage = prevLang;
            });
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child))
                yield return d;
        }
    }
}
