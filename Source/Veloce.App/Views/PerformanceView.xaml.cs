using System.Windows;
using System.Windows.Controls;

namespace Veloce.App.Views;

public partial class PerformanceView : UserControl
{
    private bool? compactLayout;

    public PerformanceView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => ApplyResponsiveLayout(ActualWidth);

    private void OnUnloaded(object sender, RoutedEventArgs e) => compactLayout = null;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        ApplyResponsiveLayout(e.NewSize.Width);
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (CaptureControlCard == null || CaptureResultsCard == null || !double.IsFinite(width) || width <= 0) return;
        bool compact = width < 740;
        if (compactLayout == compact) return;
        compactLayout = compact;
        if (compact)
        {
            Grid.SetRow(CaptureControlCard, 0);
            Grid.SetColumn(CaptureControlCard, 0);
            Grid.SetColumnSpan(CaptureControlCard, 2);
            CaptureControlCard.Margin = new Thickness(0, 0, 0, 12);

            Grid.SetRow(CaptureResultsCard, 1);
            Grid.SetColumn(CaptureResultsCard, 0);
            Grid.SetColumnSpan(CaptureResultsCard, 2);
            CaptureResultsCard.Margin = new Thickness(0);
        }
        else
        {
            Grid.SetRow(CaptureControlCard, 0);
            Grid.SetColumn(CaptureControlCard, 0);
            Grid.SetColumnSpan(CaptureControlCard, 1);
            CaptureControlCard.Margin = new Thickness(0, 0, 12, 0);

            Grid.SetRow(CaptureResultsCard, 0);
            Grid.SetColumn(CaptureResultsCard, 1);
            Grid.SetColumnSpan(CaptureResultsCard, 1);
            CaptureResultsCard.Margin = new Thickness(0);
        }
    }
}
