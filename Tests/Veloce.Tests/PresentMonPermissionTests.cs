using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Veloce.App;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Snapshot;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests;

public sealed class PresentMonPermissionTests
{
    [Fact]
    public void CreateExitFailureException_ClassifiesExitCode6AndAccessDeniedAsPermissionException()
    {
        var exit6Empty = Assert.IsType<PresentMonPermissionException>(
            PresentMonCapture.CreateExitFailureException(6, string.Empty));
        Assert.Equal(6, exit6Empty.ExitCode);
        Assert.Contains("code 6", exit6Empty.Message, StringComparison.OrdinalIgnoreCase);

        var exit6Stderr = Assert.IsType<PresentMonPermissionException>(
            PresentMonCapture.CreateExitFailureException(6, "error: failed to start trace session (access denied)."));
        Assert.Equal(6, exit6Stderr.ExitCode);
        Assert.Contains("access denied", exit6Stderr.Message, StringComparison.OrdinalIgnoreCase);

        var hresultDenied = Assert.IsType<PresentMonPermissionException>(
            PresentMonCapture.CreateExitFailureException(1, "ETW open failed: 0x80070005"));
        Assert.Equal(1, hresultDenied.ExitCode);

        var groupHint = Assert.IsType<PresentMonPermissionException>(
            PresentMonCapture.CreateExitFailureException(1, "Requires Performance Log Users group."));
        Assert.Equal(1, groupHint.ExitCode);

        var invalidArg = PresentMonCapture.CreateExitFailureException(1, "Invalid argument");
        Assert.IsType<InvalidOperationException>(invalidArg);
        Assert.IsNotType<PresentMonPermissionException>(invalidArg);

        var genericExit2 = PresentMonCapture.CreateExitFailureException(2, string.Empty);
        Assert.IsType<InvalidOperationException>(genericExit2);
        Assert.IsNotType<PresentMonPermissionException>(genericExit2);
    }

    [Fact]
    public void PerformanceLogUsersSetupCommand_UsesLocaleIndependentWellKnownSid()
    {
        Assert.Contains("S-1-5-32-559", PresentMonCapture.PerformanceLogUsersSetupCommand, StringComparison.Ordinal);
        Assert.Contains("$env:USERNAME", PresentMonCapture.PerformanceLogUsersSetupCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void MainViewModel_PermissionGuidanceVisibility_FollowsPermissionAndArchitectureFlags()
    {
        using var isolation = new TestDataIsolation("pm-perm-visibility");
        using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);

        using (PresentMonCapture.OverrideArchitectureSupportForTesting(true))
        {
            using (MainViewModel.OverridePresentMonPermissionForTesting(true))
            {
                Assert.True(vm.HasPresentMonCapturePermission);
                Assert.False(vm.NeedsPresentMonPermissionGuidance);
            }

            using (MainViewModel.OverridePresentMonPermissionForTesting(false))
            {
                Assert.False(vm.HasPresentMonCapturePermission);
                Assert.True(vm.NeedsPresentMonPermissionGuidance);
            }
        }

        using (PresentMonCapture.OverrideArchitectureSupportForTesting(false))
        using (MainViewModel.OverridePresentMonPermissionForTesting(false))
        {
            Assert.False(vm.HasPresentMonCapturePermission);
            Assert.False(vm.NeedsPresentMonPermissionGuidance);
        }
    }

    [Fact]
    public async Task MainViewModel_HandlePresentMonPermissionDenied_ShowsLocalizedStatusBannerAndNotifiesOnHotkey()
    {
        await WpfTestHost.RunAsync(() =>
        {
            using var isolation = new TestDataIsolation("pm-perm-denied");
            var loc = LocalizationManager.Instance;
            string prevLang = loc.CurrentLanguage;
            bool prevNotify = ConfigurationManager.Current.EnableNotifications;
            var notifications = new List<(string Title, string Body)>();

            try
            {
                ConfigurationManager.Current.EnableNotifications = true;
                using var archScope = PresentMonCapture.OverrideArchitectureSupportForTesting(true);
                using var permScope = MainViewModel.OverridePresentMonPermissionForTesting(true);
                using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
                vm.NotifyUserAction = (title, body) => notifications.Add((title, body));

                Assert.True(vm.HasPresentMonCapturePermission);
                Assert.False(vm.NeedsPresentMonPermissionGuidance);

                var rawEx = new PresentMonPermissionException(6, "RAW_PRESENTMON_STDERR_ACCESS_DENIED");
                vm.HandlePresentMonPermissionDenied(rawEx, triggeredByHotkey: false, triggeredByAuto: false);

                Assert.False(vm.HasPresentMonCapturePermission);
                Assert.True(vm.NeedsPresentMonPermissionGuidance);
                Assert.Empty(notifications);

                loc.CurrentLanguage = "ko-KR";
                Assert.Equal(loc["Perf_PermissionRequired"], vm.CaptureStatus);
                Assert.DoesNotContain("RAW_PRESENTMON_STDERR_ACCESS_DENIED", vm.CaptureStatus, StringComparison.Ordinal);

                loc.CurrentLanguage = "en-US";
                Assert.Equal(loc["Perf_PermissionRequired"], vm.CaptureStatus);
                Assert.DoesNotContain("RAW_PRESENTMON_STDERR_ACCESS_DENIED", vm.CaptureStatus, StringComparison.Ordinal);

                vm.HandlePresentMonPermissionDenied(rawEx, triggeredByHotkey: true, triggeredByAuto: false);
                var toast = Assert.Single(notifications);
                Assert.Equal("Veloce", toast.Title);
                Assert.Equal(loc["Perf_PermissionNotify"], toast.Body);
            }
            finally
            {
                ConfigurationManager.Current.EnableNotifications = prevNotify;
                loc.CurrentLanguage = prevLang;
            }
        });
    }

    [Fact]
    public async Task PerformanceView_ShowsPermissionGuidanceBannerOnlyWhenPermissionIsMissing()
    {
        await WpfTestHost.RunAsync(() =>
        {
            using var isolation = new TestDataIsolation("pm-perm-view");
            using var archScope = PresentMonCapture.OverrideArchitectureSupportForTesting(true);
            MainWindow? mainWindow = null;
            MainViewModel? vm = null;

            try
            {
                using (MainViewModel.OverridePresentMonPermissionForTesting(false))
                {
                    vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
                    mainWindow = new MainWindow(vm);
                    mainWindow.Show();
                    vm.CurrentView = "Performance";
                    mainWindow.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    mainWindow.UpdateLayout();

                    var banner = FindByAutomationId(mainWindow, "Performance.PermissionGuidance");
                    Assert.NotNull(banner);
                    Assert.Equal(Visibility.Visible, banner!.Visibility);
                    var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(banner);
                    Assert.NotNull(peer);
                    Assert.Equal("Performance.PermissionGuidance", peer!.GetAutomationId());
                    Assert.True(peer.IsControlElement());

                    var copyButton = FindByAutomationId(mainWindow, "Performance.CopyPermissionCommand") as Button;
                    Assert.NotNull(copyButton);
                }

                mainWindow!.Close();
                vm!.Dispose();
                mainWindow = null;
                vm = null;

                using (MainViewModel.OverridePresentMonPermissionForTesting(true))
                {
                    vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
                    mainWindow = new MainWindow(vm);
                    mainWindow.Show();
                    vm.CurrentView = "Performance";
                    mainWindow.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    mainWindow.UpdateLayout();

                    var banner = FindByAutomationId(mainWindow, "Performance.PermissionGuidance");
                    Assert.NotNull(banner);
                    Assert.Equal(Visibility.Collapsed, banner!.Visibility);
                }
            }
            finally
            {
                mainWindow?.Close();
                vm?.Dispose();
            }
        });
    }

    private static FrameworkElement? FindByAutomationId(DependencyObject root, string automationId)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == automationId)
            return fe;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindByAutomationId(VisualTreeHelper.GetChild(root, i), automationId) is { } found)
                return found;
        }
        return null;
    }
}
