using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Veloce.App.Cli;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.SingleInstance;

namespace Veloce.App
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
        }

        private const string ShowWindowEventName = @"Local\Veloce_Gaming_System_Optimizer_ShowWindow";
        private const long MaxAuxLogBytes = 2 * 1024 * 1024;
        private static readonly object BootLogLock = new();
        private static readonly object CrashLogLock = new();

        private MainViewModel? _mainViewModel;
        private SingleInstanceMutex? _singleInstanceMutex;
        private EventWaitHandle? _showWindowEvent;
        private RegisteredWaitHandle? _showWindowWaitHandle;
        private TrayIcon? _trayIcon;
        private bool _windowStylesLoaded;
        private bool _hidingMainWindow;
        private bool _exiting;
        private Rect? _windowBounds;
        private bool _windowWasMaximized;
        public static bool IsSafeMode { get; set; } = false;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        internal static bool IsDarkThemeActive()
        {
            string theme = ConfigurationManager.Current.Theme ?? "Dark";
            if (theme.Equals("Dark", StringComparison.OrdinalIgnoreCase)) return true;
            if (theme.Equals("Light", StringComparison.OrdinalIgnoreCase)) return false;
            if (theme.Equals("System", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                    var val = key?.GetValue("AppsUseLightTheme");
                    if (val is int intVal && intVal == 1) return false;
                }
                catch { }
            }
            return true;
        }

        internal static void ApplyTitleBarTheme(Window? window)
        {
            if (window == null) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                int useImmersiveDarkMode = IsDarkThemeActive() ? 1 : 0;
                if (Environment.OSVersion.Version.Build >= 18985)
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useImmersiveDarkMode, sizeof(int));
                else
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useImmersiveDarkMode, sizeof(int));
            }
            catch { }
        }

        public static void ApplyTheme(string themeMode)
        {
            try
            {
                var app = Application.Current;
                if (app == null) return;

                bool useLight = false;
                if (themeMode.Equals("Light", StringComparison.OrdinalIgnoreCase))
                {
                    useLight = true;
                }
                else if (themeMode.Equals("System", StringComparison.OrdinalIgnoreCase))
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                    if (key != null)
                    {
                        var val = key.GetValue("AppsUseLightTheme");
                        if (val != null && (int)val == 1)
                        {
                            useLight = true;
                        }
                    }
                }

                string dictName = useLight ? "Colors.Light.xaml" : "Colors.Dark.xaml";
                string sourceUri = $"pack://application:,,,/Themes/{dictName}";

                // Find existing color dictionary and replace it
                var dictionaries = app.Resources.MergedDictionaries;
                var colorDict = dictionaries.FirstOrDefault(d => d.Source != null && d.Source.OriginalString.Contains("Colors."));

                if (colorDict != null)
                {
                    dictionaries.Remove(colorDict);
                }

                dictionaries.Insert(0, new ResourceDictionary { Source = new Uri(sourceUri, UriKind.Absolute) });
                Logger.Info($"Applied theme: {dictName}", "App");

                var bg = app.TryFindResource("BgMainBrush");
                var surf = app.TryFindResource("SurfaceBrush");
                var card = app.TryFindResource("BgCardBrush");
                var border = app.TryFindResource("BorderBrush");
                var text = app.TryFindResource("TextPrimaryBrush");
                Logger.Info($"[ThemeSnapshot] Mode={themeMode} (File={dictName}) | BgMain={bg} | Surface={surf} | Card={card} | Border={border} | Text={text}", "App");

                foreach (Window window in app.Windows)
                {
                    if (window is MainWindow mw) mw.ApplyTitleBarTheme();
                    else ApplyTitleBarTheme(window);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to apply theme {themeMode}: {ex.Message}", "App");
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            // 1. Setup Global Crash Traps First
            SetupCrashHandlers();

            // 2. Log Executable Identity & Diagnostics
            string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? Assembly.GetExecutingAssembly().Location;
            var asm = Assembly.GetExecutingAssembly();
            var ver = asm.GetName().Version?.ToString() ?? "2.0.0.0";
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

            // 3. Parse command line arguments
            if (e.Args.Any(a => a.Equals("--console", StringComparison.OrdinalIgnoreCase) || a.Equals("-c", StringComparison.OrdinalIgnoreCase)))
            {
                if (!AttachConsole(-1))
                {
                    AllocConsole();
                }
            }

            IsSafeMode = e.Args.Any(a =>
                a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/safe", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("-safe", StringComparison.OrdinalIgnoreCase));

            if (IsSafeMode)
            {
                LogBoot("SAFE MODE ENABLED");
                Logger.Warning("Veloce is running in SAFE MODE. Advanced hooks & automation are disabled.", "App");
            }

            // 4. Load Configuration with Graceful Fallback
            LogBoot("Configuration loading");
            try
            {
                _ = ConfigurationManager.Current;
            }
            catch (Exception ex)
            {
                LogBoot($"Configuration error (recovered): {ex.Message}");
            }

            // 5. Load Localization with Saved Setting and Fallback
            LogBoot("Localization loading");
            try
            {
                var loc = LocalizationManager.Instance;
                var savedLanguage = ConfigurationManager.Current.Language;
                if (string.Equals(savedLanguage, "en-US", StringComparison.OrdinalIgnoreCase))
                    loc.CurrentLanguage = "en-US";
                else if (string.Equals(savedLanguage, "ko-KR", StringComparison.OrdinalIgnoreCase))
                    loc.CurrentLanguage = "ko-KR";
            }
            catch (Exception ex)
            {
                LogBoot($"Localization error (recovered): {ex.Message}");
            }

            // 5b. Intercept Headless CLI Commands before single-instance mutex and WPF UI creation
            if (HeadlessCliRunner.IsHeadlessCommand(e.Args))
            {
                if (!Console.IsOutputRedirected)
                    AttachConsole(-1);

                int cliExitCode = Task.Run(() => HeadlessCliRunner.ExecuteAsync(e.Args, Console.Out)).GetAwaiter().GetResult();
                Logger.Flush(TimeSpan.FromSeconds(2));
                Shutdown(cliExitCode);
                return;
            }

            // 6. Single Instance Check & Wake-Up Signal
            LogBoot("Single instance check");
            try
            {
                _singleInstanceMutex = new SingleInstanceMutex();
                if (!_singleInstanceMutex.IsFirstInstance())
                {
                    Logger.Info("Secondary instance launched. Signaling primary instance and exiting cleanly.", "App");
                    SignalPrimaryInstanceShowWindow();
                    _singleInstanceMutex.Dispose();
                    _singleInstanceMutex = null;
                    Shutdown(0);
                    return;
                }
            }
            catch (Exception ex)
            {
                LogBoot($"Single instance check warning: {ex.Message}");
            }

            bool startMinimized = !IsSafeMode && (ConfigurationManager.Current.StartMinimizedToTray || e.Args.Any(a =>
                a.Equals("-tray", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/minimized", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("-silent", StringComparison.OrdinalIgnoreCase)));

            var model = new MainViewModel();
            _mainViewModel = model;
            StartShowWindowListener(model);

            if (!IsSafeMode)
            {
                try
                {
                    _trayIcon = new TrayIcon(() => ShowMainWindow(model), HideMainWindow, ExitFromTray,
                        () => MainWindow?.IsVisible == true);
                    ShutdownMode = ShutdownMode.OnExplicitShutdown;
                }
                catch (Exception ex)
                {
                    LogBoot($"Could not initialize the tray: {ex.Message}");
                    startMinimized = false;
                }
            }

            if (!startMinimized)
            {
                if (!ShowMainWindow(model)) return;
            }
            else
            {
                LogBoot("Starting minimized to tray");
            }

            LogBoot("Startup complete");
            base.OnStartup(e);
        }

        private static void SignalPrimaryInstanceShowWindow()
        {
            try
            {
                using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
                showEvent.Set();
            }
            catch { }
        }

        private void StartShowWindowListener(MainViewModel model)
        {
            try
            {
                _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
                _showWindowWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                    _showWindowEvent,
                    (_, timedOut) =>
                    {
                        if (timedOut || _exiting) return;
                        try
                        {
                            if (!Dispatcher.HasShutdownStarted)
                            {
                                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                                {
                                    if (!_exiting) ShowMainWindow(model);
                                }));
                            }
                        }
                        catch { }
                    },
                    null,
                    Timeout.Infinite,
                    executeOnlyOnce: false);
            }
            catch (Exception ex)
            {
                LogBoot($"Show-window listener warning: {ex.Message}");
            }
        }

        private static Rect ClampBoundsToVirtualScreen(Rect bounds)
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vWidth = Math.Max(760, SystemParameters.VirtualScreenWidth);
            double vHeight = Math.Max(500, SystemParameters.VirtualScreenHeight);

            double width = Math.Clamp(bounds.Width, 760, vWidth);
            double height = Math.Clamp(bounds.Height, 500, vHeight);
            double left = Math.Clamp(bounds.Left, vLeft, vLeft + Math.Max(0, vWidth - width));
            double top = Math.Clamp(bounds.Top, vTop, vTop + Math.Max(0, vHeight - height));
            return new Rect(left, top, width, height);
        }

        private bool ShowMainWindow(MainViewModel model)
        {
            try
            {
                if (!_windowStylesLoaded)
                {
                    ApplyTheme(ConfigurationManager.Current.Theme);
                    Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/Themes/Theme.xaml", UriKind.Absolute)
                    });
                    _windowStylesLoaded = true;
                }

                if (MainWindow == null)
                {
                    var created = new MainWindow(model);
                    MainWindow = created;
                    if (_windowBounds is { IsEmpty: false } bounds)
                    {
                        var clamped = ClampBoundsToVirtualScreen(bounds);
                        created.Width = clamped.Width;
                        created.Height = clamped.Height;
                        created.Left = clamped.Left;
                        created.Top = clamped.Top;
                        created.WindowStartupLocation = WindowStartupLocation.Manual;
                    }
                    if (_windowWasMaximized) created.WindowState = WindowState.Maximized;
                    created.Closing += async (_, args) =>
                    {
                        if (_exiting || _hidingMainWindow) return;
                        if (_trayIcon != null)
                        {
                            args.Cancel = true;
                            QueueHideMainWindow(created);
                            return;
                        }

                        args.Cancel = true;
                        _exiting = true;
                        try { await model.ShutdownAsync(); }
                        catch (Exception ex) { LogCrash("WindowClosing", ex); }
                        finally
                        {
                            Logger.Flush(TimeSpan.FromSeconds(2));
                            Shutdown();
                        }
                    };
                    created.StateChanged += (_, _) =>
                    {
                        if (created.WindowState != WindowState.Minimized)
                            _windowWasMaximized = created.WindowState == WindowState.Maximized;
                        else
                            QueueHideMainWindow(created);
                    };
                    created.Closed += (_, _) => { if (!_hidingMainWindow && _trayIcon != null) ExitFromTray(); };
                }
                var window = MainWindow;
                if (!window.IsVisible)
                {
                    window.Show();
                    LogBoot("MainWindow shown");
                }
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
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

        private void QueueHideMainWindow(Window window)
        {
            if (_trayIcon == null || _hidingMainWindow || _exiting) return;

            // Closing the window again inside its Closing event is not allowed by WPF.
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (!_exiting && ReferenceEquals(MainWindow, window)) HideMainWindow();
            }));
        }

        private void HideMainWindow()
        {
            if (MainWindow is not { } window) return;
            _windowBounds = window.RestoreBounds;
            if (window.WindowState != WindowState.Minimized)
                _windowWasMaximized = window.WindowState == WindowState.Maximized;
            _hidingMainWindow = true;
            try
            {
                MainWindow = null;
                window.Close();
            }
            finally { _hidingMainWindow = false; }
        }

        private async void ExitFromTray()
        {
            if (_exiting) return;
            _exiting = true;
            try
            {
                if (_mainViewModel != null)
                    await _mainViewModel.ShutdownAsync();
            }
            catch (Exception ex)
            {
                LogCrash("ExitFromTray", ex);
            }
            finally
            {
                Logger.Flush(TimeSpan.FromSeconds(2));
                Shutdown();
            }
        }

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            base.OnSessionEnding(e);
            if (!e.Cancel)
            {
                _exiting = true;
                _mainViewModel?.ShutdownForSessionEnd(TimeSpan.FromSeconds(3));
                Logger.Flush(TimeSpan.FromSeconds(1));
            }
        }

        private void SetupCrashHandlers()
        {
            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    LogCrash("AppDomain.CurrentDomain.UnhandledException", ex);
                }
                else
                {
                    LogCrash("AppDomain.UnhandledException", new Exception($"Non-exception object: {args.ExceptionObject}"));
                }
            };

            DateTime lastDialogTime = DateTime.MinValue;
            string lastDialogMsg = string.Empty;
            int suppressedCount = 0;
            object dialogLock = new object();

            DispatcherUnhandledException += (s, args) =>
            {
                LogCrash("DispatcherUnhandledException", args.Exception);
                args.Handled = true; // Prevent process sudden death

                lock (dialogLock)
                {
                    var now = DateTime.UtcNow;
                    string msg = args.Exception.Message;
                    if (msg == lastDialogMsg && (now - lastDialogTime).TotalSeconds < 5)
                    {
                        suppressedCount++;
                        return;
                    }

                    lastDialogMsg = msg;
                    lastDialogTime = now;
                }

                var loc = LocalizationManager.Instance;
                MessageBox.Show(string.Format(loc["App_UiError_Body"], args.Exception.Message), loc["App_UiError_Title"], MessageBoxButton.OK, MessageBoxImage.Warning);
            };

            TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                LogCrash("TaskScheduler.UnobservedTaskException", args.Exception);
                args.SetObserved(); // Prevent task crash
            };
        }

        private static void AppendRotatedLog(string fileName, string content, object syncLock)
        {
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Veloce\Logs");
                lock (syncLock)
                {
                    Directory.CreateDirectory(logDir);
                    string filePath = Path.Combine(logDir, fileName);
                    var info = new FileInfo(filePath);
                    if (info.Exists && info.Length >= MaxAuxLogBytes)
                    {
                        string backup = Path.Combine(logDir, Path.GetFileNameWithoutExtension(fileName) + "_previous" + Path.GetExtension(fileName));
                        File.Move(filePath, backup, overwrite: true);
                    }
                    File.AppendAllText(filePath, content);
                }
            }
            catch { }
        }

        private static void LogBoot(string stage)
        {
            string msg = $"[BOOT] {stage}";
            Logger.Info(msg, "App");
            AppendRotatedLog("startup.log", $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}\n", BootLogLock);
        }

        private static void LogCrash(string source, Exception ex)
        {
            string crashInfo = $"================ CRASH REPORT [{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ================\n" +
                               $"Source: {source}\n" +
                               $"Type: {ex.GetType().FullName}\n" +
                               $"Message: {ex.Message}\n" +
                               $"OS: {Environment.OSVersion} (64-bit: {Environment.Is64BitOperatingSystem})\n" +
                               $".NET: {Environment.Version}\n" +
                               $"StackTrace:\n{ex.StackTrace}\n" +
                               $"InnerException: {ex.InnerException?.ToString() ?? "None"}\n\n";

            Logger.Error(crashInfo, "CrashHandler");
            AppendRotatedLog("crash.log", crashInfo, CrashLogLock);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _exiting = true;
            Logger.Info("Veloce Application Shutting Down.", "App");
            try
            {
                _showWindowWaitHandle?.Unregister(null);
            }
            catch { }
            _showWindowWaitHandle = null;
            _showWindowEvent?.Dispose();
            _showWindowEvent = null;
            _mainViewModel?.Dispose();
            _mainViewModel = null;
            _trayIcon?.Dispose();
            _trayIcon = null;
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
            Logger.Flush(TimeSpan.FromSeconds(2));
            base.OnExit(e);
        }
    }
}
