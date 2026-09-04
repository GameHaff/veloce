using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;

namespace Veloce.App
{
    public partial class MainWindow : Window
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        public MainWindow() : this(new MainViewModel()) { }

        public MainWindow(MainViewModel viewModel)
        {
            ArgumentNullException.ThrowIfNull(viewModel);
            DataContext = viewModel;
            InitializeComponent();
            this.SourceInitialized += MainWindow_SourceInitialized;
            
        }

        private void MergedDictionaries_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            ApplyTitleBarTheme();
        }

        private void MainWindow_SourceInitialized(object? sender, EventArgs e)
        {
            ApplyTitleBarTheme();
        }

        public void ApplyTitleBarTheme()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            string theme = ConfigurationManager.Current.Theme ?? "Dark";
            bool isDark = theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);

            if (theme.Equals("System", StringComparison.OrdinalIgnoreCase))
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key != null)
                {
                    var val = key.GetValue("AppsUseLightTheme");
                    if (val != null && (int)val == 1)
                    {
                        isDark = false;
                    }
                    else
                    {
                        isDark = true;
                    }
                }
            }

            int useImmersiveDarkMode = isDark ? 1 : 0;
            if (Environment.OSVersion.Version.Build >= 18985)
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useImmersiveDarkMode, sizeof(int));
            }
            else
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useImmersiveDarkMode, sizeof(int));
            }
        }
    }
}
