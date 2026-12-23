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
        if (CaptureControlCard == null || CaptureResultsCard == null ||
            PowerExperimentCard == null || BenchmarkExperimentCard == null ||
            !double.IsFinite(width) || width <= 0)
            return;

        bool compact = width < 740;
        if (compactLayout == compact) return;
        compactLayout = compact;

        ApplyPairLayout(CaptureControlCard, CaptureResultsCard, compact);
        ApplyPairLayout(PowerExperimentCard, BenchmarkExperimentCard, compact);
    }

    private static void ApplyPairLayout(Border left, Border right, bool compact)
    {
        if (compact)
        {
            Grid.SetRow(left, 0);
            Grid.SetColumn(left, 0);
            Grid.SetColumnSpan(left, 2);
            left.Margin = new Thickness(0, 0, 0, 12);

            Grid.SetRow(right, 1);
            Grid.SetColumn(right, 0);
            Grid.SetColumnSpan(right, 2);
            right.Margin = new Thickness(0);
        }
        else
        {
            Grid.SetRow(left, 0);
            Grid.SetColumn(left, 0);
            Grid.SetColumnSpan(left, 1);
            left.Margin = new Thickness(0, 0, 12, 0);

            Grid.SetRow(right, 0);
            Grid.SetColumn(right, 1);
            Grid.SetColumnSpan(right, 1);
            right.Margin = new Thickness(0);
        }
    }
}
