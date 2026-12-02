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

    private static Process StartLoopbackPing(string executable) => Process.Start(new ProcessStartInfo(executable, "-t 127.0.0.1")
    {
        UseShellExecute = false,
        CreateNoWindow = true
    })!;
}
