namespace Veloce.Performance;

public sealed record CaptureConditions(string ProfileId, string ExecutablePath, long ExecutableSize,
    DateTime ExecutableModifiedUtc, string Scenario, string[] OptimizationValues, bool ChangedDuringCapture = false,
    string? CollectorIdentity = null, string? EnvironmentIdentity = null, string? PowerPlan = null, string? OriginalPowerPlan = null);


public sealed record CaptureHardwareSample(DateTimeOffset Time, double? CpuPercent, double? GpuPercent,
    double? RamUsedGb, double? RamTotalGb, double? CommitUsedGb = null, double? CommitLimitGb = null, bool? OnBattery = null);

public sealed record CaptureComparison(bool MatchingConditions, bool ChangedOptimization, double AverageFpsDelta,
    double? OnePercentLowDelta, double? PointOnePercentLowDelta, double P95DeltaMs, double P99DeltaMs,
    double? CpuDelta, double? GpuDelta, double? RamDeltaGb)
{
    public static CaptureComparison? Compare(FrameCapture baseline, FrameCapture candidate)
    {
        if (baseline.Conditions is not { } first || candidate.Conditions is not { } second ||
            baseline.Statistics is not { } before || candidate.Statistics is not { } after ||
            first.ProfileId != second.ProfileId || baseline.Metric != candidate.Metric ||
            !string.Equals(first.ExecutablePath, second.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return null;

        var matched = first.ExecutableSize == second.ExecutableSize &&
            first.ExecutableModifiedUtc == second.ExecutableModifiedUtc &&
            first.CollectorIdentity == second.CollectorIdentity &&
            first.EnvironmentIdentity == second.EnvironmentIdentity &&
            (first.PowerPlan == second.PowerPlan || first.PowerPlan == second.OriginalPowerPlan ||
                first.OriginalPowerPlan == second.PowerPlan) &&
            baseline.RejectedRows == 0 && candidate.RejectedRows == 0 &&
            !first.ChangedDuringCapture && !second.ChangedDuringCapture &&
            !string.IsNullOrWhiteSpace(first.Scenario) &&
            string.Equals(first.Scenario, second.Scenario, StringComparison.OrdinalIgnoreCase) &&
            HasSampleDuration(baseline) && HasSampleDuration(candidate);
        return new(matched, !first.OptimizationValues.SequenceEqual(second.OptimizationValues, StringComparer.Ordinal),
            after.AverageFps - before.AverageFps, after.OnePercentLow - before.OnePercentLow,
            after.PointOnePercentLow - before.PointOnePercentLow, after.P95Ms - before.P95Ms,
            after.P99Ms - before.P99Ms, Mean(candidate, sample => sample.CpuPercent) - Mean(baseline, sample => sample.CpuPercent),
            Mean(candidate, sample => sample.GpuPercent) - Mean(baseline, sample => sample.GpuPercent),
            Mean(candidate, sample => sample.RamUsedGb) - Mean(baseline, sample => sample.RamUsedGb));
    }

    internal static bool HasSampleDuration(FrameCapture capture)
    {
        if (capture.Frames is not { Length: > 1 } frames) return false;
        double minTime = double.PositiveInfinity;
        double maxTime = double.NegativeInfinity;
        foreach (var frame in frames)
        {
            if (frame.TimeSeconds < minTime) minTime = frame.TimeSeconds;
            if (frame.TimeSeconds > maxTime) maxTime = frame.TimeSeconds;
        }
        return double.IsFinite(minTime) && double.IsFinite(maxTime) && (maxTime - minTime) >= 20;
    }

    private static double? Mean(FrameCapture capture, Func<CaptureHardwareSample, double?> selector) =>
        SamplesInWindow(capture).Select(selector).Average();

    internal static IEnumerable<CaptureHardwareSample> SamplesInWindow(FrameCapture capture)
    {
        if (capture.Frames is not { Length: > 0 } frames || capture.Hardware is not { Length: > 0 } hardware)
            return [];
        var minSeconds = frames.Min(frame => frame.TimeSeconds);
        var maxSeconds = frames.Max(frame => frame.TimeSeconds);
        var start = capture.StartedAt.AddSeconds(minSeconds);
        var end = capture.StartedAt.AddSeconds(maxSeconds);
        return hardware.Where(sample => sample.Time >= start && sample.Time <= end);
    }
}
