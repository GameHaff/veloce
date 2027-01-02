namespace Veloce.Performance;

public enum BoostBenchmarkPhase { Baseline, Boosted, Complete }
public enum BoostBenchmarkAcceptance { Accepted, MissingScenario, InvalidRecording, WrongBoostState, DifferentConditions, DifferentMetric, DifferentBoostSettings, DuplicateCapture, Complete }
public enum BoostBenchmarkDirection { Inconclusive, Higher, Lower }

public sealed record BoostBenchmarkRange(double Mean, double Minimum, double Maximum);

public sealed record BoostBenchmarkMetric(BoostBenchmarkRange Baseline, BoostBenchmarkRange Boosted)
{
    public double Delta => Boosted.Mean - Baseline.Mean;
    public BoostBenchmarkDirection Direction => Boosted.Minimum > Baseline.Maximum ? BoostBenchmarkDirection.Higher :
        Boosted.Maximum < Baseline.Minimum ? BoostBenchmarkDirection.Lower : BoostBenchmarkDirection.Inconclusive;
}

public sealed record BoostBenchmarkResult(FrameMetric Metric, BoostBenchmarkMetric AverageFps, BoostBenchmarkMetric? OnePercentLow)
{
    public double BaselineDriftP99Ms { get; init; }
    public double[] PairedP99DeltaMs { get; init; } = [];
    public bool PossibleRegression => PairedP99DeltaMs.Length > 0 && PairedP99DeltaMs.All(d => d > Math.Max(0.5, Math.Abs(BaselineDriftP99Ms)));
}

public sealed class BoostBenchmark
{
    private static readonly bool[] Order = [false, false, false, true, true, false];
    public const int TotalTrials = 6;
    public Guid ExperimentId { get; } = Guid.NewGuid();
    public int CompletedTrials => _baseline.Count + _boosted.Count;
    private readonly List<Trial> _baseline = [], _boosted = [];

    public BoostBenchmarkPhase Phase => CompletedTrials == TotalTrials ? BoostBenchmarkPhase.Complete :
        Order[CompletedTrials] ? BoostBenchmarkPhase.Boosted : BoostBenchmarkPhase.Baseline;
    public int BaselineCount => _baseline.Count;
    public int BoostedCount => _boosted.Count;

    public BoostBenchmarkAcceptance Accept(FrameCapture capture)
    {
        var phase = Phase;
        if (phase == BoostBenchmarkPhase.Complete) return BoostBenchmarkAcceptance.Complete;
        if (capture.Conditions is not { } cond || string.IsNullOrWhiteSpace(cond.Scenario)) return BoostBenchmarkAcceptance.MissingScenario;
        if (capture.Statistics is not { } stats || cond.ChangedDuringCapture || capture.RejectedRows != 0 || !CaptureComparison.HasSampleDuration(capture) ||
            !double.IsFinite(stats.AverageFps) || !double.IsFinite(stats.P99Ms) || stats.AverageFps <= 0)
            return BoostBenchmarkAcceptance.InvalidRecording;
        if ((cond.OptimizationValues.Length > 0) != (phase == BoostBenchmarkPhase.Boosted)) return BoostBenchmarkAcceptance.WrongBoostState;

        var id = (capture.CaptureId, capture.StartedAt, capture.ProcessId);
        if (_baseline.Concat(_boosted).Any(t => capture.CaptureId == Guid.Empty ? t.Identity == id : t.Identity.CaptureId == capture.CaptureId))
            return BoostBenchmarkAcceptance.DuplicateCapture;

        if (_baseline.FirstOrDefault() is { } first)
        {
            if (first.Metric != capture.Metric) return BoostBenchmarkAcceptance.DifferentMetric;
            var exp = first.Conditions;
            if (exp.ProfileId != cond.ProfileId || exp.ExecutableSize != cond.ExecutableSize || exp.ExecutableModifiedUtc != cond.ExecutableModifiedUtc ||
                exp.EnvironmentIdentity != cond.EnvironmentIdentity || exp.CaptureDurationSeconds != cond.CaptureDurationSeconds ||
                (exp.PowerPlan != (phase == BoostBenchmarkPhase.Baseline ? cond.PowerPlan : cond.OriginalPowerPlan)) ||
                !string.Equals(exp.ExecutablePath, cond.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(exp.CollectorIdentity, cond.CollectorIdentity, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(exp.Scenario.Trim(), cond.Scenario.Trim(), StringComparison.OrdinalIgnoreCase))
                return BoostBenchmarkAcceptance.DifferentConditions;
        }

        var values = cond.OptimizationValues.Order(StringComparer.Ordinal).ToArray();
        if (phase == BoostBenchmarkPhase.Boosted && _boosted.FirstOrDefault() is { } firstBoosted &&
            (!firstBoosted.Conditions.OptimizationValues.SequenceEqual(values) || firstBoosted.Conditions.PowerPlan != cond.PowerPlan))
            return BoostBenchmarkAcceptance.DifferentBoostSettings;

        (phase == BoostBenchmarkPhase.Baseline ? _baseline : _boosted).Add(new(id, capture.Metric, cond with { OptimizationValues = values },
            stats.AverageFps, stats.P99Ms, stats.OnePercentLow is double low && double.IsFinite(low) && low > 0 ? low : null));
        return BoostBenchmarkAcceptance.Accepted;
    }

    public BoostBenchmarkResult? GetResult()
    {
        if (Phase != BoostBenchmarkPhase.Complete) return null;
        var avg = new BoostBenchmarkMetric(Range(_baseline.Skip(2).Select(t => t.AverageFps)), Range(_boosted.Select(t => t.AverageFps)));
        var low = _baseline.Skip(2).Concat(_boosted).All(t => t.OnePercentLow.HasValue)
            ? new BoostBenchmarkMetric(Range(_baseline.Skip(2).Select(t => t.OnePercentLow!.Value)), Range(_boosted.Select(t => t.OnePercentLow!.Value))) : null;
        return new(_baseline[0].Metric, avg, low)
        {
            BaselineDriftP99Ms = _baseline[1].P99 - _baseline[0].P99,
            PairedP99DeltaMs = [_boosted[0].P99 - _baseline[2].P99, _boosted[1].P99 - _baseline[3].P99]
        };
    }

    private static BoostBenchmarkRange Range(IEnumerable<double> values)
    {
        var s = values.ToArray();
        return new(s.Average(), s.Min(), s.Max());
    }

    private sealed record Trial((Guid CaptureId, DateTimeOffset StartedAt, int ProcessId) Identity, FrameMetric Metric,
        CaptureConditions Conditions, double AverageFps, double P99, double? OnePercentLow);
}
