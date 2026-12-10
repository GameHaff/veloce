using System;
using System.Linq;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>
    /// Pure-logic tests for the single-source preset model (BoostPreset.cs).
    /// No Windows-only calls are made here: preset contents, mappings and
    /// localization keys are verified against the BoostEngine registration
    /// list, which is construction-only.
    /// </summary>
    public class BoostPresetTests
    {
        [Fact]
        public void Presets_HaveTwoDefinitionsWithDistinctIdsAndProfiles()
        {
            Assert.Equal(2, BoostPresets.All.Count);
            Assert.Equal(2, BoostPresets.All.Select(p => p.Id).Distinct().Count());
            Assert.Equal(2, BoostPresets.All.Select(p => p.ProfileType).Distinct().Count());
            Assert.Equal(2, BoostPresets.All.Select(p => p.NameKey).Distinct().Count());
            Assert.Equal(2, BoostPresets.All.Select(p => p.DescriptionKey).Distinct().Count());
        }

        [Fact]
        public void SafeGamingRecommended_MapsToGaming_WithFourRestorableItems()
        {
            var preset = BoostPresets.Get(BoostPresetId.SafeGamingRecommended);

            Assert.Equal(PerformanceProfileType.Gaming, preset.ProfileType);
            Assert.Equal(new[] { "PowerPlan", "ProcessPriority", "GameMode", "Registry" }, preset.OptimizerIds);
            Assert.Equal(4, preset.OptimizerIds.Count);
            Assert.DoesNotContain("CoreParking", preset.OptimizerIds);
            Assert.DoesNotContain("TimerResolution", preset.OptimizerIds);
            Assert.DoesNotContain("HAGS", preset.OptimizerIds);
            Assert.DoesNotContain("HPET", preset.OptimizerIds);
            Assert.DoesNotContain("BCD", preset.OptimizerIds);
            Assert.Equal("", preset.CautionKey);
        }

        [Fact]
        public void LowLatencyMaxPerformance_MapsToAggressive_WithFiveItemsIncludingTimerResolution()
        {
            var preset = BoostPresets.Get(BoostPresetId.LowLatencyMaxPerformance);

            Assert.Equal(PerformanceProfileType.Aggressive, preset.ProfileType);
            Assert.Equal(new[] { "PowerPlan", "ProcessPriority", "GameMode", "Registry", "TimerResolution" }, preset.OptimizerIds);
            Assert.Equal(5, preset.OptimizerIds.Count);
            Assert.DoesNotContain("CoreParking", preset.OptimizerIds);
            Assert.DoesNotContain("HAGS", preset.OptimizerIds);
            Assert.DoesNotContain("HPET", preset.OptimizerIds);
            Assert.DoesNotContain("BCD", preset.OptimizerIds);
            Assert.NotEqual("", preset.CautionKey);
        }

        [Fact]
        public void PresetOptimizerIds_AreAllRegisteredInBoostEngine_AndHaveNoDuplicates()
        {
            var engine = new BoostEngine(new SnapshotEngine());
            var registeredIds = engine.Optimizers.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);

            foreach (var preset in BoostPresets.All)
            {
                Assert.Equal(preset.OptimizerIds.Count, preset.OptimizerIds.Distinct(StringComparer.Ordinal).Count());
                foreach (var id in preset.OptimizerIds)
                    Assert.Contains(id, registeredIds);
            }
        }

        [Fact]
        public void CoreParking_IsRegisteredInEngine_ButInNoPreset()
        {
            var engine = new BoostEngine(new SnapshotEngine());
            Assert.Contains(engine.Optimizers, o => o.Id == "CoreParking");
            Assert.DoesNotContain(BoostPresets.All, p => p.ContainsOptimizer("CoreParking"));
        }

        [Fact]
        public void FromProfileType_RoundTripsBothPresets()
        {
            Assert.Equal(BoostPresetId.SafeGamingRecommended, BoostPresets.FromProfileType(PerformanceProfileType.Gaming)?.Id);
            Assert.Equal(BoostPresetId.LowLatencyMaxPerformance, BoostPresets.FromProfileType(PerformanceProfileType.Aggressive)?.Id);
            Assert.Null(BoostPresets.FromProfileType(PerformanceProfileType.Safe));
            Assert.Null(BoostPresets.FromProfileType(PerformanceProfileType.Balanced));
            Assert.Null(BoostPresets.FromProfileType(PerformanceProfileType.Experimental));
        }

        [Fact]
        public void Get_UnknownId_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => BoostPresets.Get((BoostPresetId)999));
            Assert.False(BoostPresets.TryGet((BoostPresetId)999, out _));
        }

        [Fact]
        public void PresetResourceKeys_ExistInBothLanguages()
        {
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                foreach (var language in new[] { "ko-KR", "en-US" })
                {
                    loc.CurrentLanguage = language;
                    foreach (var preset in BoostPresets.All)
                    {
                        Assert.NotEqual(preset.NameKey, loc[preset.NameKey]);
                        Assert.NotEqual(preset.DescriptionKey, loc[preset.DescriptionKey]);
                        if (preset.CautionKey.Length > 0)
                            Assert.NotEqual(preset.CautionKey, loc[preset.CautionKey]);
                    }
                    Assert.NotEqual("Boost_Preset_RestoreNote", loc["Boost_Preset_RestoreNote"]);
                }
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }
    }
}
