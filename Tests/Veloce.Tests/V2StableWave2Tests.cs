using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Veloce.App;
using Veloce.App.Controls;
using Veloce.App.ViewModels;
using Veloce.App.Views;
using Veloce.Cleaner;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Xunit;

namespace Veloce.Tests;

public sealed class V2StableWave2Tests
{
    [Fact]
    public async Task Motion_ClampRefreshRate_WithFrameRate_AndTransientCache_WorkWithoutChangingGlobalDefault()
    {
        Assert.Equal(60, Motion.ClampRefreshRate(0));
        Assert.Equal(60, Motion.ClampRefreshRate(-12));
        Assert.Equal(60, Motion.ClampRefreshRate(30));
        Assert.Equal(60, Motion.ClampRefreshRate(60));
        Assert.Equal(120, Motion.ClampRefreshRate(120));
        Assert.Equal(144, Motion.ClampRefreshRate(144));
        Assert.Equal(144, Motion.ClampRefreshRate(240));
        Assert.InRange(Motion.TargetFrameRate, 60, 144);

        var anim = Motion.WithFrameRate(new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        Assert.Equal(Motion.TargetFrameRate, Timeline.GetDesiredFrameRate(anim));

        // Global WPF DesiredFrameRate default must remain untouched (null -> 60fps default)
        var globalDefault = Timeline.DesiredFrameRateProperty.GetMetadata(typeof(Timeline)).DefaultValue;
        Assert.Null(globalDefault);

        await WpfTestHost.RunAsync(() =>
        {
            var border = new Border();
            var timeline = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120));
            Motion.AttachTransientCache(border, timeline);
            Assert.IsType<BitmapCache>(border.CacheMode);
            Motion.ClearTransientCache(border);
            Assert.Null(border.CacheMode);

            // Must preserve caller-owned CacheMode
            var customCache = new BitmapCache(1.5);
            border.CacheMode = customCache;
            Motion.AttachTransientCache(border, timeline);
            Assert.Same(customCache, border.CacheMode);
            Motion.ClearTransientCache(border);
            Assert.Same(customCache, border.CacheMode);
        });
    }

    [Fact]
    public async Task ThemeXaml_ToggleSwitchUsesTranslateTransformOnly_AndActionButtonPropagatesAlignment()
    {
        await WpfTestHost.RunAsync(() =>
        {
            var app = Application.Current;
            var dicts = app.Resources.MergedDictionaries;
            var themeDict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Veloce;component/Themes/Theme.xaml", UriKind.Absolute)
            };
            var colorsDict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Veloce;component/Themes/Colors.Dark.xaml", UriKind.Absolute)
            };
            dicts.Add(colorsDict);
            dicts.Add(themeDict);
            string prevMotion = Motion.Settings.Mode;

            try
            {
                Motion.Settings.SetMode("Off");
                var window = new Window { Width = 400, Height = 200, ShowInTaskbar = false };
                var panel = new StackPanel();
                var toggle = new CheckBox
                {
                    Style = Assert.IsType<Style>(app.FindResource("ToggleSwitch")),
                    IsChecked = false
                };
                var button = new Button
                {
                    Style = Assert.IsType<Style>(app.FindResource("SecondaryButton")),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Top,
                    Content = new TextBlock { Text = "Aligned" }
                };
                panel.Children.Add(toggle);
                panel.Children.Add(button);
                window.Content = panel;
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    var activeTrack = Assert.IsType<Border>(toggle.Template.FindName("ActiveTrack", toggle));
                    var thumb = Assert.IsType<System.Windows.Shapes.Ellipse>(toggle.Template.FindName("Thumb", toggle));
                    var group = Assert.IsType<TransformGroup>(thumb.RenderTransform);
                    var translate = Assert.IsType<TranslateTransform>(group.Children[1]);

                    // ToggleSwitch no longer shifts Thumb Margin when animations are off
                    Assert.Equal(new Thickness(2, 0, 0, 0), thumb.Margin);
                    Assert.Equal(0.0, translate.X, 2);
                    Assert.Equal(0.0, activeTrack.Opacity, 2);

                    toggle.IsChecked = true;
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    window.UpdateLayout();
                    translate = Assert.IsType<TranslateTransform>(Assert.IsType<TransformGroup>(thumb.RenderTransform).Children[1]);
                    Assert.Equal(new Thickness(2, 0, 0, 0), thumb.Margin);
                    Assert.Equal(20.0, translate.X, 1);
                    Assert.Equal(1.0, activeTrack.Opacity, 2);

                    toggle.IsChecked = false;
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    window.UpdateLayout();
                    translate = Assert.IsType<TranslateTransform>(Assert.IsType<TransformGroup>(thumb.RenderTransform).Children[1]);
                    Assert.Equal(0.0, translate.X, 1);
                    Assert.Equal(0.0, activeTrack.Opacity, 2);

                    // ActionButton / SecondaryButton propagates HorizontalContentAlignment & VerticalContentAlignment
                    var presenter = FindDescendant<ContentPresenter>(button);
                    Assert.NotNull(presenter);
                    Assert.Equal(HorizontalAlignment.Stretch, presenter!.HorizontalAlignment);
                    Assert.Equal(VerticalAlignment.Top, presenter.VerticalAlignment);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                Motion.Settings.SetMode(prevMotion);
                dicts.Remove(themeDict);
                dicts.Remove(colorsDict);
            }
        });

        string themePath = Path.Combine(FindRepoRoot(), "Source", "Veloce.App", "Themes", "Theme.xaml");
        string themeXaml = File.ReadAllText(themePath);
        Assert.DoesNotContain("Property=\"Margin\" Value=\"22,0,0,0\"", themeXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<Condition Binding=\"{Binding IsChecked, RelativeSource={RelativeSource TemplatedParent}}", themeXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<Condition Binding=\"{Binding IsMouseOver, RelativeSource={RelativeSource TemplatedParent}}", themeXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<Condition Binding=\"{Binding IsPressed, RelativeSource={RelativeSource TemplatedParent}}", themeXaml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Localization_AndDashboardFlow_MatchWave2WordingAndTwoStepLayout()
    {
        var loc = LocalizationManager.Instance;
        string prevLang = loc.CurrentLanguage;
        string[] newKeys =
        [
            "Cleaner_ReadyPrompt",
            "Cleaner_ScanningPrompt",
            "Cleaner_NoItemsPrompt",
            "Settings_TelemetryInterval_Title",
            "Settings_TelemetryInterval_Sub",
            "Settings_Telemetry_500ms",
            "Settings_Telemetry_1s",
            "Settings_Telemetry_2s",
            "Settings_Telemetry_5s",
            "Settings_Telemetry_10s"
        ];
        try
        {
            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("성능 측정", loc["Perf_Title"]);
            Assert.Equal("전체 변경 기록", loc["Snapshots_Tab_ChangeLedger"]);
            Assert.Equal("게임 실행 감지 중", loc["Ui_FlowDetectStep"]);
            Assert.Equal("최적화 중", loc["Ui_FlowBoostStep"]);
            foreach (var key in newKeys)
                Assert.NotEqual(key, loc[key]);

            loc.CurrentLanguage = "en-US";
            Assert.Equal("Performance Benchmark", loc["Perf_Title"]);
            Assert.Equal("Change History", loc["Snapshots_Tab_ChangeLedger"]);
            Assert.Equal("Detecting game", loc["Ui_FlowDetectStep"]);
            Assert.Equal("Optimizing", loc["Ui_FlowBoostStep"]);
            foreach (var key in newKeys)
                Assert.NotEqual(key, loc[key]);

            var restoredSnapshot = DashboardRestore.From(
            [
                new SnapshotRecord
                {
                    IsPersisted = true, IsRestored = true, IsActive = false, RestoredAt = DateTime.UtcNow,
                    Items = { new SnapshotItem { IsMutated = true, IsRestorable = true } }
                }
            ]);
            var restoringFlow = DashboardSession.Describe(loc, OptimizationState.Restoring, false, true, false, true, "Test", DashboardRestore.From([]));
            var restoredFlow = DashboardSession.Describe(loc, OptimizationState.Idle, false, true, false, true, null, restoredSnapshot);
            Assert.Equal(0, restoringFlow.HighlightedStep);
            Assert.Equal(0, restoredFlow.HighlightedStep);

            await WpfTestHost.RunAsync(() =>
            {
                var view = new DashboardView();
                var flowSteps = Assert.IsType<UniformGrid>(view.FindName("DashboardFlowSteps"));
                Assert.Equal(2, flowSteps.Columns);
                Assert.Equal(2, flowSteps.Children.Count);
            });
        }
        finally
        {
            loc.CurrentLanguage = prevLang;
        }
    }

    [Fact]
    public void TelemetryInterval_ClampsPersists_AndUpdatesFlags()
    {
        using var isolation = new TestDataIsolation("wave2-telemetry-interval");
        using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);

        vm.Config.HardwareMonitoringIntervalMs = 100;
        Assert.Equal(500, vm.ResolveTelemetryIntervalMs());
        vm.Config.HardwareMonitoringIntervalMs = 50000;
        Assert.Equal(10000, vm.ResolveTelemetryIntervalMs());

        vm.SetTelemetryIntervalCommand.Execute("500");
        Assert.Equal(500, vm.HardwareMonitoringIntervalMs);
        Assert.True(vm.IsTelemetryInterval500);
        Assert.False(vm.IsTelemetryInterval1000);
        Assert.Equal(500, ConfigurationManager.Load().HardwareMonitoringIntervalMs);

        vm.SetTelemetryIntervalCommand.Execute("2000");
        Assert.Equal(2000, vm.HardwareMonitoringIntervalMs);
        Assert.True(vm.IsTelemetryInterval2000);
        Assert.Equal(2000, ConfigurationManager.Load().HardwareMonitoringIntervalMs);

        vm.SetTelemetryIntervalCommand.Execute("10000");
        Assert.Equal(10000, vm.HardwareMonitoringIntervalMs);
        Assert.True(vm.IsTelemetryInterval10000);
        Assert.Equal(10000, ConfigurationManager.Load().HardwareMonitoringIntervalMs);
    }

    [Fact]
    public void CleanerViewModel_StateFlags_TrackReadyScanningAndEmptyStates()
    {
        var vm = new CleanerViewModel();
        Assert.True(vm.IsCleanerReadyToScan);
        Assert.False(vm.IsCleanerScanning);
        Assert.False(vm.IsCleanerEmpty);

        vm.CleanerStage = CleanerStage.Scanning;
        Assert.False(vm.IsCleanerReadyToScan);
        Assert.True(vm.IsCleanerScanning);
        Assert.False(vm.IsCleanerEmpty);

        vm.CleanerStage = CleanerStage.CleanableSummary;
        Assert.False(vm.IsCleanerReadyToScan);
        Assert.False(vm.IsCleanerScanning);
        Assert.True(vm.IsCleanerEmpty);

        vm.CleanerResults.Add(new CleanerCategoryResult { CategoryName = "Temp", DisplayName = "Temp" });
        Assert.False(vm.IsCleanerEmpty);

        vm.CleanerResults.Clear();
        Assert.True(vm.IsCleanerEmpty);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Veloce.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }
}
