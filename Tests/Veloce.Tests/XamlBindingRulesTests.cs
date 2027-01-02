using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Veloce.Tests
{
    public class XamlBindingRulesTests
    {
        private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Veloce.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate repository root containing Veloce.sln.");
        }

        [Fact]
        public void ColorPalettes_DarkAndLightThemes_HaveIdenticalResourceKeys()
        {
            string root = FindRepoRoot();
            string darkPath = Path.Combine(root, "Source", "Veloce.App", "Themes", "Colors.Dark.xaml");
            string lightPath = Path.Combine(root, "Source", "Veloce.App", "Themes", "Colors.Light.xaml");

            var darkKeys = ExtractKeys(darkPath);
            var lightKeys = ExtractKeys(lightPath);

            var missingInLight = darkKeys.Except(lightKeys, StringComparer.Ordinal).ToList();
            var missingInDark = lightKeys.Except(darkKeys, StringComparer.Ordinal).ToList();

            Assert.Empty(missingInLight);
            Assert.Empty(missingInDark);
        }

        [Fact]
        public void AllXamlFiles_SpecifyModeOneWay_OnLocalizationAndRunBindings()
        {
            string appDir = Path.Combine(FindRepoRoot(), "Source", "Veloce.App");
            var xamlFiles = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories);
            Assert.NotEmpty(xamlFiles);

            var inlineLocBindingRegex = new Regex(@"\{Binding\b[^}]*Loc\[[^}]*\}", RegexOptions.Compiled);
            var elementLocBindingRegex = new Regex(@"<Binding\b[^>]*Loc\[[^\]]+\][^>]*>", RegexOptions.Compiled | RegexOptions.Singleline);
            var runBindingRegex = new Regex(@"<Run\b[^>]*\{Binding\b[^}]*\}[^>]*>", RegexOptions.Compiled | RegexOptions.Singleline);

            var violations = new List<string>();
            foreach (string file in xamlFiles)
            {
                string name = Path.GetRelativePath(appDir, file);
                string text = File.ReadAllText(file);

                foreach (Match m in inlineLocBindingRegex.Matches(text))
                {
                    if (!m.Value.Contains("Mode=OneWay", StringComparison.Ordinal) ||
                        m.Value.Contains("Mode=OneWayToSource", StringComparison.Ordinal))
                    {
                        violations.Add($"{name}: Loc binding missing Mode=OneWay -> {m.Value}");
                    }
                }

                foreach (Match m in elementLocBindingRegex.Matches(text))
                {
                    if (!m.Value.Contains(@"Mode=""OneWay""", StringComparison.Ordinal) &&
                        !m.Value.Contains("Mode=OneWay", StringComparison.Ordinal))
                    {
                        violations.Add($"{name}: <Binding> Loc element missing Mode=OneWay -> {m.Value}");
                    }
                }

                foreach (Match m in runBindingRegex.Matches(text))
                {
                    if (!m.Value.Contains("Mode=OneWay", StringComparison.Ordinal) ||
                        m.Value.Contains("Mode=OneWayToSource", StringComparison.Ordinal))
                    {
                        violations.Add($"{name}: <Run> Binding missing Mode=OneWay -> {m.Value}");
                    }
                }
            }

            Assert.Empty(violations);
        }

        [Fact]
        public void AllViewResourceReferences_ResolveInGlobalOrLocalResources()
        {
            string appDir = Path.Combine(FindRepoRoot(), "Source", "Veloce.App");
            var globalKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string globalFile in new[]
                     {
                         Path.Combine(appDir, "App.xaml"),
                         Path.Combine(appDir, "Themes", "Icons.xaml"),
                         Path.Combine(appDir, "Themes", "Theme.xaml"),
                         Path.Combine(appDir, "Themes", "Colors.Dark.xaml"),
                         Path.Combine(appDir, "Themes", "Colors.Light.xaml")
                     })
            {
                if (File.Exists(globalFile))
                    globalKeys.UnionWith(ExtractKeys(globalFile));
            }

            var xamlTargets = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith("Colors.Dark.xaml", StringComparison.OrdinalIgnoreCase) &&
                            !f.EndsWith("Colors.Light.xaml", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var resourceRefRegex = new Regex(@"\{(?:Static|Dynamic)Resource\s+([A-Za-z0-9_]+)\s*\}", RegexOptions.Compiled);
            var unresolved = new List<string>();

            foreach (string file in xamlTargets)
            {
                var available = new HashSet<string>(globalKeys, StringComparer.Ordinal);
                available.UnionWith(ExtractKeys(file));

                string text = File.ReadAllText(file);
                string rel = Path.GetRelativePath(appDir, file);
                foreach (Match m in resourceRefRegex.Matches(text))
                {
                    string key = m.Groups[1].Value;
                    if (!available.Contains(key))
                        unresolved.Add($"{rel}: unresolved resource '{key}'");
                }
            }

            Assert.Empty(unresolved);
        }

        private static HashSet<string> ExtractKeys(string xamlPath)
        {
            var doc = XDocument.Load(xamlPath);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var elem in doc.Descendants())
            {
                var attr = elem.Attribute(XamlNs + "Key");
                if (attr != null && !string.IsNullOrWhiteSpace(attr.Value))
                    keys.Add(attr.Value);
            }
            return keys;
        }
    }
}
