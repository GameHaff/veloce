using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.GameDetection;
using Xunit;

namespace Veloce.Tests;

public sealed class GameMonitoringTests
{
    [Fact]
    public void LegacyConfigurationKeepsAlwaysOnMonitoring()
    {
        var saved = JsonSerializer.Deserialize<AppConfig>("{\"EnableAutoBoost\":false}")!;
        Assert.Equal(GameMonitoringMode.Always, saved.MonitoringMode);
        Assert.Equal(new TimeOnly(18, 0), saved.MonitoringStart);
        Assert.True(new GameMonitoringPolicy(saved.MonitoringMode, saved.MonitoringStart, saved.MonitoringEnd)
            .AllowsDiscovery(TimeOnly.MinValue));
    }

    [Theory]
    [InlineData(9, 17, 8, false)]
    [InlineData(9, 17, 9, true)]
    [InlineData(9, 17, 17, false)]
    [InlineData(22, 6, 23, true)]
    [InlineData(22, 6, 0, true)]
    [InlineData(22, 6, 6, false)]
    [InlineData(22, 6, 14, false)]
    [InlineData(22, 22, 22, false)]
    public void DailyScheduleHasInclusiveStartAndExclusiveEnd(int start, int end, int time, bool expected)
    {
        var policy = new GameMonitoringPolicy(GameMonitoringMode.Scheduled, new(start, 0), new(end, 0));
        Assert.Equal(expected, policy.AllowsDiscovery(new(time, 0)));
        Assert.False((policy with { Mode = GameMonitoringMode.LaunchOnly }).AllowsDiscovery(new(time, 0)));
    }

    [Fact]
    public async Task LaunchMonitoringTracksOnlyTheProvidedProcessAndStopsAfterExit()
    {
        if (!OperatingSystem.IsWindows()) return;
        string directory = Path.Combine(Path.GetTempPath(), $"veloce-monitor-{Guid.NewGuid():N}");
        var repository = new GameProfileRepository(directory);
        using var detector = new GameDetectionEngine(repository);
        var ping = Path.Combine(Environment.SystemDirectory, "ping.exe");
        var profile = new GameProfile { Name = "Test game", ExecutablePath = ping, ProcessName = "ping" };
        repository.AddOrUpdateProfile(profile);
        using var testProcess = StartLoopbackPing(ping);
        using var otherProcess = StartLoopbackPing(ping);
        var entered = new TaskCompletionSource<(int Pid, string Id)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<GameSessionRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        var becameIdle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int detectedCount = 0;
        detector.GameStarted += (_, process, session) =>
        {
            Interlocked.Increment(ref detectedCount);
            entered.TrySetResult((process.Id, session.Id));
        };
        detector.GameExited += (_, session) => ended.TrySetResult(session);
        detector.MonitoringChanged += () => { if (!detector.IsMonitoring) becameIdle.TrySetResult(); };
        Process? monitorHandle = null;

        try
        {
            Assert.False(detector.IsMonitoring);
            monitorHandle = Process.GetProcessById(testProcess.Id);
            Assert.True(detector.TrackLaunchedGame(profile, monitorHandle));
            monitorHandle = null;
            var session = await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(testProcess.Id, session.Pid);
            Assert.Equal(session.Id, detector.GetActiveTarget()?.SessionId);
            Assert.Equal(session.Id, Assert.Single(detector.GetActiveSessions()).SessionId);
            Assert.Equal(testProcess.Id, detector.GetActiveTarget(session.Id)?.Process.Id);
            Assert.Null(detector.GetActiveTarget("missing-session"));

            testProcess.Kill();
            var exit = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(session.Id, exit.Id);
            Assert.NotNull(exit.EndedAt);
            await becameIdle.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(detector.GetActiveTarget());
            Assert.False(otherProcess.HasExited);
            Assert.Equal(1, Volatile.Read(ref detectedCount));
        }
        finally
        {
            monitorHandle?.Dispose();
            if (!testProcess.HasExited) testProcess.Kill();
            if (!otherProcess.HasExited) otherProcess.Kill();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MultiPidProcessGroup_TriggersSingleDetectionSaveAndExitsOnlyWhenAllProcessesEnd()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var isolation = new TestDataIsolation("multi-pid-dedup");
        var repository = new GameProfileRepository(isolation.RootDirectory);
        using var detector = new GameDetectionEngine(repository);
        string probeName = $"veloce_multipid_{Guid.NewGuid():N}"[..24];
        string probeExe = Path.Combine(isolation.RootDirectory, probeName + ".exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), probeExe);
        var profile = new GameProfile { Name = "MultiPid Test", ExecutablePath = probeExe, ProcessName = probeName };
        repository.AddOrUpdateProfile(profile);
        int savesBeforeStart = repository.SaveCount;

        using var proc1 = StartStdinBlockedProbe(probeExe);
        using var proc2 = StartStdinBlockedProbe(probeExe);
        using var proc3 = StartStdinBlockedProbe(probeExe);

        int startedCount = 0;
        int exitedCount = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var detectedLogs = 0;

        void OnLog(Veloce.Core.Logging.LogEntry entry)
        {
            if (entry.Source == "GameDetection" && entry.Message.Contains("Game detected: 'MultiPid Test'", StringComparison.Ordinal))
                Interlocked.Increment(ref detectedLogs);
        }

        Veloce.Core.Logging.Logger.LogAdded += OnLog;
        detector.GameStarted += (_, _, _) => { Interlocked.Increment(ref startedCount); started.TrySetResult(); };
        detector.GameExited += (_, _) => { Interlocked.Increment(ref exitedCount); exited.TrySetResult(); };

        try
        {
            detector.Start(1000);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(2500);

            Assert.Equal(1, Volatile.Read(ref startedCount));
            Assert.Equal(1, Volatile.Read(ref detectedLogs));
            Assert.Equal(savesBeforeStart + 1, repository.SaveCount);
            Assert.Single(detector.GetActiveSessions());
            Assert.Equal(0, Volatile.Read(ref exitedCount));

            int primaryPid = detector.GetActiveTarget()!.Value.Process.Id;
            var primaryProc = new[] { proc1, proc2, proc3 }.First(p => p.Id == primaryPid);
            primaryProc.Kill();
            primaryProc.WaitForExit(5000);

            await Task.Delay(2500);
            Assert.Equal(0, Volatile.Read(ref exitedCount));
            Assert.Equal(1, Volatile.Read(ref startedCount));
            Assert.Equal(savesBeforeStart + 1, repository.SaveCount);
            Assert.Single(detector.GetActiveSessions());
            var handedOff = detector.GetActiveTarget();
            Assert.NotNull(handedOff);
            Assert.NotEqual(primaryPid, handedOff.Value.Process.Id);
            Assert.False(handedOff.Value.Process.HasExited);

            foreach (var p in new[] { proc1, proc2, proc3 })
            {
                if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); }
            }

            await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, Volatile.Read(ref exitedCount));
            Assert.Empty(detector.GetActiveSessions());
        }
        finally
        {
            Veloce.Core.Logging.Logger.LogAdded -= OnLog;
            detector.Stop();
            foreach (var p in new[] { proc1, proc2, proc3 })
            {
                if (!p.HasExited) p.Kill();
                if (!p.HasExited) p.WaitForExit(5000);
            }
        }
    }

    [Fact]
    public void GameProfileRepository_SkipsRedundantSaves_OnUnchangedLoadMergeAndCooldownRecordPlayed()
    {
        using var isolation = new TestDataIsolation("repo-save-dedup");
        var repo = new GameProfileRepository(isolation.RootDirectory);
        Assert.Equal(1, repo.SaveCount);

        var reloaded = new GameProfileRepository(isolation.RootDirectory);
        Assert.Equal(0, reloaded.SaveCount);

        string exePath = Path.Combine(isolation.RootDirectory, "SampleGame.exe");
        File.WriteAllText(exePath, "sample");
        var profile = new GameProfile
        {
            Name = "Sample Game",
            ProcessName = "SampleGame",
            ExecutablePath = exePath,
            Launcher = "Steam",
            DiscoverySource = "AutoDiscovered"
        };

        Assert.Equal(1, reloaded.MergeProfiles([profile]));
        Assert.Equal(1, reloaded.SaveCount);

        Assert.Equal(0, reloaded.MergeProfiles([profile.Copy()]));
        Assert.Equal(1, reloaded.SaveCount);

        var added = Assert.Single(reloaded.GetAllProfiles(), p => p.ProcessName == "SampleGame");
        var t0 = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Local);
        reloaded.RecordPlayed(added.Id, t0);
        Assert.Equal(2, reloaded.SaveCount);

        reloaded.RecordPlayed(added.Id, t0.AddSeconds(30));
        Assert.Equal(2, reloaded.SaveCount);

        reloaded.RecordPlayed(added.Id, t0.AddSeconds(61));
        Assert.Equal(3, reloaded.SaveCount);
    }

    [Fact]
    public void GameProfileRepository_TransientReadError_PreservesExistingGamesJsonWithoutOverwriting()
    {
        using var isolation = new TestDataIsolation("repo-transient-io");
        var repo = new GameProfileRepository(isolation.RootDirectory);
        repo.AddOrUpdateProfile(new GameProfile
        {
            Name = "LockedCustomGame",
            ProcessName = "LockedGame",
            ExecutablePath = Path.Combine(isolation.RootDirectory, "LockedGame.exe"),
            IsCustom = true
        });

        string gamesPath = Path.Combine(isolation.RootDirectory, "games.json");
        using (new FileStream(gamesPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var lockedRepo = new GameProfileRepository(isolation.RootDirectory);
            Assert.Equal(0, lockedRepo.SaveCount);
        }

        var reloaded = new GameProfileRepository(isolation.RootDirectory);
        Assert.Equal(0, reloaded.SaveCount);
        Assert.NotNull(reloaded.FindByProcessName("LockedGame"));
        Assert.Equal("LockedCustomGame", reloaded.FindByProcessName("LockedGame")!.Name);
    }

    [Fact]
    public void ExecutableCandidate_ExcludesBackgroundLauncherHelpers()
    {
        Assert.True(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Nexon\NexonPlug\NexonPlug.exe"));
        Assert.True(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Nexon\Common\NGM.exe"));
        Assert.True(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Nexon\Common\NGM64.exe"));
        Assert.True(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Steam\bin\cef\steamwebhelper.exe"));
        Assert.True(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Game\cefprocess.exe"));
        Assert.True(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Game\GameOverlay.exe"));
        Assert.True(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Game\bootstrapper.exe"));
        Assert.False(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Nexon\Maple\MapleStory.exe"));
        Assert.False(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Riot Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe"));
        Assert.False(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Games\Pathfinder\Kingmaker.exe"));
        Assert.False(Veloce.GameDetection.Discovery.ExecutableCandidate.IsAuxiliary(@"C:\Games\Strongman\Strongman.exe"));
    }

    private static Process StartLoopbackPing(string executable) => Process.Start(new ProcessStartInfo(executable, "-t 127.0.0.1")
    {
        UseShellExecute = false,
        CreateNoWindow = true
    })!;

    private static Process StartStdinBlockedProbe(string executable) => Process.Start(new ProcessStartInfo(executable, "/d /c \"set /p _=\"")
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true
    })!;
}
