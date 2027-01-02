using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Veloce.App.Views;
using Xunit;

namespace Veloce.Tests
{
    public class StartupXamlTests
    {
        [Fact]
        public async Task AppResources_LoadSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                Assert.NotNull(Application.Current.Resources);
                Assert.NotNull(Application.Current.TryFindResource("BgMainBrush"));
                Assert.NotNull(Application.Current.TryFindResource("OnBrandBrush"));
                Assert.NotNull(Application.Current.TryFindResource("PrimaryButton"));
                Assert.NotNull(Application.Current.TryFindResource("ActionCardButton"));
                Assert.NotNull(Application.Current.TryFindResource("FilterPillButton"));
                Assert.NotNull(Application.Current.TryFindResource("SurfaceCard"));
                Assert.NotNull(Application.Current.TryFindResource("NavButton"));
            });
        }

        [Fact]
        public async Task Runtime_AllStylesApplyToControlsCleanly()
        {
            await WpfTestHost.RunAsync(() =>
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
        public async Task DashboardView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new DashboardView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task BoostView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new BoostView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task GamesView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new GamesView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task OptimizerView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new OptimizerView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task CleanerView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new CleanerView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task DebloatView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new DebloatView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task ServicesView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new ServicesView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task SecurityView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new SecurityView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task StartupView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new StartupView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task SnapshotsView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new SnapshotsView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task LogsView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new LogsView();
                Assert.NotNull(v);
            });
        }

        [Fact]
        public async Task SettingsView_CreateSuccessfully()
        {
            await WpfTestHost.RunAsync(() =>
            {
                var v = new SettingsView();
                Assert.NotNull(v);
            });
        }

    }
}
