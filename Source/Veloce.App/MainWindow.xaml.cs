using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;

namespace Veloce.App;

public partial class MainWindow : Window
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const double SidebarExpandedWidth = 232;
    private const double SidebarCollapsedWidth = 60;
    private static readonly Duration OverlayDuration = TimeSpan.FromMilliseconds(180);

    public static readonly DependencyProperty IsSidebarCollapsedProperty =
        DependencyProperty.Register(nameof(IsSidebarCollapsed), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public bool IsSidebarCollapsed
    {
        get => (bool)GetValue(IsSidebarCollapsedProperty);
        set => SetValue(IsSidebarCollapsedProperty, value);
    }

    public static readonly DependencyProperty IsCommandPaletteOpenProperty =
        DependencyProperty.Register(nameof(IsCommandPaletteOpen), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public bool IsCommandPaletteOpen
    {
        get => (bool)GetValue(IsCommandPaletteOpenProperty);
        set => SetValue(IsCommandPaletteOpenProperty, value);
    }

    private static readonly (string Page, string Key, string Icon, string GroupKey)[] SearchPages =
    [
        ("Dashboard", "Nav_Dashboard", "\uE80F", "Nav_Group_MonitoringGaming"),
        ("Performance", "Perf_Title", "\uE9D9", "Nav_Group_MonitoringGaming"),
        ("Games", "Ui_GameLibrary", "\uE7FC", "Nav_Group_MonitoringGaming"),
        ("Boost", "Ui_Automation", "\uE945", "Nav_Group_MonitoringGaming"),
        ("Optimizer", "Nav_Optimizer", "\uE9E9", "Nav_Group_SystemMgmt"),
        ("Cleaner", "Nav_Cleaner", "\uE74D", "Nav_Group_SystemMgmt"),
        ("Startup", "Nav_Startup", "\uE7E8", "Nav_Group_SystemMgmt"),
        ("Services", "Nav_Services", "\uE90F", "Nav_Group_SystemMgmt"),
        ("Debloat", "Nav_Debloat", "\uE74C", "Nav_Group_SystemMgmt"),
        ("Security", "Nav_Security", "\uEA18", "Nav_Group_SystemMgmt"),
        ("ScheduledTasks", "Task_Title", "\uE787", "Nav_Group_SystemMgmt"),
        ("Snapshots", "Nav_Snapshots", "\uE81C", "Nav_Group_HistoryRecovery"),
        ("Logs", "Ui_Activity", "\uE9F9", "Nav_Group_HistoryRecovery"),
        ("Settings", "Nav_Settings", "\uE713", "Nav_Settings")
    ];

    private sealed record SearchResult(string Title, string? Page, string Icon, string Category, string Shortcut, string? Game = null);

    private MainViewModel? _subscribedViewModel;
    private int _drawerAnimVersion;
    private int _paletteAnimVersion;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow() : this(new MainViewModel()) { }

    internal MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        _subscribedViewModel = model;
        model.PropertyChanged += OnViewModelPropertyChanged;
        AnimateDrawer(model.IsDrawerOpen, instant: true);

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
        Closed += (_, _) =>
        {
            if (_subscribedViewModel != null)
            {
                _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _subscribedViewModel = null;
            }
        };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsDrawerOpen) && sender is MainViewModel vm)
        {
            if (Dispatcher.CheckAccess()) AnimateDrawer(vm.IsDrawerOpen);
            else Dispatcher.BeginInvoke(() => AnimateDrawer(vm.IsDrawerOpen));
        }
    }

    private static Duration GetTransitionDuration(bool instant = false) =>
        instant || !SystemParameters.ClientAreaAnimation ? TimeSpan.Zero : OverlayDuration;

    private void AnimateDrawer(bool open, bool instant = false)
    {
        if (DetailDrawer == null || DetailDrawerTranslate == null) return;
        int version = ++_drawerAnimVersion;
        var duration = GetTransitionDuration(instant);
        var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };

        if (open) DetailDrawer.Visibility = Visibility.Visible;

        if (duration.TimeSpan == TimeSpan.Zero)
        {
            DetailDrawer.BeginAnimation(OpacityProperty, null);
            DetailDrawerTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            DetailDrawer.Opacity = open ? 1.0 : 0.0;
            DetailDrawerTranslate.X = open ? 0.0 : 28.0;
            if (!open) DetailDrawer.Visibility = Visibility.Collapsed;
            return;
        }

        var fade = new DoubleAnimation(open ? 1.0 : 0.0, duration) { EasingFunction = ease };
        var slide = new DoubleAnimation(open ? 0.0 : 28.0, duration) { EasingFunction = ease };
        if (!open)
        {
            fade.Completed += (_, _) =>
            {
                if (version == _drawerAnimVersion && _subscribedViewModel?.IsDrawerOpen != true)
                    DetailDrawer.Visibility = Visibility.Collapsed;
            };
        }
        DetailDrawer.BeginAnimation(OpacityProperty, fade);
        DetailDrawerTranslate.BeginAnimation(TranslateTransform.XProperty, slide);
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
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenCommandPalette();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (IsCommandPaletteOpen)
            {
                CloseCommandPalette();
                e.Handled = true;
            }
            else if (DataContext is MainViewModel { IsDrawerOpen: true } vm && vm.CloseDrawerCommand.CanExecute(null))
            {
                vm.CloseDrawerCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is RadioButton { Command: { } cmd } btn && cmd.CanExecute(btn.CommandParameter))
        {
            btn.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
            cmd.Execute(btn.CommandParameter);
            e.Handled = true;
        }
    }

    private void OpenCommandPaletteClick(object sender, RoutedEventArgs e) => OpenCommandPalette();

    private void CommandPaletteBackdropClick(object sender, MouseButtonEventArgs e) => CloseCommandPalette();

    private void OpenCommandPalette()
    {
        if (CommandPaletteOverlay == null || CommandPaletteInput == null || CommandPaletteDialog == null || CommandPaletteBackdrop == null || CommandPaletteTranslate == null) return;
        if (IsCommandPaletteOpen)
        {
            CommandPaletteInput.Focus();
            CommandPaletteInput.SelectAll();
            return;
        }

        int version = ++_paletteAnimVersion;
        IsCommandPaletteOpen = true;
        CommandPaletteOverlay.Visibility = Visibility.Visible;
        CommandPaletteInput.Clear();
        UpdateCommandPaletteResults();

        var duration = GetTransitionDuration();
        if (duration.TimeSpan == TimeSpan.Zero)
        {
            CommandPaletteBackdrop.BeginAnimation(OpacityProperty, null);
            CommandPaletteDialog.BeginAnimation(OpacityProperty, null);
            CommandPaletteTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            CommandPaletteBackdrop.Opacity = 1.0;
            CommandPaletteDialog.Opacity = 1.0;
            CommandPaletteTranslate.Y = 0.0;
        }
        else
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            CommandPaletteBackdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
            CommandPaletteDialog.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
            CommandPaletteTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-12.0, 0.0, duration) { EasingFunction = ease });
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (version == _paletteAnimVersion && IsCommandPaletteOpen)
            {
                CommandPaletteInput.Focus();
                CommandPaletteInput.SelectAll();
            }
        });
    }

    private void CloseCommandPalette()
    {
        if (CommandPaletteOverlay == null || CommandPaletteDialog == null || CommandPaletteBackdrop == null || CommandPaletteTranslate == null || !IsCommandPaletteOpen) return;
        int version = ++_paletteAnimVersion;
        IsCommandPaletteOpen = false;

        var duration = GetTransitionDuration();
        if (duration.TimeSpan == TimeSpan.Zero)
        {
            CommandPaletteBackdrop.BeginAnimation(OpacityProperty, null);
            CommandPaletteDialog.BeginAnimation(OpacityProperty, null);
            CommandPaletteTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            CommandPaletteBackdrop.Opacity = 0.0;
            CommandPaletteDialog.Opacity = 0.0;
            CommandPaletteTranslate.Y = -12.0;
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(0.0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (version == _paletteAnimVersion && !IsCommandPaletteOpen)
                CommandPaletteOverlay.Visibility = Visibility.Collapsed;
        };
        CommandPaletteBackdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, duration) { EasingFunction = ease });
        CommandPaletteDialog.BeginAnimation(OpacityProperty, fade);
        CommandPaletteTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10.0, duration) { EasingFunction = ease });
    }

    private void CommandPaletteInputChanged(object sender, TextChangedEventArgs e) => UpdateCommandPaletteResults();

    private void UpdateCommandPaletteResults()
    {
        if (CommandPaletteList == null || CommandPaletteInput == null || DataContext is not MainViewModel model) return;
        var query = CommandPaletteInput.Text.Trim();
        string gamesCategory = model.Loc["Palette_Category_Games"];

        var pageResults = SearchPages
            .Select(p => (p.Page, Title: model.Loc[p.Key], p.Icon, Category: model.Loc[p.GroupKey]))
            .Where(p => query.Length == 0
                || p.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || p.Page.Contains(query, StringComparison.OrdinalIgnoreCase)
                || p.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(p => new SearchResult(p.Title, p.Page, p.Icon, p.Category, "↵"));

        var gameResults = model.Games
            .Where(g => query.Length == 0
                || g.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || g.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(query.Length == 0 ? 5 : 8)
            .Select(g => new SearchResult(g.Name, "Games", "\uE7FC", gamesCategory, "↵", g.Name));

        var results = pageResults.Concat(gameResults).ToList();
        if (results.Count == 0)
            results.Add(new SearchResult(model.Loc["Ui_NoSearchResults"], null, "\uE721", string.Empty, string.Empty));

        CommandPaletteList.ItemsSource = results;
        CommandPaletteList.SelectedIndex = 0;
        if (CommandPaletteList.SelectedItem != null)
            CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
    }

    private void CommandPaletteInputKeyDown(object sender, KeyEventArgs e)
    {
        if (CommandPaletteList == null || CommandPaletteList.Items.Count == 0) return;
        if (e.Key is Key.Down or Key.Up)
        {
            CommandPaletteList.SelectedIndex = Math.Clamp(CommandPaletteList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, CommandPaletteList.Items.Count - 1);
            CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            ChooseCommandPaletteResult();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseCommandPalette();
            e.Handled = true;
        }
    }

    private void CommandPaletteResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && ItemsControl.ContainerFromElement(CommandPaletteList, src) is ListBoxItem item)
        {
            CommandPaletteList.SelectedItem = item.Content;
            ChooseCommandPaletteResult();
        }
    }

    private void CommandPaletteResultKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ChooseCommandPaletteResult(); e.Handled = true; }
        else if (e.Key == Key.Escape) { CloseCommandPalette(); e.Handled = true; }
    }

    private void ChooseCommandPaletteResult()
    {
        if (CommandPaletteList.SelectedItem is not SearchResult { Page: { } page } res || DataContext is not MainViewModel model) return;
        CloseCommandPalette();
        if (res.Game is { } game) model.OpenGameSearch(game);
        else if (page == "Games") model.OpenGameSearch(string.Empty);
        else model.NavigateCommand.Execute(page);
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeClick(object sender, RoutedEventArgs e) { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }
    private void CloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
    public void ApplyTitleBarTheme() => App.ApplyTitleBarTheme(this);
}
