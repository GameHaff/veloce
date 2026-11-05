using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>
    /// Static checks on the XAML sources (no WPF needed).
    /// </summary>
    public class XamlBindingRulesTests
    {
        /// <summary>
        /// Inside an item template the DataContext is the row item (package, service, ...), not the
        /// view model, so "{Binding Loc[...]}" finds nothing: the Debloat remove button rendered as an
        /// empty orange box and the Security uninstall button always showed its Korean fallback.
        /// Templates must reach Loc through the view, e.g.
        /// {Binding RelativeSource={RelativeSource AncestorType=UserControl}, Path=DataContext.Loc[Key]}.
        /// </summary>
        [Fact]
        public void DataTemplates_DoNotBindLocDirectly()
        {
            var template = new Regex(@"<DataTemplate\b.*?</DataTemplate>", RegexOptions.Singleline);
            var directLoc = new Regex(@"\{Binding\s+(Path=)?Loc\[");
            var violations = new List<string>();

            foreach (var file in XamlFiles())
            {
                string text = File.ReadAllText(file);
                foreach (Match block in template.Matches(text))
                {
                    foreach (Match hit in directLoc.Matches(block.Value))
                    {
                        int line = text.Take(block.Index + hit.Index).Count(c => c == '\n') + 1;
                        violations.Add($"{Path.GetFileName(file)}:{line}");
                    }
                }
            }

            Assert.True(violations.Count == 0, "Loc bound directly inside a DataTemplate:\n" + string.Join("\n", violations));
        }

        internal static IEnumerable<string> XamlFiles()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Veloce.sln"))) dir = dir.Parent;
            if (dir == null) throw new DirectoryNotFoundException("Veloce.sln not found above " + AppContext.BaseDirectory);

            string appDir = Path.Combine(dir.FullName, "Source", "Veloce.App");
            string sep = Path.DirectorySeparatorChar.ToString();
            var files = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories)
                .Where(f => !f.Contains(sep + "obj" + sep) && !f.Contains(sep + "bin" + sep))
                .ToList();
            Assert.NotEmpty(files);
            return files;
        }
    }
}
