using System;
using Veloce.Performance;
using Xunit;

namespace Veloce.Tests;

public sealed class BoostBenchmarkTests
{
    [Fact]
    public void ComparesRepeatedMeasurementsAndReportsOverlappingRanges()
    {
        var benchmark = new BoostBenchmark();
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(1, 60, 40)));
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(2, 62, 43)));
        Assert.Equal(BoostBenchmarkPhase.Baseline, benchmark.Phase);
        Assert.Null(benchmark.GetResult());
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(3, 60, 40)));
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(4, 65, 42, ["boost"])));
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(5, 67, 46, ["boost"])));

        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(6, 62, 43)));
        Assert.Equal(BoostBenchmarkPhase.Complete, benchmark.Phase);
        var result = Assert.IsType<BoostBenchmarkResult>(benchmark.GetResult());
        Assert.Equal(FrameMetric.Displayed, result.Metric);
        Assert.Equal(5, result.AverageFps.Delta);
        Assert.Equal(new[] { -5.0, -5.0 }, result.PairedP99DeltaMs);
        Assert.Equal(-2, result.BaselineDriftP99Ms);
        Assert.Equal(BoostBenchmarkDirection.Higher, result.AverageFps.Direction);
        Assert.Equal(60, result.AverageFps.Baseline.Minimum);
        Assert.Equal(67, result.AverageFps.Boosted.Maximum);
        Assert.Equal(BoostBenchmarkDirection.Inconclusive, result.OnePercentLow!.Direction);
        Assert.Equal(BoostBenchmarkAcceptance.Complete, benchmark.Accept(Capture(5, 67, 48, ["boost"])));
    }

    [Fact]
    public void RejectsIncompatibleCapturesWithoutAdvancingTheComparison()
    {
        var benchmark = new BoostBenchmark();
        var first = Capture(1, 60, 42);
        var capture = Capture(2, 61, 42);
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(first));
        Assert.Equal(BoostBenchmarkAcceptance.DuplicateCapture, benchmark.Accept(first));
        Assert.Equal(BoostBenchmarkAcceptance.InvalidRecording,
            benchmark.Accept(capture with { Conditions = capture.Conditions! with { ChangedDuringCapture = true } }));
        Assert.Equal(BoostBenchmarkAcceptance.InvalidRecording,
            benchmark.Accept(capture with { Frames = [new(0, 15), new(10, 16)] }));
        Assert.Equal(BoostBenchmarkAcceptance.WrongBoostState, benchmark.Accept(Capture(2, 61, 42, ["boost"])));
        Assert.Equal(BoostBenchmarkAcceptance.DifferentMetric, benchmark.Accept(capture with { Metric = FrameMetric.Submitted }));
        Assert.Equal(BoostBenchmarkAcceptance.DifferentConditions,
            benchmark.Accept(capture with { Conditions = capture.Conditions! with { CollectorIdentity = "changed" } }));
        Assert.Equal(BoostBenchmarkAcceptance.DifferentConditions,
            benchmark.Accept(capture with { Conditions = capture.Conditions! with { Scenario = "Other track" } }));
        Assert.Equal(BoostBenchmarkAcceptance.DifferentConditions,
            benchmark.Accept(capture with { Conditions = capture.Conditions! with { ExecutableModifiedUtc = DateTime.UnixEpoch.AddMinutes(1) } }));
        Assert.Equal(BoostBenchmarkAcceptance.DifferentConditions,
            benchmark.Accept(capture with
            {
                Frames = [new(0, 20), new(120, 20)],
                Conditions = capture.Conditions! with { CaptureDurationSeconds = 150 }
            }));
        Assert.Equal(1, benchmark.BaselineCount);
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(capture));
        Assert.Equal(BoostBenchmarkAcceptance.InvalidRecording, benchmark.Accept(Capture(3, 60, 42) with { RejectedRows = 1 }));
        Assert.Equal(BoostBenchmarkAcceptance.DifferentConditions, benchmark.Accept(Capture(3, 60, 42) with
            { Conditions = capture.Conditions! with { EnvironmentIdentity = "different AC mode" } }));
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(3, 60, 42)));
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(5, 58, null, ["boost"])));
        Assert.Equal(BoostBenchmarkAcceptance.DifferentBoostSettings, benchmark.Accept(Capture(4, 56, 38, ["other"])));
        Assert.Equal(1, benchmark.BoostedCount);
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(4, 56, 38, ["boost"])));
        Assert.Equal(BoostBenchmarkAcceptance.Accepted, benchmark.Accept(Capture(6, 60, 42)));
        var result = Assert.IsType<BoostBenchmarkResult>(benchmark.GetResult());
        Assert.Equal(BoostBenchmarkDirection.Lower, result.AverageFps.Direction);
        Assert.Null(result.OnePercentLow);
    }

    private static FrameCapture Capture(int trial, double fps, double? low, string[]? changes = null) =>
        new(DateTimeOffset.UnixEpoch.AddMinutes(trial), "Example", "session", 42, "A", [new(0, 20), new(21, 20)],
            new(120, fps, low, null, 0, 100 - fps, 0, 33.33, []))
        {
            CaptureId = Guid.NewGuid(),
            Conditions = new("profile", "Game.exe", 100, DateTime.UnixEpoch, "Test track", changes ?? [],
                CollectorIdentity: "PresentMon")
        };
}
