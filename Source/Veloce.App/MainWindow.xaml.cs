using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;

namespace Veloce.App;

public partial class MainWindow : Window
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const double SidebarExpandedWidth = 232;
    private const double SidebarCollapsedWidth = 60;

    public static readonly DependencyProperty IsSidebarCollapsedProperty =
        DependencyProperty.Register(nameof(IsSidebarCollapsed), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public bool IsSidebarCollapsed
    {
        get => (bool)GetValue(IsSidebarCollapsedProperty);
        set => SetValue(IsSidebarCollapsedProperty, value);
    }

    private static readonly (string Page, string Key)[] SearchPages =
    [
        ("Dashboard", "Nav_Dashboard"), ("Games", "Ui_GameLibrary"), ("Boost", "Ui_Automation"),
        ("Snapshots", "Nav_Snapshots"), ("Optimizer", "Nav_Optimizer"), ("Cleaner", "Nav_Cleaner"),
        ("Startup", "Nav_Startup"), ("Services", "Nav_Services"), ("Debloat", "Nav_Debloat"),
        ("Performance", "Perf_Title"), ("ScheduledTasks", "Task_Title"),
        ("Security", "Nav_Security"), ("Logs", "Ui_Activity"), ("Settings", "Nav_Settings")
    ];

    private sealed record SearchResult(string Title, string? Page, string? Game = null);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow() : this(new MainViewModel()) { }

    internal MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        var workArea = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height));
        StateChanged += (_, _) =>
        {
            UpdateTelemetryVisibility();
            bool max = WindowState == WindowState.Maximized;
            MaximizeButton.Content = max ? "\uE923" : "\uE922";
            string label = LocalizationManager.Instance[max ? "Ui_RestoreWindow" : "Ui_Maximize"];
            MaximizeButton.ToolTip = label;
            AutomationProperties.SetName(MaximizeButton, label);
        };
        IsVisibleChanged += (_, _) => UpdateTelemetryVisibility();
        Activated += (_, _) => UpdateActiveChromeTone(true);
        Deactivated += (_, _) => UpdateActiveChromeTone(false);
        SourceInitialized += (_, _) =>
        {
            ApplyTitleBarTheme();
            ApplyWindowCornerPreference();
            UpdateActiveChromeTone(IsActive);
        };
    }

    private void UpdateActiveChromeTone(bool isActive)
    {
        double opacity = isActive ? 1.0 : 0.75;
        if (HeaderBarContent != null) HeaderBarContent.Opacity = opacity;
        if (WindowControlButtons != null) WindowControlButtons.Opacity = opacity;
        if (SidebarNavScroll != null) SidebarNavScroll.Opacity = opacity;
    }

    private void ApplyWindowCornerPreference()
    {
        try
        {
            if (Environment.OSVersion.Version.Build < 22000) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int preference = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch { }
    }

    private void ToggleSidebarClick(object sender, RoutedEventArgs e)
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        SidebarColumn.Width = new GridLength(IsSidebarCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth);
    }

    private void UpdateTelemetryVisibility() { if (DataContext is MainViewModel model) model.SetTelemetryVisibility(IsVisible && WindowState != WindowState.Minimized); }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && SearchPopup.IsOpen) { SearchPopup.IsOpen = false; e.Handled = true; }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is RadioButton { Command: { } cmd } btn && cmd.CanExecute(btn.CommandParameter)) { btn.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true); cmd.Execute(btn.CommandParameter); e.Handled = true; }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => UpdateSearch();
    private void SearchFocused(object sender, KeyboardFocusChangedEventArgs e) => UpdateSearch();

    private void UpdateSearch()
    {
        if (SearchPopup == null || SearchResults == null || DataContext is not MainViewModel model) return;
        var query = SearchBox.Text.Trim();
        if (query.Length == 0) { SearchPopup.IsOpen = false; return; }
        var results = SearchPages.Where(p => model.Loc[p.Key].Contains(query, StringComparison.CurrentCultureIgnoreCase) || p.Page.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(p => new SearchResult(model.Loc[p.Key], p.Page))
            .Concat(model.Games.Where(g => g.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || g.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(8).Select(g => new SearchResult(g.Name, "Games", g.Name)))
            .ToList();
        if (results.Count == 0) results.Add(new SearchResult(model.Loc["Ui_NoSearchResults"], null));
        SearchResults.ItemsSource = results;
        SearchResults.SelectedIndex = 0;
        SearchPopup.IsOpen = true;
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (!SearchPopup.IsOpen) return;
        if (e.Key is Key.Down or Key.Up)
        {
            SearchResults.SelectedIndex = Math.Clamp(SearchResults.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, SearchResults.Items.Count - 1);
            SearchResults.ScrollIntoView(SearchResults.SelectedItem);
        }
        else if (e.Key == Key.Enter) ChooseSearchResult();
        else return;
        e.Handled = true;
    }

    private void SearchResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && ItemsControl.ContainerFromElement(SearchResults, src) is ListBoxItem item)
        { SearchResults.SelectedItem = item.Content; ChooseSearchResult(); }
    }

    private void SearchResultKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ChooseSearchResult(); else if (e.Key == Key.Escape) SearchPopup.IsOpen = false; }

    private void ChooseSearchResult()
    {
        if (SearchResults.SelectedItem is not SearchResult { Page: { } page } res || DataContext is not MainViewModel model) return;
        SearchPopup.IsOpen = false; SearchBox.Clear();
        if (res.Game is { } game) model.OpenGameSearch(game);
        else if (page == "Games") model.OpenGameSearch(string.Empty);
        else model.NavigateCommand.Execute(page);
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeClick(object sender, RoutedEventArgs e) { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }
    private void CloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
    public void ApplyTitleBarTheme() => App.ApplyTitleBarTheme(this);
}
