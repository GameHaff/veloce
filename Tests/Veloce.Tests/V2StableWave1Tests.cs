using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Veloce.App;
using Veloce.App.ViewModels;
using Veloce.Cleaner.Modules;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.GameDetection;
using Veloce.GameDetection.Discovery;
using Veloce.Optimization;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests;

public sealed class V2StableWave1Tests
{
    [Fact]
    public void HoYoPlayAndSubcultureScanners_DiscoverGamesAndExcludeLaunchers()
    {
        using var isolation = new TestDataIsolation("wave1-subculture");
        string root = isolation.RootDirectory;

        // HoYoPlay titles + launcher helpers
        string hypLauncher = Path.Combine(root, "HoYoPlay", "HYP.exe");
        string starRailExe = Path.Combine(root, "HoYoPlay", "games", "Star Rail Game", "StarRail.exe");
        string genshinExe = Path.Combine(root, "HoYoPlay", "games", "Genshin Impact game", "GenshinImpact.exe");
        string zzzExe = Path.Combine(root, "HoYoPlay", "games", "ZenlessZoneZero Game", "ZenlessZoneZero.exe");
        string bh3Exe = Path.Combine(root, "HoYoPlay", "games", "Honkai Impact 3rd glb", "Games", "BH3.exe");
        string zfBrowser = Path.Combine(root, "HoYoPlay", "games", "Star Rail Game", "ZFGameBrowser.exe");

        // Subculture titles + launcher helpers
        string wuwaExe = Path.Combine(root, "Wuthering Waves", "Wuthering Waves Game", "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe");
        string wuwaLauncher = Path.Combine(root, "Wuthering Waves", "launcher.exe");
        string nikkeExe = Path.Combine(root, "NIKKE", "game", "nikke.exe");
        string nikkeLauncher = Path.Combine(root, "NIKKE", "nikke_launcher.exe");
        string gf2Exe = Path.Combine(root, "GF2Exilium", "Game", "GF2_Exilium.exe");

        foreach (var file in new[] { hypLauncher, starRailExe, genshinExe, zzzExe, bh3Exe, zfBrowser, wuwaExe, wuwaLauncher, nikkeExe, nikkeLauncher, gf2Exe })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "stub");
        }

        var hoyo = HoYoPlayScanner.ScanRoots([Path.Combine(root, "HoYoPlay")]);
        Assert.Equal(4, hoyo.Count);
        Assert.Contains(hoyo, g => g.Name == "Honkai: Star Rail" && g.ExecutablePath == starRailExe);
        Assert.Contains(hoyo, g => g.Name == "Genshin Impact" && g.ExecutablePath == genshinExe);
        Assert.Contains(hoyo, g => g.Name == "Zenless Zone Zero" && g.ExecutablePath == zzzExe);
        Assert.Contains(hoyo, g => g.Name == "Honkai Impact 3rd" && g.ExecutablePath == bh3Exe);
        Assert.DoesNotContain(hoyo, g => g.ProcessName.Contains("HYP", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(hoyo, g => g.ProcessName.Contains("ZFGameBrowser", StringComparison.OrdinalIgnoreCase));

        var sub = SubcultureGameScanner.ScanRoots([
            Path.Combine(root, "Wuthering Waves"),
            Path.Combine(root, "NIKKE"),
            Path.Combine(root, "GF2Exilium")
        ]);
        Assert.Equal(3, sub.Count);
        Assert.Contains(sub, g => g.Name == "Wuthering Waves" && g.ExecutablePath == wuwaExe);
        Assert.Contains(sub, g => g.Name == "GODDESS OF VICTORY: NIKKE" && g.ExecutablePath == nikkeExe);
        Assert.Contains(sub, g => g.Name == "Girls' Frontline 2: Exilium" && g.ExecutablePath == gf2Exe);
        Assert.DoesNotContain(sub, g => g.ProcessName.Contains("launcher", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void NonGameLaunchersAndUtilities_AreExcluded_AndCustomProfilesPreserved_AndJsonIgnoresDisplayProps()
    {
        using var isolation = new TestDataIsolation("wave1-exclusions");

        Assert.True(SteamScanner.IsExcludedApp("993090", "Lossless Scaling", "Lossless Scaling"));
        Assert.True(SteamScanner.IsExcludedApp("431960", "Wallpaper Engine", "wallpaper_engine"));
        Assert.True(SteamScanner.IsExcludedApp("123", "Proton Experimental", "Proton Experimental"));
        Assert.False(SteamScanner.IsExcludedApp("570", "Dota 2", "dota 2 beta", @"C:\Steam\dota2.exe"));

        Assert.True(ExecutableCandidate.IsNonGameLauncherOrUtility("NexonPlug", @"C:\Nexon\NexonPlug\NexonPlug.exe"));
        Assert.True(ExecutableCandidate.IsNonGameLauncherOrUtility("Nexon Play", @"C:\Nexon\NexonPlay.exe"));
        Assert.True(ExecutableCandidate.IsNonGameLauncherOrUtility("HoYoPlay", @"C:\HoYoPlay\HYP.exe"));
        Assert.True(ExecutableCandidate.IsNonGameLauncherOrUtility("KRLauncher", @"C:\Wuwa\KRLauncher.exe"));
        Assert.True(ExecutableCandidate.IsNonGameLauncherOrUtility("League Client", @"C:\Riot Games\League of Legends\LeagueClient.exe"));
        Assert.True(ExecutableCandidate.IsNonGameLauncherOrUtility("Minecraft Launcher", @"C:\XboxGames\Minecraft Launcher\Content\MinecraftLauncher.exe"));
        Assert.False(ExecutableCandidate.IsNonGameLauncherOrUtility("Minecraft", @"C:\XboxGames\Minecraft for Windows\Content\Minecraft.Windows.exe"));

        // XboxScanner excludes Minecraft Launcher manifest
        string mcFolder = Path.Combine(isolation.RootDirectory, "XboxGames", "Minecraft Launcher");
        string mcContent = Path.Combine(mcFolder, "Content");
        Directory.CreateDirectory(mcContent);
        File.WriteAllText(Path.Combine(mcContent, "MinecraftLauncher.exe"), "stub");
        File.WriteAllText(Path.Combine(mcContent, "MicrosoftGame.config"), """
            <Game>
                <ExecutableList><Executable Name="MinecraftLauncher.exe"/></ExecutableList>
                <ShellVisuals DefaultDisplayName="Minecraft Launcher"/>
            </Game>
            """);
        Assert.Null(XboxScanner.ReadInstalledGame(mcFolder));

        // Legacy games.json cleanup: removes auto-discovered non-games, keeps IsCustom=true, fills LoL keep-alive
        string gamesPath = Path.Combine(isolation.RootDirectory, "games.json");
        var seed = new[]
        {
            new GameProfile { Name = "NexonPlug", ProcessName = "NexonPlug", ExecutablePath = @"C:\Nexon\NexonPlug\NexonPlug.exe", DiscoverySource = "AutoDiscovered", IsCustom = false },
            new GameProfile { Name = "Lossless Scaling", ProcessName = "LosslessScaling", ExecutablePath = @"C:\Steam\LosslessScaling.exe", DiscoverySource = "AutoDiscovered", IsCustom = false },
            new GameProfile { Name = "My Custom Scaling", ProcessName = "LosslessScaling", ExecutablePath = @"C:\Tools\LosslessScaling.exe", DiscoverySource = "Manual", IsCustom = true },
            new GameProfile { Name = "League of Legends", ProcessName = "League of Legends", ExecutablePath = @"C:\Riot Games\League of Legends\Game\League of Legends.exe", Launcher = "Riot", DiscoverySource = "AutoDiscovered" }
        };
        File.WriteAllText(gamesPath, JsonSerializer.Serialize(seed));

        var repo = new GameProfileRepository(isolation.RootDirectory);
        var loaded = repo.GetAllProfiles();
        Assert.DoesNotContain(loaded, g => !g.IsCustom && g.Name == "NexonPlug");
        Assert.DoesNotContain(loaded, g => !g.IsCustom && g.Name == "Lossless Scaling");
        Assert.Contains(loaded, g => g.IsCustom && g.Name == "My Custom Scaling");
        var lol = Assert.Single(loaded, g => g.ProcessName == "League of Legends");
        Assert.Contains("LeagueClient", lol.KeepSessionAliveProcessNames);
        Assert.Contains("LeagueClientUx", lol.KeepSessionAliveProcessNames);

        // DET-01: UI computed display properties must NOT be serialized into games.json
        string savedJson = File.ReadAllText(gamesPath);
        Assert.DoesNotContain("\"PriorityDisplay\"", savedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"DiscoveryBadge\"", savedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"IsExecutableFound\"", savedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void GameDetection_LauncherKeepAlive_LobbyRejoin_LauncherExit_AndIdleTimeout()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var isolation = new TestDataIsolation("wave1-lobby-lifecycle");
        var repo = new GameProfileRepository(isolation.RootDirectory);
        using var detector = new GameDetectionEngine(repo);
        string pingExe = Path.Combine(Environment.SystemDirectory, "ping.exe");
        var profile = new GameProfile
        {
            Name = "LoL Lobby Test",
            ProcessName = "ping",
            ExecutablePath = pingExe,
            KeepSessionAliveProcessNames = ["FakeLeagueClient"]
        };
        repo.AddOrUpdateProfile(profile);

        bool companionRunning = true;
        DateTime fakeNow = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        detector.IsCompanionProcessRunningOverride = name => companionRunning && name.Equals("FakeLeagueClient", StringComparison.OrdinalIgnoreCase);
        detector.UtcNowProvider = () => fakeNow;
        detector.LobbyIdleRestoreMinutes = 30;

        int started = 0, enteredLobby = 0, rejoined = 0, timedOut = 0, exited = 0;
        detector.GameStarted += (_, _, _) => started++;
        detector.GameEnteredLobby += (_, _) => enteredLobby++;
        detector.GameRejoinedFromLobby += (_, _, _) => rejoined++;
        detector.LobbyIdleTimeoutExpired += (_, _) => timedOut++;
        detector.GameExited += (_, _) => exited++;

        using var match1 = Process.Start(new ProcessStartInfo(pingExe, "-t 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
        using var match2 = Process.Start(new ProcessStartInfo(pingExe, "-t 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
        using var match3 = Process.Start(new ProcessStartInfo(pingExe, "-t 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            // (a) Companion running alone -> no detection
            detector.RunScanTickForTesting();
            Assert.Equal(0, started);

            // (b) In-game starts -> GameStarted
            Assert.True(detector.TrackLaunchedGame(profile, Process.GetProcessById(match1.Id)));
            WaitForTick(detector, () => Volatile.Read(ref started) == 1);
            Assert.Equal(1, started);
            Assert.False(detector.IsAnySessionInLobby);

            // (c) In-game exits while companion alive -> lobby wait, GameExited deferred
            match1.Kill();
            match1.WaitForExit(5000);
            WaitForTick(detector, () => Volatile.Read(ref enteredLobby) == 1);
            Assert.Equal(1, enteredLobby);
            Assert.Equal(0, exited);
            Assert.True(detector.IsAnySessionInLobby);

            // (d) Next match launches while in lobby -> rejoin without duplicate GameStarted
            Assert.True(detector.TrackLaunchedGame(profile, Process.GetProcessById(match2.Id)));
            WaitForTick(detector, () => Volatile.Read(ref rejoined) == 1);
            Assert.Equal(1, started);
            Assert.Equal(1, rejoined);
            Assert.False(detector.IsAnySessionInLobby);

            // (e) In-game exits, then companion exits -> GameExited fires
            match2.Kill();
            match2.WaitForExit(5000);
            WaitForTick(detector, () => Volatile.Read(ref enteredLobby) == 2);
            Assert.Equal(2, enteredLobby);
            Assert.Equal(0, exited);
            companionRunning = false;
            WaitForTick(detector, () => Volatile.Read(ref exited) == 1);
            Assert.Equal(1, exited);
            Assert.False(detector.IsAnySessionInLobby);

            // (f) Idle timeout while companion stays open -> LobbyIdleTimeoutExpired + GameExited
            companionRunning = true;
            Assert.True(detector.TrackLaunchedGame(profile, Process.GetProcessById(match3.Id)));
            WaitForTick(detector, () => Volatile.Read(ref started) == 2);
            Assert.Equal(2, started);
            match3.Kill();
            match3.WaitForExit(5000);
            WaitForTick(detector, () => Volatile.Read(ref enteredLobby) == 3);
            Assert.Equal(3, enteredLobby);
            Assert.Equal(0, timedOut);

            fakeNow = fakeNow.AddMinutes(31);
            WaitForTick(detector, () => Volatile.Read(ref timedOut) == 1 && Volatile.Read(ref exited) == 2);
            Assert.Equal(1, timedOut);
            Assert.Equal(2, exited);
        }
        finally
        {
            foreach (var p in new[] { match1, match2, match3 })
                if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); }
        }
    }

    private static void WaitForTick(GameDetectionEngine detector, Func<bool> predicate, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            detector.RunScanTickForTesting();
            if (predicate()) return;
            Thread.Sleep(25);
        }
        detector.RunScanTickForTesting();
        Assert.True(predicate(), $"Timed out after {timeoutMs}ms waiting for GameDetectionEngine scan tick condition.");
    }

    [Fact]
    public async Task SafeDirectoryCleaner_TwoStageFilter_AndCleanerViewSkippedSummaryBinding()
    {
        using var isolation = new TestDataIsolation("wave1-cleaner");
        string tempRoot = Path.Combine(Path.GetTempPath(), "veloce-cleaner-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string oldCleanable = Path.Combine(tempRoot, "old_temp.tmp");
            string recentFile = Path.Combine(tempRoot, "recent_temp.tmp");
            string lockFile = Path.Combine(tempRoot, "active.lock");
            string lockedFile = Path.Combine(tempRoot, "locked_old.tmp");

            File.WriteAllText(oldCleanable, "1234567890");
            File.WriteAllText(recentFile, "12345");
            File.WriteAllText(lockFile, "1234");
            File.WriteAllText(lockedFile, "12345678");

            DateTime oldUtc = DateTime.UtcNow.AddMinutes(-5);
            File.SetLastWriteTimeUtc(oldCleanable, oldUtc);
            File.SetLastWriteTimeUtc(lockFile, oldUtc);
            File.SetLastWriteTimeUtc(lockedFile, oldUtc);

            using (new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var (bytes, files) = SafeDirectoryCleaner.ScanDirectory(tempRoot, "*", TimeSpan.FromSeconds(60), excludeLockedOnScan: true);
                Assert.Equal(1, files);
                Assert.Equal(10, bytes);

                var cleanReport = SafeDirectoryCleaner.CleanDirectory(tempRoot, "*", TimeSpan.FromSeconds(60));
                Assert.Equal(1, cleanReport.DeletedFiles);
                Assert.Equal(10, cleanReport.DeletedBytes);
                Assert.True(cleanReport.FailedFiles >= 1);
                Assert.False(File.Exists(oldCleanable));
                Assert.True(File.Exists(recentFile));
                Assert.True(File.Exists(lockFile));
                Assert.True(File.Exists(lockedFile));
            }
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // Verify CleanerView.xaml binds CleanerFreedSummary with skipped count
        await WpfTestHost.RunAsync(() =>
        {
            var loc = LocalizationManager.Instance;
            string prevLang = loc.CurrentLanguage;
            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
            var window = new MainWindow(vm);
            try
            {
                loc.CurrentLanguage = "ko-KR";
                vm.CleanerVM.FreedBytesFormatted = "12.5 MB";
                vm.CleanerVM.SkippedFilesCount = 3;
                vm.CleanerVM.CleanerStage = CleanerStage.CleanCompleted;
                Assert.Contains("12.5 MB", vm.CleanerFreedSummary);
                Assert.Contains("3", vm.CleanerFreedSummary);

                window.Show();
                vm.CurrentView = "Cleaner";
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.UpdateLayout();

                var banner = FindByAutomationId(window, "Cleaner.FreedSummary") as TextBlock;
                Assert.NotNull(banner);
                Assert.Equal(Visibility.Visible, banner!.Visibility);
                Assert.Equal(vm.CleanerFreedSummary, banner.Text);
            }
            finally
            {
                window.Close();
                loc.CurrentLanguage = prevLang;
            }
        });
    }

    [Fact]
    public async Task DuplicateManualBoost_WhileHealthyBoostActive_DoesNotTriggerRecoveryRequiredOrCreateEmptySnapshot()
    {
        Task test = Task.CompletedTask;
        await WpfTestHost.RunAsync(() => { test = VerifyDuplicateBoostBug01Async(); });
        await test.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static async Task VerifyDuplicateBoostBug01Async()
    {
        using var isolation = new TestDataIsolation("wave1-bug01");
        var snapshots = new SnapshotEngine(isolation.SnapshotsDirectory);
        var fakePowerPlan = new SessionFakeOptimizer { Id = "PowerPlan" };
        using var vm = new MainViewModel(snapshots, new BoostEngine(snapshots, [fakePowerPlan]));

        bool prevSafeMode = Veloce.App.App.IsSafeMode;
        bool prevAutoRestore = vm.Config.EnableAutoRestore;
        try
        {
            Veloce.App.App.IsSafeMode = false;
            vm.Config.EnableAutoRestore = true;
            var profile = new GameProfile { Name = "SANABI", ProcessName = "sanabi", AutoRestore = true, PowerPlanGuid = "high" };
            var session = new GameSessionRecord { ProfileId = profile.Id, DetectedAt = DateTime.UtcNow };
            using var process = Process.GetCurrentProcess();

            await vm.OnGameStartedAsync(profile, process, session);
            var first = await vm.RunSessionBoostForProfileAsync(profile);
            Assert.NotNull(first);
            Assert.True(first!.IsActive);
            Assert.Equal(OptimizationState.BoostActive, vm.CurrentState);
            int snapshotCountAfterFirst = snapshots.GetAllSnapshots().Count;

            var second = await vm.RunSessionBoostForProfileAsync(profile);
            Assert.NotNull(second);
            Assert.True(second!.BoostBlocked);
            Assert.False(second.IsActive);
            Assert.Equal(OptimizationState.BoostActive, vm.CurrentState);
            Assert.Equal(snapshotCountAfterFirst, snapshots.GetAllSnapshots().Count);

            session.EndedAt = DateTime.UtcNow;
            await vm.OnGameExitedAsync(profile, session);
            Assert.Equal("A", fakePowerPlan.CurrentValue);
            Assert.True(snapshots.GetAllSnapshots().Single(s => s.Id == first.Id).IsRestored);
        }
        finally
        {
            Veloce.App.App.IsSafeMode = prevSafeMode;
            vm.Config.EnableAutoRestore = prevAutoRestore;
        }
    }

    [Fact]
    public void CaptureDuration_Clamping_TimedOptions_HasSampleDuration_Comparison_AndViewModelLabels()
    {
        using var isolation = new TestDataIsolation("wave1-capture-duration");
        var cfg = new AppConfig { CaptureDurationSeconds = 3, LobbyIdleRestoreMinutes = -5 };
        ConfigurationManager.Save(cfg);
        Assert.Equal(10, cfg.CaptureDurationSeconds);
        Assert.Equal(0, cfg.LobbyIdleRestoreMinutes);

        cfg.CaptureDurationSeconds = 9999;
        cfg.LobbyIdleRestoreMinutes = 500;
        ConfigurationManager.Save(cfg);
        Assert.Equal(600, cfg.CaptureDurationSeconds);
        Assert.Equal(240, cfg.LobbyIdleRestoreMinutes);

        Assert.Equal(("10", TimeSpan.FromSeconds(25)), PresentMonCapture.BuildTimedOptions(1));
        Assert.Equal(("180", TimeSpan.FromSeconds(195)), PresentMonCapture.BuildTimedOptions(180));
        Assert.Equal(("600", TimeSpan.FromSeconds(615)), PresentMonCapture.BuildTimedOptions(9999));

        var start = DateTimeOffset.UnixEpoch;
        var frames10s = new[] { new FrameSample(0, 16), new FrameSample(8, 16) };
        var stats10s = FrameStatistics.Calculate(frames10s);
        var cap10s = new FrameCapture(start, "Game", null, 1, "0x1", frames10s, stats10s)
        {
            Conditions = new CaptureConditions("p1", "game.exe", 100, start.UtcDateTime, "Scene", [], CaptureDurationSeconds: 10)
        };
        var cap30sTooShort = cap10s with { Conditions = cap10s.Conditions! with { CaptureDurationSeconds = 30 } };
        var cap30sValid = cap30sTooShort with { Frames = [new FrameSample(0, 16), new FrameSample(21, 16)] };

        Assert.True(CaptureComparison.HasSampleDuration(cap10s));
        Assert.False(CaptureComparison.HasSampleDuration(cap30sTooShort));
        Assert.True(CaptureComparison.HasSampleDuration(cap30sValid));

        var mismatched = CaptureComparison.Compare(cap10s, cap30sValid);
        Assert.NotNull(mismatched);
        Assert.False(mismatched!.MatchingConditions);

        var loc = LocalizationManager.Instance;
        string prevLang = loc.CurrentLanguage;
        try
        {
            loc.CurrentLanguage = "ko-KR";
            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
            vm.SetCaptureDurationCommand.Execute("180");
            Assert.Equal(180, vm.CaptureDurationSeconds);
            Assert.True(vm.IsCaptureDuration180);
            Assert.Contains("3분", vm.QuickStartCaptureText);
            Assert.Contains("3분", vm.CaptureDescriptionText);

            vm.CaptureDurationInput = "12";
            Assert.Equal(12, vm.CaptureDurationSeconds);
            Assert.Contains("12초", vm.QuickStartCaptureText);

            vm.CaptureDurationInput = "5";
            Assert.Equal(10, vm.CaptureDurationSeconds);

            loc.CurrentLanguage = "en-US";
            Assert.Contains("10s", vm.QuickStartCaptureText);
        }
        finally
        {
            loc.CurrentLanguage = prevLang;
        }
    }

    private sealed class SessionFakeOptimizer : FakeResourceOptimizer, IOptimizer
    {
        OptimizationScope IOptimizer.Scope => OptimizationScope.Session;
    }

    private static FrameworkElement? FindByAutomationId(DependencyObject root, string automationId)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == automationId)
            return fe;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindByAutomationId(VisualTreeHelper.GetChild(root, i), automationId) is { } found)
                return found;
        }
        return null;
    }
}
