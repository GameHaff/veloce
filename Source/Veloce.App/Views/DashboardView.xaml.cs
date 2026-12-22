using System.Windows;
using System.Windows.Controls;

namespace Veloce.App.Views;

public partial class DashboardView : UserControl
{
    private bool? compactLayout;

    public DashboardView() => InitializeComponent();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Hero == null || Restore == null || TelemetryGrid == null || !e.WidthChanged) return;
        var compact = e.NewSize.Width < 760;
        if (compactLayout == compact) return;
        compactLayout = compact;
        if (compact)
        {
            Place(Hero, 0, 0, 12, false);
            Place(Actions, 1, 0, 12, false);
            Place(Metrics, 2, 0, 12, false);
            Place(GamesPanel, 3, 0, 12, false);
            Place(Restore, 4, 0, 12, false);
            Place(Activity, 5, 0, 12, false);
            Place(LastSession, 6, 0, 12, false);
            TelemetryGrid.Columns = 1;
            foreach (FrameworkElement card in TelemetryGrid.Children)
                card.Margin = new Thickness(0, 0, 0, 12);
        }
        else
        {
            Place(Hero, 0, 0, 8, true);
            Place(Actions, 0, 8, 4, false);
            Place(Metrics, 1, 0, 12, false);
            Place(GamesPanel, 2, 0, 8, true);
            Place(Restore, 2, 8, 4, false);
            Place(Activity, 3, 0, 12, false);
            Place(LastSession, 4, 0, 12, false);
            TelemetryGrid.Columns = 3;
            for (int i = 0; i < TelemetryGrid.Children.Count; i++)
                if (TelemetryGrid.Children[i] is FrameworkElement card)
                    card.Margin = new Thickness(0, 0, i < TelemetryGrid.Children.Count - 1 ? 12 : 0, 0);
        }
    }

    private static void Place(FrameworkElement element, int row, int column, int span, bool gapOnRight)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
        element.Margin = new Thickness(0, 0, gapOnRight ? 12 : 0, 12);
    }
}
