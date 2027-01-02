using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Veloce.App.ViewModels;

namespace Veloce.App.Views;

public partial class PerformanceView : UserControl
{
    private bool? compactLayout;
    private MainViewModel? _subscribedViewModel;

    public PerformanceView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateViewModelSubscription(DataContext as MainViewModel);
        ApplyResponsiveLayout(ActualWidth);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UpdateViewModelSubscription(null);
        compactLayout = null;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateViewModelSubscription(e.NewValue as MainViewModel);
    }

    private void UpdateViewModelSubscription(MainViewModel? next)
    {
        if (ReferenceEquals(_subscribedViewModel, next)) return;
        if (_subscribedViewModel != null)
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedViewModel = next;
        if (_subscribedViewModel != null)
            _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm) return;
        if (e.PropertyName is not (nameof(MainViewModel.CanConfirmExperiment) or nameof(MainViewModel.ExperimentPowerStatus)))
            return;
        if (!vm.CanConfirmExperiment) return;

        Dispatcher.BeginInvoke(() =>
        {
            if (IsLoaded && vm.CanConfirmExperiment)
                PowerPlanConfirmButton?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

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
