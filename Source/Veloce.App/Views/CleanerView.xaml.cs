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
        Unloaded += (_, _) => DetachCleaner();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachCleaner();
        if (e.NewValue is MainViewModel main)
            _observedCleaner = main.CleanerVM;
        else if (e.NewValue is CleanerViewModel cleaner)
            _observedCleaner = cleaner;

        if (_observedCleaner != null)
        {
            _observedCleaner.CleanerResults.CollectionChanged += OnResultsChanged;
            _observedCleaner.PropertyChanged += OnCleanerPropertyChanged;
        }
        RebuildCategoryBar();
    }

    private void DetachCleaner()
    {
        if (_observedCleaner == null) return;
        _observedCleaner.CleanerResults.CollectionChanged -= OnResultsChanged;
        _observedCleaner.PropertyChanged -= OnCleanerPropertyChanged;
        _observedCleaner = null;
    }

    private void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildCategoryBar();

    private void OnCleanerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanerViewModel.CleanableBytesFormatted))
            RebuildCategoryBar();
    }

    private void RebuildCategoryBar()
    {
        if (CategoryBarGrid == null) return;
        CategoryBarGrid.Children.Clear();
        CategoryBarGrid.ColumnDefinitions.Clear();
        if (_observedCleaner == null) return;

        var items = _observedCleaner.CleanerResults.Where(r => r.IsSelected && r.BytesTotal > 0).ToArray();
        if (items.Length == 0) return;

        for (int i = 0; i < items.Length; i++)
        {
            CategoryBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(items[i].BytesTotal, GridUnitType.Star) });
            var segment = new Border
            {
                ToolTip = $"{items[i].DisplayName}: {items[i].SizeDisplay}",
                Margin = i < items.Length - 1 ? new Thickness(0, 0, 1, 0) : new Thickness(0)
            };
            segment.SetResourceReference(Border.BackgroundProperty, SegmentBrushKeys[i % SegmentBrushKeys.Length]);
            Grid.SetColumn(segment, i);
            CategoryBarGrid.Children.Add(segment);
        }
    }
}
