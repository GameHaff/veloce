using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Microsoft.Win32;
using Veloce.App.Cli;
using Veloce.App.Controls;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.SingleInstance;

namespace Veloce.App;

public partial class App : Application
{
    private const string ShowWindowEventName = @"Local\Veloce_Gaming_System_Optimizer_ShowWindow";
    private const long MaxAuxLogBytes = 2 * 1024 * 1024;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19, DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private static readonly object BootLogLock = new(), CrashLogLock = new();

    private MainViewModel? _mainViewModel;
    private SingleInstanceMutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private RegisteredWaitHandle? _showWindowWaitHandle;
    private TrayIcon? _trayIcon;
    private GlobalHotkeyManager? _hotkeyManager;
    private bool _windowStylesLoaded, _hidingMainWindow, _exiting, _shutdownComplete, _windowWasMaximized, _userPreferenceSubscribed;
    private Rect? _windowBounds;
    public static bool IsSafeMode { get; set; }

    public App() => InitializeComponent();

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AllocConsole();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(int dwProcessId);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static bool IsSystemLightTheme()
    {
        try { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"); return key?.GetValue("AppsUseLightTheme") is 1; }
        catch { return false; }
    }

    internal static bool IsDarkThemeActive()
    {
        string theme = ConfigurationManager.Current.Theme ?? "Dark";
        if (theme.Equals("Dark", StringComparison.OrdinalIgnoreCase)) return true;
        if (theme.Equals("Light", StringComparison.OrdinalIgnoreCase)) return false;
        return !theme.Equals("System", StringComparison.OrdinalIgnoreCase) || !IsSystemLightTheme();
    }

    internal static void ApplyTitleBarTheme(Window? window) => ApplyTitleBarTheme(window, IsDarkThemeActive());

    private static void ApplyTitleBarTheme(Window? window, bool isDark)
    {
        if (window == null) return;
        try { IntPtr hwnd = new WindowInteropHelper(window).Handle; if (hwnd != IntPtr.Zero) { int dark = isDark ? 1 : 0; DwmSetWindowAttribute(hwnd, Environment.OSVersion.Version.Build >= 18985 ? DWMWA_USE_IMMERSIVE_DARK_MODE : DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref dark, sizeof(int)); } } catch { }
    }

    public static void ApplyTheme(string? themeMode)
    {
        try
        {
            if (Current is not { } app) return;
            string mode = string.IsNullOrWhiteSpace(themeMode) ? "Dark" : themeMode;
            bool useLight = mode.Equals("Light", StringComparison.OrdinalIgnoreCase) || (mode.Equals("System", StringComparison.OrdinalIgnoreCase) && IsSystemLightTheme());
            string dictName = useLight ? "Colors.Light.xaml" : "Colors.Dark.xaml";
            var next = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/{dictName}", UriKind.Absolute) };
            var dicts = app.Resources.MergedDictionaries;
            int existingIndex = -1;
            for (int i = 0; i < dicts.Count; i++)
            {
                if (dicts[i].Source != null && dicts[i].Source.OriginalString.Contains("Colors.", StringComparison.OrdinalIgnoreCase))
                {
                    existingIndex = i;
                    break;
                }
            }
            bool themeChanged = existingIndex >= 0 && dicts[existingIndex].Source?.OriginalString.Contains(dictName, StringComparison.OrdinalIgnoreCase) != true;
            var crossfadeTargets = themeChanged ? app.Windows.OfType<MainWindow>().ToList() : null;
            if (crossfadeTargets != null)
            {
                foreach (var mw in crossfadeTargets) mw.BeginThemeCrossfade();
            }

            if (existingIndex >= 0) dicts[existingIndex] = next;
            else dicts.Insert(0, next);
            Logger.Debug($"Applied theme: {dictName}", "App");
            Logger.Debug($"[ThemeSnapshot] Mode={mode} (File={dictName}) | BgMain={app.TryFindResource("BgMainBrush")} | Surface={app.TryFindResource("SurfaceBrush")} | Card={app.TryFindResource("BgCardBrush")} | Border={app.TryFindResource("BorderBrush")} | Text={app.TryFindResource("TextPrimaryBrush")}", "App");
            foreach (Window w in app.Windows)
            {
                ApplyTitleBarTheme(w, !useLight);
                RefreshThemeAwareBindings(w);
            }
            if (crossfadeTargets != null)
            {
                foreach (var mw in crossfadeTargets) mw.CompleteThemeCrossfade();
            }
        }
        catch (Exception ex) { Logger.Error($"Failed to apply theme {themeMode}: {ex.Message}", "App"); }
    }

    private static void RefreshThemeAwareBindings(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            var localValues = current.GetLocalValueEnumerator();
            while (localValues.MoveNext())
            {
                var entry = localValues.Current;
                if (BindingOperations.GetBindingExpression(current, entry.Property) is { ParentBinding.Converter: IThemeAwareConverter } expr)
                    expr.UpdateTarget();
            }

            if (current is Visual || current is Visual3D)
            {
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                    stack.Push(VisualTreeHelper.GetChild(current, i));
            }
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_exiting) return;
        Motion.RefreshDisplayFrameRate();
    }

    private void OnSystemUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_exiting) return;
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { if (!_exiting) Motion.Settings.RefreshSystemPreference(); }));
        }
        if (e.Category != UserPreferenceCategory.General) return;
        if (!string.Equals(ConfigurationManager.Current.Theme, "System", StringComparison.OrdinalIgnoreCase)) return;
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { if (!_exiting) ApplyTheme("System"); }));
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        SetupCrashHandlers();
        string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? Assembly.GetExecutingAssembly().Location;
        var ver = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "2.0.0.0";
        string fileVer = File.Exists(exePath) ? FileVersionInfo.GetVersionInfo(exePath).FileVersion ?? "2.0.0.0" : "2.0.0.0";
        DateTime writeTime = File.Exists(exePath) ? File.GetLastWriteTime(exePath) : DateTime.Now;
        bool isSingleFile = !File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Veloce.dll"));
        LogBoot("==========================================================");
        LogBoot("Veloce Application Starting");
        LogBoot($"Executable: {exePath}");
        LogBoot($"Assembly Version: {ver} | File Version: {fileVer}");
        LogBoot($"Build Timestamp: {writeTime:yyyy-MM-dd HH:mm:ss}");
        LogBoot($"Deployment: {(isSingleFile ? "Standalone Single-File" : "Framework Release")}");
        LogBoot("==========================================================");

        if (e.Args.Any(a => a.Equals("--console", StringComparison.OrdinalIgnoreCase) || a.Equals("-c", StringComparison.OrdinalIgnoreCase)) && !AttachConsole(-1)) AllocConsole();
        IsSafeMode = e.Args.Any(a => a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase) || a.Equals("/safe", StringComparison.OrdinalIgnoreCase) || a.Equals("-safe", StringComparison.OrdinalIgnoreCase));
        if (IsSafeMode) { LogBoot("SAFE MODE ENABLED"); Logger.Warning("Veloce is running in SAFE MODE. Advanced hooks & automation are disabled.", "App"); }

        LogBoot("Configuration loading");
        try { _ = ConfigurationManager.Current; Motion.Settings.SetMode(ConfigurationManager.Current.UiAnimationMode); } catch (Exception ex) { LogBoot($"Configuration error (recovered): {ex.Message}"); }
        LogBoot("Localization loading");
        try { var lang = ConfigurationManager.Current.Language; if (string.Equals(lang, "en-US", StringComparison.OrdinalIgnoreCase)) LocalizationManager.Instance.CurrentLanguage = "en-US"; else if (string.Equals(lang, "ko-KR", StringComparison.OrdinalIgnoreCase)) LocalizationManager.Instance.CurrentLanguage = "ko-KR"; }
        catch (Exception ex) { LogBoot($"Localization error (recovered): {ex.Message}"); }

        if (HeadlessCliRunner.IsHeadlessCommand(e.Args))
        {
            if (!Console.IsOutputRedirected) AttachConsole(-1);
            int code = Task.Run(() => HeadlessCliRunner.ExecuteAsync(e.Args, Console.Out)).GetAwaiter().GetResult();
            Logger.Flush(TimeSpan.FromSeconds(2)); Shutdown(code); return;
        }

        LogBoot("Single instance check");
        try
        {
            _singleInstanceMutex = new SingleInstanceMutex();
            if (!_singleInstanceMutex.IsFirstInstance())
            {
                Logger.Info("Secondary instance launched. Signaling primary instance and exiting cleanly.", "App");
                SignalPrimaryInstanceShowWindow();
                _singleInstanceMutex.Dispose(); _singleInstanceMutex = null; Shutdown(0); return;
            }
        }
        catch (Exception ex) { LogBoot($"Single instance check warning: {ex.Message}"); }

        bool startMinimized = !IsSafeMode && (ConfigurationManager.Current.StartMinimizedToTray || e.Args.Any(a => a.Equals("-tray", StringComparison.OrdinalIgnoreCase) || a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) || a.Equals("/minimized", StringComparison.OrdinalIgnoreCase) || a.Equals("-silent", StringComparison.OrdinalIgnoreCase)));
        var model = _mainViewModel = new MainViewModel();
        StartShowWindowListener(model);
        if (!IsSafeMode)
        {
            try { _trayIcon = new TrayIcon(() => ShowMainWindow(model), HideMainWindow, ExitFromTray, () => MainWindow?.IsVisible == true); model.NotifyUserAction = (t, b) => _trayIcon.ShowNotification(t, b); model.SetTrayTooltipAction = tip => _trayIcon.SetTooltip(tip); ShutdownMode = ShutdownMode.OnExplicitShutdown; }
            catch (Exception ex) { LogBoot($"Could not initialize the tray: {ex.Message}"); startMinimized = false; }
            try
            {
                _hotkeyManager = new GlobalHotkeyManager();
                _hotkeyManager.CaptureHotkeyPressed += () => _ = model.ToggleHotkeyCaptureAsync();
                model.ApplyCaptureHotkeyPreference = enabled => _hotkeyManager?.SetEnabled(enabled) ?? false;
                model.SyncCaptureHotkeyRegistration();
            }
            catch (Exception ex) { LogBoot($"Global hotkey initialization warning: {ex.Message}"); }
        }
        if (!startMinimized) { if (!ShowMainWindow(model)) return; } else LogBoot("Starting minimized to tray");
        LogBoot("Startup complete");
        base.OnStartup(e);
    }

    private static void SignalPrimaryInstanceShowWindow() { try { using var e = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName); e.Set(); } catch { } }

    private void StartShowWindowListener(MainViewModel model)
    {
        try
        {
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
            _showWindowWaitHandle = ThreadPool.RegisterWaitForSingleObject(_showWindowEvent, (_, timedOut) =>
            {
                if (timedOut || _exiting) return;
                try { if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { if (!_exiting) ShowMainWindow(model); })); } catch { }
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex) { LogBoot($"Show-window listener warning: {ex.Message}"); }
    }

    private static Rect ClampBoundsToVirtualScreen(Rect bounds)
    {
        double vL = SystemParameters.VirtualScreenLeft, vT = SystemParameters.VirtualScreenTop, vW = Math.Max(760, SystemParameters.VirtualScreenWidth), vH = Math.Max(500, SystemParameters.VirtualScreenHeight);
        double w = Math.Clamp(bounds.Width, 760, vW), h = Math.Clamp(bounds.Height, 500, vH);
        return new(Math.Clamp(bounds.Left, vL, vL + Math.Max(0, vW - w)), Math.Clamp(bounds.Top, vT, vT + Math.Max(0, vH - h)), w, h);
    }

    private bool ShowMainWindow(MainViewModel model)
    {
        try
        {
            if (!_windowStylesLoaded)
            {
                ApplyTheme(ConfigurationManager.Current.Theme);
                Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Theme.xaml", UriKind.Absolute) });
                if (!_userPreferenceSubscribed)
                {
                    SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
                    SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
                    _userPreferenceSubscribed = true;
                }
                _windowStylesLoaded = true;
            }
            if (MainWindow == null)
            {
                var created = MainWindow = new MainWindow(model);
                if (_windowBounds is { IsEmpty: false } b) { var c = ClampBoundsToVirtualScreen(b); (created.Width, created.Height, created.Left, created.Top, created.WindowStartupLocation) = (c.Width, c.Height, c.Left, c.Top, WindowStartupLocation.Manual); }
                if (_windowWasMaximized) created.WindowState = WindowState.Maximized;
                created.Closing += async (_, args) => { if (_hidingMainWindow || _shutdownComplete) return; args.Cancel = true; if (_exiting) return; if (_trayIcon != null) { QueueHideMainWindow(created); return; } await ShutdownFromUserAsync("WindowClosing"); };
                created.StateChanged += (_, _) => { if (created.WindowState != WindowState.Minimized) _windowWasMaximized = created.WindowState == WindowState.Maximized; else QueueHideMainWindow(created); };
                created.Closed += (_, _) => { if (!_hidingMainWindow && _trayIcon != null) ExitFromTray(); };
            }
            var win = MainWindow;
            if (!win.IsVisible) { win.Show(); LogBoot("MainWindow shown"); }
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
            return true;
        }
        catch (Exception ex)
        {
            LogCrash("CRITICAL: MainWindow creation failed", ex);
            MessageBox.Show($"Veloce failed to initialize main user interface:\n\n{ex.Message}\n\nCheck logs at %LOCALAPPDATA%\\Veloce\\Logs", "Veloce Startup Error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return false;
        }
    }

    private void QueueHideMainWindow(Window window) { if (_trayIcon != null && !_hidingMainWindow && !_exiting) Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { if (!_exiting && ReferenceEquals(MainWindow, window)) HideMainWindow(); })); }

    private void HideMainWindow()
    {
        if (MainWindow is not { } window) return;
        _windowBounds = window.RestoreBounds;
        if (window.WindowState != WindowState.Minimized) _windowWasMaximized = window.WindowState == WindowState.Maximized;
        _hidingMainWindow = true;
        try { MainWindow = null; window.Close(); } finally { _hidingMainWindow = false; }
    }

    private async Task ShutdownFromUserAsync(string origin)
    {
        if (_exiting) return;
        _exiting = true;
        try { if (_mainViewModel != null) await _mainViewModel.ShutdownAsync(); } catch (Exception ex) { LogCrash(origin, ex); }
        finally { _shutdownComplete = true; Logger.Flush(TimeSpan.FromSeconds(2)); Shutdown(); }
    }

    private async void ExitFromTray() => await ShutdownFromUserAsync("ExitFromTray");

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (e.Cancel) return;
        _exiting = true; _mainViewModel?.ShutdownForSessionEnd(TimeSpan.FromSeconds(3)); Logger.Flush(TimeSpan.FromSeconds(1));
    }

    private void SetupCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(
            args.ExceptionObject is Exception ? "AppDomain.CurrentDomain.UnhandledException" : "AppDomain.UnhandledException",
            args.ExceptionObject as Exception ?? new Exception($"Non-exception object: {args.ExceptionObject}"));
        DateTime lastDialogTime = DateTime.MinValue; string lastDialogMsg = string.Empty; object dialogLock = new();
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
            lock (dialogLock) { var now = DateTime.UtcNow; string msg = args.Exception.Message; if (msg == lastDialogMsg && (now - lastDialogTime).TotalSeconds < 5) return; (lastDialogMsg, lastDialogTime) = (msg, now); }
            var loc = LocalizationManager.Instance;
            MessageBox.Show(string.Format(loc["App_UiError_Body"], args.Exception.Message), loc["App_UiError_Title"], MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { LogCrash("TaskScheduler.UnobservedTaskException", args.Exception); args.SetObserved(); };
    }

    internal static void AppendStartupLog(string content) => AppendRotatedLog("startup.log", content, BootLogLock);

    internal static void AppendRotatedLog(string fileName, string content, object syncLock)
    {
        try
        {
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Veloce\Logs");
            lock (syncLock)
            {
                Directory.CreateDirectory(logDir);
                string filePath = Path.Combine(logDir, fileName);
                if (new FileInfo(filePath) is { Exists: true, Length: >= MaxAuxLogBytes }) File.Move(filePath, Path.Combine(logDir, Path.GetFileNameWithoutExtension(fileName) + "_previous" + Path.GetExtension(fileName)), overwrite: true);
                File.AppendAllText(filePath, content);
            }
        }
        catch { }
    }

    private static void LogBoot(string stage) { string msg = $"[BOOT] {stage}"; Logger.Debug(msg, "App"); AppendStartupLog($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}\n"); }

    private static void LogCrash(string source, Exception ex)
    {
        string crashInfo = $"================ CRASH REPORT [{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ================\nSource: {source}\nType: {ex.GetType().FullName}\nMessage: {ex.Message}\nOS: {Environment.OSVersion} (64-bit: {Environment.Is64BitOperatingSystem})\n.NET: {Environment.Version}\nStackTrace:\n{ex.StackTrace}\nInnerException: {ex.InnerException?.ToString() ?? "None"}\n\n";
        Logger.Error(crashInfo, "CrashHandler"); AppendRotatedLog("crash.log", crashInfo, CrashLogLock);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true; Logger.Info("Veloce Application Shutting Down.", "App");
        if (_userPreferenceSubscribed)
        {
            SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _userPreferenceSubscribed = false;
        }
        try { _showWindowWaitHandle?.Unregister(null); } catch { }
        _showWindowWaitHandle = null;
        _showWindowEvent?.Dispose(); _showWindowEvent = null;
        _hotkeyManager?.Dispose(); _hotkeyManager = null;
        _mainViewModel?.Dispose(); _mainViewModel = null;
        _trayIcon?.Dispose(); _trayIcon = null;
        _singleInstanceMutex?.Dispose(); _singleInstanceMutex = null;
        Logger.Flush(TimeSpan.FromSeconds(2));
        base.OnExit(e);
    }
}
