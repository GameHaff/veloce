using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Veloce.Tests;

public sealed class V2StableWave4Tests
{
    [Fact]
    public void AppManifest_AndBrokerManifest_RequestAdministratorWithoutUiAccess()
    {
        string root = FindRepoRoot();
        string[] manifests =
        [
            Path.Combine(root, "Source", "Veloce.App", "app.manifest"),
            Path.Combine(root, "Source", "Veloce.PowerBroker", "app.manifest")
        ];

        foreach (string path in manifests)
        {
            var doc = XDocument.Load(path);
            var levelNode = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "requestedExecutionLevel");
            Assert.NotNull(levelNode);
            Assert.Equal("requireAdministrator", (string?)levelNode.Attribute("level"));
            Assert.Equal("false", (string?)levelNode.Attribute("uiAccess"));
        }
    }

    [Fact]
    public void InstallerScript_LaunchesElevatedWithCurrentUser_AndRetainsLegacyRunAsAdminCleanup()
    {
        string issPath = Path.Combine(FindRepoRoot(), "Installer", "Veloce.iss");
        string content = File.ReadAllText(issPath);

        Assert.Contains("runascurrentuser", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("runasoriginaluser", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ClearLegacyRunAsAdminFlag", content, StringComparison.Ordinal);
    }

    [Fact]
    public void UiCode_HasNoDragDropHandlers_SafeUnderAdminUipi()
    {
        string appDir = Path.Combine(FindRepoRoot(), "Source", "Veloce.App");
        var files = Directory.EnumerateFiles(appDir, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain("AllowDrop", text, StringComparison.Ordinal);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Veloce.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }
}
