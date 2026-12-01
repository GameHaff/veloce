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

public sealed record BoostBenchmarkResult(FrameMetric Metric, BoostBenchmarkMetric AverageFps, BoostBenchmarkMetric? OnePercentLow);

public sealed class BoostBenchmark
{
    public const int CapturesPerPhase = 2;
    private readonly List<Trial> _baseline = [];
    private readonly List<Trial> _boosted = [];

    public BoostBenchmarkPhase Phase => _baseline.Count < CapturesPerPhase ? BoostBenchmarkPhase.Baseline :
        _boosted.Count < CapturesPerPhase ? BoostBenchmarkPhase.Boosted : BoostBenchmarkPhase.Complete;
    public int BaselineCount => _baseline.Count;
    public int BoostedCount => _boosted.Count;

    public BoostBenchmarkAcceptance Accept(FrameCapture capture)
    {
        var phase = Phase;
        if (phase == BoostBenchmarkPhase.Complete) return BoostBenchmarkAcceptance.Complete;
        if (capture.Conditions is not { } conditions || string.IsNullOrWhiteSpace(conditions.Scenario))
            return BoostBenchmarkAcceptance.MissingScenario;
        if (capture.Statistics is not { } stats || conditions.ChangedDuringCapture || !CaptureComparison.HasSampleDuration(capture) ||
            !double.IsFinite(stats.AverageFps) || stats.AverageFps <= 0)
            return BoostBenchmarkAcceptance.InvalidRecording;
        if ((conditions.OptimizationValues.Length > 0) != (phase == BoostBenchmarkPhase.Boosted))
            return BoostBenchmarkAcceptance.WrongBoostState;

        var identity = (capture.StartedAt, capture.ProcessId);
        if (_baseline.Concat(_boosted).Any(trial => trial.Identity == identity))
            return BoostBenchmarkAcceptance.DuplicateCapture;

        if (_baseline.FirstOrDefault() is { } first)
        {
            if (first.Metric != capture.Metric) return BoostBenchmarkAcceptance.DifferentMetric;
            var expected = first.Conditions;
            if (expected.ProfileId != conditions.ProfileId || expected.ExecutableSize != conditions.ExecutableSize ||
                expected.ExecutableModifiedUtc != conditions.ExecutableModifiedUtc ||
                !string.Equals(expected.ExecutablePath, conditions.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(expected.CollectorIdentity, conditions.CollectorIdentity, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(expected.Scenario.Trim(), conditions.Scenario.Trim(), StringComparison.OrdinalIgnoreCase))
                return BoostBenchmarkAcceptance.DifferentConditions;
        }

        var values = conditions.OptimizationValues.Order(StringComparer.Ordinal).ToArray();
        if (_boosted.FirstOrDefault() is { } firstBoosted && !firstBoosted.Conditions.OptimizationValues.SequenceEqual(values))
            return BoostBenchmarkAcceptance.DifferentBoostSettings;

        var group = phase == BoostBenchmarkPhase.Baseline ? _baseline : _boosted;
        group.Add(new(identity, capture.Metric, conditions with { OptimizationValues = values }, stats.AverageFps,
            stats.OnePercentLow is double low && double.IsFinite(low) && low > 0 ? low : null));
        return BoostBenchmarkAcceptance.Accepted;
    }

    public BoostBenchmarkResult? GetResult()
    {
        if (Phase != BoostBenchmarkPhase.Complete) return null;
        var average = new BoostBenchmarkMetric(Range(_baseline.Select(trial => trial.AverageFps)),
            Range(_boosted.Select(trial => trial.AverageFps)));
        var low = _baseline.Concat(_boosted).All(trial => trial.OnePercentLow.HasValue)
            ? new BoostBenchmarkMetric(Range(_baseline.Select(trial => trial.OnePercentLow!.Value)),
                Range(_boosted.Select(trial => trial.OnePercentLow!.Value))) : null;
        return new(_baseline[0].Metric, average, low);
    }

    private static BoostBenchmarkRange Range(IEnumerable<double> values)
    {
        var samples = values.ToArray();
        return new(samples.Average(), samples.Min(), samples.Max());
    }

    private sealed record Trial((DateTimeOffset StartedAt, int ProcessId) Identity, FrameMetric Metric,
        CaptureConditions Conditions, double AverageFps, double? OnePercentLow);
}
