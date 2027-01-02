using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Veloce.App;
using Veloce.App.Controls;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Snapshot;
using Xunit;

namespace Veloce.Tests
{
    public class MotionAnimationTests
    {
        [Fact]
        public void MotionSettings_ModesAndSystemPreference_WorkAndRaiseNotifications()
        {
            var settings = new MotionSettings();
            var changed = new List<string?>();
            settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            settings.SetSystemPreferenceForTest(true);
            changed.Clear();

            Assert.Equal("System", settings.Mode);
            Assert.True(settings.IsEnabled);

            settings.SetSystemPreferenceForTest(false);
            Assert.False(settings.IsEnabled);
            Assert.Contains(nameof(MotionSettings.SystemAnimationsEnabled), changed);
            Assert.Contains(nameof(MotionSettings.IsEnabled), changed);

            changed.Clear();
            settings.SetMode("on");
            Assert.Equal("On", settings.Mode);
            Assert.True(settings.IsEnabled);
            Assert.Contains(nameof(MotionSettings.Mode), changed);
            Assert.Contains(nameof(MotionSettings.IsEnabled), changed);

            changed.Clear();
            settings.SetMode("OFF");
            Assert.Equal("Off", settings.Mode);
            Assert.False(settings.IsEnabled);
            Assert.Contains(nameof(MotionSettings.Mode), changed);
            Assert.Contains(nameof(MotionSettings.IsEnabled), changed);

            changed.Clear();
            settings.SetMode("invalid-value");
            Assert.Equal("System", settings.Mode);
            Assert.False(settings.IsEnabled);
            Assert.Contains(nameof(MotionSettings.Mode), changed);
            Assert.DoesNotContain(nameof(MotionSettings.IsEnabled), changed);

            settings.SetSystemPreferenceForTest(true);
            Assert.True(settings.IsEnabled);
        }

        [Fact]
        public void AppConfig_UiAnimationMode_DefaultsToSystemAndNormalizesOnSaveAndLoad()
        {
            using var isolation = new TestDataIsolation("motion-config");
            var fresh = new AppConfig();
            Assert.Equal("System", fresh.UiAnimationMode);

            var cfg = ConfigurationManager.Current;
            string original = cfg.UiAnimationMode;
            try
            {
                cfg.UiAnimationMode = "  oN ";
                ConfigurationManager.Save(cfg);
                Assert.Equal("On", ConfigurationManager.Load().UiAnimationMode);

                cfg.UiAnimationMode = "bogus";
                ConfigurationManager.Save(cfg);
                Assert.Equal("System", ConfigurationManager.Load().UiAnimationMode);

                cfg.UiAnimationMode = "off";
                ConfigurationManager.Save(cfg);
                Assert.Equal("Off", ConfigurationManager.Load().UiAnimationMode);
            }
            finally
            {
                cfg.UiAnimationMode = original;
                ConfigurationManager.Save(cfg);
            }
        }

        [Fact]
        public void Localization_SettingsAnimationKeys_ExistInKoreanAndEnglish()
        {
            var loc = LocalizationManager.Instance;
            string original = loc.CurrentLanguage;
            string[] keys =
            {
                "Settings_Animation_Title",
                "Settings_Animation_Sub",
                "Settings_Animation_System",
                "Settings_Animation_On",
                "Settings_Animation_Off"
            };

            try
            {
                foreach (string lang in new[] { "ko-KR", "en-US" })
                {
                    loc.CurrentLanguage = lang;
                    foreach (string key in keys)
                    {
                        string val = loc[key];
                        Assert.False(string.IsNullOrWhiteSpace(val), $"Missing value for {key} ({lang})");
                        Assert.DoesNotContain($"[{key}]", val);
                    }
                }
            }
            finally
            {
                loc.CurrentLanguage = original;
            }
        }

        [Fact]
        public async Task MotionReveal_RespectsOffModeAndHandlesRapidToggling()
        {
            await WpfTestHost.RunAsync(() =>
            {
                string prevMode = Motion.Settings.Mode;
                var window = new Window { Width = 320, Height = 240, ShowInTaskbar = false };
                try
                {
                    var panel = new StackPanel();
                    var target = new Border { Height = 40 };
                    Motion.SetRevealMode(target, RevealMode.Accordion);
                    Motion.SetReveal(target, false);
                    panel.Children.Add(target);
                    window.Content = panel;
                    window.Show();
                    window.UpdateLayout();

                    Motion.Settings.SetMode("Off");
                    Assert.Equal(Visibility.Collapsed, target.Visibility);

                    Motion.SetReveal(target, true);
                    Assert.Equal(Visibility.Visible, target.Visibility);
                    Assert.Equal(1.0, target.Opacity);
                    Assert.True(target.IsHitTestVisible);

                    Motion.SetReveal(target, false);
                    Assert.Equal(Visibility.Collapsed, target.Visibility);
                    Assert.Equal(0.0, target.Opacity);
                    Assert.False(target.IsHitTestVisible);

                    Motion.Settings.SetMode("On");
                    Motion.SetRevealMode(target, RevealMode.Pop);
                    Motion.SetReveal(target, true);
                    Motion.SetReveal(target, false);
                    Motion.SetReveal(target, true);
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    Assert.Equal(Visibility.Visible, target.Visibility);
                    Assert.True(target.IsHitTestVisible);
                }
                finally
                {
                    window.Close();
                    Motion.Settings.SetMode(prevMode);
                }
            });
        }

        [Fact]
        public async Task UsageRing_HandlesValidAndNonFiniteValuesSafely()
        {
            await WpfTestHost.RunAsync(() =>
            {
                string prevMode = Motion.Settings.Mode;
                var window = new Window { Width = 200, Height = 200, ShowInTaskbar = false };
                try
                {
                    var ring = new UsageRing { Width = 64, Height = 64 };
                    window.Content = ring;
                    window.Show();
                    window.UpdateLayout();

                    Motion.Settings.SetMode("Off");
                    ring.Value = 75;
                    ring.Value = double.NaN;
                    ring.Value = double.PositiveInfinity;
                    ring.Value = -10;
                    ring.Value = 150;

                    Motion.Settings.SetMode("On");
                    ring.Value = 42.5;
                    ring.Value = double.NegativeInfinity;
                    window.UpdateLayout();
                }
                finally
                {
                    window.Close();
                    Motion.Settings.SetMode(prevMode);
                }
            });
        }

        [Fact]
        public async Task MainWindow_SidebarAndPageTransitions_AndViewModelAnimationMode_WorkCleanly()
        {
            await WpfTestHost.RunAsync(() =>
            {
                using var isolation = new TestDataIsolation("motion-window");
                string prevMode = ConfigurationManager.Current.UiAnimationMode;
                string prevLang = LocalizationManager.Instance.CurrentLanguage;
                string prevMotion = Motion.Settings.Mode;
                MainWindow? mainWindow = null;
                MainViewModel? vm = null;

                try
                {
                    vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
                    mainWindow = new MainWindow(vm);
                    mainWindow.Show();
                    mainWindow.UpdateLayout();

                    vm.SetUiAnimationModeCommand.Execute("Off");
                    Assert.Equal("Off", vm.SelectedUiAnimationMode);
                    Assert.True(vm.IsUiAnimationOff);
                    Assert.False(vm.IsUiAnimationOn);
                    Assert.False(vm.IsUiAnimationSystem);
                    Assert.Equal("Off", Motion.Settings.Mode);

                    var toggle = Assert.IsType<Button>(mainWindow.FindName("SidebarToggleButton"));
                    var shell = Assert.IsType<Border>(mainWindow.FindName("SidebarShell"));
                    var railColumn = Assert.IsType<ColumnDefinition>(mainWindow.FindName("SidebarColumn"));
                    var backdrop = Assert.IsType<Border>(mainWindow.FindName("SidebarOverlayBackdrop"));

                    // Default state: permanent 60px icon rail (collapsed overlay)
                    Assert.True(mainWindow.IsSidebarCollapsed);
                    Assert.Equal(60.0, shell.Width);
                    Assert.Equal(60.0, railColumn.Width.Value);
                    Assert.Equal(0.0, mainWindow.SidebarTextOpacity);
                    Assert.Equal(1.0, mainWindow.SidebarDividerOpacity);
                    Assert.Equal(Visibility.Collapsed, backdrop.Visibility);

                    // Expand overlay drawer: rail stays 60px (zero content reflow)
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(mainWindow.IsSidebarCollapsed);
                    Assert.Equal(232.0, shell.Width);
                    Assert.Equal(60.0, railColumn.Width.Value);
                    Assert.Equal(1.0, mainWindow.SidebarTextOpacity);
                    Assert.Equal(0.0, mainWindow.SidebarDividerOpacity);
                    Assert.Equal(Visibility.Visible, backdrop.Visibility);

                    // Collapse back with animations enabled
                    vm.SetUiAnimationModeCommand.Execute("On");
                    Assert.Equal("On", vm.SelectedUiAnimationMode);
                    Assert.True(vm.IsUiAnimationOn);
                    Assert.Equal("On", Motion.Settings.Mode);

                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(mainWindow.IsSidebarCollapsed);
                    Assert.Equal(60.0, railColumn.Width.Value);

                    vm.CurrentView = "Settings";
                    mainWindow.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    vm.CurrentView = "Dashboard";
                    mainWindow.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                    LocalizationManager.Instance.CurrentLanguage = "ko-KR";
                    Assert.True(vm.IsKoreanLanguage);
                    Assert.False(vm.IsEnglishLanguage);
                    LocalizationManager.Instance.CurrentLanguage = "en-US";
                    Assert.False(vm.IsKoreanLanguage);
                    Assert.True(vm.IsEnglishLanguage);
                }
                finally
                {
                    mainWindow?.Close();
                    vm?.Dispose();
                    LocalizationManager.Instance.CurrentLanguage = prevLang;
                    ConfigurationManager.Current.UiAnimationMode = prevMode;
                    ConfigurationManager.Save(ConfigurationManager.Current);
                    Motion.Settings.SetMode(prevMotion);
                }
            });
        }
    }
}
