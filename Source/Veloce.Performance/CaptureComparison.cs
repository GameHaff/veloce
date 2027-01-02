namespace Veloce.Performance;

public sealed record CaptureConditions(string ProfileId, string ExecutablePath, long ExecutableSize,
    DateTime ExecutableModifiedUtc, string Scenario, string[] OptimizationValues, bool ChangedDuringCapture = false,
    string? CollectorIdentity = null, string? EnvironmentIdentity = null, string? PowerPlan = null, string? OriginalPowerPlan = null,
    int CaptureDurationSeconds = 30);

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

        bool powerPlanMatched = string.Equals(first.PowerPlan, second.PowerPlan, StringComparison.OrdinalIgnoreCase) ||
            (first.PowerPlan != null && string.Equals(first.PowerPlan, second.OriginalPowerPlan, StringComparison.OrdinalIgnoreCase)) ||
            (second.PowerPlan != null && string.Equals(first.OriginalPowerPlan, second.PowerPlan, StringComparison.OrdinalIgnoreCase));
        var matched = first.ExecutableSize == second.ExecutableSize && first.ExecutableModifiedUtc == second.ExecutableModifiedUtc &&
            first.CollectorIdentity == second.CollectorIdentity && first.EnvironmentIdentity == second.EnvironmentIdentity &&
            first.CaptureDurationSeconds == second.CaptureDurationSeconds &&
            powerPlanMatched &&
            baseline.RejectedRows == 0 && candidate.RejectedRows == 0 && !first.ChangedDuringCapture && !second.ChangedDuringCapture &&
            !string.IsNullOrWhiteSpace(first.Scenario) && string.Equals(first.Scenario.Trim(), second.Scenario?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            HasSampleDuration(baseline) && HasSampleDuration(candidate);
        var firstOpts = (first.OptimizationValues ?? []).Order(StringComparer.Ordinal).ToArray();
        var secondOpts = (second.OptimizationValues ?? []).Order(StringComparer.Ordinal).ToArray();
        return new(matched, !firstOpts.SequenceEqual(secondOpts, StringComparer.Ordinal),
            after.AverageFps - before.AverageFps, after.OnePercentLow - before.OnePercentLow,
            after.PointOnePercentLow - before.PointOnePercentLow, after.P95Ms - before.P95Ms, after.P99Ms - before.P99Ms,
            Mean(candidate, s => s.CpuPercent) - Mean(baseline, s => s.CpuPercent),
            Mean(candidate, s => s.GpuPercent) - Mean(baseline, s => s.GpuPercent),
            Mean(candidate, s => s.RamUsedGb) - Mean(baseline, s => s.RamUsedGb));
    }

    internal static bool HasSampleDuration(FrameCapture capture)
    {
        if (capture.Frames is not { Length: > 1 } frames) return false;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var f in frames) { if (double.IsFinite(f.TimeSeconds)) { if (f.TimeSeconds < min) min = f.TimeSeconds; if (f.TimeSeconds > max) max = f.TimeSeconds; } }
        int targetDuration = Math.Clamp(capture.Conditions?.CaptureDurationSeconds ?? 30, 10, 600);
        double minSpanSeconds = Math.Max(5.0, targetDuration * (2.0 / 3.0));
        return double.IsFinite(min) && double.IsFinite(max) && (max - min) >= minSpanSeconds;
    }

    private static double? Mean(FrameCapture capture, Func<CaptureHardwareSample, double?> selector) => SamplesInWindow(capture).Select(selector).Average();

    internal static IEnumerable<CaptureHardwareSample> SamplesInWindow(FrameCapture capture)
    {
        if (capture.Frames is not { Length: > 0 } frames || capture.Hardware is not { Length: > 0 } hardware) return [];
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var f in frames)
        {
            if (!double.IsFinite(f.TimeSeconds)) continue;
            if (f.TimeSeconds < min) min = f.TimeSeconds;
            if (f.TimeSeconds > max) max = f.TimeSeconds;
        }
        if (!double.IsFinite(min) || !double.IsFinite(max)) return [];
        var start = capture.StartedAt.AddSeconds(min);
        var end = capture.StartedAt.AddSeconds(max);
        return hardware.Where(s => s.Time >= start && s.Time <= end);
    }
}
