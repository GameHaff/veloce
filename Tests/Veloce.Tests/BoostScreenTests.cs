using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.App.Views;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>The redesigned Boost screen: plan rows, switches and profile selection.</summary>
    public class BoostScreenTests
    {
        internal sealed class PlanOptimizer : IOptimizer
        {
            public PlanOptimizer(string id, OptimizationRiskLevel risk) { Id = id; RiskLevel = risk; }
            public string Id { get; }
            public string Name => "Name " + Id;
            public string Description => "Description " + Id;
            public OptimizationRiskLevel RiskLevel { get; }
            public bool IsSupported() => true;
            public Task<string> QueryCurrentValueAsync() => Task.FromResult("value " + Id);
            public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
                => throw new InvalidOperationException("The Boost screen must never apply an optimizer by itself.");
            public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
                => throw new InvalidOperationException("The Boost screen must never restore an optimizer by itself.");
        }

        [Fact]
        public void EnumToCheckedConverter_RoundTrips()
        {
            var c = new EnumToCheckedConverter();
            Assert.Equal(true, c.Convert(PerformanceProfileType.Balanced, typeof(bool), "Balanced", CultureInfo.InvariantCulture));
            Assert.Equal(false, c.Convert(PerformanceProfileType.Gaming, typeof(bool), "Balanced", CultureInfo.InvariantCulture));
            Assert.Equal(PerformanceProfileType.Safe, c.ConvertBack(true, typeof(PerformanceProfileType), "Safe", CultureInfo.InvariantCulture));
            Assert.Same(Binding.DoNothing, c.ConvertBack(false, typeof(PerformanceProfileType), "Safe", CultureInfo.InvariantCulture));
        }

        [Fact]
        public void PlanItem_ShowsStateAndWritesSwitchThroughCallback()
        {
            var config = ConfigurationManager.Current;
            bool original = config.EnableTimerResolutionOptimization;
            try
            {
                config.EnableTimerResolutionOptimization = true;
                bool? toggled = null;
                var item = new BoostPlanItem(new PlanOptimizer("TimerResolution", OptimizationRiskLevel.Experimental),
                    (_, value) => { toggled = value; BoostPolicy.SetEnabled("TimerResolution", config, value); });

                item.Refresh(PerformanceProfileType.Gaming);
                Assert.True(item.WillApply);

                item.Refresh(PerformanceProfileType.Balanced);
                Assert.Equal(BoostItemState.BlockedByProfile, item.State);
                Assert.False(item.WillApply);

                item.IsEnabled = false;
                Assert.Equal(false, toggled);
                item.Refresh(PerformanceProfileType.Gaming);
                Assert.Equal(BoostItemState.DisabledByUser, item.State);
            }
            finally
            {
                config.EnableTimerResolutionOptimization = original;
            }
        }

        [Fact]
        public void BoostView_RendersPlanRows_AndProfileChips()
        {
            var config = ConfigurationManager.Current;
            var originalProfile = config.DefaultPerformanceProfile;
            try
            {
                WpfTestHost.Run(() =>
                {
                    StartupXamlTests.EnsureTestAppResources();
                    var vm = WpfTestHost.CreateSafeMainViewModel();
                    vm.BoostPlan.Add(new BoostPlanItem(new PlanOptimizer("PowerPlan", OptimizationRiskLevel.Safe), (_, _) => { }));
                    vm.BoostPlan.Add(new BoostPlanItem(new PlanOptimizer("TimerResolution", OptimizationRiskLevel.Experimental), (_, _) => { }));

                    var view = new BoostView { DataContext = vm };
                    view.Measure(new Size(1280, 900));
                    view.Arrange(new Rect(0, 0, 1280, 900));
                    view.UpdateLayout();

                    var checkBoxes = FindVisual<CheckBox>(view).ToList();
                    Assert.Equal(2, checkBoxes.Count);

                    // Choosing "Balanced" sets the default profile and excludes the experimental row.
                    var chips = FindVisual<RadioButton>(view).Where(r => r.GroupName == "BoostProfile").ToList();
                    Assert.Equal(3, chips.Count);
                    chips[1].IsChecked = true;
                    Assert.Equal(PerformanceProfileType.Balanced, vm.BoostProfile);
                    Assert.False(vm.BoostPlan[1].WillApply);
                    Assert.True(vm.BoostPlan[0].WillApply);
                });
            }
            finally
            {
                config.DefaultPerformanceProfile = originalProfile;
            }
        }

        private static System.Collections.Generic.IEnumerable<T> FindVisual<T>(DependencyObject root) where T : DependencyObject
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in FindVisual<T>(child)) yield return nested;
            }
        }
    }
}
