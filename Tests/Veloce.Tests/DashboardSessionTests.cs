using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Veloce.App.ViewModels;
using Veloce.App.Views;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Xunit;

namespace Veloce.Tests;

public class DashboardSessionTests
{
    [Fact]
    public async Task WaitingAndAppliedStatesShowDifferentNextSteps()
    {
        var loc = LocalizationManager.Instance;
        var waiting = DashboardSession.Describe(loc, OptimizationState.Idle, false, true, true, true, null,
            DashboardRestore.From(Array.Empty<SnapshotRecord>()));
        var saved = DashboardRestore.From(new[]
        {
            new SnapshotRecord
            {
                GameName = "Example game", IsPersisted = true,
                Items = { new SnapshotItem { IsMutated = true, IsRestorable = true } }
            }
        });
        var applied = DashboardSession.Describe(loc, OptimizationState.BoostActive, false, true, true, true, "Example game", saved);
        var anotherGame = DashboardSession.Describe(loc, OptimizationState.BoostActive, false, true, true, true, "Another game", saved);

        Assert.Equal(1, waiting.HighlightedStep);
        Assert.Equal(loc["Ui_FlowLaunch"], waiting.NextStep);
        Assert.Equal(2, applied.HighlightedStep);
        Assert.Equal(loc["Ui_FlowEndGame"], applied.NextStep);
        Assert.Equal(loc["Ui_FlowReview"], anotherGame.NextStep);

        // Capture the actual WPF hero at two controlled states without running an optimizer.
        var workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE");
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" && !string.IsNullOrEmpty(workspace))
        {
            await WpfTestHost.RunAsync(() =>
            {
                var colors = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Veloce;component/Themes/Colors.Dark.xaml", UriKind.Absolute)
                };
                var dictionaries = Application.Current.Resources.MergedDictionaries;
                dictionaries.Insert(0, colors);
                var previousLanguage = loc.CurrentLanguage;
                try
                {
                    loc.CurrentLanguage = "ko-KR";
                    var folder = Path.Combine(workspace, "TestResults", "dashboard-states");
                    Directory.CreateDirectory(folder);
                    CaptureHero(folder, "01-waiting.png", DashboardSession.Describe(loc,
                        OptimizationState.Idle, false, true, true, true, null, DashboardRestore.From(Array.Empty<SnapshotRecord>())),
                        OptimizationState.Idle, loc);
                    CaptureHero(folder, "02-optimized.png", DashboardSession.Describe(loc,
                        OptimizationState.BoostActive, false, true, true, true, "Example game", saved),
                        OptimizationState.BoostActive, loc);
                }
                finally
                {
                    loc.CurrentLanguage = previousLanguage;
                    dictionaries.Remove(colors);
                }
            });
        }
    }

    [Fact]
    public void RestoreUsesLatestEligibleSaveAndIgnoresUnrestorableOrUnpersistedChanges()
    {
        var saved = DateTime.UtcNow.AddMinutes(-5);
        var eligible = new SnapshotRecord { IsPersisted = true, CreatedAt = saved };
        eligible.Items.Add(new SnapshotItem { IsMutated = true, IsRestorable = true });
        eligible.Items.Add(new SnapshotItem { IsMutated = true, IsRestorable = false });
        var newerWithoutChanges = new SnapshotRecord { IsPersisted = true, CreatedAt = saved.AddMinutes(1) };
        var notSaved = new SnapshotRecord { Items = { new SnapshotItem { IsMutated = true, IsRestorable = true } } };
        var afterRestore = new SnapshotRecord
        {
            IsPersisted = true, IsRestored = true, IsActive = false, RestoredAt = saved.AddMinutes(2),
            Items = { new SnapshotItem { IsMutated = true, IsRestorable = true } }
        };

        var pending = DashboardRestore.From(new[] { eligible, newerWithoutChanges, notSaved });
        Assert.Equal(1, pending.ItemCount);
        Assert.Equal(saved.ToLocalTime(), pending.SavedAt);
        Assert.False(pending.LatestWasRestored);
        Assert.True(DashboardRestore.From(new[] { afterRestore }).LatestWasRestored);
        Assert.Equal(0, DashboardRestore.From(new[] { afterRestore }).ItemCount);
    }

    private static void CaptureHero(string folder, string fileName, DashboardSession flow, OptimizationState state, LocalizationManager loc)
    {
        var dashboard = new DashboardView
        {
            DataContext = new { DashboardFlow = flow, CurrentState = state, Loc = loc },
            Foreground = (Brush)Application.Current.FindResource("TextPrimaryBrush"),
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont")
        };
        var size = new Size(1024, 640);
        dashboard.Measure(size);
        dashboard.Arrange(new Rect(size));
        dashboard.UpdateLayout();

        var hero = Assert.IsAssignableFrom<FrameworkElement>(dashboard.FindName("Hero"));
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(hero.ActualWidth), (int)Math.Ceiling(hero.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(hero);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, fileName));
        encoder.Save(file);
    }
}
