using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using Veloce.App;
using Veloce.App.ViewModels;
using Veloce.App.Views;
using Veloce.Core.Localization;
using Xunit;

namespace Veloce.Tests
{
    public class LocalizationBindingTests
    {
        [Fact]
        public void LocalizationManager_Indexer_IsReadOnly()
        {
            var prop = typeof(LocalizationManager).GetProperty("Item");
            Assert.NotNull(prop);
            Assert.True(prop.CanRead);
            Assert.False(prop.CanWrite);
        }

        [Fact]
        public void LocalizationManager_LoadsKoreanAndEnglish_Correctly()
        {
            var loc = LocalizationManager.Instance;

            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("대시보드", loc["Nav_Dashboard"]);
            Assert.Equal("환경 설정", loc["Nav_Settings"]);
            Assert.Equal("시스템 준비 완료", loc["State_Idle"]);
            Assert.Equal("실시간 시스템 상태", loc["Dash_LiveTelemetry"]);
            Assert.Equal("부스트 시작", loc["Dash_Action_BoostNow"]);

            loc.CurrentLanguage = "en-US";
            Assert.Equal("Dashboard", loc["Nav_Dashboard"]);
            Assert.Equal("Settings", loc["Nav_Settings"]);
            Assert.Equal("System Ready", loc["State_Idle"]);
            Assert.Equal("Live System Telemetry", loc["Dash_LiveTelemetry"]);
            Assert.Equal("Boost Now", loc["Dash_Action_BoostNow"]);

            loc.CurrentLanguage = "ko-KR";
        }

        [Fact]
        public void LocalizationManager_LanguageChange_FiresNotifications()
        {
            var loc = LocalizationManager.Instance;
            loc.CurrentLanguage = "ko-KR";

            bool languageChangedFired = false;
            bool itemPropertyFired = false;

            loc.LanguageChanged += () => languageChangedFired = true;
            loc.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == "Item[]" || string.IsNullOrEmpty(e.PropertyName))
                {
                    itemPropertyFired = true;
                }
            };

            loc.CurrentLanguage = "en-US";
            Assert.True(languageChangedFired);
            Assert.True(itemPropertyFired);

            loc.CurrentLanguage = "ko-KR";
        }

        [Fact]
        public void XAML_AllLocalizationBindings_UseExplicitOneWayMode()
        {
            string solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\.."));
            string appDir = Path.Combine(solutionRoot, @"Source\Veloce.App");

            Assert.True(Directory.Exists(appDir), $"App directory does not exist: {appDir}");

            var xamlFiles = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories);
            var locBindingRegex = new Regex(@"\{Binding\s+([^}]*?Loc\[[^}]*?)\}", RegexOptions.IgnoreCase);

            int checkedBindings = 0;

            foreach (var file in xamlFiles)
            {
                string content = File.ReadAllText(file);
                var matches = locBindingRegex.Matches(content);

                foreach (Match m in matches)
                {
                    checkedBindings++;
                    string expr = m.Groups[1].Value;

                    Assert.DoesNotContain("Mode=TwoWay", expr);
                    Assert.DoesNotContain("Mode=OneWayToSource", expr);
                    Assert.Contains("Mode=OneWay", expr);
                }
            }

            Assert.True(checkedBindings > 0, "Expected to find Localization bindings in XAML files.");
        }

        [Fact]
        public void XAML_AllLocalizationKeys_AreDefinedInBothDictionaries()
        {
            string solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\.."));
            string appDir = Path.Combine(solutionRoot, @"Source\Veloce.App");

            var xamlFiles = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories);
            var locKeyRegex = new Regex(@"Loc\[([a-zA-Z0-9_]+)\]");

            var loc = LocalizationManager.Instance;

            foreach (var file in xamlFiles)
            {
                string content = File.ReadAllText(file);
                var matches = locKeyRegex.Matches(content);

                foreach (Match m in matches)
                {
                    string key = m.Groups[1].Value;

                    // Verify in Korean
                    loc.CurrentLanguage = "ko-KR";
                    string koVal = loc[key];
                    Assert.False(string.IsNullOrEmpty(koVal), $"Key '{key}' in file '{Path.GetFileName(file)}' returned empty for ko-KR");
                    Assert.DoesNotContain($"[{key}]", koVal);

                    // Verify in English
                    loc.CurrentLanguage = "en-US";
                    string enVal = loc[key];
                    Assert.False(string.IsNullOrEmpty(enVal), $"Key '{key}' in file '{Path.GetFileName(file)}' returned empty for en-US");
                    Assert.DoesNotContain($"[{key}]", enVal);
                }
            }

            loc.CurrentLanguage = "ko-KR";
        }

        /// <summary>
        /// Text written straight into XAML never follows a language switch; English mode showed the
        /// cleaner risk badge as "위험도: Safe". Korean is allowed only in FallbackValue and comments.
        /// </summary>
        [Fact]
        public void XAML_HasNoHardCodedKoreanOutsideFallbackValues()
        {
            string solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\.."));
            string appDir = Path.Combine(solutionRoot, @"Source\Veloce.App");
            var xamlFiles = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                         && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

            var comment = new Regex(@"<!--.*?-->", RegexOptions.Singleline);
            var fallback = new Regex(@"FallbackValue\s*=\s*'[^']*'");
            var hangul = new Regex(@"[가-힣]");
            var violations = new System.Collections.Generic.List<string>();

            foreach (var file in xamlFiles)
            {
                var lines = File.ReadAllLines(file);
                string stripped = comment.Replace(string.Join("\n", lines), m => new string('\n', m.Value.Count(c => c == '\n')));
                var strippedLines = stripped.Split('\n');
                for (int i = 0; i < strippedLines.Length; i++)
                {
                    if (hangul.IsMatch(fallback.Replace(strippedLines[i], "")))
                        violations.Add($"{Path.GetFileName(file)}:{i + 1}: {strippedLines[i].Trim()}");
                }
            }

            Assert.True(violations.Count == 0, "Hard-coded Korean in XAML:\n" + string.Join("\n", violations));
        }

        [Fact]
        public void LocalizationManager_NeverReturnsBrackets_ForMissingKeys()
        {
            var loc = LocalizationManager.Instance;
            string result = loc["NonExistent_Test_Key_12345"];
            Assert.DoesNotContain("[NonExistent_Test_Key_12345]", result);
        }

        [Fact]
        public void Runtime_AllViewsRenderAndSwitchLanguages_WithoutBindingExceptions()
        {
            Exception? ex = null;
            WpfTestHost.Run(() =>
            {
                try
                {
                    Veloce.App.App.IsSafeMode = true;
                    StartupXamlTests.EnsureTestAppResources();

                    var mainWindow = new MainWindow();
                    var vm = mainWindow.DataContext as MainViewModel;
                    Assert.NotNull(vm);

                    // Test all 12 views under Korean
                    LocalizationManager.Instance.CurrentLanguage = "ko-KR";
                    string[] views = new[]
                    {
                        "Dashboard", "Boost", "Games", "Optimizer", "Cleaner",
                        "Debloat", "Services", "Security", "Startup", "Snapshots", "Logs", "Settings"
                    };

                    foreach (var view in views)
                    {
                        vm.CurrentView = view;
                    }

                    // Test all 12 views under English
                    LocalizationManager.Instance.CurrentLanguage = "en-US";
                    foreach (var view in views)
                    {
                        vm.CurrentView = view;
                    }

                    LocalizationManager.Instance.CurrentLanguage = "ko-KR";
                    // The dispatcher is shared by every WPF test, so only the window is closed here.
                    try { mainWindow.Close(); } catch { }
                }
                catch (Exception e)
                {
                    ex = e;
                }
            });

            if (ex != null)
            {
                throw new Exception($"STA thread threw exception during runtime view render test: {ex.Message}", ex);
            }
        }
    }
}
