using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Veloce.App.Controls;

public enum RevealMode
{
    Accordion,
    SlideDown,
    SlideUp,
    Pop,
    Fade
}

public sealed class MotionSettings : INotifyPropertyChanged
{
    private string _mode = "System";
    private bool _systemAnimationsEnabled = ReadSystemAnimationsEnabled();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Mode => _mode;

    public bool SystemAnimationsEnabled => _systemAnimationsEnabled;

    public bool IsEnabled =>
        string.Equals(_mode, "On", StringComparison.OrdinalIgnoreCase)
        || (!string.Equals(_mode, "Off", StringComparison.OrdinalIgnoreCase) && _systemAnimationsEnabled);

    public static string NormalizeMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "on" => "On",
        "off" => "Off",
        _ => "System"
    };

    public void SetMode(string? mode)
    {
        string normalized = NormalizeMode(mode);
        bool prevEnabled = IsEnabled;
        bool modeChanged = !string.Equals(_mode, normalized, StringComparison.Ordinal);
        if (!modeChanged) return;

        _mode = normalized;
        OnPropertyChanged(nameof(Mode));
        if (prevEnabled != IsEnabled)
            OnPropertyChanged(nameof(IsEnabled));
    }

    public void RefreshSystemPreference()
    {
        bool next = ReadSystemAnimationsEnabled();
        if (next == _systemAnimationsEnabled) return;

        bool prevEnabled = IsEnabled;
        _systemAnimationsEnabled = next;
        OnPropertyChanged(nameof(SystemAnimationsEnabled));
        if (prevEnabled != IsEnabled)
            OnPropertyChanged(nameof(IsEnabled));
    }

    internal void SetSystemPreferenceForTest(bool enabled)
    {
        bool prevEnabled = IsEnabled;
        bool sysChanged = _systemAnimationsEnabled != enabled;
        _systemAnimationsEnabled = enabled;
        if (sysChanged)
            OnPropertyChanged(nameof(SystemAnimationsEnabled));
        if (prevEnabled != IsEnabled)
            OnPropertyChanged(nameof(IsEnabled));
    }

    private static bool ReadSystemAnimationsEnabled()
    {
        try { return SystemParameters.ClientAreaAnimation; }
        catch { return true; }
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public static class Motion
{
    private const int EnumCurrentSettings = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    private static int _targetFrameRate = ReadDisplayRefreshRate();

    public static MotionSettings Settings { get; } = new();

    public static int TargetFrameRate => _targetFrameRate;

    public static int ClampRefreshRate(int hz) => Math.Clamp(hz <= 0 ? 60 : hz, 60, 144);

    public static void RefreshDisplayFrameRate() => _targetFrameRate = ReadDisplayRefreshRate();

    private static int ReadDisplayRefreshRate()
    {
        if (!OperatingSystem.IsWindows()) return 60;
        try
        {
            var devMode = new DEVMODEW
            {
                dmDeviceName = string.Empty,
                dmFormName = string.Empty,
                dmSize = (ushort)Marshal.SizeOf<DEVMODEW>()
            };
            if (EnumDisplaySettingsW(null, EnumCurrentSettings, ref devMode) && devMode.dmDisplayFrequency > 1)
                return ClampRefreshRate((int)Math.Min(devMode.dmDisplayFrequency, int.MaxValue));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return 60;
        }
        return 60;
    }

    public static T WithFrameRate<T>(T timeline) where T : Timeline
    {
        if (timeline != null)
            Timeline.SetDesiredFrameRate(timeline, _targetFrameRate);
        return timeline!;
    }

    private static readonly DependencyProperty TransientCacheVersionProperty = DependencyProperty.RegisterAttached(
        "TransientCacheVersion",
        typeof(int),
        typeof(Motion),
        new PropertyMetadata(0));

    private static readonly DependencyProperty TransientCacheProperty = DependencyProperty.RegisterAttached(
        "TransientCache",
        typeof(BitmapCache),
        typeof(Motion),
        new PropertyMetadata(null));

    public static void AttachTransientCache(FrameworkElement element, Timeline primaryTimeline)
    {
        if (element == null || primaryTimeline == null) return;
        var existingTransient = element.GetValue(TransientCacheProperty) as BitmapCache;
        if (element.CacheMode != null && !ReferenceEquals(element.CacheMode, existingTransient)) return;
        int version = (int)element.GetValue(TransientCacheVersionProperty) + 1;
        element.SetValue(TransientCacheVersionProperty, version);
        var cache = existingTransient ?? new BitmapCache { EnableClearType = true, SnapsToDevicePixels = true };
        element.SetValue(TransientCacheProperty, cache);
        element.CacheMode = cache;
        primaryTimeline.Completed += (_, _) =>
        {
            if ((int)element.GetValue(TransientCacheVersionProperty) == version && ReferenceEquals(element.CacheMode, cache))
            {
                element.CacheMode = null;
                element.ClearValue(TransientCacheProperty);
            }
        };
    }

    public static void ClearTransientCache(FrameworkElement element)
    {
        if (element == null) return;
        int version = (int)element.GetValue(TransientCacheVersionProperty) + 1;
        element.SetValue(TransientCacheVersionProperty, version);
        if (element.GetValue(TransientCacheProperty) is BitmapCache tc && ReferenceEquals(element.CacheMode, tc))
        {
            element.CacheMode = null;
            element.ClearValue(TransientCacheProperty);
        }
    }

    public static readonly TimeSpan DurationMicro = TimeSpan.FromMilliseconds(130);
    public static readonly TimeSpan DurationFast = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan DurationNormal = TimeSpan.FromMilliseconds(175);
    public static readonly TimeSpan DurationSidebar = TimeSpan.FromMilliseconds(200);

    public static readonly IEasingFunction EaseOutCubic = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });
    public static readonly IEasingFunction EaseInCubic = Freeze(new CubicEase { EasingMode = EasingMode.EaseIn });
    public static readonly IEasingFunction EaseOutQuart = Freeze(new QuarticEase { EasingMode = EasingMode.EaseOut });

    public static readonly DependencyProperty RevealProperty = DependencyProperty.RegisterAttached(
        "Reveal",
        typeof(bool?),
        typeof(Motion),
        new PropertyMetadata(null, OnRevealChanged));

    public static readonly DependencyProperty RevealModeProperty = DependencyProperty.RegisterAttached(
        "RevealMode",
        typeof(RevealMode),
        typeof(Motion),
        new PropertyMetadata(RevealMode.Accordion));

    private static readonly DependencyProperty RevealVersionProperty = DependencyProperty.RegisterAttached(
        "RevealVersion",
        typeof(int),
        typeof(Motion),
        new PropertyMetadata(0));

    private static readonly DependencyProperty RevealHookedProperty = DependencyProperty.RegisterAttached(
        "RevealHooked",
        typeof(bool),
        typeof(Motion),
        new PropertyMetadata(false));

    public static bool? GetReveal(DependencyObject element) => (bool?)element.GetValue(RevealProperty);
    public static void SetReveal(DependencyObject element, bool? value) => element.SetValue(RevealProperty, value);

    public static RevealMode GetRevealMode(DependencyObject element) => (RevealMode)element.GetValue(RevealModeProperty);
    public static void SetRevealMode(DependencyObject element, RevealMode value) => element.SetValue(RevealModeProperty, value);

    public static bool CanAnimate(FrameworkElement? element)
    {
        if (!Settings.IsEnabled || element == null) return false;
        if (element.Dispatcher.HasShutdownStarted || element.Dispatcher.HasShutdownFinished) return false;
        if (!element.IsLoaded) return false;
        var window = Window.GetWindow(element);
        return window == null || window.WindowState != WindowState.Minimized;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }

    private static void OnRevealChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el || e.NewValue is not bool visible) return;
        EnsureLifecycleHooks(el);

        if (!el.IsLoaded || !CanAnimate(el))
        {
            ApplyRevealImmediate(el, visible);
            return;
        }

        AnimateReveal(el, visible, GetRevealMode(el));
    }

    private static void EnsureLifecycleHooks(FrameworkElement el)
    {
        if ((bool)el.GetValue(RevealHookedProperty)) return;
        el.SetValue(RevealHookedProperty, true);
        el.Loaded += OnRevealElementLoaded;
        el.Unloaded += OnRevealElementUnloaded;
    }

    private static void OnRevealElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && GetReveal(el) is bool visible)
            ApplyRevealImmediate(el, visible);
    }

    private static void OnRevealElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        int nextVersion = (int)el.GetValue(RevealVersionProperty) + 1;
        el.SetValue(RevealVersionProperty, nextVersion);
        ClearRevealAnimations(el);
        if (GetReveal(el) is bool visible)
            ApplyRevealImmediate(el, visible);
    }

    private static void ClearRevealAnimations(FrameworkElement el)
    {
        ClearTransientCache(el);
        el.BeginAnimation(UIElement.OpacityProperty, null);
        el.BeginAnimation(FrameworkElement.HeightProperty, null);
        if (el.RenderTransform is TranslateTransform tt)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.YProperty, null);
        }
        else if (el.RenderTransform is ScaleTransform st)
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }
        else if (el.RenderTransform is TransformGroup group)
        {
            foreach (var child in group.Children)
            {
                if (child is ScaleTransform gst)
                {
                    gst.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    gst.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                }
                else if (child is TranslateTransform gtt)
                {
                    gtt.BeginAnimation(TranslateTransform.XProperty, null);
                    gtt.BeginAnimation(TranslateTransform.YProperty, null);
                }
            }
        }
    }

    private static void ApplyRevealImmediate(FrameworkElement el, bool visible)
    {
        int nextVersion = (int)el.GetValue(RevealVersionProperty) + 1;
        el.SetValue(RevealVersionProperty, nextVersion);
        ClearRevealAnimations(el);

        el.Height = double.NaN;
        el.Opacity = visible ? 1.0 : 0.0;
        el.IsHitTestVisible = visible;
        el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        if (el.RenderTransform is TranslateTransform tt)
        {
            tt.X = 0;
            tt.Y = 0;
        }
        else if (el.RenderTransform is ScaleTransform st)
        {
            st.ScaleX = 1;
            st.ScaleY = 1;
        }
        else if (el.RenderTransform is TransformGroup group)
        {
            foreach (var child in group.Children)
            {
                if (child is ScaleTransform gst) { gst.ScaleX = 1; gst.ScaleY = 1; }
                else if (child is TranslateTransform gtt) { gtt.X = 0; gtt.Y = 0; }
            }
        }
    }

    private static TranslateTransform EnsureTranslateTransform(FrameworkElement el)
    {
        if (el.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            return existing;
        var created = new TranslateTransform();
        el.RenderTransform = created;
        return created;
    }

    private static (ScaleTransform Scale, TranslateTransform Translate) EnsurePopTransforms(FrameworkElement el)
    {
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        if (el.RenderTransform is TransformGroup group && !group.IsFrozen
            && group.Children.Count >= 2
            && group.Children[0] is ScaleTransform s && !s.IsFrozen
            && group.Children[1] is TranslateTransform t && !t.IsFrozen)
        {
            return (s, t);
        }

        var scale = new ScaleTransform(1, 1);
        var translate = new TranslateTransform(0, 0);
        var nextGroup = new TransformGroup();
        nextGroup.Children.Add(scale);
        nextGroup.Children.Add(translate);
        el.RenderTransform = nextGroup;
        return (scale, translate);
    }

    private static void AnimateReveal(FrameworkElement el, bool visible, RevealMode mode)
    {
        int version = (int)el.GetValue(RevealVersionProperty) + 1;
        el.SetValue(RevealVersionProperty, version);

        if (visible)
        {
            el.Visibility = Visibility.Visible;
            el.IsHitTestVisible = true;
        }
        else
        {
            el.IsHitTestVisible = false;
        }

        void OnCloseCompleted(object? _, EventArgs __)
        {
            if ((int)el.GetValue(RevealVersionProperty) != version) return;
            if (GetReveal(el) == true) return;
            el.BeginAnimation(FrameworkElement.HeightProperty, null);
            el.Height = double.NaN;
            el.Visibility = Visibility.Collapsed;
        }

        switch (mode)
        {
            case RevealMode.Accordion:
                AnimateAccordion(el, visible, version, OnCloseCompleted);
                break;

            case RevealMode.SlideDown:
                AnimateSlide(el, visible, enterOffsetY: -10, exitOffsetY: -8, OnCloseCompleted);
                break;

            case RevealMode.SlideUp:
                AnimateSlide(el, visible, enterOffsetY: 10, exitOffsetY: 8, OnCloseCompleted);
                break;

            case RevealMode.Pop:
                AnimatePop(el, visible, OnCloseCompleted);
                break;

            case RevealMode.Fade:
                AnimateFade(el, visible, OnCloseCompleted);
                break;
        }
    }

    private static void AnimateAccordion(FrameworkElement el, bool visible, int version, EventHandler onCloseCompleted)
    {
        el.ClipToBounds = true;
        var tt = EnsureTranslateTransform(el);

        if (visible)
        {
            double startHeight = double.IsFinite(el.ActualHeight) && el.ActualHeight > 0 && el.Opacity > 0.05 ? el.ActualHeight : 0.0;
            el.BeginAnimation(FrameworkElement.HeightProperty, null);
            el.Height = double.NaN;

            double measureWidth = ResolveMeasureWidth(el);
            el.Measure(new Size(measureWidth, double.PositiveInfinity));
            double desiredHeight = el.DesiredSize.Height - el.Margin.Top - el.Margin.Bottom;

            if (double.IsFinite(desiredHeight) && desiredHeight > 0.5)
            {
                var heightAnim = WithFrameRate(new DoubleAnimation(startHeight, desiredHeight, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseOutQuart });
                heightAnim.Completed += (_, _) =>
                {
                    if ((int)el.GetValue(RevealVersionProperty) != version) return;
                    if (GetReveal(el) != true) return;
                    el.BeginAnimation(FrameworkElement.HeightProperty, null);
                    el.Height = double.NaN;
                };
                AttachTransientCache(el, heightAnim);
                el.BeginAnimation(FrameworkElement.HeightProperty, heightAnim);
            }

            el.BeginAnimation(UIElement.OpacityProperty, WithFrameRate(new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutCubic }));
            tt.BeginAnimation(TranslateTransform.YProperty, WithFrameRate(new DoubleAnimation(-6.0, 0.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseOutQuart }));
        }
        else
        {
            double startHeight = el.ActualHeight;
            if (!double.IsFinite(startHeight) || startHeight <= 0.5)
            {
                ApplyRevealImmediate(el, false);
                return;
            }

            var heightAnim = WithFrameRate(new DoubleAnimation(startHeight, 0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseInCubic });
            heightAnim.Completed += onCloseCompleted;
            AttachTransientCache(el, heightAnim);
            el.BeginAnimation(FrameworkElement.HeightProperty, heightAnim);
            el.BeginAnimation(UIElement.OpacityProperty, WithFrameRate(new DoubleAnimation(el.Opacity, 0.0, TimeSpan.FromMilliseconds(120)) { EasingFunction = EaseInCubic }));
            tt.BeginAnimation(TranslateTransform.YProperty, WithFrameRate(new DoubleAnimation(0.0, -4.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseInCubic }));
        }
    }

    private static double ResolveMeasureWidth(FrameworkElement el)
    {
        if (el.ActualWidth > 0 && double.IsFinite(el.ActualWidth))
            return el.ActualWidth;
        if (el.Parent is FrameworkElement parent && parent.ActualWidth > 0 && double.IsFinite(parent.ActualWidth))
        {
            double available = parent.ActualWidth - el.Margin.Left - el.Margin.Right;
            if (available > 0) return available;
        }
        return double.PositiveInfinity;
    }

    private static void AnimateSlide(FrameworkElement el, bool visible, double enterOffsetY, double exitOffsetY, EventHandler onCloseCompleted)
    {
        var tt = EnsureTranslateTransform(el);
        if (visible)
        {
            el.BeginAnimation(UIElement.OpacityProperty, WithFrameRate(new DoubleAnimation(0.0, 1.0, DurationNormal) { EasingFunction = EaseOutCubic }));
            tt.BeginAnimation(TranslateTransform.YProperty, WithFrameRate(new DoubleAnimation(enterOffsetY, 0.0, DurationNormal) { EasingFunction = EaseOutQuart }));
        }
        else
        {
            var fade = WithFrameRate(new DoubleAnimation(el.Opacity, 0.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseInCubic });
            fade.Completed += onCloseCompleted;
            el.BeginAnimation(UIElement.OpacityProperty, fade);
            tt.BeginAnimation(TranslateTransform.YProperty, WithFrameRate(new DoubleAnimation(0.0, exitOffsetY, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseInCubic }));
        }
    }

    private static void AnimatePop(FrameworkElement el, bool visible, EventHandler onCloseCompleted)
    {
        var (scale, tt) = EnsurePopTransforms(el);
        if (visible)
        {
            el.BeginAnimation(UIElement.OpacityProperty, WithFrameRate(new DoubleAnimation(0.0, 1.0, DurationNormal) { EasingFunction = EaseOutCubic }));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, WithFrameRate(new DoubleAnimation(0.92, 1.0, DurationNormal) { EasingFunction = EaseOutQuart }));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, WithFrameRate(new DoubleAnimation(0.92, 1.0, DurationNormal) { EasingFunction = EaseOutQuart }));
            tt.BeginAnimation(TranslateTransform.XProperty, WithFrameRate(new DoubleAnimation(8.0, 0.0, DurationNormal) { EasingFunction = EaseOutQuart }));
        }
        else
        {
            var fade = WithFrameRate(new DoubleAnimation(el.Opacity, 0.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseInCubic });
            fade.Completed += onCloseCompleted;
            el.BeginAnimation(UIElement.OpacityProperty, fade);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, WithFrameRate(new DoubleAnimation(0.94, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseInCubic }));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, WithFrameRate(new DoubleAnimation(0.94, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseInCubic }));
            tt.BeginAnimation(TranslateTransform.XProperty, WithFrameRate(new DoubleAnimation(4.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseInCubic }));
        }
    }

    private static void AnimateFade(FrameworkElement el, bool visible, EventHandler onCloseCompleted)
    {
        if (visible)
        {
            el.BeginAnimation(UIElement.OpacityProperty, WithFrameRate(new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutCubic }));
        }
        else
        {
            var fade = WithFrameRate(new DoubleAnimation(el.Opacity, 0.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = EaseInCubic });
            fade.Completed += onCloseCompleted;
            el.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }

    public static void PlayEntrance(FrameworkElement element, double offsetX = 0, double offsetY = 8, int durationMs = 170, double fromOpacity = 0.0)
    {
        if (!CanAnimate(element))
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            if (element.RenderTransform is TranslateTransform resetTt && !resetTt.IsFrozen)
            {
                resetTt.BeginAnimation(TranslateTransform.XProperty, null);
                resetTt.BeginAnimation(TranslateTransform.YProperty, null);
                resetTt.X = 0;
                resetTt.Y = 0;
            }
            return;
        }

        var duration = TimeSpan.FromMilliseconds(durationMs);
        element.BeginAnimation(UIElement.OpacityProperty, WithFrameRate(new DoubleAnimation(fromOpacity, 1.0, duration)
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.Stop
        }));

        if (offsetX != 0 || offsetY != 0)
        {
            var tt = EnsureTranslateTransform(element);
            if (offsetX != 0)
            {
                tt.BeginAnimation(TranslateTransform.XProperty, WithFrameRate(new DoubleAnimation(offsetX, 0.0, duration)
                {
                    EasingFunction = EaseOutQuart,
                    FillBehavior = FillBehavior.Stop
                }));
            }
            if (offsetY != 0)
            {
                tt.BeginAnimation(TranslateTransform.YProperty, WithFrameRate(new DoubleAnimation(offsetY, 0.0, duration)
                {
                    EasingFunction = EaseOutQuart,
                    FillBehavior = FillBehavior.Stop
                }));
            }
        }
    }

    public static void PlayRefreshFade(FrameworkElement element, double fromOpacity = 0.72, int durationMs = 140)
    {
        if (!CanAnimate(element))
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            return;
        }

        element.BeginAnimation(UIElement.OpacityProperty, WithFrameRate(new DoubleAnimation(fromOpacity, 1.0, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.Stop
        }));
    }

    public static void PulseSubtleFeedback(FrameworkElement element)
    {
        if (!CanAnimate(element)) return;
        element.BeginAnimation(UIElement.OpacityProperty, WithFrameRate(new DoubleAnimation(0.86, 1.0, DurationFast)
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.Stop
        }));
    }

    public static Border? FindParentCard(DependencyObject? source)
    {
        var cardStyle = Application.Current?.TryFindResource("SettingsCard") as Style;
        for (var current = source; current != null; current = GetParent(current))
        {
            if (current is Border border && (cardStyle == null || ReferenceEquals(border.Style, cardStyle)))
                return border;
        }
        return null;
    }

    public static void PulseParentCard(DependencyObject? source)
    {
        if (FindParentCard(source) is { } card)
            PulseSubtleFeedback(card);
    }

    private static DependencyObject? GetParent(DependencyObject obj) =>
        obj is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(obj) ?? LogicalTreeHelper.GetParent(obj)
            : LogicalTreeHelper.GetParent(obj);

    public static readonly DependencyProperty ToggleSlideProperty = DependencyProperty.RegisterAttached(
        "ToggleSlide",
        typeof(bool),
        typeof(Motion),
        new PropertyMetadata(false, OnToggleSlideChanged));

    public static bool GetToggleSlide(DependencyObject obj) => (bool)obj.GetValue(ToggleSlideProperty);
    public static void SetToggleSlide(DependencyObject obj, bool value) => obj.SetValue(ToggleSlideProperty, value);

    private static void OnToggleSlideChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Primitives.ToggleButton toggle) return;
        toggle.Loaded -= OnToggleLoaded;
        toggle.Checked -= OnToggleCheckedChanged;
        toggle.Unchecked -= OnToggleCheckedChanged;
        toggle.MouseEnter -= OnToggleHoverChanged;
        toggle.MouseLeave -= OnToggleHoverChanged;

        if ((bool)e.NewValue)
        {
            toggle.Loaded += OnToggleLoaded;
            toggle.Checked += OnToggleCheckedChanged;
            toggle.Unchecked += OnToggleCheckedChanged;
            toggle.MouseEnter += OnToggleHoverChanged;
            toggle.MouseLeave += OnToggleHoverChanged;
            if (toggle.IsLoaded)
                ApplyToggleVisual(toggle, animate: false);
        }
    }

    private static void OnToggleLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Primitives.ToggleButton toggle)
            ApplyToggleVisual(toggle, animate: false);
    }

    private static void OnToggleCheckedChanged(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Primitives.ToggleButton toggle)
            ApplyToggleVisual(toggle, animate: toggle.IsLoaded && Settings.IsEnabled);
    }

    private static (ScaleTransform Scale, TranslateTransform Translate) EnsureMutableToggleTransforms(FrameworkElement thumb)
    {
        if (thumb.RenderTransform is TransformGroup group && !group.IsFrozen &&
            group.Children.Count >= 2 &&
            group.Children[0] is ScaleTransform existingScale && !existingScale.IsFrozen &&
            group.Children[1] is TranslateTransform existingTranslate && !existingTranslate.IsFrozen)
        {
            return (existingScale, existingTranslate);
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var mutable = new TransformGroup();
        mutable.Children.Add(scale);
        mutable.Children.Add(translate);
        thumb.RenderTransform = mutable;
        return (scale, translate);
    }

    private static void OnToggleHoverChanged(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.ToggleButton toggle) return;
        if (toggle.Template?.FindName("Thumb", toggle) is not FrameworkElement thumb) return;
        var (scale, _) = EnsureMutableToggleTransforms(thumb);

        double target = toggle.IsMouseOver && toggle.IsEnabled ? 1.08 : 1.0;
        if (!Settings.IsEnabled || !toggle.IsLoaded)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = target;
            scale.ScaleY = target;
            return;
        }

        var animX = WithFrameRate(new DoubleAnimation(target, TimeSpan.FromMilliseconds(110)) { EasingFunction = EaseOutCubic });
        var animY = WithFrameRate(new DoubleAnimation(target, TimeSpan.FromMilliseconds(110)) { EasingFunction = EaseOutCubic });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
    }

    private static void ApplyToggleVisual(System.Windows.Controls.Primitives.ToggleButton toggle, bool animate)
    {
        if (toggle.Template == null) return;
        bool isOn = toggle.IsChecked == true;
        double targetX = isOn ? 20.0 : 0.0;
        double targetOpacity = isOn ? 1.0 : 0.0;

        var activeTrack = toggle.Template.FindName("ActiveTrack", toggle) as UIElement;
        var thumb = toggle.Template.FindName("Thumb", toggle) as FrameworkElement;
        TranslateTransform? translate = thumb != null ? EnsureMutableToggleTransforms(thumb).Translate : null;

        if (!animate)
        {
            if (translate != null)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.X = targetX;
            }
            if (activeTrack != null)
            {
                activeTrack.BeginAnimation(UIElement.OpacityProperty, null);
                activeTrack.Opacity = targetOpacity;
            }
            return;
        }

        if (translate != null)
        {
            var slide = WithFrameRate(new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(170)) { EasingFunction = EaseOutQuart });
            translate.BeginAnimation(TranslateTransform.XProperty, slide);
        }
        if (activeTrack != null)
        {
            var fade = WithFrameRate(new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(170)) { EasingFunction = EaseOutCubic });
            activeTrack.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }
}
