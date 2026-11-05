using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Veloce.App.Controls;
using Veloce.Core.Configuration;

namespace Veloce.App
{
    public partial class MainWindow : Window
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        public MainWindow()
        {
            InitializeComponent();
            SourceInitialized += (_, _) => ApplyTitleBarTheme();
            Closing += MainWindow_Closing;
        }

        private void NavPanel_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var items = NavPanel.Children.OfType<RadioButton>().Where(r => r.IsVisible && r.IsEnabled).ToList();
            int current = items.FindIndex(r => r.IsKeyboardFocusWithin);
            if (NavKeyboard.TargetIndex(current, items.Count, e.Key) is int target)
            {
                items[target].Focus();
                items[target].BringIntoView();
                e.Handled = true;
            }
            else if (current >= 0 && NavKeyboard.IsActivationKey(e.Key))
            {
                items[current].IsChecked = true;
                e.Handled = true;
            }
        }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            if (App.IsExiting || Application.Current is not App app) return;

            // Veloce is a resident utility: closing the window keeps game detection running in the tray.
            e.Cancel = true;
            if (ConfigurationManager.Current.CloseToTray && app.HasTrayIcon)
            {
                Hide();
                app.NotifyHiddenToTray();
            }
            else
            {
                app.RequestExit();
            }
        }

        public void ApplyTitleBarTheme()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int useImmersiveDarkMode = App.IsLightThemeActive(ConfigurationManager.Current.Theme ?? "Dark") ? 0 : 1;
            int attr = Environment.OSVersion.Version.Build >= 18985
                ? DWMWA_USE_IMMERSIVE_DARK_MODE
                : DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1;
            DwmSetWindowAttribute(hwnd, attr, ref useImmersiveDarkMode, sizeof(int));
        }
    }
}
