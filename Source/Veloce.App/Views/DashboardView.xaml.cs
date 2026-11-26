using System.Windows;
using System.Windows.Controls;

namespace Veloce.App.Views;

public partial class DashboardView : UserControl
{
    private bool? compactLayout;

    public DashboardView() => InitializeComponent();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Hero == null || Restore == null || !e.WidthChanged) return;
        var compact = e.NewSize.Width < 760;
        if (compactLayout == compact) return;
        compactLayout = compact;
        Place(Hero, 0, 0, compact ? 3 : 2, !compact);
        Place(Actions, compact ? 1 : 0, compact ? 0 : 2, compact ? 3 : 1, false);
        Place(Metrics, compact ? 2 : 1, 0, compact ? 3 : 1, !compact);
        Place(GamesPanel, compact ? 3 : 1, compact ? 0 : 1, compact ? 3 : 2, false);
        Place(Activity, compact ? 4 : 2, 0, compact ? 3 : 2, !compact);
        Place(Restore, compact ? 5 : 2, compact ? 0 : 2, compact ? 3 : 1, false);
    }

    private static void Place(FrameworkElement element, int row, int column, int span, bool gapOnRight)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
        element.Margin = new Thickness(0, 0, gapOnRight ? 10 : 0, 10);
    }
}
