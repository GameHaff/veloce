namespace Veloce.Performance;

public enum BoostBenchmarkPhase { Baseline, Boosted, Complete }

public enum BoostBenchmarkAcceptance
{
    Accepted, MissingScenario, InvalidRecording, WrongBoostState, DifferentConditions, DifferentMetric,
    DifferentBoostSettings, DuplicateCapture, Complete
}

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

    public bool PossibleRegression => PairedP99DeltaMs.Length > 0 &&
        PairedP99DeltaMs.All(delta => delta > Math.Max(0.5, Math.Abs(BaselineDriftP99Ms)));
}

public sealed class BoostBenchmark
{
    private static readonly bool[] Order = [false, false, false, true, true, false];
    public const int TotalTrials = 6;
    public Guid ExperimentId { get; } = Guid.NewGuid();
    public int CompletedTrials => _baseline.Count + _boosted.Count;
    private readonly List<Trial> _baseline = [];
    private readonly List<Trial> _boosted = [];

    public BoostBenchmarkPhase Phase => CompletedTrials == TotalTrials ? BoostBenchmarkPhase.Complete :
        Order[CompletedTrials] ? BoostBenchmarkPhase.Boosted : BoostBenchmarkPhase.Baseline;
    public int BaselineCount => _baseline.Count;
    public int BoostedCount => _boosted.Count;

    public BoostBenchmarkAcceptance Accept(FrameCapture capture)
    {
        var phase = Phase;
        if (phase == BoostBenchmarkPhase.Complete) return BoostBenchmarkAcceptance.Complete;
        if (capture.Conditions is not { } conditions || string.IsNullOrWhiteSpace(conditions.Scenario))
            return BoostBenchmarkAcceptance.MissingScenario;
        if (capture.Statistics is not { } stats || conditions.ChangedDuringCapture || capture.RejectedRows != 0 || !CaptureComparison.HasSampleDuration(capture) ||
            !double.IsFinite(stats.AverageFps) || !double.IsFinite(stats.P99Ms) || stats.AverageFps <= 0)
            return BoostBenchmarkAcceptance.InvalidRecording;
        if ((conditions.OptimizationValues.Length > 0) != (phase == BoostBenchmarkPhase.Boosted))
            return BoostBenchmarkAcceptance.WrongBoostState;

        var identity = (capture.CaptureId, capture.StartedAt, capture.ProcessId);
        if (_baseline.Concat(_boosted).Any(trial => capture.CaptureId == Guid.Empty
            ? trial.Identity == identity : trial.Identity.CaptureId == capture.CaptureId))
            return BoostBenchmarkAcceptance.DuplicateCapture;

        if (_baseline.FirstOrDefault() is { } first)
        {
            if (first.Metric != capture.Metric) return BoostBenchmarkAcceptance.DifferentMetric;
            var expected = first.Conditions;
            if (expected.ProfileId != conditions.ProfileId || expected.ExecutableSize != conditions.ExecutableSize ||
                expected.ExecutableModifiedUtc != conditions.ExecutableModifiedUtc ||
                expected.EnvironmentIdentity != conditions.EnvironmentIdentity ||
                (expected.PowerPlan != (phase == BoostBenchmarkPhase.Baseline ? conditions.PowerPlan : conditions.OriginalPowerPlan)) ||
                !string.Equals(expected.ExecutablePath, conditions.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(expected.CollectorIdentity, conditions.CollectorIdentity, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(expected.Scenario.Trim(), conditions.Scenario.Trim(), StringComparison.OrdinalIgnoreCase))
                return BoostBenchmarkAcceptance.DifferentConditions;
        }

        var values = conditions.OptimizationValues.Order(StringComparer.Ordinal).ToArray();
        if (phase == BoostBenchmarkPhase.Boosted && _boosted.FirstOrDefault() is { } firstBoosted &&
            (!firstBoosted.Conditions.OptimizationValues.SequenceEqual(values) || firstBoosted.Conditions.PowerPlan != conditions.PowerPlan))
            return BoostBenchmarkAcceptance.DifferentBoostSettings;

        var group = phase == BoostBenchmarkPhase.Baseline ? _baseline : _boosted;
        group.Add(new(identity, capture.Metric, conditions with { OptimizationValues = values }, stats.AverageFps, stats.P99Ms,
            stats.OnePercentLow is double low && double.IsFinite(low) && low > 0 ? low : null));
        return BoostBenchmarkAcceptance.Accepted;
    }

    public BoostBenchmarkResult? GetResult()
    {
        if (Phase != BoostBenchmarkPhase.Complete) return null;
        var average = new BoostBenchmarkMetric(Range(_baseline.Skip(2).Select(trial => trial.AverageFps)),
            Range(_boosted.Select(trial => trial.AverageFps)));
        var low = _baseline.Skip(2).Concat(_boosted).All(trial => trial.OnePercentLow.HasValue)
            ? new BoostBenchmarkMetric(Range(_baseline.Skip(2).Select(trial => trial.OnePercentLow!.Value)),
                Range(_boosted.Select(trial => trial.OnePercentLow!.Value))) : null;
        var aa = _baseline[1].P99 - _baseline[0].P99;
        var pairs = new[] { _boosted[0].P99 - _baseline[2].P99, _boosted[1].P99 - _baseline[3].P99 };
        return new(_baseline[0].Metric, average, low)
        {
            BaselineDriftP99Ms = aa,
            PairedP99DeltaMs = pairs
        };
    }

    private static BoostBenchmarkRange Range(IEnumerable<double> values)
    {
        var samples = values.ToArray();
        return new(samples.Average(), samples.Min(), samples.Max());
    }

    private sealed record Trial((Guid CaptureId, DateTimeOffset StartedAt, int ProcessId) Identity, FrameMetric Metric,
        CaptureConditions Conditions, double AverageFps, double P99, double? OnePercentLow);
}
