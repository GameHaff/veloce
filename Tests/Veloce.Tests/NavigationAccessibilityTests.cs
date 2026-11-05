using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Data;
using Veloce.App;
using Veloce.App.Controls;
using Veloce.App.Converters;
using Veloce.App.Views;
using Veloce.Core.Models;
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
                        // Stable, language-independent id used by Scripts\Update-And-Run.ps1 to drive the sidebar.
                        Assert.Equal("Nav_" + Views[i], AutomationProperties.GetAutomationId(button));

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

        [Theory]
        [InlineData(0, Key.Down, 1)]
        [InlineData(11, Key.Down, 0)]
        [InlineData(0, Key.Up, 11)]
        [InlineData(5, Key.Up, 4)]
        [InlineData(7, Key.Home, 0)]
        [InlineData(3, Key.End, 11)]
        public void NavKeyboard_MovesFocusWithArrows(int current, Key key, int expected)
        {
            Assert.Equal(expected, NavKeyboard.TargetIndex(current, 12, key));
        }

        /// <summary>
        /// WPF RadioButtons switch on Space but ignore Enter, so Enter on a focused sidebar item
        /// left the view unchanged. The sidebar handles Enter itself.
        /// </summary>
        [Theory]
        [InlineData(Key.Enter, true)]
        [InlineData(Key.Space, false)]
        [InlineData(Key.Down, false)]
        public void NavKeyboard_EnterActivatesFocusedItem(Key key, bool activates)
        {
            Assert.Equal(activates, NavKeyboard.IsActivationKey(key));
        }

        [Fact]
        public void NavKeyboard_IgnoresOtherKeys_AndUnfocusedSidebar()
        {
            Assert.Null(NavKeyboard.TargetIndex(3, 12, Key.Space));
            Assert.Null(NavKeyboard.TargetIndex(3, 12, Key.Left));
            Assert.Null(NavKeyboard.TargetIndex(-1, 12, Key.Down));
            Assert.Null(NavKeyboard.TargetIndex(0, 0, Key.Down));
        }

        /// <summary>
        /// Every button, check box, toggle and combo box in the window and in all 12 views must expose
        /// a non-empty accessible name. WPF only derives one from string content, so icon buttons ("✕"),
        /// buttons whose content is a panel (icon + label) and check boxes labeled by a separate
        /// TextBlock read as unnamed unless AutomationProperties.Name is set.
        /// Parts of a control's own template (e.g. a ComboBox's drop-down toggle) are skipped: screen
        /// readers announce the owning control, not its parts.
        /// </summary>
        [Fact]
        public void AllInteractiveControls_HaveAccessibleNames()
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
                    // A game row, so the per-row delete button is generated.
                    vm.FilteredGames.Add(new GameProfile { Name = "Test Game", ProcessName = "testgame" });
                    // A cleaner row, so the per-row selection check box is generated.
                    vm.CleanerResults.Add(new Veloce.Cleaner.CleanerCategoryResult { CategoryName = "Recycle Bin", DisplayName = "Recycle Bin" });
                    // Package and security rows, so their per-row remove/uninstall buttons are generated.
                    vm.DebloatPackages.Add(new Veloce.Management.AppxPackageItem { Name = "Test.Package", RecommendationCode = "Optional" });
                    vm.SecurityModules.Add(new Veloce.Management.DetectedSecurityModule { Name = "Test Module" });
                    // A Boost plan row, so its on/off check box is checked too.
                    vm.BoostPlan.Add(new BoostPlanItem(new BoostScreenTests.PlanOptimizer("PowerPlan", Veloce.Core.Models.OptimizationRiskLevel.Safe), (_, _) => { }));

                    var roots = new List<FrameworkElement> { window };
                    roots.AddRange(new FrameworkElement[]
                    {
                        new DashboardView(), new BoostView(), new GamesView(), new OptimizerView(),
                        new CleanerView(), new DebloatView(), new ServicesView(), new SecurityView(),
                        new StartupView(), new SnapshotsView(), new LogsView(), new SettingsView()
                    });

                    var unnamed = new List<string>();
                    foreach (var root in roots)
                    {
                        if (root != window) root.DataContext = vm;
                        root.Measure(new Size(1320, 820));
                        root.Arrange(new Rect(0, 0, 1320, 820));
                        root.UpdateLayout();

                        foreach (var control in FindVisual<Control>(root))
                        {
                            if (control is not (ButtonBase or ComboBox)) continue;
                            if (control.TemplatedParent is Control) continue; // part of another control's template

                            var name = UIElementAutomationPeer.CreatePeerForElement(control)?.GetName();
                            if (string.IsNullOrWhiteSpace(name))
                            {
                                string content = control is ContentControl cc ? $" content='{cc.Content}'" : "";
                                unnamed.Add($"{root.GetType().Name}: {control.GetType().Name}{content}");
                            }
                        }
                    }

                    Assert.True(unnamed.Count == 0, "Controls without an accessible name:\n" + string.Join("\n", unnamed));
                }
                finally
                {
                    window.Close();
                }
            });
        }

        private static IEnumerable<T> FindVisual<T>(DependencyObject root) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in FindVisual<T>(child)) yield return nested;
            }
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
