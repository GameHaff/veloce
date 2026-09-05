using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.SingleInstance;
using Veloce.Native;

namespace Veloce.App
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
        }

        private SingleInstanceMutex? _singleInstanceMutex;
        private SingleInstanceActivationListener? _activationListener;
        private WindowActivationCoordinator? _activationCoordinator;
        public static bool IsSafeMode { get; set; } = false;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        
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
            // 1. Setup Global Crash Traps First
            SetupCrashHandlers();

            // 2. Log Executable Identity & Diagnostics
            string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? Assembly.GetExecutingAssembly().Location;
            var asm = Assembly.GetExecutingAssembly();
            var ver = asm.GetName().Version?.ToString() ?? "1.0.3";
            string fileVer = File.Exists(exePath) ? FileVersionInfo.GetVersionInfo(exePath).FileVersion ?? "1.0.3" : "1.0.3";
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
                var config = ConfigurationManager.Current;
            
                ApplyTheme(config.Theme);
            }
            catch (Exception ex)
            {
                LogBoot($"Configuration error (recovered): {ex.Message}");
            }

            // 5. Load Localization with Fallback
            LogBoot("Localization loading");
            try
            {
                var loc = LocalizationManager.Instance;
            }
            catch (Exception ex)
            {
                LogBoot($"Localization error (recovered): {ex.Message}");
            }

            // 6. Single Instance Check
            LogBoot("Single instance check");
            try
            {
                _singleInstanceMutex = new SingleInstanceMutex();
                if (!_singleInstanceMutex.IsFirstInstance())
                {
                    bool delivered = SingleInstanceActivationClient.TrySendActivation(
                        SingleInstanceActivation.GetPipeNameForCurrentSession(), TimeSpan.FromSeconds(3));
                    Logger.Info(delivered
                        ? "Secondary instance requested activation from the primary instance. Exiting cleanly."
                        : "Secondary instance could not reach the primary activation listener. Exiting cleanly.", "App");
                    Shutdown(0);
                    return;
                }

                _activationCoordinator = new WindowActivationCoordinator();
                _activationListener = new SingleInstanceActivationListener(
                    SingleInstanceActivation.GetPipeNameForCurrentSession(),
                    RequestMainWindowActivationAsync);
                _activationListener.Start();
            }
            catch (Exception ex)
            {
                LogBoot($"Single instance check warning: {ex.Message}");
            }

            // 7. Create and Show MainWindow (UI First Paint)
            LogBoot("MainWindow initialization");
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

            bool startMinimized = e.Args.Any(a => 
                a.Equals("-tray", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("/minimized", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("-silent", StringComparison.OrdinalIgnoreCase));

            if (!startMinimized)
            {
                LogBoot("MainWindow shown");
                mainWindow.Show();
            }
            else
            {
                LogBoot("Starting minimized to tray");
            }

            _activationCoordinator!.AttachWindow(new MainWindowActivationTarget(mainWindow));

            LogBoot("Startup complete");
            base.OnStartup(e);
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

                MessageBox.Show($"Veloce UI 오류가 발생했습니다:\n\n{args.Exception.Message}\n\n상세 내용은 로그에서 확인할 수 있습니다.", "Veloce UI Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            };

            TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                LogCrash("TaskScheduler.UnobservedTaskException", args.Exception);
                args.SetObserved(); // Prevent task crash
            };
        }

        private static void LogBoot(string stage)
        {
            string msg = $"[BOOT] {stage}";
            Logger.Info(msg, "App");
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Veloce\Logs");
                Directory.CreateDirectory(logDir);
                string bootLog = Path.Combine(logDir, "startup.log");
                File.AppendAllText(bootLog, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}\n");
            }
            catch { }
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

            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Veloce\Logs");
                Directory.CreateDirectory(logDir);
                string crashLog = Path.Combine(logDir, "crash.log");
                File.AppendAllText(crashLog, crashInfo);
            }
            catch { }
        }

        private Task RequestMainWindowActivationAsync(System.Threading.CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return Task.CompletedTask;
            }

            return Dispatcher.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                {
                    return;
                }

                _activationCoordinator?.RequestActivation();
            }, DispatcherPriority.Normal).Task;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Logger.Info("Veloce Application Shutting Down.", "App");
            _activationListener?.RequestStop();
            _singleInstanceMutex?.Dispose();
            base.OnExit(e);
        }

        private sealed class MainWindowActivationTarget : IWindowActivationTarget
        {
            private readonly Window _window;

            public MainWindowActivationTarget(Window window)
            {
                _window = window;
            }

            public bool IsVisible => _window.IsVisible;
            public bool IsMinimized => _window.WindowState == WindowState.Minimized;

            public void Show() => _window.Show();

            public void Restore() => _window.WindowState = WindowState.Normal;

            public void Activate()
            {
                _window.Activate();
                _window.Focus();
            }

            public void BringToForeground()
            {
                var handle = new WindowInteropHelper(_window).Handle;
                if (handle == IntPtr.Zero) return;

                bool wasTopmost = _window.Topmost;
                _window.Topmost = true;
                _window.Topmost = wasTopmost;
                NativeMethods.SetForegroundWindow(handle);
            }
        }
    }
}
