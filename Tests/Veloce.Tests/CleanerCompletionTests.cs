using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Veloce.App.ViewModels;
using Veloce.Cleaner;
using Veloce.Cleaner.Modules;
using Veloce.Core.Localization;
using Xunit;

namespace Veloce.Tests
{
    public class CleanerCompletionTests
    {
        private sealed class FakeModule : ICleanerModule
        {
            private readonly CleanerCleanSummary _cleanSummary;
            public FakeModule(string name, CleanerCleanSummary cleanSummary)
            {
                Name = name;
                _cleanSummary = cleanSummary;
            }

            public string Name { get; }
            public string Description => "Test module.";
            public Task<CleanerCategoryResult> ScanAsync() => Task.FromResult(new CleanerCategoryResult
            {
                CategoryName = Name,
                Description = Description
            });
            public Task<CleanerCleanSummary> CleanAsync() => Task.FromResult(_cleanSummary);
        }

        [Fact]
        public void SkippedFileCount_IsSkippedPlusFailed_Q9()
        {
            var summary = new CleanerCleanSummary
            {
                DeletedFiles = 10,
                SkippedFiles = 3,
                FailedFiles = 2
            };
            Assert.Equal(5, summary.SkippedFileCount);
        }

        [Fact]
        public void Summary_Add_MergesCountsAndReasons()
        {
            var total = new CleanerCleanSummary { DeletedFiles = 1, SkippedFiles = 1 };
            total.AddSkipped(CleanerCleanSummary.ReasonLocked, 2);

            var other = new CleanerCleanSummary { DeletedFiles = 4, DeletedBytes = 100, FailedFiles = 3, SkippedFiles = 2 };
            other.AddSkipped(CleanerCleanSummary.ReasonLocked, 1);
            other.AddSkipped(CleanerCleanSummary.ReasonBrowserRunning, 2);

            total.Add(other);

            Assert.Equal(5, total.DeletedFiles);
            Assert.Equal(100, total.DeletedBytes);
            Assert.Equal(3, total.FailedFiles);
            Assert.Equal(3, total.SkippedFiles);
            Assert.Equal(6, total.SkippedFileCount);
            Assert.Equal(3, total.SkippedByReason[CleanerCleanSummary.ReasonLocked]);
            Assert.Equal(2, total.SkippedByReason[CleanerCleanSummary.ReasonBrowserRunning]);
        }

        [Fact]
        public async Task CleanSelectedAsync_AggregatesSkipsAcrossModules()
        {
            var summaryA = new CleanerCleanSummary { DeletedFiles = 5, DeletedBytes = 500, SkippedFiles = 2 };
            var summaryB = new CleanerCleanSummary { DeletedFiles = 3, DeletedBytes = 300, FailedFiles = 4 };
            summaryB.AddSkipped(CleanerCleanSummary.ReasonLocked, 4);
            var moduleA = new FakeModule("A", summaryA);
            var moduleB = new FakeModule("B", summaryB);
            var engine = new CleanerEngine(new[] { moduleA, moduleB });

            var summary = await engine.CleanSelectedAsync(new[] { "A", "B" });

            Assert.Equal(8, summary.DeletedFiles);
            Assert.Equal(800, summary.DeletedBytes);
            Assert.Equal(2, summary.SkippedFiles);
            Assert.Equal(4, summary.FailedFiles);
            Assert.Equal(6, summary.SkippedFileCount);
            Assert.Equal(4, summary.SkippedByReason[CleanerCleanSummary.ReasonLocked]);
        }

        [Fact]
        public async Task NewModules_DefaultSelectionMatchesQ2()
        {
            var engine = new CleanerEngine();
            var results = await engine.ScanAllAsync();

            CleanerCategoryResult Find(string name) =>
                results.First(r => r.CategoryName == name);

            // Q2: WER and thumbnail selected by default; browser and game
            // launcher not selected by default.
            Assert.True(Find("Windows Error Reports").IsSelected);
            Assert.True(Find("Thumbnail Cache").IsSelected);
            Assert.False(Find("Browser Cache").IsSelected);
            Assert.False(Find("Game Launcher Cache").IsSelected);

            // Existing defaults are unchanged.
            Assert.True(Find("User Temp Files").IsSelected);
            Assert.True(Find("Windows System Temp").IsSelected);
            Assert.False(Find("GPU & DirectX Shader Cache").IsSelected);
            Assert.False(Find("Recycle Bin").IsSelected);
            Assert.True(Find("Recycle Bin").RequiresExplicitSelection);
        }

        [Fact]
        public void FormatCompletionSummary_KoreanAndEnglish()
        {
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                Assert.Equal(
                    "총 12.5 MB 확보 완료 (삭제 7개 / 사용 중 스킵 2개)",
                    CleanerViewModel.FormatCompletionSummary(loc, "12.5 MB", 7, 2));

                loc.CurrentLanguage = "en-US";
                Assert.Equal(
                    "Freed 12.5 MB total (deleted 7 files / skipped 2 in use)",
                    CleanerViewModel.FormatCompletionSummary(loc, "12.5 MB", 7, 2));
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }

        [Fact]
        public void BuildSkippedReasonSummary_EmptyWhenNothingSkipped()
        {
            var loc = LocalizationManager.Instance;
            Assert.Equal(string.Empty, CleanerViewModel.BuildSkippedReasonSummary(loc, new CleanerCleanSummary()));
        }

        [Fact]
        public void BuildSkippedReasonSummary_ListsReasonsAndBrowserNotice()
        {
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                var report = new CleanerCleanSummary { SkippedFiles = 2, FailedFiles = 3 };
                report.AddSkipped(CleanerCleanSummary.ReasonLocked, 3);
                report.AddSkipped(CleanerCleanSummary.ReasonBrowserRunning, 2);

                string summary = CleanerViewModel.BuildSkippedReasonSummary(loc, report);

                Assert.Contains("사용 중 / 잠금 3개", summary);
                Assert.Contains("브라우저 실행 중 2개", summary);
                Assert.Contains("브라우저를 종료한 뒤 다시 검사하세요", summary);
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }

        [Fact]
        public void BuildSkippedReasonSummary_UnknownReasonFallsBackToOther()
        {
            var loc = LocalizationManager.Instance;
            string previous = loc.CurrentLanguage;
            try
            {
                loc.CurrentLanguage = "en-US";
                var report = new CleanerCleanSummary { FailedFiles = 1 };

                string summary = CleanerViewModel.BuildSkippedReasonSummary(loc, report);

                Assert.Contains("Other: 1", summary);
            }
            finally
            {
                loc.CurrentLanguage = previous;
            }
        }

        [Fact]
        public void NewCleanerKeys_ExistInBothLanguages()
        {
            var loc = LocalizationManager.Instance;
            var field = typeof(LocalizationManager).GetField("_strings", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            var strings = field.GetValue(loc) as Dictionary<string, Dictionary<string, string>>;
            Assert.NotNull(strings);

            string[] keys =
            {
                "Cleaner_Item_UserTemp_Role", "Cleaner_Item_UserTemp_Impact",
                "Cleaner_Item_UserTemp_Recommendation", "Cleaner_Item_UserTemp_Risk",
                "Cleaner_Item_WinTemp_Role", "Cleaner_Item_WinTemp_Impact",
                "Cleaner_Item_WinTemp_Recommendation", "Cleaner_Item_WinTemp_Risk",
                "Cleaner_Item_Shader_Role", "Cleaner_Item_Shader_Impact",
                "Cleaner_Item_Shader_Recommendation", "Cleaner_Item_Shader_Risk",
                "Cleaner_Item_Recycle_Role", "Cleaner_Item_Recycle_Impact",
                "Cleaner_Item_Recycle_Recommendation", "Cleaner_Item_Recycle_Risk",
                "Cleaner_Item_Wer", "Cleaner_Item_Wer_Role", "Cleaner_Item_Wer_Impact",
                "Cleaner_Item_Wer_Recommendation", "Cleaner_Item_Wer_Risk",
                "Cleaner_Item_Thumbnail", "Cleaner_Item_Thumbnail_Role", "Cleaner_Item_Thumbnail_Impact",
                "Cleaner_Item_Thumbnail_Recommendation", "Cleaner_Item_Thumbnail_Risk",
                "Cleaner_Item_Browser", "Cleaner_Item_Browser_Role", "Cleaner_Item_Browser_Impact",
                "Cleaner_Item_Browser_Recommendation", "Cleaner_Item_Browser_Risk",
                "Cleaner_Item_GameLauncher", "Cleaner_Item_GameLauncher_Role", "Cleaner_Item_GameLauncher_Impact",
                "Cleaner_Item_GameLauncher_Recommendation", "Cleaner_Item_GameLauncher_Risk",
                "Cleaner_CompletedSummary",
                "Cleaner_SkipReason_Locked", "Cleaner_SkipReason_AccessDenied",
                "Cleaner_SkipReason_BrowserRunning", "Cleaner_SkipReason_Other",
                "Cleaner_BrowserRunningNotice"
            };

            Assert.Equal(42, keys.Length);
            foreach (string key in keys)
            {
                Assert.True(strings["ko-KR"].ContainsKey(key), $"Missing ko-KR key: {key}");
                Assert.True(strings["en-US"].ContainsKey(key), $"Missing en-US key: {key}");
            }
        }
    }
}
