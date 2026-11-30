using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Veloce.GameDetection;
using Veloce.GameDetection.Discovery;
using Xunit;

namespace Veloce.Tests;

public sealed class LauncherExpansionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "veloce-launchers-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void GogRequiresAnExistingExecutableInsideTheRegisteredDirectory()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "gog")).FullName;
        string outside = Path.Combine(_root, "other.exe");
        File.WriteAllText(Path.Combine(folder, "game.exe"), "");
        File.WriteAllText(outside, "");
        var profile = GogScanner.CreateProfile("Example GOG game", folder, "\"game.exe\"");
        Assert.NotNull(profile);
        Assert.Equal("GOG", profile.Launcher);
        Assert.Equal("game", profile.ProcessName);
        Assert.Null(GogScanner.CreateProfile("Missing", folder, "missing.exe"));
        Assert.Null(GogScanner.CreateProfile("Out of directory", folder, outside));
    }

    [Fact]
    public async Task RobloxUpdaterKeepsPreferencesAndIgnoresStudio()
    {
        string old = Directory.CreateDirectory(Path.Combine(_root, "version-old")).FullName;
        string current = Directory.CreateDirectory(Path.Combine(_root, "version-current")).FullName;
        string studio = Directory.CreateDirectory(Path.Combine(_root, "version-studio")).FullName;
        string oldExe = Path.Combine(old, "RobloxPlayerBeta.exe");
        string newExe = Path.Combine(current, "RobloxPlayerBeta.exe");
        File.WriteAllText(oldExe, "");
        File.WriteAllText(newExe, "");
        File.WriteAllText(Path.Combine(studio, "RobloxStudioBeta.exe"), "");
        File.SetLastWriteTimeUtc(oldExe, DateTime.UtcNow.AddDays(-3));

        var repo = new GameProfileRepository(Path.Combine(_root, "profiles"));
        var initial = new Veloce.Core.Models.GameProfile
        {
            Launcher = "Roblox", DiscoverySource = "AutoDiscovered", Name = "Roblox Player",
            ExecutablePath = oldExe, ProcessName = "RobloxPlayerBeta", AutoBoost = false, AutoRestore = false
        };
        repo.AddOrUpdateProfile(initial);

        var discovered = await new RobloxScanner(_root).ScanAsync();
        Assert.Equal(newExe, Assert.Single(discovered).ExecutablePath);
        new GameDiscoveryEngine().MergeDiscoveredIntoRepository(discovered, repo);
        var updated = Assert.Single(repo.GetAllProfiles().Where(profile => profile.Launcher == "Roblox"));
        Assert.Equal(initial.Id, updated.Id);
        Assert.Equal(newExe, updated.ExecutablePath);
        Assert.False(updated.AutoBoost);
        Assert.False(updated.AutoRestore);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
