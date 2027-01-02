using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Veloce.App.Controls;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;
using Veloce.Core.Logging;

namespace Veloce.App;

public partial class MainWindow : Window
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWCP_ROUND = 2;
    private const int SM_CXSIZEFRAME = 32;
    private const int SM_CYSIZEFRAME = 33;
    private const int SM_CXPADDEDBORDER = 92;
    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint ABM_GETSTATE = 0x00000004;
    private const int ABS_AUTOHIDE = 0x00000001;
    private const double SidebarExpandedWidth = 232;
    private const double SidebarCollapsedWidth = 60;
    private static readonly Duration OverlayDuration = TimeSpan.FromMilliseconds(180);

    public static readonly DependencyProperty IsSidebarCollapsedProperty =
        DependencyProperty.Register(nameof(IsSidebarCollapsed), typeof(bool), typeof(MainWindow), new PropertyMetadata(true));

    public bool IsSidebarCollapsed
    {
        get => (bool)GetValue(IsSidebarCollapsedProperty);
        set => SetValue(IsSidebarCollapsedProperty, value);
    }

    public static readonly DependencyProperty SidebarTextOpacityProperty =
        DependencyProperty.Register(nameof(SidebarTextOpacity), typeof(double), typeof(MainWindow), new PropertyMetadata(0.0));

    public double SidebarTextOpacity
    {
        get => (double)GetValue(SidebarTextOpacityProperty);
        set => SetValue(SidebarTextOpacityProperty, value);
    }

    public static readonly DependencyProperty SidebarDividerOpacityProperty =
        DependencyProperty.Register(nameof(SidebarDividerOpacity), typeof(double), typeof(MainWindow), new PropertyMetadata(1.0));

    public double SidebarDividerOpacity
    {
        get => (double)GetValue(SidebarDividerOpacityProperty);
        set => SetValue(SidebarDividerOpacityProperty, value);
    }

    public static readonly DependencyProperty SidebarTextOffsetXProperty =
        DependencyProperty.Register(nameof(SidebarTextOffsetX), typeof(double), typeof(MainWindow), new PropertyMetadata(-6.0, OnSidebarTextOffsetXChanged));

    public double SidebarTextOffsetX
    {
        get => (double)GetValue(SidebarTextOffsetXProperty);
        set => SetValue(SidebarTextOffsetXProperty, value);
    }

    private static void OnSidebarTextOffsetXChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MainWindow mw && e.NewValue is double x)
        {
            foreach (var tt in mw._sidebarTextTransforms)
                tt.X = x;
        }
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

    private readonly List<TranslateTransform> _sidebarTextTransforms = [];
    private MainViewModel? _subscribedViewModel;
    private HwndSource? _hwndSource;
    private bool _maximizedBoundsHandled;
    private IInputElement? _previousFocusElement;
    private int _drawerAnimVersion;
    private int _paletteAnimVersion;
    private int _sidebarAnimVersion;
    private int _pageAnimVersion;
    private int _themeFadeVersion;
    private bool _isClosed;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    public MainWindow() : this(new MainViewModel()) { }

    internal MainWindow(MainViewModel model)
    {
        InitializeComponent();
        CollectSidebarTextTransforms();
        DataContext = model;
        _subscribedViewModel = model;
        model.PropertyChanged += OnViewModelPropertyChanged;
        LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
        AnimateSidebar(IsSidebarCollapsed, instant: true);
        AnimateDrawer(model.IsDrawerOpen && model.SelectedDrawerItem != null, instant: true);

        var workArea = SystemParameters.WorkArea;
        if (workArea.Width > 0 && workArea.Height > 0)
        {
            Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width));
            Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height));
        }

        StateChanged += OnWindowStateChanged;
        IsVisibleChanged += OnWindowIsVisibleChanged;
        Activated += OnWindowActivated;
        Deactivated += OnWindowDeactivated;
        SourceInitialized += OnWindowSourceInitialized;
        Closed += OnWindowClosed;

        UpdateMaximizeButtonState();
    }

    private void CollectSidebarTextTransforms()
    {
        _sidebarTextTransforms.Clear();
        var labelStyle = TryFindResource("SidebarLabelStyle") as Style;
        var headerStyle = TryFindResource("SidebarGroupHeaderStyle") as Style;

        void Attach(FrameworkElement el)
        {
            if (el.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            {
                _sidebarTextTransforms.Add(existing);
                return;
            }
            var tt = new TranslateTransform(SidebarTextOffsetX, 0);
            el.RenderTransform = tt;
            _sidebarTextTransforms.Add(tt);
        }

        if (SidebarBrandPanel != null) Attach(SidebarBrandPanel);
        if (SidebarStatusPanel != null) Attach(SidebarStatusPanel);

        void Walk(DependencyObject? node)
        {
            if (node == null) return;
            foreach (var child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is not DependencyObject childObj) continue;
                if (childObj is TextBlock tb && ((labelStyle != null && ReferenceEquals(tb.Style, labelStyle)) || (headerStyle != null && ReferenceEquals(tb.Style, headerStyle))))
                    Attach(tb);
                else
                    Walk(childObj);
            }
        }

        Walk(SidebarNavStack);
        Walk(SidebarFooterStack);
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (_isClosed) return;
        UpdateTelemetryVisibility();
        UpdateMaximizeButtonState();
        UpdateMaximizedLayout();
        ApplyWindowCornerPreference();
    }

    private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_isClosed) return;
        UpdateTelemetryVisibility();
    }

    private void OnWindowActivated(object? sender, EventArgs e) => UpdateActiveChromeTone(true);

    private void OnWindowDeactivated(object? sender, EventArgs e) => UpdateActiveChromeTone(false);

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (_isClosed) return;
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
        }
        ApplyTitleBarTheme();
        ApplyWindowCornerPreference();
        UpdateMaximizedLayout();
        UpdateMaximizeButtonState();
        UpdateActiveChromeTone(IsActive);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _drawerAnimVersion++;
        _paletteAnimVersion++;
        _sidebarAnimVersion++;
        _pageAnimVersion++;
        _themeFadeVersion++;
        _previousFocusElement = null;

        DetailDrawer?.BeginAnimation(OpacityProperty, null);
        DetailDrawerTranslate?.BeginAnimation(TranslateTransform.XProperty, null);
        CommandPaletteBackdrop?.BeginAnimation(OpacityProperty, null);
        CommandPaletteDialog?.BeginAnimation(OpacityProperty, null);
        CommandPaletteTranslate?.BeginAnimation(TranslateTransform.YProperty, null);
        SidebarShell?.BeginAnimation(WidthProperty, null);
        if (SidebarShell?.Clip is RectangleGeometry closedClip)
            closedClip.BeginAnimation(RectangleGeometry.RectProperty, null);
        SidebarOverlayBackdrop?.BeginAnimation(OpacityProperty, null);
        SidebarEdgeTranslate?.BeginAnimation(TranslateTransform.XProperty, null);
        SidebarToggleScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        SidebarToggleScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        PageHost?.BeginAnimation(OpacityProperty, null);
        PageHostTranslate?.BeginAnimation(TranslateTransform.YProperty, null);
        PageTitleText?.BeginAnimation(OpacityProperty, null);
        PageTitleTranslate?.BeginAnimation(TranslateTransform.XProperty, null);
        BeginAnimation(SidebarTextOpacityProperty, null);
        BeginAnimation(SidebarDividerOpacityProperty, null);
        BeginAnimation(SidebarTextOffsetXProperty, null);
        if (ThemeCrossfadeOverlay != null)
        {
            ThemeCrossfadeOverlay.BeginAnimation(OpacityProperty, null);
            ThemeCrossfadeOverlay.Source = null;
            ThemeCrossfadeOverlay.Visibility = Visibility.Collapsed;
        }
        _sidebarTextTransforms.Clear();

        StateChanged -= OnWindowStateChanged;
        IsVisibleChanged -= OnWindowIsVisibleChanged;
        Activated -= OnWindowActivated;
        Deactivated -= OnWindowDeactivated;
        SourceInitialized -= OnWindowSourceInitialized;
        Closed -= OnWindowClosed;
        LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;

        if (_subscribedViewModel != null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }
    }

    internal static (int MaxPosX, int MaxPosY, int MaxWidth, int MaxHeight) ComputeMaximizedBounds(
        int monitorLeft, int monitorTop, int monitorRight, int monitorBottom,
        int workLeft, int workTop, int workRight, int workBottom,
        bool autoHideTaskbar = false)
    {
        int posX = workLeft - monitorLeft;
        int posY = workTop - monitorTop;
        int width = Math.Max(0, workRight - workLeft);
        int height = Math.Max(0, workBottom - workTop);
        bool coversEntireMonitor = workLeft == monitorLeft && workTop == monitorTop && workRight == monitorRight && workBottom == monitorBottom;
        if (autoHideTaskbar && coversEntireMonitor && height > 1)
            height -= 1;
        return (posX, posY, width, height);
    }

    private static bool IsTaskbarAutoHide()
    {
        try
        {
            var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
            long state = SHAppBarMessage(ABM_GETSTATE, ref data).ToInt64();
            return (state & ABS_AUTOHIDE) != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            try
            {
                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref monitorInfo))
                    {
                        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                        var bounds = ComputeMaximizedBounds(
                            monitorInfo.rcMonitor.Left, monitorInfo.rcMonitor.Top,
                            monitorInfo.rcMonitor.Right, monitorInfo.rcMonitor.Bottom,
                            monitorInfo.rcWork.Left, monitorInfo.rcWork.Top,
                            monitorInfo.rcWork.Right, monitorInfo.rcWork.Bottom,
                            IsTaskbarAutoHide());
                        mmi.ptMaxPosition.X = bounds.MaxPosX;
                        mmi.ptMaxPosition.Y = bounds.MaxPosY;
                        mmi.ptMaxSize.X = bounds.MaxWidth;
                        mmi.ptMaxSize.Y = bounds.MaxHeight;
                        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: true);
                        _maximizedBoundsHandled = true;
                    }
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Logger.Warning($"Monitor bounds API unavailable: {ex.Message}", "MainWindow");
            }
        }
        // Leave handled=false so WPF continues enforcing MinWidth/MinHeight via ptMinTrackSize.
        return IntPtr.Zero;
    }

    private void OnLanguageChanged()
    {
        if (_isClosed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        void Apply()
        {
            if (_isClosed) return;
            UpdateMaximizeButtonState();
            if (IsCommandPaletteOpen) UpdateCommandPaletteResults();
            if (PageHost != null) Motion.PlayRefreshFade(PageHost);
            if (PageTitleText != null) Motion.PlayRefreshFade(PageTitleText);
        }
        if (Dispatcher.CheckAccess()) Apply();
        else Dispatcher.BeginInvoke(Apply);
    }

    private void UpdateMaximizeButtonState()
    {
        if (MaximizeButton == null) return;
        bool max = WindowState == WindowState.Maximized;
        MaximizeButton.Content = max ? "\uE923" : "\uE922";
        string label = LocalizationManager.Instance[max ? "Ui_RestoreWindow" : "Ui_Maximize"];
        MaximizeButton.ToolTip = label;
        AutomationProperties.SetName(MaximizeButton, label);
    }

    private void UpdateMaximizedLayout()
    {
        if (RootLayoutGrid == null) return;
        if (WindowState != WindowState.Maximized || _maximizedBoundsHandled)
        {
            RootLayoutGrid.Margin = new Thickness(0);
            return;
        }

        double padX = 7.0;
        double padY = 7.0;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            int padded = GetSystemMetrics(SM_CXPADDEDBORDER);
            int frameX = GetSystemMetrics(SM_CXSIZEFRAME) + padded;
            int frameY = GetSystemMetrics(SM_CYSIZEFRAME) + padded;
            if (frameX > 0) padX = Math.Clamp(frameX / scaleX, 4.0, 16.0);
            if (frameY > 0) padY = Math.Clamp(frameY / scaleY, 4.0, 16.0);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Logger.Warning($"GetSystemMetrics unavailable: {ex.Message}", "MainWindow");
        }
        RootLayoutGrid.Margin = new Thickness(padX, padY, padX, padY);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (e.PropertyName == nameof(MainViewModel.CurrentView))
        {
            if (Dispatcher.CheckAccess()) AnimatePageEntrance();
            else Dispatcher.BeginInvoke(() => { if (!_isClosed) AnimatePageEntrance(); });
        }
        if ((e.PropertyName == nameof(MainViewModel.IsDrawerOpen) || e.PropertyName == nameof(MainViewModel.SelectedDrawerItem)) && sender is MainViewModel vm)
        {
            bool shouldOpen = vm.IsDrawerOpen && vm.SelectedDrawerItem != null;
            if (Dispatcher.CheckAccess()) AnimateDrawer(shouldOpen);
            else Dispatcher.BeginInvoke(() => { if (!_isClosed) AnimateDrawer(vm.IsDrawerOpen && vm.SelectedDrawerItem != null); });
        }
    }

    private static Duration GetTransitionDuration(bool instant = false) =>
        instant || !Motion.Settings.IsEnabled ? TimeSpan.Zero : OverlayDuration;

    private void AnimatePageEntrance()
    {
        if (_isClosed || PageHost == null || PageTitleText == null) return;
        int version = ++_pageAnimVersion;
        if (!Motion.CanAnimate(PageHost))
        {
            PageHost.BeginAnimation(OpacityProperty, null);
            PageHostTranslate?.BeginAnimation(TranslateTransform.YProperty, null);
            if (PageHostTranslate != null) PageHostTranslate.Y = 0;
            PageTitleText.BeginAnimation(OpacityProperty, null);
            PageTitleTranslate?.BeginAnimation(TranslateTransform.XProperty, null);
            if (PageTitleTranslate != null) PageTitleTranslate.X = 0;
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            if (_isClosed || version != _pageAnimVersion || PageHost == null || PageTitleText == null || !Motion.CanAnimate(PageHost)) return;
            var hostFade = Motion.WithFrameRate(new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = Motion.EaseOutCubic,
                FillBehavior = FillBehavior.Stop
            });
            Motion.AttachTransientCache(PageHost, hostFade);
            PageHost.BeginAnimation(OpacityProperty, hostFade);
            PageHostTranslate?.BeginAnimation(TranslateTransform.YProperty, Motion.WithFrameRate(new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(175))
            {
                EasingFunction = Motion.EaseOutQuart,
                FillBehavior = FillBehavior.Stop
            }));
            PageTitleText.BeginAnimation(OpacityProperty, Motion.WithFrameRate(new DoubleAnimation(0.4, 1.0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = Motion.EaseOutCubic,
                FillBehavior = FillBehavior.Stop
            }));
            PageTitleTranslate?.BeginAnimation(TranslateTransform.XProperty, Motion.WithFrameRate(new DoubleAnimation(-6.0, 0.0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = Motion.EaseOutQuart,
                FillBehavior = FillBehavior.Stop
            }));
        }));
    }

    internal void BeginThemeCrossfade()
    {
        if (_isClosed || ThemeCrossfadeOverlay == null || RootLayoutGrid == null) return;
        if (!Motion.CanAnimate(RootLayoutGrid) || !IsVisible) return;

        double width = RootLayoutGrid.ActualWidth;
        double height = RootLayoutGrid.ActualHeight;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1) return;

        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            int pxW = Math.Max(1, (int)Math.Ceiling(width * scaleX));
            int pxH = Math.Max(1, (int)Math.Ceiling(height * scaleY));

            var rtb = new RenderTargetBitmap(pxW, pxH, 96.0 * scaleX, 96.0 * scaleY, PixelFormats.Pbgra32);
            rtb.Render(RootLayoutGrid);
            rtb.Freeze();

            _themeFadeVersion++;
            ThemeCrossfadeOverlay.BeginAnimation(OpacityProperty, null);
            ThemeCrossfadeOverlay.Source = rtb;
            ThemeCrossfadeOverlay.Opacity = 1.0;
            ThemeCrossfadeOverlay.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Theme crossfade capture skipped: {ex.Message}", "MainWindow");
            ThemeCrossfadeOverlay.Source = null;
            ThemeCrossfadeOverlay.Visibility = Visibility.Collapsed;
        }
    }

    internal void CompleteThemeCrossfade()
    {
        if (_isClosed || ThemeCrossfadeOverlay == null || ThemeCrossfadeOverlay.Visibility != Visibility.Visible) return;
        int version = ++_themeFadeVersion;

        if (!Motion.Settings.IsEnabled)
        {
            ThemeCrossfadeOverlay.BeginAnimation(OpacityProperty, null);
            ThemeCrossfadeOverlay.Source = null;
            ThemeCrossfadeOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var fade = Motion.WithFrameRate(new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(190)) { EasingFunction = Motion.EaseOutCubic });
        fade.Completed += (_, _) =>
        {
            if (!_isClosed && version == _themeFadeVersion && ThemeCrossfadeOverlay != null)
            {
                ThemeCrossfadeOverlay.BeginAnimation(OpacityProperty, null);
                ThemeCrossfadeOverlay.Source = null;
                ThemeCrossfadeOverlay.Visibility = Visibility.Collapsed;
            }
        };
        ThemeCrossfadeOverlay.BeginAnimation(OpacityProperty, fade);
    }

    private void AnimateDrawer(bool open, bool instant = false)
    {
        if (_isClosed || DetailDrawer == null || DetailDrawerTranslate == null) return;
        int version = ++_drawerAnimVersion;
        var duration = GetTransitionDuration(instant);
        var ease = open ? Motion.EaseOutCubic : Motion.EaseInCubic;

        if (open) DetailDrawer.Visibility = Visibility.Visible;

        if (duration.TimeSpan == TimeSpan.Zero)
        {
            Motion.ClearTransientCache(DetailDrawer);
            DetailDrawer.BeginAnimation(OpacityProperty, null);
            DetailDrawerTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            DetailDrawer.Opacity = open ? 1.0 : 0.0;
            DetailDrawerTranslate.X = open ? 0.0 : 28.0;
            if (!open) DetailDrawer.Visibility = Visibility.Collapsed;
            return;
        }

        var fade = Motion.WithFrameRate(new DoubleAnimation(open ? 1.0 : 0.0, duration) { EasingFunction = ease });
        var slide = Motion.WithFrameRate(new DoubleAnimation(open ? 0.0 : 28.0, duration) { EasingFunction = ease });
        if (!open)
        {
            fade.Completed += (_, _) =>
            {
                if (!_isClosed && version == _drawerAnimVersion && _subscribedViewModel?.IsDrawerOpen != true)
                    DetailDrawer.Visibility = Visibility.Collapsed;
            };
        }
        Motion.AttachTransientCache(DetailDrawer, fade);
        DetailDrawer.BeginAnimation(OpacityProperty, fade);
        DetailDrawerTranslate.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void UpdateActiveChromeTone(bool isActive)
    {
        if (_isClosed) return;
        double opacity = isActive ? 1.0 : 0.75;
        if (HeaderBarContent != null) HeaderBarContent.Opacity = opacity;
        if (SidebarHeaderContent != null) SidebarHeaderContent.Opacity = opacity;
        if (SidebarNavScroll != null) SidebarNavScroll.Opacity = opacity;
    }

    private void ApplyWindowCornerPreference()
    {
        if (_isClosed || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int preference = WindowState == WindowState.Maximized ? DWMWCP_DONOTROUND : DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Logger.Warning($"DWM corner preference unavailable: {ex.Message}", "MainWindow");
        }
    }

    private void ToggleSidebarClick(object sender, RoutedEventArgs e)
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        AnimateSidebar(IsSidebarCollapsed);
    }

    private void SidebarBackdropClick(object sender, MouseButtonEventArgs e)
    {
        if (!IsSidebarCollapsed)
        {
            IsSidebarCollapsed = true;
            AnimateSidebar(true);
            e.Handled = true;
        }
    }

    private void OnSidebarNavClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is RadioButton && !IsSidebarCollapsed)
        {
            IsSidebarCollapsed = true;
            AnimateSidebar(true);
        }
    }

    private void AnimateSidebar(bool collapsed, bool instant = false)
    {
        if (_isClosed || SidebarShell == null) return;
        int version = ++_sidebarAnimVersion;
        double targetWidth = collapsed ? SidebarCollapsedWidth : SidebarExpandedWidth;
        double targetEdgeX = targetWidth - 1.0;
        double targetTextOpacity = collapsed ? 0.0 : 1.0;
        double targetDividerOpacity = collapsed ? 1.0 : 0.0;
        double targetOffsetX = collapsed ? -6.0 : 0.0;
        double targetBackdropOpacity = collapsed ? 0.0 : 0.45;

        if (instant || !Motion.Settings.IsEnabled || !IsLoaded || WindowState == WindowState.Minimized)
        {
            SidebarShell.BeginAnimation(WidthProperty, null);
            if (SidebarShell.Clip is RectangleGeometry existingImmediateClip)
                existingImmediateClip.BeginAnimation(RectangleGeometry.RectProperty, null);
            SidebarShell.Clip = null;
            SidebarShell.Width = targetWidth;

            SidebarEdgeTranslate?.BeginAnimation(TranslateTransform.XProperty, null);
            if (SidebarEdgeTranslate != null) SidebarEdgeTranslate.X = targetEdgeX;

            if (SidebarOverlayBackdrop != null)
            {
                SidebarOverlayBackdrop.BeginAnimation(OpacityProperty, null);
                SidebarOverlayBackdrop.Opacity = targetBackdropOpacity;
                SidebarOverlayBackdrop.IsHitTestVisible = !collapsed;
                SidebarOverlayBackdrop.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            }

            BeginAnimation(SidebarTextOpacityProperty, null);
            BeginAnimation(SidebarDividerOpacityProperty, null);
            BeginAnimation(SidebarTextOffsetXProperty, null);
            SidebarToggleScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            SidebarToggleScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            SidebarTextOpacity = targetTextOpacity;
            SidebarDividerOpacity = targetDividerOpacity;
            SidebarTextOffsetX = targetOffsetX;
            if (SidebarToggleScale != null)
            {
                SidebarToggleScale.ScaleX = 1.0;
                SidebarToggleScale.ScaleY = 1.0;
            }
            return;
        }

        if (SidebarToggleScale != null)
        {
            var pressX = Motion.WithFrameRate(new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(140), FillBehavior = FillBehavior.Stop });
            pressX.KeyFrames.Add(new EasingDoubleKeyFrame(0.90, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55)), Motion.EaseOutCubic));
            pressX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)), Motion.EaseOutCubic));
            var pressY = Motion.WithFrameRate(pressX.Clone());
            SidebarToggleScale.BeginAnimation(ScaleTransform.ScaleXProperty, pressX);
            SidebarToggleScale.BeginAnimation(ScaleTransform.ScaleYProperty, pressY);
        }

        // Pure overlay drawer over permanent 60px rail: zero MainContentColumn reflow or BitmapCache churn.
        double startClipW = SidebarShell.Clip is RectangleGeometry existingClip && existingClip.Rect.Width > 0
            ? existingClip.Rect.Width
            : (SidebarShell.ActualWidth > 0 ? SidebarShell.ActualWidth : (collapsed ? SidebarExpandedWidth : SidebarCollapsedWidth));
        double clipHeight = Math.Max(1.0, RootLayoutGrid.ActualHeight > 0 ? RootLayoutGrid.ActualHeight : ActualHeight);

        SidebarShell.BeginAnimation(WidthProperty, null);
        SidebarShell.Width = SidebarExpandedWidth;

        var clipGeom = new RectangleGeometry(new Rect(0, 0, startClipW, clipHeight));
        SidebarShell.Clip = clipGeom;

        var clipAnim = Motion.WithFrameRate(new RectAnimation(
            new Rect(0, 0, startClipW, clipHeight),
            new Rect(0, 0, targetWidth, clipHeight),
            Motion.DurationSidebar)
        { EasingFunction = Motion.EaseOutQuart });

        clipAnim.Completed += (_, _) =>
        {
            if (!_isClosed && version == _sidebarAnimVersion)
            {
                SidebarShell.Clip = null;
                SidebarShell.Width = targetWidth;
            }
        };
        clipGeom.BeginAnimation(RectangleGeometry.RectProperty, clipAnim);

        if (SidebarEdgeTranslate != null)
        {
            var edgeAnim = Motion.WithFrameRate(new DoubleAnimation(startClipW - 1.0, targetEdgeX, Motion.DurationSidebar)
            { EasingFunction = Motion.EaseOutQuart });
            SidebarEdgeTranslate.BeginAnimation(TranslateTransform.XProperty, edgeAnim);
        }

        if (SidebarOverlayBackdrop != null)
        {
            if (!collapsed)
            {
                SidebarOverlayBackdrop.Visibility = Visibility.Visible;
                SidebarOverlayBackdrop.IsHitTestVisible = true;
                var scrimIn = Motion.WithFrameRate(new DoubleAnimation(targetBackdropOpacity, Motion.DurationSidebar) { EasingFunction = Motion.EaseOutCubic });
                SidebarOverlayBackdrop.BeginAnimation(OpacityProperty, scrimIn);
            }
            else
            {
                SidebarOverlayBackdrop.IsHitTestVisible = false;
                var scrimOut = Motion.WithFrameRate(new DoubleAnimation(0.0, Motion.DurationSidebar) { EasingFunction = Motion.EaseInCubic });
                scrimOut.Completed += (_, _) =>
                {
                    if (!_isClosed && version == _sidebarAnimVersion && IsSidebarCollapsed && SidebarOverlayBackdrop != null)
                        SidebarOverlayBackdrop.Visibility = Visibility.Collapsed;
                };
                SidebarOverlayBackdrop.BeginAnimation(OpacityProperty, scrimOut);
            }
        }

        if (collapsed)
        {
            BeginAnimation(SidebarTextOpacityProperty, Motion.WithFrameRate(new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(85)) { EasingFunction = Motion.EaseInCubic }));
            BeginAnimation(SidebarTextOffsetXProperty, Motion.WithFrameRate(new DoubleAnimation(-6.0, TimeSpan.FromMilliseconds(85)) { EasingFunction = Motion.EaseInCubic }));
            BeginAnimation(SidebarDividerOpacityProperty, Motion.WithFrameRate(new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)) { BeginTime = TimeSpan.FromMilliseconds(60), EasingFunction = Motion.EaseOutCubic }));
        }
        else
        {
            BeginAnimation(SidebarDividerOpacityProperty, Motion.WithFrameRate(new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(80)) { EasingFunction = Motion.EaseInCubic }));
            BeginAnimation(SidebarTextOpacityProperty, Motion.WithFrameRate(new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)) { BeginTime = TimeSpan.FromMilliseconds(50), EasingFunction = Motion.EaseOutCubic }));
            BeginAnimation(SidebarTextOffsetXProperty, Motion.WithFrameRate(new DoubleAnimation(-6.0, 0.0, TimeSpan.FromMilliseconds(160)) { BeginTime = TimeSpan.FromMilliseconds(40), EasingFunction = Motion.EaseOutQuart }));
        }
    }

    private void UpdateTelemetryVisibility() { if (DataContext is MainViewModel model) model.SetTelemetryVisibility(IsVisible && WindowState != WindowState.Minimized); }

    private bool IsTextInputFocused(DependencyObject? source)
    {
        for (var current = source; current != null; current = GetVisualOrLogicalParent(current))
        {
            if (ReferenceEquals(current, CommandPaletteInput)) return false;
            if (current is TextBoxBase tb && !tb.IsReadOnly) return true;
            if (current is PasswordBox) return true;
            if (current is ComboBox cb && (cb.IsDropDownOpen || cb.IsEditable)) return true;
            if (current is ComboBoxItem) return true;
        }
        return false;
    }

    private static bool IsOpenComboBoxFocused(DependencyObject? source)
    {
        for (var current = source; current != null; current = GetVisualOrLogicalParent(current))
        {
            if (current is ComboBox { IsDropDownOpen: true }) return true;
            if (current is ComboBoxItem) return true;
        }
        return false;
    }

    private static DependencyObject? GetVisualOrLogicalParent(DependencyObject obj) =>
        obj is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(obj) ?? LogicalTreeHelper.GetParent(obj)
            : LogicalTreeHelper.GetParent(obj);

    private bool IsDescendantOfOverlay(DependencyObject? element)
    {
        for (var current = element; current != null; current = GetVisualOrLogicalParent(current))
            if (ReferenceEquals(current, CommandPaletteOverlay)) return true;
        return false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key effectiveKey = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        var focusSource = e.OriginalSource as DependencyObject ?? Keyboard.FocusedElement as DependencyObject;

        if (effectiveKey == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!IsCommandPaletteOpen && IsTextInputFocused(focusSource)) return;
            OpenCommandPalette();
            e.Handled = true;
        }
        else if (effectiveKey == Key.Escape)
        {
            if (IsCommandPaletteOpen)
            {
                CloseCommandPalette(restoreFocus: true);
                e.Handled = true;
            }
            else if (!IsOpenComboBoxFocused(focusSource) && DataContext is MainViewModel { IsDrawerOpen: true } vm && vm.CloseDrawerCommand.CanExecute(null))
            {
                vm.CloseDrawerCommand.Execute(null);
                e.Handled = true;
            }
            else if (!IsOpenComboBoxFocused(focusSource) && !IsSidebarCollapsed)
            {
                IsSidebarCollapsed = true;
                AnimateSidebar(true);
                e.Handled = true;
            }
        }
        else if (!IsCommandPaletteOpen && effectiveKey == Key.Enter && Keyboard.FocusedElement is RadioButton { Command: { } cmd } btn && cmd.CanExecute(btn.CommandParameter))
        {
            btn.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            cmd.Execute(btn.CommandParameter);
            e.Handled = true;
        }
    }

    private void OpenCommandPaletteClick(object sender, RoutedEventArgs e) => OpenCommandPalette();

    private void CommandPaletteBackdropClick(object sender, MouseButtonEventArgs e)
    {
        CloseCommandPalette(restoreFocus: true);
        e.Handled = true;
    }

    private void OpenCommandPalette()
    {
        if (_isClosed || CommandPaletteOverlay == null || CommandPaletteInput == null || CommandPaletteDialog == null || CommandPaletteBackdrop == null || CommandPaletteTranslate == null) return;
        if (IsCommandPaletteOpen)
        {
            CommandPaletteInput.Focus();
            CommandPaletteInput.SelectAll();
            return;
        }

        if (Keyboard.FocusedElement is DependencyObject focused && !IsDescendantOfOverlay(focused))
            _previousFocusElement = Keyboard.FocusedElement;
        else
            _previousFocusElement = null;

        int version = ++_paletteAnimVersion;
        IsCommandPaletteOpen = true;
        CommandPaletteOverlay.Visibility = Visibility.Visible;
        bool wasEmpty = CommandPaletteInput.Text.Length == 0;
        CommandPaletteInput.Clear();
        if (wasEmpty) UpdateCommandPaletteResults();

        var duration = GetTransitionDuration();
        if (duration.TimeSpan == TimeSpan.Zero)
        {
            Motion.ClearTransientCache(CommandPaletteDialog);
            CommandPaletteBackdrop.BeginAnimation(OpacityProperty, null);
            CommandPaletteDialog.BeginAnimation(OpacityProperty, null);
            CommandPaletteTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            CommandPaletteBackdrop.Opacity = 1.0;
            CommandPaletteDialog.Opacity = 1.0;
            CommandPaletteTranslate.Y = 0.0;
        }
        else
        {
            var ease = Motion.EaseOutCubic;
            var dialogFade = Motion.WithFrameRate(new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease });
            Motion.AttachTransientCache(CommandPaletteDialog, dialogFade);
            CommandPaletteBackdrop.BeginAnimation(OpacityProperty, Motion.WithFrameRate(new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease }));
            CommandPaletteDialog.BeginAnimation(OpacityProperty, dialogFade);
            CommandPaletteTranslate.BeginAnimation(TranslateTransform.YProperty, Motion.WithFrameRate(new DoubleAnimation(-12.0, 0.0, duration) { EasingFunction = ease }));
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed && version == _paletteAnimVersion && IsCommandPaletteOpen)
            {
                CommandPaletteInput.Focus();
                CommandPaletteInput.SelectAll();
            }
        });
    }

    private void CloseCommandPalette(bool restoreFocus = false)
    {
        if (_isClosed || CommandPaletteOverlay == null || CommandPaletteDialog == null || CommandPaletteBackdrop == null || CommandPaletteTranslate == null || !IsCommandPaletteOpen) return;
        int version = ++_paletteAnimVersion;
        IsCommandPaletteOpen = false;
        var restoreTarget = restoreFocus ? _previousFocusElement : null;
        _previousFocusElement = null;

        var duration = GetTransitionDuration();
        if (duration.TimeSpan == TimeSpan.Zero)
        {
            Motion.ClearTransientCache(CommandPaletteDialog);
            CommandPaletteBackdrop.BeginAnimation(OpacityProperty, null);
            CommandPaletteDialog.BeginAnimation(OpacityProperty, null);
            CommandPaletteTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            CommandPaletteBackdrop.Opacity = 0.0;
            CommandPaletteDialog.Opacity = 0.0;
            CommandPaletteTranslate.Y = -12.0;
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
        }
        else
        {
            var ease = Motion.EaseInCubic;
            var fade = Motion.WithFrameRate(new DoubleAnimation(0.0, duration) { EasingFunction = ease });
            fade.Completed += (_, _) =>
            {
                if (!_isClosed && version == _paletteAnimVersion && !IsCommandPaletteOpen)
                    CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            };
            Motion.AttachTransientCache(CommandPaletteDialog, fade);
            CommandPaletteBackdrop.BeginAnimation(OpacityProperty, Motion.WithFrameRate(new DoubleAnimation(0.0, duration) { EasingFunction = ease }));
            CommandPaletteDialog.BeginAnimation(OpacityProperty, fade);
            CommandPaletteTranslate.BeginAnimation(TranslateTransform.YProperty, Motion.WithFrameRate(new DoubleAnimation(-10.0, duration) { EasingFunction = ease }));
        }

        if (restoreTarget is UIElement { IsVisible: true, IsEnabled: true, Focusable: true } uiTarget)
            uiTarget.Focus();
    }

    private void CommandPaletteInputChanged(object sender, TextChangedEventArgs e)
    {
        if (IsCommandPaletteOpen) UpdateCommandPaletteResults();
    }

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
            .Where(g => g != null && (query.Length == 0
                || g.Name?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true
                || g.ProcessName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
            .Take(query.Length == 0 ? 5 : 8)
            .Select(g => new SearchResult(g.Name ?? string.Empty, "Games", "\uE7FC", gamesCategory, "↵", g.Name));

        var results = pageResults.Concat(gameResults).ToList();
        if (results.Count == 0)
        {
            CommandPaletteList.ItemsSource = Array.Empty<SearchResult>();
            CommandPaletteList.SelectedIndex = -1;
            CommandPaletteList.Visibility = Visibility.Collapsed;
            if (CommandPaletteEmptyState != null) CommandPaletteEmptyState.Visibility = Visibility.Visible;
            return;
        }

        if (CommandPaletteEmptyState != null) CommandPaletteEmptyState.Visibility = Visibility.Collapsed;
        CommandPaletteList.Visibility = Visibility.Visible;
        CommandPaletteList.ItemsSource = results;
        CommandPaletteList.SelectedIndex = 0;
        if (CommandPaletteList.SelectedItem != null)
            CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
    }

    private void MoveCommandPaletteSelection(int delta)
    {
        if (CommandPaletteList == null) return;
        int count = CommandPaletteList.Items.Count;
        if (count == 0) return;
        int current = CommandPaletteList.SelectedIndex;
        int next = current < 0
            ? (delta > 0 ? 0 : count - 1)
            : (current + delta + count) % count;
        CommandPaletteList.SelectedIndex = next;
        if (CommandPaletteList.SelectedItem != null)
            CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
    }

    private void CommandPaletteInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseCommandPalette(restoreFocus: true);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            ChooseCommandPaletteResult();
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Down or Key.Up)
        {
            MoveCommandPaletteSelection(e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
        }
    }

    private void CommandPaletteResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && ItemsControl.ContainerFromElement(CommandPaletteList, src) is ListBoxItem item)
        {
            CommandPaletteList.SelectedItem = item.Content;
            ChooseCommandPaletteResult();
            e.Handled = true;
        }
    }

    private void CommandPaletteResultKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ChooseCommandPaletteResult(); e.Handled = true; }
        else if (e.Key == Key.Escape) { CloseCommandPalette(restoreFocus: true); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up) { MoveCommandPaletteSelection(e.Key == Key.Down ? 1 : -1); e.Handled = true; }
    }

    private void ChooseCommandPaletteResult()
    {
        if (CommandPaletteList == null || CommandPaletteList.SelectedItem is not SearchResult { Page: { } page } res || DataContext is not MainViewModel model) return;
        CloseCommandPalette(restoreFocus: false);
        if (res.Game is { } game) model.OpenGameSearch(game);
        else if (page == "Games") model.OpenGameSearch(string.Empty);
        else model.NavigateCommand.Execute(page);
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeClick(object sender, RoutedEventArgs e) { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }
    private void CloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
    public void ApplyTitleBarTheme() { if (!_isClosed) App.ApplyTitleBarTheme(this); }
}
