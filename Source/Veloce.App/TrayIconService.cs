using System;
using System.Windows;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Forms = System.Windows.Forms;

namespace Veloce.App
{
    /// <summary>System tray icon: keeps Veloce reachable while the window is hidden and shows notifications.</summary>
    public sealed class TrayIconService : IDisposable
    {
        private readonly Forms.NotifyIcon _notifyIcon;
        private readonly Forms.ToolStripMenuItem _openItem = new();
        private readonly Forms.ToolStripMenuItem _boostItem = new();
        private readonly Forms.ToolStripMenuItem _restoreItem = new();
        private readonly Forms.ToolStripMenuItem _exitItem = new();
        private bool _disposed;

        public event Action? OpenRequested;
        public event Action? BoostRequested;
        public event Action? RestoreRequested;
        public event Action? ExitRequested;

        public TrayIconService()
        {
            _notifyIcon = new Forms.NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "Veloce",
                Visible = true,
                ContextMenuStrip = new Forms.ContextMenuStrip()
            };

            _openItem.Click += (_, _) => OpenRequested?.Invoke();
            _boostItem.Click += (_, _) => BoostRequested?.Invoke();
            _restoreItem.Click += (_, _) => RestoreRequested?.Invoke();
            _exitItem.Click += (_, _) => ExitRequested?.Invoke();

            _notifyIcon.ContextMenuStrip.Items.AddRange(new Forms.ToolStripItem[]
            {
                _openItem,
                new Forms.ToolStripSeparator(),
                _boostItem,
                _restoreItem,
                new Forms.ToolStripSeparator(),
                _exitItem
            });
            _openItem.Font = new System.Drawing.Font(_openItem.Font, System.Drawing.FontStyle.Bold);

            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke();
            };
            _notifyIcon.BalloonTipClicked += (_, _) => OpenRequested?.Invoke();

            UpdateTexts();
            LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
        }

        public void SetStatus(string status)
        {
            if (_disposed) return;
            // NotifyIcon.Text is limited to 127 characters.
            string text = $"Veloce - {status}";
            _notifyIcon.Text = text.Length > 127 ? text[..127] : text;
        }

        public void ShowNotification(string title, string message, bool isWarning = false)
        {
            if (_disposed || !ConfigurationManager.Current.EnableNotifications) return;
            try
            {
                _notifyIcon.ShowBalloonTip(3000, title, message, isWarning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                Logger.Warning($"Tray notification failed: {ex.Message}", "Tray");
            }
        }

        private void OnLanguageChanged()
        {
            Application.Current?.Dispatcher.BeginInvoke(UpdateTexts);
        }

        private void UpdateTexts()
        {
            if (_disposed) return;
            var loc = LocalizationManager.Instance;
            _openItem.Text = loc["Tray_Open"];
            _boostItem.Text = loc["Tray_Boost"];
            _restoreItem.Text = loc["Tray_Restore"];
            _exitItem.Text = loc["Tray_Exit"];
        }

        private static System.Drawing.Icon LoadIcon()
        {
            try
            {
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Veloce.ico", UriKind.Absolute));
                if (info != null)
                {
                    using var stream = info.Stream;
                    return new System.Drawing.Icon(stream);
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to load tray icon: {ex.Message}", "Tray");
            }
            return System.Drawing.SystemIcons.Application;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            _notifyIcon.Visible = false;
            _notifyIcon.ContextMenuStrip?.Dispose();
            _notifyIcon.Dispose();
        }
    }
}
