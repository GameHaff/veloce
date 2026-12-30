using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using Xunit;
using Veloce.App.ViewModels;
using Veloce.Core.Localization;
using Veloce.Core.Snapshot;
using Veloce.Management;

namespace Veloce.Tests
{
    public class HotfixTests
    {
        [Fact]
        public void DebloatSearchTests_FiltersCorrectly()
        {
            using var isolation = new TestDataIsolation("hotfix-debloat");
            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
            var p1 = new AppxPackageItem { Name = "Microsoft.XboxApp", Publisher = "Microsoft", IsProtected = true, RecommendationCode = "Protected" };
            var p2 = new AppxPackageItem { Name = "CandyCrush", Publisher = "King", RecommendationCode = "Remove" };
            var p3 = new AppxPackageItem { Name = "UnknownApp", RecommendationCode = "Unknown" };

            Assert.False(p3.IsRemovable); 
            Assert.True(p2.IsRemovable);  
            Assert.False(p1.IsRemovable); 
        }

        [Fact]
        public void LocalizationTerminologyTests_NoBloatwareExposed()
        {
            var loc = LocalizationManager.Instance;
            string krTitle = loc["Debloat_Title"];
            Assert.DoesNotContain("Debloat", krTitle, StringComparison.OrdinalIgnoreCase);
        }

        private static HashSet<string> GetResourceKeys(string relativePath)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            // Navigate up to solution directory
            string solDir = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\..\.."));
            string fullPath = Path.Combine(solDir, "Source", "Veloce.App", relativePath);
            if (!File.Exists(fullPath))
            {
                // Fallback direct path
                fullPath = Path.Combine(@"C:\Users\PC\Desktop\벨로체\Source\Veloce.App", relativePath);
            }

            var keys = new HashSet<string>();
            string content = File.ReadAllText(fullPath);
            foreach (Match m in Regex.Matches(content, @"x:Key=""([^""]+)"""))
            {
                keys.Add(m.Groups[1].Value);
            }
            return keys;
        }

        [Fact]
        public void ThemeDarkResources_AllSemanticKeysExist()
        {
            var darkKeys = GetResourceKeys(@"Themes\Colors.Dark.xaml");
            Assert.Contains("BgMainBrush", darkKeys);
            Assert.Contains("BgSecondaryBrush", darkKeys);
            Assert.Contains("BgCardBrush", darkKeys);
            Assert.Contains("SurfaceBrush", darkKeys);
            Assert.Contains("BorderBrush", darkKeys);
            Assert.Contains("BorderSubtleBrush", darkKeys);
            Assert.Contains("TextPrimaryBrush", darkKeys);
            Assert.Contains("TextSecondaryBrush", darkKeys);
            Assert.Contains("TextMutedBrush", darkKeys);
            Assert.Contains("AccentCyanBrush", darkKeys);
            Assert.Contains("AccentGreenBrush", darkKeys);
            Assert.Contains("AccentOrangeBrush", darkKeys);
            Assert.Contains("AccentRedBrush", darkKeys);
        }

        [Fact]
        public void ThemeLightResources_AllSemanticKeysExist()
        {
            var lightKeys = GetResourceKeys(@"Themes\Colors.Light.xaml");
            Assert.Contains("BgMainBrush", lightKeys);
            Assert.Contains("BgSecondaryBrush", lightKeys);
            Assert.Contains("BgCardBrush", lightKeys);
            Assert.Contains("SurfaceBrush", lightKeys);
            Assert.Contains("BorderBrush", lightKeys);
            Assert.Contains("BorderSubtleBrush", lightKeys);
            Assert.Contains("TextPrimaryBrush", lightKeys);
            Assert.Contains("TextSecondaryBrush", lightKeys);
            Assert.Contains("TextMutedBrush", lightKeys);
            Assert.Contains("AccentCyanBrush", lightKeys);
            Assert.Contains("AccentGreenBrush", lightKeys);
            Assert.Contains("AccentOrangeBrush", lightKeys);
            Assert.Contains("AccentRedBrush", lightKeys);
        }

        [Fact]
        public void Theme_DarkAndLightKeys_MatchSymmetrically()
        {
            var darkKeys = GetResourceKeys(@"Themes\Colors.Dark.xaml");
            var lightKeys = GetResourceKeys(@"Themes\Colors.Light.xaml");

            var darkOnly = darkKeys.Except(lightKeys).ToList();
            var lightOnly = lightKeys.Except(darkKeys).ToList();

            Assert.Empty(darkOnly);
            Assert.Empty(lightOnly);
        }

        [Fact]
        public void Theme_Views_HaveNoMissingDynamicResources()
        {
            var darkKeys = GetResourceKeys(@"Themes\Colors.Dark.xaml");
            var lightKeys = GetResourceKeys(@"Themes\Colors.Light.xaml");
            var iconKeys = GetResourceKeys(@"Themes\Icons.xaml");
            var themeKeys = GetResourceKeys(@"Themes\Theme.xaml");
            var appKeys = GetResourceKeys(@"App.xaml");

            var allDefined = new HashSet<string>(darkKeys);
            allDefined.UnionWith(lightKeys);
            allDefined.UnionWith(iconKeys);
            allDefined.UnionWith(themeKeys);
            allDefined.UnionWith(appKeys);

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string solDir = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\..\.."));
            string viewsDir = Path.Combine(solDir, "Source", "Veloce.App", "Views");
            if (!Directory.Exists(viewsDir))
            {
                viewsDir = @"C:\Users\PC\Desktop\벨로체\Source\Veloce.App\Views";
            }

            var missing = new List<string>();
            foreach (var file in Directory.GetFiles(viewsDir, "*.xaml"))
            {
                string content = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(content, @"\{DynamicResource\s+([^}]+)\}"))
                {
                    string key = m.Groups[1].Value.Trim();
                    if (!allDefined.Contains(key))
                    {
                        missing.Add($"{Path.GetFileName(file)} -> {key}");
                    }
                }
            }

            Assert.Empty(missing);
        }

        [Fact]
        public void Theme_Views_HaveNoHardcodedHexColors()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string solDir = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\..\.."));
            string viewsDir = Path.Combine(solDir, "Source", "Veloce.App", "Views");
            if (!Directory.Exists(viewsDir))
            {
                viewsDir = @"C:\Users\PC\Desktop\벨로체\Source\Veloce.App\Views";
            }

            var hexMatches = new List<string>();
            foreach (var file in Directory.GetFiles(viewsDir, "*.xaml"))
            {
                string content = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(content, @"(?:Background|Foreground|BorderBrush|Fill|Stroke)=""(#[0-9a-fA-F]{3,8})"""))
                {
                    hexMatches.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}");
                }
            }

            Assert.Empty(hexMatches);
        }
    }
}
