using System;
using System.IO;
using System.Linq;
using Veloce.Core;
using Veloce.Core.Configuration;
using Veloce.Core.History;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>
    /// The Boost screen shows what a boost will do. BoostPolicy is the single rule set both the
    /// screen and BoostEngine use, so these tests pin the rules down.
    /// </summary>
    public class BoostPlanTests
    {
        [Theory]
        [InlineData(PerformanceProfileType.Safe, OptimizationRiskLevel.Safe, BoostItemState.Apply)]
        [InlineData(PerformanceProfileType.Safe, OptimizationRiskLevel.Advanced, BoostItemState.BlockedByProfile)]
        [InlineData(PerformanceProfileType.Balanced, OptimizationRiskLevel.Advanced, BoostItemState.Apply)]
        [InlineData(PerformanceProfileType.Balanced, OptimizationRiskLevel.Experimental, BoostItemState.BlockedByProfile)]
        [InlineData(PerformanceProfileType.Gaming, OptimizationRiskLevel.Experimental, BoostItemState.Apply)]
        [InlineData(PerformanceProfileType.Experimental, OptimizationRiskLevel.Experimental, BoostItemState.Apply)]
        public void GetState_FollowsProfileRiskLimit(PerformanceProfileType profile, OptimizationRiskLevel risk, BoostItemState expected)
        {
            Assert.Equal(expected, BoostPolicy.GetState("TimerResolution", risk, profile, new AppConfig()));
        }

        [Fact]
        public void GetState_UserSwitchWinsOverProfile()
        {
            var config = new AppConfig { EnableTimerResolutionOptimization = false };
            Assert.Equal(BoostItemState.DisabledByUser,
                BoostPolicy.GetState("TimerResolution", OptimizationRiskLevel.Experimental, PerformanceProfileType.Safe, config));
        }

        [Theory]
        [InlineData("PowerPlan")]
        [InlineData("ProcessPriority")]
        [InlineData("GameMode")]
        [InlineData("Registry")]
        [InlineData("CoreParking")]
        [InlineData("TimerResolution")]
        public void EveryBuiltInOptimizer_CanBeSwitchedOffAndOn(string id)
        {
            var config = new AppConfig();
            Assert.True(BoostPolicy.CanToggle(id));
            Assert.True(BoostPolicy.IsEnabled(id, config));

            BoostPolicy.SetEnabled(id, config, false);
            Assert.False(BoostPolicy.IsEnabled(id, config));
            Assert.Equal(BoostItemState.DisabledByUser, BoostPolicy.GetState(id, OptimizationRiskLevel.Safe, PerformanceProfileType.Gaming, config));

            BoostPolicy.SetEnabled(id, config, true);
            Assert.True(BoostPolicy.IsEnabled(id, config));
        }

        [Fact]
        public void UnknownOptimizer_IsAlwaysOn_AndCannotBeToggled()
        {
            Assert.False(BoostPolicy.CanToggle("Custom"));
            Assert.True(BoostPolicy.IsEnabled("Custom", new AppConfig()));
            Assert.Throws<ArgumentException>(() => BoostPolicy.SetEnabled("Custom", new AppConfig(), false));
        }

        [Fact]
        public void SelectableProfiles_AreSafeBalancedGaming()
        {
            Assert.Equal(new[] { PerformanceProfileType.Safe, PerformanceProfileType.Balanced, PerformanceProfileType.Gaming },
                BoostPolicy.SelectableProfiles.ToArray());
        }

        [Fact]
        public void EveryProfile_HasNameAndDescription_InBothLanguages()
        {
            var loc = LocalizationManager.Instance;
            try
            {
                foreach (var lang in new[] { "ko-KR", "en-US" })
                {
                    loc.CurrentLanguage = lang;
                    foreach (PerformanceProfileType p in Enum.GetValues(typeof(PerformanceProfileType)))
                    {
                        string key = GameProfile.GetProfileLocKey(p);
                        Assert.False(string.IsNullOrWhiteSpace(loc[key]));
                        Assert.NotEqual(key, loc[key]);
                        Assert.NotEqual(key + "_Desc", loc[key + "_Desc"]);
                    }
                    foreach (OptimizationRiskLevel r in Enum.GetValues(typeof(OptimizationRiskLevel)))
                    {
                        Assert.NotEqual($"Risk_{r}", loc[$"Risk_{r}"]);
                    }
                }
            }
            finally
            {
                loc.CurrentLanguage = "ko-KR";
            }
        }

        [Fact]
        public void LastBoost_SurvivesRestart()
        {
            var summary = new BoostSummary
            {
                GameName = "Test Game",
                Profile = PerformanceProfileType.Balanced,
                Timestamp = new DateTime(2026, 11, 5, 5, 20, 0, DateTimeKind.Utc),
                AppliedCount = 2,
                SkippedCount = 1
            };
            summary.Results.Add(new OptimizationResult { OptimizerName = "Power", Status = OptimizerStatus.Success, Message = "ok", Duration = TimeSpan.FromMilliseconds(42) });
            summary.Results.Add(new OptimizationResult { OptimizerName = "Timer", Status = OptimizerStatus.Skipped, Message = "profile" });

            BoostHistoryStore.Save(BoostRecord.FromSummary(summary));
            var loaded = BoostHistoryStore.Load();

            Assert.NotNull(loaded);
            Assert.Equal("Test Game", loaded!.GameName);
            Assert.Equal(PerformanceProfileType.Balanced, loaded.Profile);
            Assert.True(loaded.Succeeded);
            Assert.Equal(2, loaded.AppliedCount);
            var results = loaded.ToResults();
            Assert.Equal(new[] { "Power", "Timer" }, results.Select(r => r.OptimizerName).ToArray());
            Assert.Equal(42, results[0].Duration.TotalMilliseconds, 3);
            // Written into the isolated test data folder, never the user's real one.
            Assert.True(File.Exists(Path.Combine(AppPaths.DataRoot, "last_boost.json")));
        }

        [Fact]
        public void OldConfigWithoutPowerPlanSwitch_KeepsPowerPlanOn()
        {
            var config = System.Text.Json.JsonSerializer.Deserialize<AppConfig>("{\"EnableRegistryOptimization\": false}")!;
            Assert.True(config.EnablePowerPlanOptimization);
            Assert.False(config.EnableRegistryOptimization);
        }
    }
}
