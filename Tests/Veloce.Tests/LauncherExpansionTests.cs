using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Veloce.GameDetection;
using Veloce.GameDetection.Discovery;
using Xunit;

namespace Veloce.Tests;

public sealed class LauncherExpansionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "veloce-launchers-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ValorantDiscoveryTargetsGameAndRepairsLegacyProfileWithoutLosingSettings()
    {
        string live = Directory.CreateDirectory(Path.Combine(_root, "VALORANT", "live")).FullName;
        string legacyPath = Path.Combine(live, "VALORANT.exe");
        File.WriteAllText(legacyPath, "launcher");
        string binaryDir = Directory.CreateDirectory(Path.Combine(live, "ShooterGame", "Binaries", "Win64")).FullName;
        string binary = Path.Combine(binaryDir, "VALORANT-Win64-Shipping.exe");
        File.WriteAllText(binary, "game");
        var old = new Veloce.Core.Models.GameProfile {
            Id = "valorant-id", Name = "VALORANT", Launcher = "Riot", DiscoverySource = "AutoDiscovered",
            ExecutablePath = legacyPath, ProcessName = "VALORANT", AutoBoost = false, AutoRestore = false
        };
        string profiles = Directory.CreateDirectory(Path.Combine(_root, "profiles")).FullName;
        File.WriteAllText(Path.Combine(profiles, "games.json"), System.Text.Json.JsonSerializer.Serialize(new[] { old }));
        var repo = new GameProfileRepository(profiles);

        var game = Assert.Single(await new RiotGamesScanner(_root).ScanAsync());
        Assert.Equal(binary, game.ExecutablePath);
        Assert.Equal("VALORANT-Win64-Shipping", game.ProcessName);
        new GameDiscoveryEngine().MergeDiscoveredIntoRepository(new() { game }, repo);
        var repaired = Assert.Single(repo.GetAllProfiles().Where(p => p.Id == "valorant-id"));
        Assert.Equal(binary, repaired.ExecutablePath);
        Assert.Equal(game.ProcessName, repaired.ProcessName);
        Assert.False(repaired.AutoBoost);
        Assert.False(repaired.AutoRestore);
    }

    [Fact]
    public void SteamSearchIgnoresLaunchersAndAnticheatHelpersWhenLocatingAGame()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "steam-game")).FullName;
        File.WriteAllText(Path.Combine(folder, "GameLauncher.exe"), new string('x', 1000));
        File.WriteAllText(Path.Combine(folder, "EasyAntiCheat_Setup.exe"), new string('x', 2000));
        var binaries = Directory.CreateDirectory(Path.Combine(folder, "Binaries", "Win64")).FullName;
        var game = Path.Combine(binaries, "ExampleGame.exe");
        File.WriteAllText(game, "game");
        Assert.Equal(game, SteamScanner.FindPrimaryExecutable(folder));
        File.Delete(game);
        Assert.Null(SteamScanner.FindPrimaryExecutable(folder));
    }

    [Fact]
    public async Task RiotDiscoveryUsesTheSharedGameExecutableAndDoesNotMislabelItAsTft()
    {
        string client = Directory.CreateDirectory(Path.Combine(_root, "League of Legends")).FullName;
        File.WriteAllText(Path.Combine(client, "LeagueClient.exe"), "");
        string gameDir = Directory.CreateDirectory(Path.Combine(client, "Game")).FullName;
        string gameExe = Path.Combine(gameDir, "League of Legends.exe");
        File.WriteAllText(gameExe, "");

        var game = Assert.Single(await new RiotGamesScanner(_root).ScanAsync());
        Assert.Equal("League of Legends", game.Name);
        Assert.Equal("League of Legends", game.ProcessName);
        Assert.Equal(gameExe, game.ExecutablePath);
    }

    [Fact]
    public void LegacyTftMislabelIsRepairedWithoutChangingProfileIdentityOrSettings()
    {
        string profiles = Directory.CreateDirectory(Path.Combine(_root, "profiles")).FullName;
        var legacy = new Veloce.Core.Models.GameProfile {
            Id = "existing-id", Name = "Teamfight Tactics", Launcher = "Riot", DiscoverySource = "AutoDiscovered",
            ExecutablePath = @"C:\Riot Games\League of Legends\Game\League of Legends.exe",
            ProcessName = "League of Legends", AutoBoost = false, AutoRestore = false
        };
        var custom = legacy.Copy();
        custom.Id = "custom-id";
        custom.IsCustom = true;
        File.WriteAllText(Path.Combine(profiles, "games.json"), System.Text.Json.JsonSerializer.Serialize(new[] { legacy, custom }));

        var all = new GameProfileRepository(profiles).GetAllProfiles();
        var repaired = Assert.Single(all.Where(p => p.Id == "existing-id"));
        Assert.Equal("League of Legends", repaired.Name);
        Assert.False(repaired.AutoBoost);
        Assert.False(repaired.AutoRestore);
        Assert.Equal("Teamfight Tactics", Assert.Single(all.Where(p => p.Id == "custom-id")).Name);
    }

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

    [Fact]
    public void UbisoftRequiresARegisteredGameExecutableInsideTheInstall()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Ubisoft")).FullName;
        var game = Path.Combine(folder, "ExampleGame.exe");
        var launcher = Path.Combine(folder, "UbisoftConnect.exe");
        var outside = Path.Combine(_root, "OtherGame.exe");
        foreach (var path in new[] { game, launcher, outside }) File.WriteAllText(path, "");

        Assert.Equal(game, UbisoftScanner.ReadInstalledGame("Example", folder, $"\"{game}\",0")?.ExecutablePath);
        Assert.Null(UbisoftScanner.ReadInstalledGame("Example", folder, launcher));
        Assert.Null(UbisoftScanner.ReadInstalledGame("Example", folder, outside));
        Assert.Null(UbisoftScanner.ReadInstalledGame("Example", folder, Path.Combine(folder, "icon.ico")));
    }

    [Fact]
    public void XboxReadsAccessibleGameManifestsWithoutEscapingTheLibrary()
    {
        static byte[] Marker(string path) => [.. "RGBX"u8, 1, 0, 0, 0, .. Encoding.Unicode.GetBytes(path + "\0")];
        var library = Path.Combine(_root, "XboxGames");
        Assert.Equal(library, XboxScanner.ReadLibrary(_root, Marker(@"\XboxGames")));
        Assert.Null(XboxScanner.ReadLibrary(_root, Marker(@"..\Other")));
        Assert.Null(XboxScanner.ReadLibrary(_root, Marker(@"\\server\Games")));
        var installed = Path.Combine(library, "Example");
        var content = Directory.CreateDirectory(Path.Combine(installed, "Content")).FullName;
        var binary = Path.Combine(content, "ExampleGame.exe");
        File.WriteAllText(binary, "");
        var manifest = Path.Combine(content, "MicrosoftGame.config");
        File.WriteAllText(manifest, """
            <Game>
                <ExecutableList>
                    <Executable Name="Development.exe" IsDevOnly="true"/>
                    <Executable Name="ExampleGame.exe"/>
                </ExecutableList>
                <ShellVisuals DefaultDisplayName="Example Game"/>
            </Game>
            """);
        var game = XboxScanner.ReadInstalledGame(installed);
        Assert.NotNull(game);
        Assert.Equal("Example Game", game.Name);
        Assert.Equal(binary, game.ExecutablePath);
        File.Delete(binary);
        Assert.Null(XboxScanner.ReadInstalledGame(installed));
        File.WriteAllText(manifest, "<!DOCTYPE Game [<!ENTITY x SYSTEM 'file:///private'>]><Game>&x;</Game>");
        Assert.Null(XboxScanner.ReadInstalledGame(installed));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
