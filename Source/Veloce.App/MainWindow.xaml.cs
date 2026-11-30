using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using System.Windows.Controls;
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

        internal MainWindow(MainViewModel model)
        {
            InitializeComponent();
            DataContext = model;
            var workArea = SystemParameters.WorkArea;
            Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width));
            Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height));
            StateChanged += (_, _) =>
            {
                UpdateTelemetryVisibility();
                var maximized = WindowState == WindowState.Maximized;
                MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
                System.Windows.Automation.AutomationProperties.SetName(MaximizeButton,
                    Veloce.Core.Localization.LocalizationManager.Instance[maximized ? "Ui_RestoreWindow" : "Ui_Maximize"]);
            };
            IsVisibleChanged += (_, _) => UpdateTelemetryVisibility();
            this.SourceInitialized += MainWindow_SourceInitialized;
            
        }

        private void UpdateTelemetryVisibility()
        {
            if (DataContext is MainViewModel model)
                model.SetTelemetryVisibility(IsVisible && WindowState != WindowState.Minimized);
        }

        private static readonly (string Page, string Key)[] SearchPages =
        {
            ("Dashboard", "Nav_Dashboard"), ("Games", "Ui_GameLibrary"), ("Boost", "Ui_Automation"),
            ("Snapshots", "Nav_Snapshots"), ("Optimizer", "Nav_Optimizer"), ("Cleaner", "Nav_Cleaner"),
            ("Startup", "Nav_Startup"), ("Services", "Nav_Services"), ("Debloat", "Nav_Debloat"),
            ("Performance", "Perf_Title"), ("ScheduledTasks", "Task_Title"),
            ("Security", "Nav_Security"), ("Logs", "Ui_Activity"), ("Settings", "Nav_Settings")
        };

        private sealed record SearchResult(string Title, string? Page, string? Game = null);

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SearchPopup.IsOpen)
            {
                SearchPopup.IsOpen = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Keyboard.FocusedElement is RadioButton { Command: { } command } button &&
                command.CanExecute(button.CommandParameter))
            {
                command.Execute(button.CommandParameter);
                e.Handled = true;
            }
        }

        private void SearchChanged(object sender, TextChangedEventArgs e) => UpdateSearch();
        private void SearchFocused(object sender, KeyboardFocusChangedEventArgs e) => UpdateSearch();

        private void UpdateSearch()
        {
            if (SearchPopup == null || SearchResults == null || DataContext is not MainViewModel model) return;
            var query = SearchBox.Text.Trim();
            if (query.Length == 0)
            {
                SearchPopup.IsOpen = false;
                return;
            }

            var results = new List<SearchResult>();
            results.AddRange(SearchPages.Where(page =>
                model.Loc[page.Key].Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                page.Page.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(page => new SearchResult(model.Loc[page.Key], page.Page)));
            results.AddRange(model.Games.Where(game =>
                game.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                game.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(8).Select(game => new SearchResult(game.Name, "Games", game.Name)));
            if (results.Count == 0) results.Add(new SearchResult(model.Loc["Ui_NoSearchResults"], null));
            SearchResults.ItemsSource = results;
            SearchResults.SelectedIndex = 0;
            SearchPopup.IsOpen = true;
        }

        private void SearchKeyDown(object sender, KeyEventArgs e)
        {
            if (!SearchPopup.IsOpen) return;
            if (e.Key is Key.Down or Key.Up)
            {
                var next = Math.Clamp(SearchResults.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, SearchResults.Items.Count - 1);
                SearchResults.SelectedIndex = next;
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
            }
            else if (e.Key == Key.Enter) ChooseSearchResult();
            else return;
            e.Handled = true;
        }

        private void SearchResultClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem item)
            {
                SearchResults.SelectedItem = item.Content;
                ChooseSearchResult();
            }
        }

        private void SearchResultKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) ChooseSearchResult();
            else if (e.Key == Key.Escape) SearchPopup.IsOpen = false;
        }

        private void ChooseSearchResult()
        {
            if (SearchResults.SelectedItem is not SearchResult { Page: { } page } result ||
                DataContext is not MainViewModel model) return;
            SearchPopup.IsOpen = false;
            SearchBox.Clear();
            if (result.Game is { } game) model.OpenGameSearch(game);
            else if (page == "Games") model.OpenGameSearch(string.Empty);
            else model.NavigateCommand.Execute(page);
        }

        private void MinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

        private void MaximizeClick(object sender, RoutedEventArgs e)
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }

        private void CloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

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
