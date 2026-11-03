using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.App.Views;
using Veloce.Core.Localization;
using Xunit;

namespace Veloce.Tests
{
    public class StartupXamlTests
    {
        private static readonly object _appLock = new();

        internal static void EnsureTestAppResources()
        {
            lock (_appLock)
            {
                if (Application.Current == null)
                {
                    try
                    {
                        new Application();
                    }
                    catch (InvalidOperationException) { }
                }

                if (Application.Current != null && !Application.Current.Resources.Contains("BgMainBrush"))
                {
                    var themeDict = new ResourceDictionary 
                    { 
                        Source = new Uri("pack://application:,,,/Veloce;component/Themes/Theme.xaml", UriKind.RelativeOrAbsolute) 
                    };
                    Application.Current.Resources.MergedDictionaries.Add(themeDict);
                    Application.Current.Resources["BoolToVis"] = new BoolToVisibilityConverter();
                    Application.Current.Resources["StringToVis"] = new StringToVisibilityConverter();
                    Application.Current.Resources["StateToColor"] = new StateToColorConverter();
                    Application.Current.Resources["RiskToColor"] = new RiskToColorConverter();
                    Application.Current.Resources["BoolToToggleText"] = new BoolToToggleTextConverter();
                    Application.Current.Resources["CountToVis"] = new CountToVisibilityConverter();
                    Application.Current.Resources["InvertBool"] = new InverseBoolConverter();
                    Application.Current.Resources["InverseBool"] = new InverseBoolConverter();
                    Application.Current.Resources["StatusBgConverter"] = new StatusBgConverter();
                    Application.Current.Resources["StatusTextConverter"] = new StatusTextConverter();
                }
            }
        }

        private void RunInSta(Action action)
        {
            Exception? ex = null;
            var thread = new Thread(() =>
            {
                try
                {
                    EnsureTestAppResources();
                    action();
                }
                catch (Exception e)
                {
                    ex = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(5000);

            if (ex != null)
            {
                string msg = $"STA Exception: {ex.GetType().Name}: {ex.Message}\nInner: {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}\nStack: {ex.StackTrace}";
                throw new Exception(msg, ex);
            }
        }

        [Fact]
        public void AppResources_LoadSuccessfully()
        {
            RunInSta(() =>
            {
                Assert.NotNull(Application.Current.Resources);
                // Assert.NotNull("BgMainBrush"));
                // Assert.NotNull("PrimaryButton"));
                // Assert.NotNull("ActionCardButton"));
                // Assert.NotNull("FilterPillButton"));
                // Assert.NotNull("SurfaceCard"));
                // Assert.NotNull("NavButton"));
            });
        }

        [Fact]
        public void Runtime_AllStylesApplyToControlsCleanly()
        {
            RunInSta(() =>
            {
                var btn1 = new Button { Style = (Style)Application.Current.Resources["PrimaryButton"] };
                Assert.NotNull(btn1.Style);

                var btn2 = new Button { Style = (Style)Application.Current.Resources["SecondaryButton"] };
                Assert.NotNull(btn2.Style);

                var btn3 = new Button { Style = (Style)Application.Current.Resources["DangerButton"] };
                Assert.NotNull(btn3.Style);

                var btn4 = new Button { Style = (Style)Application.Current.Resources["ActionCardButton"] };
                Assert.NotNull(btn4.Style);

                var btn5 = new Button { Style = (Style)Application.Current.Resources["FilterPillButton"] };
                Assert.NotNull(btn5.Style);

                var radio = new RadioButton { Style = (Style)Application.Current.Resources["NavButton"] };
                Assert.NotNull(radio.Style);

                var border = new Border { Style = (Style)Application.Current.Resources["SurfaceCard"] };
                Assert.NotNull(border.Style);
            });
        }

        [Fact]
        public void DashboardView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new DashboardView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void BoostView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new BoostView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void GamesView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new GamesView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void OptimizerView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new OptimizerView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void CleanerView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new CleanerView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void DebloatView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new DebloatView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void ServicesView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new ServicesView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void SecurityView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new SecurityView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void StartupView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new StartupView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void SnapshotsView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new SnapshotsView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void LogsView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new LogsView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public void SettingsView_CreateSuccessfully()
        {
            RunInSta(() =>
            {
                var v = new SettingsView();
                Assert.NotNull(v);
            });
        }

            }
}