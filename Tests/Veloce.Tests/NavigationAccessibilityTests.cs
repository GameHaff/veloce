using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using Veloce.App;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>
    /// The sidebar used to switch views only through a click Command: keyboard or UI Automation
    /// "Select" checked the button without changing the view, and screen readers got no name.
    /// </summary>
    public class NavigationAccessibilityTests
    {
        private static readonly string[] Views =
        {
            "Dashboard", "Boost", "Games", "Optimizer", "Cleaner",
            "Debloat", "Services", "Security", "Startup", "Snapshots", "Logs", "Settings"
        };

        [Fact]
        public void ViewKeyToCheckedConverter_RoundTrips()
        {
            var c = new ViewKeyToCheckedConverter();
            Assert.Equal(true, c.Convert("Logs", typeof(bool), "Logs", CultureInfo.InvariantCulture));
            Assert.Equal(false, c.Convert("Logs", typeof(bool), "Games", CultureInfo.InvariantCulture));
            Assert.Equal("Games", c.ConvertBack(true, typeof(string), "Games", CultureInfo.InvariantCulture));
            Assert.Same(Binding.DoNothing, c.ConvertBack(false, typeof(string), "Games", CultureInfo.InvariantCulture));
        }

        [Fact]
        public void SidebarButtons_HaveNames_AndSwitchViewsViaAutomationSelect()
        {
            WpfTestHost.Run(() =>
            {
                StartupXamlTests.EnsureTestAppResources();
                Veloce.App.App.IsSafeMode = true;
                LocalizationManager.Instance.CurrentLanguage = "ko-KR";

                var window = new MainWindow();
                try
                {
                    var vm = Assert.IsType<MainViewModel>(window.DataContext);
                    window.Measure(new Size(1320, 820));
                    window.Arrange(new Rect(0, 0, 1320, 820));
                    window.UpdateLayout();

                    var nav = FindLogical<RadioButton>(window).Where(r => r.GroupName == "MainNav").ToList();
                    Assert.Equal(Views.Length, nav.Count);

                    for (int i = 0; i < Views.Length; i++)
                    {
                        var button = nav[i];
                        var peer = UIElementAutomationPeer.CreatePeerForElement(button);
                        Assert.Equal(LocalizationManager.Instance["Nav_" + Views[i]], peer.GetName());

                        // What a screen reader / keyboard selection does: select, not click.
                        var select = (ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem);
                        select.Select();
                        Assert.Equal(Views[i], vm.CurrentView);
                    }

                    // Navigating from code (e.g. "go to cleaner") highlights the matching button.
                    vm.CurrentView = "Cleaner";
                    Assert.True(nav[Array.IndexOf(Views, "Cleaner")].IsChecked);
                    Assert.Single(nav, b => b.IsChecked == true);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        private static IEnumerable<T> FindLogical<T>(DependencyObject root) where T : DependencyObject
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                if (child is T match) yield return match;
                foreach (var nested in FindLogical<T>(child)) yield return nested;
            }
        }
    }
}
