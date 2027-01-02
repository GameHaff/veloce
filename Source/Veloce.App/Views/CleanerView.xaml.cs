using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Veloce.App.ViewModels;

namespace Veloce.App.Views;

public partial class CleanerView : UserControl
{
    private static readonly string[] SegmentBrushKeys =
    [
        "AccentBlueBrush", "AccentCyanBrush", "AccentVioletBrush",
        "AccentGreenBrush", "AccentOrangeBrush", "TextMutedBrush"
    ];

    private CleanerViewModel? _observedCleaner;

    public CleanerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachCleaner(DataContext);
        ScheduleRebuildCategoryBar();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachCleaner();

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachCleaner(e.NewValue);
        ScheduleRebuildCategoryBar();
    }

    private void AttachCleaner(object? dataContext)
    {
        var next = dataContext switch
        {
            MainViewModel main => main.CleanerVM,
            CleanerViewModel cleaner => cleaner,
            _ => null
        };
        if (ReferenceEquals(_observedCleaner, next)) return;
        DetachCleaner();
        _observedCleaner = next;
        if (_observedCleaner != null)
        {
            _observedCleaner.CleanerResults.CollectionChanged += OnResultsChanged;
            _observedCleaner.PropertyChanged += OnCleanerPropertyChanged;
        }
    }

    private void DetachCleaner()
    {
        if (_observedCleaner == null) return;
        _observedCleaner.CleanerResults.CollectionChanged -= OnResultsChanged;
        _observedCleaner.PropertyChanged -= OnCleanerPropertyChanged;
        _observedCleaner = null;
    }

    private void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleRebuildCategoryBar();

    private void OnCleanerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanerViewModel.CleanableBytesFormatted))
            ScheduleRebuildCategoryBar();
    }

    private void ScheduleRebuildCategoryBar()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(RebuildCategoryBar);
            return;
        }
        RebuildCategoryBar();
    }

    private void RebuildCategoryBar()
    {
        if (CategoryBarGrid == null || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        CategoryBarGrid.Children.Clear();
        CategoryBarGrid.ColumnDefinitions.Clear();
        if (_observedCleaner == null) return;

        var items = _observedCleaner.CleanerResults.Where(r => r != null && r.IsSelected && r.BytesTotal > 0).ToArray();
        if (items.Length == 0) return;

        int colIndex = 0;
        for (int i = 0; i < items.Length; i++)
        {
            double weight = items[i].BytesTotal;
            if (!double.IsFinite(weight) || weight <= 0) continue;
            CategoryBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            var segment = new Border
            {
                ToolTip = $"{items[i].DisplayName}: {items[i].SizeDisplay}",
                Margin = i < items.Length - 1 ? new Thickness(0, 0, 1, 0) : new Thickness(0)
            };
            segment.SetResourceReference(Border.BackgroundProperty, SegmentBrushKeys[colIndex % SegmentBrushKeys.Length]);
            Grid.SetColumn(segment, colIndex);
            CategoryBarGrid.Children.Add(segment);
            colIndex++;
        }
    }
}
