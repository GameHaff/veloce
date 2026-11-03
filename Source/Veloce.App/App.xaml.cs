using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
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

        private SingleInstanceMutex? _singleInstanceMutex;
        private TrayIconService? _tray;
        private bool _shutdownStarted;

        public static bool IsSafeMode { get; set; } = false;

        /// <summary>True once a real exit was requested (tray "Exit", session end). Window close then quits.</summary>
        public static bool IsExiting { get; private set; }

        public static string ExecutablePath =>
            Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? Path.Combine(AppContext.BaseDirectory, "Veloce.exe");

        public static string VersionString
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v == null ? "v1.1.0" : $"v{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        public static bool IsLightThemeActive(string themeMode)
        {
            if (themeMode.Equals("Light", StringComparison.OrdinalIgnoreCase)) return true;
            if (!themeMode.Equals("System", StringComparison.OrdinalIgnoreCase)) return false;

            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int val && val == 1;
            }
            catch
            {
                return false;
            }
        }

        public static void ApplyTheme(string themeMode)
        {
            try
            {
                var app = Application.Current;
                if (app == null) return;

                string dictName = IsLightThemeActive(themeMode) ? "Colors.Light.xaml" : "Colors.Dark.xaml";
                string sourceUri = $"pack://application:,,,/Themes/{dictName}";

                // Replace the existing color dictionary
                var dictionaries = app.Resources.MergedDictionaries;
                var colorDict = dictionaries.FirstOrDefault(d => d.Source != null && d.Source.OriginalString.Contains("Colors."));
                if (colorDict != null)
                {
                    dictionaries.Remove(colorDict);
                }

                dictionaries.Insert(0, new ResourceDictionary { Source = new Uri(sourceUri, UriKind.Absolute) });
                Logger.Info($"Applied theme: {themeMode} ({dictName})", "App");

                if (app.MainWindow is MainWindow mw)
                {
                    mw.ApplyTitleBarTheme();
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to apply theme {themeMode}: {ex.Message}", "App");
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            // 1. Global crash traps first
            SetupCrashHandlers();

            // 2. Single instance: hand over to the running instance and quit
            _singleInstanceMutex = new SingleInstanceMutex();
            if (!_singleInstanceMutex.IsFirstInstance())
            {
                Logger.Info("Secondary instance launched. Activating the running instance and exiting.", "App");
                SingleInstanceMutex.SignalExistingInstance();
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                Shutdown(0);
                return;
            }
            _singleInstanceMutex.ActivationRequested += () => Dispatcher.BeginInvoke(ShowMainWindow);

            // 3. Diagnostics
            string exePath = ExecutablePath;
            bool isSingleFile = !File.Exists(Path.Combine(AppContext.BaseDirectory, "Veloce.dll"));
            LogBoot("==========================================================");
            LogBoot($"Veloce {VersionString} starting");
            LogBoot($"Executable: {exePath}");
            LogBoot($"Deployment: {(isSingleFile ? "Standalone Single-File" : "Framework Release")}");
            LogBoot("==========================================================");

            // 4. Command line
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
                Logger.Warning("Veloce is running in SAFE MODE. Automatic detection and boosting are disabled.", "App");
            }

            bool minimizedArg = e.Args.Any(a =>
                a.Equals("-tray", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/minimized", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("-silent", StringComparison.OrdinalIgnoreCase));

            // 5. Configuration, language and theme
            var config = ConfigurationManager.Current;
            try
            {
                LocalizationManager.Instance.CurrentLanguage = config.Language;
                ApplyTheme(config.Theme);
            }
            catch (Exception ex)
            {
                LogBoot($"Configuration error (recovered): {ex.Message}");
            }

            // The window may be hidden in the tray, so only an explicit exit ends the app.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // 6. Main window
            MainWindow mainWindow;
            try
            {
                mainWindow = new MainWindow();
                MainWindow = mainWindow;
            }
            catch (Exception ex)
            {
                LogCrash("CRITICAL: MainWindow creation failed", ex);
                MessageBox.Show($"Veloce failed to initialize main user interface:\n\n{ex.Message}\n\nCheck logs at %LOCALAPPDATA%\\Veloce\\Logs", "Veloce Startup Error", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            // 7. Tray icon
            try
            {
                _tray = new TrayIconService();
                _tray.OpenRequested += () => Dispatcher.BeginInvoke(ShowMainWindow);
                _tray.BoostRequested += () => Dispatcher.BeginInvoke(async () =>
                {
                    if (mainWindow.DataContext is MainViewModel vm) await vm.ExecuteOneClickBoostAsync();
                });
                _tray.RestoreRequested += () => Dispatcher.BeginInvoke(async () =>
                {
                    if (mainWindow.DataContext is MainViewModel vm) await vm.ExecuteRestoreAsync();
                });
                _tray.ExitRequested += () => Dispatcher.BeginInvoke(RequestExit);

                if (mainWindow.DataContext is MainViewModel viewModel)
                {
                    viewModel.NotificationRequested += (title, message, warning) =>
                        Dispatcher.BeginInvoke(() => _tray?.ShowNotification(title, message, warning));
                    viewModel.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == nameof(MainViewModel.StatusDisplay))
                        {
                            Dispatcher.BeginInvoke(() => _tray?.SetStatus(viewModel.StatusDisplay));
                        }
                    };
                }
            }
            catch (Exception ex)
            {
                // Without a tray icon a hidden window could never be reopened, so always show it.
                Logger.Error($"Tray icon unavailable: {ex.Message}", "App");
                _tray = null;
            }

            bool startHidden = (minimizedArg || config.StartMinimizedToTray) && _tray != null;
            if (startHidden)
            {
                LogBoot("Starting minimized to tray");
            }
            else
            {
                mainWindow.Show();
            }

            LogBoot("Startup complete");
            base.OnStartup(e);
        }

        public void ShowMainWindow()
        {
            if (MainWindow is not Window window) return;
            if (!window.IsVisible) window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            window.Topmost = true;   // reliably bring to front from tray / second instance
            window.Topmost = false;
            window.Focus();
        }

        /// <summary>Notifies that the window was hidden to the tray (shown once per session).</summary>
        private bool _hiddenNoticeShown;
        public void NotifyHiddenToTray()
        {
            if (_hiddenNoticeShown || _tray == null) return;
            _hiddenNoticeShown = true;
            _tray.ShowNotification("Veloce", LocalizationManager.Instance["Tray_RunningInBackground"]);
        }

        public bool HasTrayIcon => _tray != null;

        /// <summary>Restores any active boost, then shuts the application down.</summary>
        public async void RequestExit()
        {
            if (_shutdownStarted) return;
            _shutdownStarted = true;
            IsExiting = true;

            try
            {
                if (MainWindow?.DataContext is MainViewModel vm)
                {
                    var shutdown = vm.ShutdownAsync();
                    await Task.WhenAny(shutdown, Task.Delay(TimeSpan.FromSeconds(15)));
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Shutdown restore failed: {ex.Message}", "App");
            }

            _tray?.Dispose();
            _tray = null;
            Shutdown(0);
        }

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            // Windows logoff/shutdown: restore the baseline synchronously (bounded) so no boost leaks.
            Logger.Info($"Session ending ({e.ReasonSessionEnding}). Restoring active optimizations.", "App");
            IsExiting = true;
            try
            {
                if (MainWindow?.DataContext is MainViewModel vm)
                {
                    Task.Run(() => vm.ShutdownAsync()).Wait(TimeSpan.FromSeconds(10));
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Session end restore failed: {ex.Message}", "App");
            }
            base.OnSessionEnding(e);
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
                Logger.Flush();
            };

            DateTime lastDialogTime = DateTime.MinValue;
            string lastDialogMsg = string.Empty;
            object dialogLock = new object();

            DispatcherUnhandledException += (s, args) =>
            {
                LogCrash("DispatcherUnhandledException", args.Exception);
                args.Handled = true; // Keep the resident process alive

                lock (dialogLock)
                {
                    var now = DateTime.UtcNow;
                    string msg = args.Exception.Message;
                    if (msg == lastDialogMsg && (now - lastDialogTime).TotalSeconds < 5)
                    {
                        return;
                    }

                    lastDialogMsg = msg;
                    lastDialogTime = now;
                }

                var loc = LocalizationManager.Instance;
                MessageBox.Show($"{loc["Dialog_OpFailed_Text"]}\n\n{args.Exception.Message}\n\n{Logger.GetLogDirectory()}",
                    $"Veloce - {loc["Dialog_Error_Title"]}", MessageBoxButton.OK, MessageBoxImage.Warning);
            };

            TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                LogCrash("TaskScheduler.UnobservedTaskException", args.Exception);
                args.SetObserved();
            };
        }

        private static void LogBoot(string stage)
        {
            Logger.Info($"[BOOT] {stage}", "App");
        }

        private static void LogCrash(string source, Exception ex)
        {
            string crashInfo = $"================ CRASH REPORT [{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ================\n" +
                               $"Source: {source}\n" +
                               $"Version: {VersionString}\n" +
                               $"OS: {Environment.OSVersion} (64-bit: {Environment.Is64BitOperatingSystem})\n" +
                               $".NET: {Environment.Version}\n" +
                               $"Exception: {ex}\n\n";

            Logger.Error(crashInfo, "CrashHandler");

            try
            {
                string crashLog = Path.Combine(Logger.GetLogDirectory(), "crash.log");
                File.AppendAllText(crashLog, crashInfo);
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Logger.Info("Veloce Application Shutting Down.", "App");
            _tray?.Dispose();
            _singleInstanceMutex?.Dispose();
            Logger.Flush();
            base.OnExit(e);
        }
    }
}
