using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>
    /// Task 4 tests: risk-badge text conversion, optimizer applied/default
    /// status, explanation completeness, preset item counts and the
    /// localization symmetry / FallbackValue rules for the touched XAML.
    /// No Windows-only calls: the fake optimizer below stands in for the
    /// registry/power optimizers, and the real BoostEngine + SnapshotEngine
    /// run against a temp snapshot folder.
    /// </summary>
    public class OptimizerBadgeTests
    {
        private static readonly string[] NewKeys =
        {
            "Boost_Preset_SelectTitle", "Boost_Preset_ApplyCount", "Boost_Preset_Hint",
            "Opt_Risk_Safe", "Opt_Risk_Advanced", "Opt_Risk_Experimental",
            "Opt_Status_Applied", "Opt_Status_Default", "Opt_Current_Value",
            "Opt_Explanation_Missing"
        };

        [Theory]
        [InlineData(OptimizationRiskLevel.Safe, "안전", "Safe")]
        [InlineData(OptimizationRiskLevel.Advanced, "주의", "Caution")]
        [InlineData(OptimizationRiskLevel.Experimental, "고급", "Advanced")]
        public void RiskToTextConverter_MapsEachLevel_ToLocalizedBadge(
            OptimizationRiskLevel risk, string expectedKo, string expectedEn)
        {
            var converter = new RiskToTextConverter();
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                Assert.Equal(expectedKo, converter.Convert(risk, typeof(string), null!, null!));
                loc.CurrentLanguage = "en-US";
                Assert.Equal(expectedEn, converter.Convert(risk, typeof(string), null!, null!));
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }

        [Fact]
        public void RiskToTextConverter_UnknownValue_FallsBackToDefaultLabel()
        {
            var converter = new RiskToTextConverter();
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                Assert.Equal("기본값", converter.Convert(null!, typeof(string), null!, null!));
                Assert.Equal("기본값", converter.Convert((OptimizationRiskLevel)999, typeof(string), null!, null!));
                loc.CurrentLanguage = "en-US";
                Assert.Equal("Default", converter.Convert(null!, typeof(string), null!, null!));
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }

        [Fact]
        public void RiskToTextConverter_NeverShowsRawEnumName()
        {
            var converter = new RiskToTextConverter();
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                foreach (OptimizationRiskLevel risk in Enum.GetValues(typeof(OptimizationRiskLevel)))
                {
                    string text = (string)converter.Convert(risk, typeof(string), null!, null!)!;
                    Assert.DoesNotContain(risk.ToString(), text);
                }
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }

        [Fact]
        public void OptimizerCard_ComputeIsApplied_FollowsActiveUnrestoredSnapshots()
        {
            var applied = new SnapshotRecord
            {
                IsActive = true,
                IsRestored = false,
                Items =
                {
                    new SnapshotItem { Category = "Registry", IsMutated = true, IsRestorable = true, BeforeValue = "1", AfterActualValue = "0" }
                }
            };
            var restored = new SnapshotRecord
            {
                IsActive = false,
                IsRestored = true,
                Items =
                {
                    new SnapshotItem { Category = "Registry", IsMutated = true, IsRestorable = true, BeforeValue = "1", AfterActualValue = "0", RestoreStatus = OptimizerStatus.Success }
                }
            };
            var otherOptimizer = new SnapshotRecord
            {
                IsActive = true,
                IsRestored = false,
                Items =
                {
                    new SnapshotItem { Category = "PowerPlan", IsMutated = true, IsRestorable = true, BeforeValue = "A", AfterActualValue = "B" }
                }
            };
            var notMutated = new SnapshotRecord
            {
                IsActive = true,
                IsRestored = false,
                Items =
                {
                    new SnapshotItem { Category = "Registry", IsMutated = false, IsRestorable = true, BeforeValue = "1", AfterActualValue = "1" }
                }
            };

            Assert.True(OptimizerCardViewModel.ComputeIsApplied("Registry", new[] { applied }));
            Assert.False(OptimizerCardViewModel.ComputeIsApplied("Registry", new[] { restored }));
            Assert.False(OptimizerCardViewModel.ComputeIsApplied("Registry", new[] { otherOptimizer }));
            Assert.False(OptimizerCardViewModel.ComputeIsApplied("Registry", new[] { notMutated }));
            Assert.False(OptimizerCardViewModel.ComputeIsApplied("Registry", Array.Empty<SnapshotRecord>()));
            Assert.False(OptimizerCardViewModel.ComputeIsApplied("Registry", new[] { applied, restored }));
        }

        [Fact]
        public async Task OptimizerCard_RefreshCurrentValueAsync_RequeriesLiveValue()
        {
            var fake = new FakeMutableResourceOptimizer { CurrentValue = "Before" };
            var card = new OptimizerCardViewModel(fake);

            fake.CurrentValue = "After";
            await card.RefreshCurrentValueAsync();

            Assert.Equal("After", card.CurrentValue);
            Assert.Contains("After", card.CurrentValueDisplay);
        }

        [Fact]
        public void OptimizerCard_StatusText_FollowsIsApplied_AndLocalizes()
        {
            var card = new OptimizerCardViewModel(new FakeMutableResourceOptimizer());
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                Assert.Equal("기본값", card.StatusText);
                card.IsApplied = true;
                Assert.Equal("적용됨", card.StatusText);
                loc.CurrentLanguage = "en-US";
                Assert.Equal("Applied", card.StatusText);
                card.IsApplied = false;
                Assert.Equal("Default", card.StatusText);
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }

        [Fact]
        public void OptimizerExplanations_ExistForEveryRegisteredOptimizerAndAudit()
        {
            var engine = new BoostEngine(new SnapshotEngine());
            var ids = engine.Optimizers.Select(o => o.Id)
                .Concat(engine.SystemAudits.Select(a => a.Id))
                .Concat(new[] { "Memory" })
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            // 11 registered optimizers + 4 audits + unregistered MemoryOptimizer
            // (GameDvr/WindowedGameFlip/MouseAcceleration/ProcessEcoQos/NetworkDns
            // and the VbsHvci audit added in the PR #4 port).
            Assert.Equal(16, ids.Length);

            foreach (var id in ids)
            {
                foreach (var culture in new[] { "ko-KR", "en-US" })
                {
                    var explanation = ExplanationMetadataRepository.GetOptimizerExplanation(id, culture);
                    Assert.False(string.IsNullOrWhiteSpace(explanation.RoleDescription), $"{id} ({culture}) RoleDescription");
                    Assert.False(string.IsNullOrWhiteSpace(explanation.ImpactDescription), $"{id} ({culture}) ImpactDescription");
                    Assert.False(string.IsNullOrWhiteSpace(explanation.RecommendationText), $"{id} ({culture}) RecommendationText");
                    Assert.NotEqual("Unknown", explanation.RiskLevel);
                    Assert.NotEqual("NeedsReview", explanation.RecommendationCode);
                }
            }
        }

        [Fact]
        public void OptimizerExplanations_RiskLevel_MatchesOptimizationRiskLevel()
        {
            var engine = new BoostEngine(new SnapshotEngine());
            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var optimizer in engine.Optimizers)
                expected[optimizer.Id] = optimizer.RiskLevel switch
                {
                    OptimizationRiskLevel.Safe => "Low",
                    OptimizationRiskLevel.Advanced => "Medium",
                    OptimizationRiskLevel.Experimental => "High",
                    _ => "Unknown"
                };
            foreach (var audit in engine.SystemAudits)
                expected[audit.Id] = audit.RiskLevel switch
                {
                    OptimizationRiskLevel.Safe => "Low",
                    OptimizationRiskLevel.Advanced => "Medium",
                    OptimizationRiskLevel.Experimental => "High",
                    _ => "Unknown"
                };
            expected["Memory"] = "High";

            foreach (var (id, risk) in expected)
                Assert.Equal(risk, ExplanationMetadataRepository.GetOptimizerExplanation(id).RiskLevel);
        }

        [Fact]
        public void OptimizerCards_UseResultFocusedExplanation_NotEmptyDescription()
        {
            var engine = new BoostEngine(new SnapshotEngine());
            foreach (var optimizer in engine.Optimizers)
            {
                var card = new OptimizerCardViewModel(optimizer);
                Assert.False(string.IsNullOrWhiteSpace(card.ResultExplanation));
                Assert.False(string.IsNullOrWhiteSpace(card.Explanation.ImpactDescription));
            }
        }

        [Fact]
        public void PresetOptions_ItemCounts_ComeFromSingleSourceDefinitions()
        {
            foreach (var definition in BoostPresets.All)
            {
                var option = new BoostPresetOption(definition);
                Assert.Equal(definition.OptimizerIds.Count, option.ItemCount);
            }

            Assert.Equal(4, new BoostPresetOption(BoostPresets.Get(BoostPresetId.SafeGamingRecommended)).ItemCount);
            Assert.Equal(5, new BoostPresetOption(BoostPresets.Get(BoostPresetId.LowLatencyMaxPerformance)).ItemCount);
        }

        [Fact]
        public void PresetApplyCount_Format_HasMatchingPlaceholder_InBothLanguages()
        {
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                Assert.Equal("적용 예정 항목 4개", string.Format(loc["Boost_Preset_ApplyCount"], 4));
                loc.CurrentLanguage = "en-US";
                Assert.Equal("Applies 5 items", string.Format(loc["Boost_Preset_ApplyCount"], 5));
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }

        [Fact]
        public void NewLocalizationKeys_AreSymmetrical_AndPlaceholdersMatch()
        {
            var loc = LocalizationManager.Instance;
            var field = typeof(LocalizationManager).GetField("_strings", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            var strings = (Dictionary<string, Dictionary<string, string>>)field.GetValue(loc)!;
            var ko = strings["ko-KR"];
            var en = strings["en-US"];

            var placeholder = new Regex(@"\{\d+\}");
            foreach (var key in NewKeys)
            {
                Assert.True(ko.ContainsKey(key), $"Missing ko-KR key {key}");
                Assert.True(en.ContainsKey(key), $"Missing en-US key {key}");
                Assert.False(string.IsNullOrWhiteSpace(ko[key]));
                Assert.False(string.IsNullOrWhiteSpace(en[key]));
                Assert.Equal(
                    placeholder.Matches(ko[key]).Select(m => m.Value).OrderBy(v => v),
                    placeholder.Matches(en[key]).Select(m => m.Value).OrderBy(v => v));
            }
        }

        [Fact]
        public void ModifiedXaml_FallbackValues_ContainNoEnglishWords()
        {
            string solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\.."));
            var englishWord = new Regex(@"[A-Za-z]{2,}");
            foreach (var file in new[] { "BoostView.xaml", "OptimizerView.xaml", "DashboardView.xaml" })
            {
                string path = Path.Combine(solutionRoot, "Source", "Veloce.App", "Views", file);
                Assert.True(File.Exists(path), $"Missing {path}");
                string content = File.ReadAllText(path).Replace("&amp;", "&");
                foreach (Match match in Regex.Matches(content, @"FallbackValue='([^']*)'"))
                {
                    string fallback = match.Groups[1].Value;
                    Assert.DoesNotMatch(englishWord, fallback);
                }
            }
        }

        [Fact]
        public async Task RestoreNote_IsTrue_ApplyThenRestoreFlipsCardStatus()
        {
            string folder = Path.Combine(Path.GetTempPath(), $"veloce-task4-{Guid.NewGuid():N}");
            try
            {
                var snapshotEngine = new SnapshotEngine(folder);
                var fake = new FakeMutableResourceOptimizer { CurrentValue = "A" };
                var scopedEngine = new BoostEngine(snapshotEngine, new[] { fake });
                var card = new OptimizerCardViewModel(fake);

                var summary = await scopedEngine.BoostAsync("Optimizer", "", PerformanceProfileType.Gaming);
                Assert.True(summary.IsSuccessful);
                Assert.NotNull(summary.Snapshot);

                card.RefreshStatus(new[] { summary.Snapshot! });
                Assert.True(card.IsApplied);
                await card.RefreshCurrentValueAsync();
                Assert.Equal("B", card.CurrentValue);

                var restore = await scopedEngine.RestoreWithResultAsync(summary.Snapshot!);
                Assert.True(restore.SettingsRestored);
                Assert.Equal("A", fake.CurrentValue);

                card.RefreshStatus(new[] { summary.Snapshot! });
                Assert.False(card.IsApplied);
                await card.RefreshCurrentValueAsync();
                Assert.Equal("A", card.CurrentValue);
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public async Task MainViewModel_PresetSelection_DrivesItemCountAndCaution()
        {
            await WpfTestHost.RunAsync(() =>
            {
                string folder = Path.Combine(Path.GetTempPath(), $"veloce-task4-{Guid.NewGuid():N}");
                try
                {
                    var vm = new MainViewModel(new SnapshotEngine(folder), null);
                    Assert.Equal(2, vm.BoostPresetOptions.Count);
                    Assert.Equal(BoostPresetId.SafeGamingRecommended, vm.SelectedBoostPresetOption!.Id);
                    Assert.Equal(4, vm.SelectedPresetItemCount);
                    Assert.Contains("4", vm.SelectedPresetItemCountText);
                    Assert.False(vm.HasSelectedPresetCaution);

                    vm.SelectedBoostPresetOption = vm.BoostPresetOptions.First(o => o.Id == BoostPresetId.LowLatencyMaxPerformance);
                    Assert.Equal(5, vm.SelectedPresetItemCount);
                    Assert.Contains("5", vm.SelectedPresetItemCountText);
                    Assert.True(vm.HasSelectedPresetCaution);
                    Assert.False(string.IsNullOrWhiteSpace(vm.SelectedPresetCaution));
                }
                finally
                {
                    if (Directory.Exists(folder))
                        Directory.Delete(folder, recursive: true);
                }
            });
        }
    }
}
