using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Veloce.App.ViewModels;

namespace Veloce.App.Views;

public partial class LogsView : UserControl
{
    private string _activeLevel = "All";
    private ICollectionView? _logView;

    public LogsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        AttachLogView(e.NewValue as MainViewModel);

    private void OnLoaded(object sender, RoutedEventArgs e) =>
        AttachLogView(DataContext as MainViewModel);

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        DetachLogView();

    private void AttachLogView(MainViewModel? vm)
    {
        if (vm == null)
        {
            DetachLogView();
            return;
        }
        var view = CollectionViewSource.GetDefaultView(vm.RecentLogs);
        if (!ReferenceEquals(_logView, view))
        {
            DetachLogView();
            _logView = view;
        }
        ApplyFilter();
    }

    private void DetachLogView()
    {
        if (_logView != null)
        {
            _logView.Filter = null;
            _logView = null;
        }
    }

    private void OnLevelFilterChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string level })
        {
            _activeLevel = level;
            ApplyFilter();
        }
    }

    private void ApplyFilter()
    {
        if (_logView == null || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (_activeLevel == "All")
        {
            _logView.Filter = null;
            return;
        }

        _logView.Filter = item =>
        {
            string s = item?.ToString() ?? string.Empty;
            return _activeLevel switch
            {
                "Error" => s.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase) || s.Contains("[FATAL]", StringComparison.OrdinalIgnoreCase),
                "Warn" => s.Contains("[WARN]", StringComparison.OrdinalIgnoreCase) || s.Contains("[WARNING]", StringComparison.OrdinalIgnoreCase),
                "Info" => !s.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase) && !s.Contains("[FATAL]", StringComparison.OrdinalIgnoreCase) &&
                          !s.Contains("[WARN]", StringComparison.OrdinalIgnoreCase) && !s.Contains("[WARNING]", StringComparison.OrdinalIgnoreCase),
                _ => true
            };
        };
    }
}
