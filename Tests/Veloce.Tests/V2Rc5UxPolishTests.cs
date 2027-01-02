using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using Veloce.App;
using Veloce.App.Controls;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Management;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests;

public sealed class V2Rc5UxPolishTests
{
    private static readonly XNamespace WpfNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void SettingsView_StickyUnsavedBanner_NoDuplicateSaveButton_AndAccordionNoBitmapCache()
    {
        string root = FindRepoRoot();
        var settingsDoc = XDocument.Load(Path.Combine(root, "Source", "Veloce.App", "Views", "SettingsView.xaml"));
        var grid = Assert.Single(settingsDoc.Root!.Elements(WpfNs + "Grid"));
        var rowDefs = grid.Element(WpfNs + "Grid.RowDefinitions")!.Elements(WpfNs + "RowDefinition").ToList();
        Assert.Equal(2, rowDefs.Count);
        Assert.Equal("Auto", (string?)rowDefs[0].Attribute("Height"));
        Assert.Equal("*", (string?)rowDefs[1].Attribute("Height"));

        var banner = settingsDoc.Descendants(WpfNs + "Border")
            .FirstOrDefault(e => (string?)e.Attribute("AutomationProperties.AutomationId") == "Settings.UnsavedBanner");
        Assert.NotNull(banner);
        Assert.Empty(banner!.Ancestors(WpfNs + "ScrollViewer"));

        var saveBtn = settingsDoc.Descendants(WpfNs + "Button")
            .FirstOrDefault(e => (string?)e.Attribute("AutomationProperties.AutomationId") == "Settings.SaveBtn");
        Assert.NotNull(saveBtn);
        var hideTrigger = saveBtn!.Descendants(WpfNs + "DataTrigger")
            .FirstOrDefault(dt => (string?)dt.Attribute("Binding") == "{Binding HasUnsavedSettings}" && (string?)dt.Attribute("Value") == "True");
        Assert.NotNull(hideTrigger);
        Assert.Contains(hideTrigger!.Elements(WpfNs + "Setter"), s =>
            (string?)s.Attribute("Property") == "Visibility" && (string?)s.Attribute("Value") == "Collapsed");

        string motionSource = File.ReadAllText(Path.Combine(root, "Source", "Veloce.App", "Controls", "Motion.cs"));
        int accStart = motionSource.IndexOf("private static void AnimateAccordion(", StringComparison.Ordinal);
        Assert.True(accStart >= 0);
        int accEnd = motionSource.IndexOf("private static double ResolveMeasureWidth(", accStart, StringComparison.Ordinal);
        Assert.True(accEnd > accStart);
        string accordionBody = motionSource[accStart..accEnd];
        Assert.DoesNotContain("AttachTransientCache", accordionBody, StringComparison.Ordinal);
    }

    [Fact]
    public void ScheduledTasks_SearchFilterSort_AndLanguageSwitch_WorkCorrectly()
    {
        using var isolation = new TestDataIsolation("rc5-tasks-filter-sort");
        var loc = LocalizationManager.Instance;
        string prevLang = loc.CurrentLanguage;
        try
        {
            loc.CurrentLanguage = "ko-KR";
            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
            var tasks = new[]
            {
                new ScheduledTaskInfo(@"\Microsoft\Windows\Defrag\ScheduledDefrag", true, "Task_Ready", false)
                {
                    LastRun = new DateTime(2026, 12, 20, 10, 0, 0),
                    NextRun = new DateTime(2027, 1, 5, 10, 0, 0)
                },
                new ScheduledTaskInfo(@"\Custom\ZebraTask", false, "Task_Disabled", true)
                {
                    LastRun = new DateTime(2026, 12, 25, 10, 0, 0),
                    NextRun = null
                },
                new ScheduledTaskInfo(@"\Custom\AlphaTask", true, "Task_Running", false)
                {
                    LastRun = new DateTime(2027, 1, 1, 12, 0, 0),
                    NextRun = new DateTime(2027, 1, 3, 8, 0, 0)
                }
            };
            vm.SetScheduledTasksForTest(tasks);

            // Default sort: ManageableFirst (non-Microsoft first, then Path ascending)
            var initial = vm.ScheduledTaskRows.ToArray();
            Assert.Equal(3, initial.Length);
            Assert.Equal(@"\Custom\AlphaTask", initial[0].Path);
            Assert.Equal(@"\Custom\ZebraTask", initial[1].Path);
            Assert.Equal(@"\Microsoft\Windows\Defrag\ScheduledDefrag", initial[2].Path);
            Assert.Equal("3 / 3개", vm.ScheduledTasksCountText);

            // Filter: BackedUp
            vm.ScheduledTasksFilter = "BackedUp";
            var backedUp = vm.ScheduledTaskRows.ToArray();
            Assert.Single(backedUp);
            Assert.Equal(@"\Custom\ZebraTask", backedUp[0].Path);

            // Filter: Protected
            vm.ScheduledTasksFilter = "Protected";
            var protectedRows = vm.ScheduledTaskRows.ToArray();
            Assert.Single(protectedRows);
            Assert.True(protectedRows[0].IsProtected);

            // Filter: Enabled + Search that matches nothing
            vm.ScheduledTasksFilter = "Enabled";
            vm.ScheduledTasksSearchQuery = "nonexistent-task";
            Assert.Empty(vm.ScheduledTaskRows);
            Assert.True(vm.IsScheduledTasksFilteredEmpty);

            // Clear search & verify sort orders
            vm.ScheduledTasksSearchQuery = "";
            vm.ScheduledTasksFilter = "All";
            vm.ScheduledTasksSortOrder = "PathDesc";
            Assert.Equal(@"\Microsoft\Windows\Defrag\ScheduledDefrag", vm.ScheduledTaskRows.First().Path);

            vm.ScheduledTasksSortOrder = "LastRunDesc";
            Assert.Equal(@"\Custom\AlphaTask", vm.ScheduledTaskRows.First().Path);

            vm.ScheduledTasksSortOrder = "NextRunAsc";
            Assert.Equal(@"\Custom\AlphaTask", vm.ScheduledTaskRows.First().Path);
            Assert.Equal(@"\Custom\ZebraTask", vm.ScheduledTaskRows.Last().Path);

            // Switch language and verify localized search & sort labels update
            vm.SwitchLanguage("en-US");
            Assert.Equal("3 of 3", vm.ScheduledTasksCountText);
            Assert.Contains(vm.ScheduledTasksSortOptions, o => o.Key == "ManageableFirst" && o.Label == "Manageable First");
            vm.ScheduledTasksSearchQuery = "Running";
            var running = vm.ScheduledTaskRows.ToArray();
            Assert.Single(running);
            Assert.Equal(@"\Custom\AlphaTask", running[0].Path);
        }
        finally
        {
            loc.CurrentLanguage = prevLang;
        }
    }

    [Fact]
    public async Task NetworkDns_RemovedFromUiAndDefaultEngine_PreservesLegacySnapshotRestoreAndPresetCompat()
    {
        string root = FindRepoRoot();
        var optViewDoc = XDocument.Load(Path.Combine(root, "Source", "Veloce.App", "Views", "OptimizerView.xaml"));
        Assert.DoesNotContain(optViewDoc.Descendants(), el => (string?)el.Attribute("CommandParameter") == "Network");
        Assert.DoesNotContain(optViewDoc.ToString(), "AvailableDnsPresets", StringComparison.Ordinal);

        using var isolation = new TestDataIsolation("rc5-dns-removal");
        var snapshots = new SnapshotEngine(isolation.SnapshotsDirectory);
        var engine = new BoostEngine(snapshots);
        Assert.DoesNotContain(engine.Optimizers, o => string.Equals(o.Id, "NetworkDns", StringComparison.OrdinalIgnoreCase));
        Assert.False(BoostPolicy.IsOptimizerEnabledInConfig("NetworkDns", new AppConfig { EnableNetworkDnsOptimization = true }));

        // Verify legacy NetworkDns snapshot is still routed through LegacyRestoreOptimizers
        var legacySnap = snapshots.CreateSnapshot("LegacyDnsTest", "legacy", PerformanceProfileType.Gaming);
        legacySnap.Items.Add(new SnapshotItem
        {
            Category = "NetworkDns",
            TargetName = Guid.NewGuid().ToString("D"),
            BeforeValue = "not-valid-json",
            TargetValue = "Cloudflare",
            AfterActualValue = "Cloudflare",
            IsMutated = true,
            IsRestorable = true
        });
        snapshots.SaveSnapshot(legacySnap);
        var restoreResult = await engine.RestoreWithResultAsync(legacySnap);
        Assert.False(restoreResult.SettingsRestored);
        Assert.Equal(OptimizerStatus.Failed, legacySnap.Items[0].RestoreStatus);
        Assert.False(string.IsNullOrWhiteSpace(legacySnap.Items[0].RestoreError));
    }

    [Fact]
    public async Task MainWindow_OverlaySidebar_FixedRailWidth_ZeroContentReflow_AndBackdropClose()
    {
        await WpfTestHost.RunAsync(() =>
        {
            using var isolation = new TestDataIsolation("rc5-overlay-sidebar");
            string prevMotion = Motion.Settings.Mode;
            MainWindow? window = null;
            MainViewModel? vm = null;
            try
            {
                Motion.Settings.SetMode("Off");
                vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
                window = new MainWindow(vm);
                window.Show();
                window.UpdateLayout();

                var railCol = Assert.IsType<ColumnDefinition>(window.FindName("SidebarColumn"));
                var shell = Assert.IsType<Border>(window.FindName("SidebarShell"));
                var backdrop = Assert.IsType<Border>(window.FindName("SidebarOverlayBackdrop"));
                var edge = Assert.IsType<TranslateTransform>(window.FindName("SidebarEdgeTranslate"));
                var toggle = Assert.IsType<Button>(window.FindName("SidebarToggleButton"));

                Assert.True(window.IsSidebarCollapsed);
                Assert.Equal(60.0, railCol.Width.Value);
                Assert.Equal(60.0, shell.Width);
                Assert.Equal(59.0, edge.X);
                Assert.Equal(Visibility.Collapsed, backdrop.Visibility);

                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(window.IsSidebarCollapsed);
                Assert.Equal(60.0, railCol.Width.Value);
                Assert.Equal(232.0, shell.Width);
                Assert.Equal(231.0, edge.X);
                Assert.Equal(Visibility.Visible, backdrop.Visibility);

                var mouseDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonDownEvent
                };
                backdrop.RaiseEvent(mouseDown);
                Assert.True(window.IsSidebarCollapsed);
                Assert.Equal(60.0, shell.Width);
                Assert.Equal(Visibility.Collapsed, backdrop.Visibility);
            }
            finally
            {
                window?.Close();
                vm?.Dispose();
                Motion.Settings.SetMode(prevMotion);
            }
        });
    }

    [Fact]
    public void OptimizationFailureMessages_LocalizeDynamically_AcrossLanguageSwitches()
    {
        using var isolation = new TestDataIsolation("rc5-opt-i18n");
        var loc = LocalizationManager.Instance;
        string prevLang = loc.CurrentLanguage;
        try
        {
            loc.CurrentLanguage = "ko-KR";
            var res = new OptimizationResult
            {
                Status = OptimizerStatus.Failed,
                MessageKey = "Opt_Fail_TimerNtStatus",
                Message = "NtSetTimerResolution failed with NTSTATUS 0xC0000001",
                MessageArgs = ["0xC0000001"]
            };
            Assert.Contains("0xC0000001", res.MessageDisplay);
            Assert.Contains("실패", res.MessageDisplay);
            Assert.Equal("실패", res.StatusDisplay);

            string koBrokerErr = OptimizationMessageLocalizer.Localize("The elevated broker exited (5) without writing a result.");
            Assert.Contains("코드 5", koBrokerErr);

            var item = new SnapshotItem { RestoreError = "The setting changed outside Veloce. Review the conflict before restoring it." };
            Assert.Contains("외부에서 설정이 변경", item.RestoreErrorDisplay);

            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
            vm.ShowLocalizedError("Opt_Title", loc["Opt_Title"], "Session_ApplyFailed", loc["Session_ApplyFailed"],
                "Opt_Fail_PowerPlanApply", "Failed to set power scheme");
            Assert.Equal("최적화 적용 실패", vm.ErrorSummary);
            Assert.Contains("전원 계획", vm.ErrorDetails);

            vm.SwitchLanguage("en-US");
            Assert.Equal("Optimization failed", vm.ErrorSummary);
            Assert.Equal("Failed to set power scheme", vm.ErrorDetails);
            Assert.Equal("Failed", res.StatusDisplay);
            Assert.Equal("NtSetTimerResolution failed with NTSTATUS 0xC0000001", res.MessageDisplay);
            Assert.Equal("The setting changed outside Veloce. Review the conflict before restoring it.", item.RestoreErrorDisplay);
        }
        finally
        {
            loc.CurrentLanguage = prevLang;
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Veloce.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate Veloce.sln.");
    }
}
