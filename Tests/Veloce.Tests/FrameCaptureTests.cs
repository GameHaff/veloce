using System;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Performance;
using Veloce.Hardware;
using Xunit;

namespace Veloce.Tests;

public sealed class FrameCaptureTests
{
    [WindowsHostIntegrationFact("performance")]
    public async Task CaptureReadsRealEtwFrames()
    {
        var executable = Environment.GetEnvironmentVariable("VELOCE_TEST_PRESENTER")!;
        var destination = Environment.GetEnvironmentVariable("VELOCE_TEST_FRAME_RESULT")!;
        using var target = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true
        })!;
        var rendererMessages = target.StandardOutput.ReadToEndAsync();
        try
        {
            await Task.Delay(1500);
            Assert.False(target.HasExited, $"D3D fixture exited with {(target.HasExited ? target.ExitCode : 0)}");
            using var monitor = new HardwareMonitorEngine { ForegroundGameActive = true };
            var measuredGpu = new TaskCompletionSource<HardwareTelemetryData>(TaskCreationOptions.RunContinuationsAsynchronously);
            monitor.TelemetryUpdated += data => { if (data.IsGpuSupported) measuredGpu.TrySetResult(data); };
            monitor.SetSamplingEnabled(true);
            await using var rawOutput = File.CreateText(Path.ChangeExtension(destination, ".csv"));
            await using var diagnostics = File.CreateText(Path.ChangeExtension(destination, ".log"));
            var capture = await PresentMonCapture.RunAsync(
                Environment.GetEnvironmentVariable("VELOCE_TEST_PRESENTMON")!, target.Id, "D3D11", null,
                rawOutput: rawOutput, diagnostics: diagnostics);
            await File.WriteAllTextAsync(destination,
                JsonSerializer.Serialize(capture, new JsonSerializerOptions { WriteIndented = true }));
            Assert.NotNull(capture.Statistics);
            Assert.True(capture.Frames.Length >= 20);
            var gpu = await measuredGpu.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEmpty(gpu.GpuUsageByAdapter);
            Assert.All(gpu.GpuUsageByAdapter.Values, usage => Assert.InRange(usage, 0, 100));
            await File.WriteAllTextAsync(Path.ChangeExtension(destination, ".gpu.json"),
                JsonSerializer.Serialize(gpu.GpuUsageByAdapter));
            await rawOutput.FlushAsync();
            using var rawReader = new StreamReader(new FileStream(Path.ChangeExtension(destination, ".csv"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            var csv = await rawReader.ReadToEndAsync();
            Assert.Contains(capture.Metric == FrameMetric.Displayed ? "MsBetweenDisplayChange" : "MsBetweenPresents",
                csv, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (!target.HasExited) target.Kill();
            await target.WaitForExitAsync();
            await File.WriteAllTextAsync(Path.ChangeExtension(destination, ".renderer.log"), await rendererMessages);
        }
    }

    [WindowsHostIntegrationFact("performance")]
    public async Task CaptureReadsRecordedEtwFrames()
    {
        var trace = Environment.GetEnvironmentVariable("VELOCE_TEST_ETL")!;
        var options = new ProcessStartInfo(Environment.GetEnvironmentVariable("VELOCE_TEST_PRESENTMON")!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "--etl_file", trace, "--v1_metrics", "--output_stdout", "--no_console_stats" })
            options.ArgumentList.Add(argument);
        using var process = Process.Start(options)!;
        var errors = process.StandardError.ReadToEndAsync();
        var capture = await PresentMonCapture.ReadAsync(process.StandardOutput, DateTimeOffset.UnixEpoch, 1300, "dwm.exe", null);
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await errors);
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(
            Environment.GetEnvironmentVariable("VELOCE_TEST_FRAME_RESULT")!)!, "replay-statistics.json"),
            JsonSerializer.Serialize(capture.Statistics, new JsonSerializerOptions { WriteIndented = true }));
        Assert.True(capture.Frames.Length >= 20);
    }

    [Fact]
    public async Task ChangedProcessIdentityRejectsCaptureBeforeStartingCollector()
    {
        using var target = Process.GetCurrentProcess();
        await Assert.ThrowsAsync<InvalidOperationException>(() => PresentMonCapture.RunAsync(
            "collector-must-not-run", target.Id, "Game", null, expectedStartTime: target.StartTime.AddSeconds(-1)));
    }

    [Fact]
    public async Task EachCaptureInASessionKeepsItsOwnSamplesAndRejectsOverwrite()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new FrameCaptureStore(directory);
        var session = Guid.NewGuid().ToString("N");
        var frames = new[] { new FrameSample(0, 10), new FrameSample(21, 20) };
        var first = new FrameCapture(DateTimeOffset.UnixEpoch, "Game", session, 42, "A", frames,
            FrameStatistics.Calculate(frames)) { CaptureId = Guid.NewGuid() };
        var second = first with { CaptureId = Guid.NewGuid(), StartedAt = first.StartedAt.AddMinutes(1) };
        try
        {
            await store.SaveAsync(first);
            await store.SaveAsync(second);
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(first with { Game = "Different" }));
            Assert.Equal("Game", (await store.ReadCaptureAsync(session, first.CaptureId))!.Game);
            Assert.Equal(second.StartedAt, (await store.ReadCaptureAsync(session, second.CaptureId))!.StartedAt);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task TruncatedRowIsRecordedAsAQualityIssue()
    {
        using var csv = new StringReader("ProcessID,SwapChainAddress,Dropped,TimeInSeconds,MsBetweenDisplayChange\n42,A,0,0.2,15\n42,A,0");
        var capture = await PresentMonCapture.ReadAsync(csv, DateTimeOffset.UnixEpoch, 42, "Game", null);
        Assert.Single(capture.Frames);
        Assert.Equal(1, capture.RejectedRows);
    }

    [Fact]
    public async Task CsvMeasuresDisplayedFramesFromOneProcessAndSwapChain()
    {
        using var csv = new StringReader("""
            Application,ProcessID,SwapChainAddress,Dropped,TimeInSeconds,msBetweenDisplayChange
            game.exe,42,A,0,0.02,10
            game.exe,42,A,0,0.04,20
            game.exe,9,A,0,0.05,900
            game.exe,42,A,1,0.06,500
            game.exe,42,A,0,0.08,NA
            game.exe,42,B,0,0.1,200
            game.exe,42,A,0,0.12,30
            """);
        var firstFrames = new System.Collections.Generic.List<FrameMetric>();
        var capture = await PresentMonCapture.ReadAsync(csv, DateTimeOffset.UnixEpoch, 42, "Game", "session",
            firstFrame: firstFrames.Add);
        Assert.Equal(FrameMetric.Displayed, Assert.Single(firstFrames));
        Assert.Equal("A", capture.SwapChain);
        Assert.Equal("session", capture.SessionId);
        Assert.Equal(3, capture.Frames.Length);
        Assert.NotNull(capture.Statistics);
        Assert.Equal(50, capture.Statistics.AverageFps);
        Assert.Null(capture.Statistics.OnePercentLow);
    }

    [Fact]
    public async Task NoTraceReturnsNoMeasurement()
    {
        using var csv = new StringReader(string.Empty);
        var capture = await PresentMonCapture.ReadAsync(csv, DateTimeOffset.UnixEpoch, 42, "Game", null,
            firstFrame: _ => throw new InvalidOperationException("No frame should have been reported."));
        Assert.Empty(capture.Frames);
        Assert.Null(capture.Statistics);
    }

    [Fact]
    public async Task SubmittedTimingsAreNotReportedAsDisplayTimings()
    {
        const string data = "Application,ProcessID,SwapChainAddress,Dropped,TimeInSeconds,msBetweenPresents\n" +
                            "game.exe,42,A,0,0.02,10\n";
        using var csv = new StringReader(data);
        var capture = await PresentMonCapture.ReadAsync(csv, DateTimeOffset.UnixEpoch, 42, "Game", null,
            metric: FrameMetric.Submitted);
        Assert.Equal(FrameMetric.Submitted, capture.Metric);
        Assert.Equal(100, capture.Statistics?.AverageFps);
        Assert.Null(capture.Evidence);
        await Assert.ThrowsAsync<InvalidDataException>(() => PresentMonCapture.ReadAsync(new StringReader(data),
            DateTimeOffset.UnixEpoch, 42, "Game", null));
    }

    [Fact]
    public async Task QpcCaptureAndHardwareSamplesShareAnOrigin()
    {
        var start = DateTimeOffset.UnixEpoch;
        long origin = 123456;
        using var csv = new StringReader($"""
            Application,ProcessID,SwapChainAddress,Dropped,TimeInQPC,MsBetweenDisplayChange
            game.exe,42,A,0,{origin + Stopwatch.Frequency},10
            game.exe,42,A,0,{origin + 22 * Stopwatch.Frequency},20
            """);
        var reading = await PresentMonCapture.ReadAsync(csv, start, 42, "Game", null, qpcOrigin: origin);
        Assert.Equal([1d, 22d], reading.Frames.Select(frame => frame.TimeSeconds));
        var conditions = new CaptureConditions("profile", "game.exe", 123, start.UtcDateTime, "training scene", []);
        var first = reading with
        {
            Conditions = conditions,
            Hardware = [new(start, 100, 100, 1, 16), new(start.AddSeconds(2), 40, null, 8, 16)]
        };
        var second = reading with
        {
            Conditions = conditions with { OptimizationValues = ["Power plan = Balanced"] },
            Hardware = [new(start.AddSeconds(21), 55, 95, 7, 16), new(start.AddSeconds(23), 100, 100, 1, 16)]
        };
        var comparison = CaptureComparison.Compare(first, second);
        Assert.NotNull(comparison);
        Assert.True(comparison.MatchingConditions);
        Assert.True(comparison.ChangedOptimization);
        Assert.Equal(15, comparison.CpuDelta);
        Assert.Equal(-1, comparison.RamDeltaGb);
        Assert.Null(comparison.GpuDelta);
        Assert.False(CaptureComparison.Compare(first, second with
        {
            Conditions = conditions with { Scenario = "different scene" }
        })!.MatchingConditions);
    }

    [Fact]
    public async Task SessionReportPreservesFrameEvidenceAfterTheGameEnds()
    {
        var directory = Path.Combine(Path.GetTempPath(), "veloce-frame-reports-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid().ToString("N");
        var frames = Enumerable.Range(0, 40)
            .Select(i => i < 35 ? new FrameSample(i, 12, 5) : new FrameSample(i, 55, 50)).ToArray();
        var capture = new FrameCapture(DateTimeOffset.UnixEpoch, "Game", id, 42, "A", frames,
            FrameStatistics.Calculate(frames));

        try
        {
            await new FrameCaptureStore(directory).SaveAsync(capture);
            var saved = new FrameCaptureStore(directory).ReadSummary(id);
            Assert.NotNull(saved);
            Assert.Equal(40, saved.Statistics.Count);
            Assert.True(saved.Evidence?.GpuWorkIsCandidate);
            Assert.Null(new FrameCaptureStore(directory).ReadSummary("../other-session"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LowsUseMeanOfSlowestFramesAndPercentilesUseNearestRank()
    {
        var frames = Enumerable.Range(1, 1000)
            .Select(i => new FrameSample(i / 100.0, i <= 990 ? 10 : i == 1000 ? 50 : 20)).ToArray();
        var stats = FrameStatistics.Calculate(frames)!;
        Assert.Equal(1000 / 23.0, stats.OnePercentLow!.Value, 5);
        Assert.Equal(20, stats.PointOnePercentLow);
        Assert.Equal(10, stats.P99Ms);
        Assert.Equal(20, stats.P999Ms);
        Assert.Single(stats.LongFrameTimes);
        Assert.Null(FrameStatistics.Calculate(Array.Empty<FrameSample>()));
    }
}
