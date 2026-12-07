using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.ComponentModel;

namespace Veloce.Performance;

public sealed record FrameSample(double TimeSeconds, double DisplayIntervalMs, double? GpuActiveMs = null);
[JsonConverter(typeof(JsonStringEnumConverter<FrameMetric>))]
public enum FrameMetric { Displayed, Submitted }
public sealed record FrameStatistics(int Count, double AverageFps, double? OnePercentLow, double? PointOnePercentLow,
    double P95Ms, double P99Ms, double P999Ms, double LongFrameThresholdMs, double[] LongFrameTimes)
{
    public static FrameStatistics? Calculate(IReadOnlyCollection<FrameSample> frames)
    {
        if (frames.Count == 0) return null;

        var sorted = frames.Select(frame => frame.DisplayIntervalMs).Order().ToArray();
        double Percentile(double p) => sorted[(int)Math.Ceiling(sorted.Length * p) - 1];
        double? Low(int divisor)
        {
            if (sorted.Length < divisor) return null;
            return 1000 / sorted.TakeLast((int)Math.Ceiling((double)sorted.Length / divisor)).Average();
        }

        var threshold = Math.Max(33.333, Percentile(0.5) * 2);
        return new(sorted.Length, 1000 / sorted.Average(), Low(100), Low(1000),
            Percentile(0.95), Percentile(0.99), Percentile(0.999), threshold,
            frames.Where(frame => frame.DisplayIntervalMs > threshold).Select(frame => frame.TimeSeconds).ToArray());
    }
}

public sealed record FrameCapture(DateTimeOffset StartedAt, string Game, string? SessionId, int ProcessId,
    string SwapChain, FrameSample[] Frames, FrameStatistics? Statistics)
{
    public Guid CaptureId { get; init; }
    public Guid? ExperimentId { get; init; }
    public int? TrialNumber { get; init; }
    public int RejectedRows { get; init; }
    public CaptureConditions? Conditions { get; init; }
    public CaptureHardwareSample[] Hardware { get; init; } = [];
    public FrameMetric Metric { get; init; }
    public FrameEvidence? Evidence => Metric == FrameMetric.Displayed ? FrameEvidence.Analyze(Frames, Statistics) : null;
    public CommitPressureEvidence? CommitPressure => CommitPressureEvidence.Analyze(this);
}

public sealed record CommitPressureEvidence(int LongFrameWindows, int HighCommitWindows, int TypicalWindows, int TypicalHighCommitWindows)
{
    public static CommitPressureEvidence? Analyze(FrameCapture capture)
    {
        if (capture.Statistics == null) return null;
        // Use independent 1-second windows. Several long frames in one burst count once.
        var buckets = capture.Statistics.LongFrameTimes.Select(value => (long)Math.Floor(value)).ToHashSet();
        int longCount = 0, longHigh = 0, typicalCount = 0, typicalHigh = 0;
        foreach (var group in CaptureComparison.SamplesInWindow(capture)
            .Where(sample => sample.CommitLimitGb is > 0 && sample.CommitUsedGb is >= 0)
            .GroupBy(sample => (long)Math.Floor((sample.Time - capture.StartedAt).TotalSeconds)))
        {
            var sample = group.First();
            bool high = sample.CommitUsedGb!.Value / sample.CommitLimitGb!.Value >= 0.90;
            if (buckets.Contains(group.Key)) { longCount++; if (high) longHigh++; }
            else { typicalCount++; if (high) typicalHigh++; }
        }
        if (longCount < 3 || typicalCount < 3 || (double)longHigh / longCount < 0.75 ||
            (double)longHigh / longCount - (double)typicalHigh / typicalCount < 0.5) return null;
        return new(longCount, longHigh, typicalCount, typicalHigh);
    }
}

public sealed record FrameEvidence(int PairedFrames, int LongFrames, double TypicalGpuShare, double LongFrameGpuShare)
{
    public bool GpuWorkIsCandidate => LongFrameGpuShare >= 0.75 && LongFrameGpuShare - TypicalGpuShare >= 0.2;

    public static FrameEvidence? Analyze(FrameSample[] frames, FrameStatistics? statistics)
    {
        if (statistics == null) return null;
        var samples = frames.Where(frame => frame.GpuActiveMs is > 0).ToArray();
        var typical = samples.Where(frame => frame.DisplayIntervalMs <= statistics.LongFrameThresholdMs).ToArray();
        var longer = samples.Where(frame => frame.DisplayIntervalMs > statistics.LongFrameThresholdMs).ToArray();
        if (typical.Length < 30 || longer.Length < 5) return null;

        static double MedianShare(FrameSample[] items) => items
            .Select(frame => Math.Min(1, frame.GpuActiveMs!.Value / frame.DisplayIntervalMs))
            .Order().ElementAt(items.Length / 2);
        return new(samples.Length, longer.Length, MedianShare(typical), MedianShare(longer));
    }
}

public static class PresentMonCapture
{
    private static Func<bool>? _architectureSupportedOverride;

    public static bool IsCurrentArchitectureSupported()
    {
        if (_architectureSupportedOverride != null)
            return _architectureSupportedOverride();

        return RuntimeInformation.ProcessArchitecture != Architecture.Arm64 &&
               RuntimeInformation.OSArchitecture != Architecture.Arm64;
    }

    internal static IDisposable OverrideArchitectureSupportForTesting(bool isSupported)
    {
        var previous = _architectureSupportedOverride;
        _architectureSupportedOverride = () => isSupported;
        return new ArchitectureRestoreScope(previous);
    }

    private sealed class ArchitectureRestoreScope(Func<bool>? previous) : IDisposable
    {
        public void Dispose() => _architectureSupportedOverride = previous;
    }

    public static async Task<FrameCapture> RunAsync(string executable, int pid, string game, string? sessionId,
        IProgress<FrameStatistics?>? progress = null, CancellationToken cancellationToken = default,
        TextWriter? rawOutput = null, TextWriter? diagnostics = null, Action? startingSubmissionCapture = null,
        Action<FrameMetric>? firstFrame = null, DateTime? expectedStartTime = null)
    {
        if (!IsCurrentArchitectureSupported())
            throw new PlatformNotSupportedException("PresentMon 2.6.0 x64 capture is not supported on Windows on ARM64.");

        using var target = Process.GetProcessById(pid);
        var started = target.StartTime;
        if (target.HasExited || (expectedStartTime.HasValue && started != expectedStartTime.Value))
            throw new InvalidOperationException("The selected game process is no longer running.");
        var displayed = await RunCaptureAsync(executable, pid, game, sessionId, FrameMetric.Displayed, progress,
            cancellationToken, rawOutput, diagnostics, firstFrame);
        if (displayed.Statistics != null || !IsRunning(pid, started)) return displayed;
        startingSubmissionCapture?.Invoke();
        return await RunCaptureAsync(executable, pid, game, sessionId, FrameMetric.Submitted, progress,
            cancellationToken, rawOutput, diagnostics, firstFrame);
    }

    private static bool IsRunning(int pid, DateTime started)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.StartTime == started;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    private static async Task<FrameCapture> RunCaptureAsync(string executable, int pid, string game, string? sessionId,
        FrameMetric metric, IProgress<FrameStatistics?>? progress, CancellationToken cancellationToken,
        TextWriter? rawOutput, TextWriter? diagnostics, Action<FrameMetric>? firstFrame)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var origin = Stopwatch.GetTimestamp();
        var start = DateTimeOffset.UtcNow;
        var traceName = $"Veloce-{Guid.NewGuid():N}";
        var command = CreateCommand(executable, "--process_id", pid.ToString(CultureInfo.InvariantCulture),
            "--session_name", traceName, "--v1_metrics", "--qpc_time", "--output_stdout", "--no_console_stats",
            "--no_track_input", "--timed", "30", "--terminate_after_timed",
            "--terminate_on_proc_exit");
        if (metric == FrameMetric.Submitted)
        {
            command.ArgumentList.Add("--no_track_gpu");
            command.ArgumentList.Add("--no_track_display");
        }
        if (diagnostics != null) command.ArgumentList.Add("--track_etw_status");
        using var process = Process.Start(command) ?? throw new InvalidOperationException("PresentMon did not start.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var errors = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            var result = await ReadAsync(process.StandardOutput, start, pid, game, sessionId, progress, deadline.Token,
                rawOutput, origin, metric, firstFrame).ConfigureAwait(false);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            var messages = (await errors.ConfigureAwait(false)).Trim();
            if (diagnostics != null) await diagnostics.WriteLineAsync(messages).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(messages.Length > 0
                    ? messages : $"PresentMon exited with code {process.ExitCode}.");
            return result;
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    var termInfo = new ProcessStartInfo(executable)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    termInfo.ArgumentList.Add("--session_name");
                    termInfo.ArgumentList.Add(traceName);
                    termInfo.ArgumentList.Add("--terminate_existing_session");

                    using var terminator = Process.Start(termInfo);
                    using var stopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await process.WaitForExitAsync(stopDeadline.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                    }
                    if (terminator is { HasExited: false })
                    {
                        try { terminator.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
            catch { }
        }
    }

    public static async Task<FrameCapture> ReadAsync(TextReader input, DateTimeOffset start, int pid, string game,
        string? sessionId, IProgress<FrameStatistics?>? progress = null, CancellationToken cancellationToken = default,
        TextWriter? rawOutput = null, long? qpcOrigin = null, FrameMetric metric = FrameMetric.Displayed,
        Action<FrameMetric>? firstFrame = null)
    {
        int rejectedRows = 0;
        var streams = new Dictionary<string, List<FrameSample>>();
        int pidColumn = -1, chainColumn = -1, timeColumn = -1, intervalColumn = -1, droppedColumn = -1;
        var refresh = Stopwatch.StartNew();
        int maximumIndex = -1;
        int gpuColumn = -1;
        bool usesQpc = false;
        while (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (rawOutput != null) await rawOutput.WriteLineAsync(line).ConfigureAwait(false);
            var columns = line.TrimStart('﻿').Split(',');
            if (pidColumn < 0)
            {
                pidColumn = HeaderColumn(columns, "ProcessID");
                if (pidColumn < 0) continue;
                chainColumn = HeaderColumn(columns, "SwapChainAddress");
                timeColumn = HeaderColumn(columns, "TimeInSeconds");
                if (timeColumn < 0 && qpcOrigin.HasValue)
                {
                    timeColumn = HeaderColumn(columns, "TimeInQPC");
                    usesQpc = timeColumn >= 0;
                }
                intervalColumn = HeaderColumn(columns, metric == FrameMetric.Displayed ? "MsBetweenDisplayChange" : "MsBetweenPresents");
                droppedColumn = HeaderColumn(columns, "Dropped");
                gpuColumn = HeaderColumn(columns, "msGPUActive");
                if (chainColumn < 0 || timeColumn < 0 || intervalColumn < 0 || droppedColumn < 0)
                    throw new InvalidDataException("PresentMon CSV does not contain the requested display metrics.");
                maximumIndex = new[] { pidColumn, chainColumn, timeColumn, intervalColumn, droppedColumn }.Max();
                continue;
            }

            if (columns.Length <= maximumIndex || !int.TryParse(columns[pidColumn], out var recordedPid) ||
                recordedPid != pid || columns[droppedColumn] != "0" ||
                !TryNumber(columns[timeColumn], out var time) || time < 0 ||
                !TryNumber(columns[intervalColumn], out var interval) || interval <= 0)
            {
                // Dropped frames can be valid input, but a truncated row is not.
                if (columns.Length <= maximumIndex) rejectedRows++;
                continue;
            }
            if (usesQpc) time = (time - qpcOrigin!.Value) / Stopwatch.Frequency;
            if (time < 0) continue;
            var chain = columns[chainColumn];
            if (streams.Count == 0) firstFrame?.Invoke(metric);
            if (!streams.TryGetValue(chain, out var frames))
            {
                frames = [];
                streams.Add(chain, frames);
            }
            double? gpu = gpuColumn >= 0 && gpuColumn < columns.Length &&
                TryNumber(columns[gpuColumn], out double active) && active > 0 ? active : null;
            frames.Add(new(time, interval, gpu));
            if (progress != null && refresh.ElapsedMilliseconds >= 1000)
            {
                var primary = streams.Values.MaxBy(list => list.Count)!;
                double cutoff = primary[^1].TimeSeconds - 2;
                progress.Report(FrameStatistics.Calculate(primary.Where(frame => frame.TimeSeconds >= cutoff).ToArray()));
                refresh.Restart();
            }
        }

        if (streams.Count == 0) return new FrameCapture(start, game, sessionId, pid, string.Empty, [], null) { Metric = metric };
        var selected = streams.MaxBy(entry => entry.Value.Count);
        var samples = selected.Value?.ToArray() ?? [];
        return new FrameCapture(start, game, sessionId, pid, selected.Key ?? string.Empty, samples,
            FrameStatistics.Calculate(samples)) { Metric = metric, CaptureId = Guid.NewGuid(), RejectedRows = rejectedRows };
    }

    private static int HeaderColumn(string[] columns, string name) =>
        Array.FindIndex(columns, column => string.Equals(column.Trim(), name, StringComparison.OrdinalIgnoreCase));

    private static bool TryNumber(string value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);

    private static ProcessStartInfo CreateCommand(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }
}
