using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Veloce.Performance;

public sealed record FrameSample(double TimeSeconds, double DisplayIntervalMs, double? GpuActiveMs = null);

public sealed class PresentMonPermissionException(int exitCode, string message) : UnauthorizedAccessException(message)
{
    public int ExitCode { get; } = exitCode;
}

[JsonConverter(typeof(JsonStringEnumConverter<FrameMetric>))]
public enum FrameMetric { Displayed, Submitted }

public sealed record FrameStatistics(int Count, double AverageFps, double? OnePercentLow, double? PointOnePercentLow,
    double P95Ms, double P99Ms, double P999Ms, double LongFrameThresholdMs, double[] LongFrameTimes)
{
    public static FrameStatistics? Calculate(IReadOnlyCollection<FrameSample> frames)
    {
        var valid = frames.Where(f => double.IsFinite(f.DisplayIntervalMs) && f.DisplayIntervalMs > 0).ToArray();
        if (valid.Length == 0) return null;
        var sorted = valid.Select(f => f.DisplayIntervalMs).Order().ToArray();
        double Percentile(double p) => sorted[(int)Math.Ceiling(sorted.Length * p) - 1];
        double? Low(int div) => sorted.Length < div ? null : 1000 / sorted.TakeLast((int)Math.Ceiling((double)sorted.Length / div)).Average();
        var threshold = Math.Max(33.333, Percentile(0.5) * 2);
        return new(sorted.Length, 1000 / sorted.Average(), Low(100), Low(1000),
            Percentile(0.95), Percentile(0.99), Percentile(0.999), threshold,
            valid.Where(f => f.DisplayIntervalMs > threshold).Select(f => f.TimeSeconds).ToArray());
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
        // Independent 1-second windows; bursts count once.
        var buckets = capture.Statistics.LongFrameTimes.Select(v => (long)Math.Floor(v)).ToHashSet();
        int longCount = 0, longHigh = 0, typicalCount = 0, typicalHigh = 0;
        foreach (var group in CaptureComparison.SamplesInWindow(capture)
            .Where(s => s.CommitLimitGb is > 0 && s.CommitUsedGb is >= 0)
            .GroupBy(s => (long)Math.Floor((s.Time - capture.StartedAt).TotalSeconds)))
        {
            var s = group.First();
            bool high = s.CommitUsedGb!.Value / s.CommitLimitGb!.Value >= 0.90;
            if (buckets.Contains(group.Key)) { longCount++; if (high) longHigh++; }
            else { typicalCount++; if (high) typicalHigh++; }
        }
        return longCount < 3 || typicalCount < 3 || (double)longHigh / longCount < 0.75 ||
               (double)longHigh / longCount - (double)typicalHigh / typicalCount < 0.5
            ? null : new(longCount, longHigh, typicalCount, typicalHigh);
    }
}

public sealed record FrameEvidence(int PairedFrames, int LongFrames, double TypicalGpuShare, double LongFrameGpuShare)
{
    public bool GpuWorkIsCandidate => LongFrameGpuShare >= 0.75 && LongFrameGpuShare - TypicalGpuShare >= 0.2;

    public static FrameEvidence? Analyze(FrameSample[] frames, FrameStatistics? statistics)
    {
        if (statistics == null) return null;
        var samples = frames.Where(f => f.GpuActiveMs is > 0).ToArray();
        var typical = samples.Where(f => f.DisplayIntervalMs <= statistics.LongFrameThresholdMs).ToArray();
        var longer = samples.Where(f => f.DisplayIntervalMs > statistics.LongFrameThresholdMs).ToArray();
        if (typical.Length < 30 || longer.Length < 5) return null;
        static double MedianShare(FrameSample[] items) => items
            .Select(f => Math.Min(1, f.GpuActiveMs!.Value / f.DisplayIntervalMs)).Order().ElementAt(items.Length / 2);
        return new(samples.Length, longer.Length, MedianShare(typical), MedianShare(longer));
    }
}

public static class PresentMonCapture
{
    public const int AccessDeniedExitCode = 6;
    public const string PerformanceLogUsersSetupCommand = "Add-LocalGroupMember -SID S-1-5-32-559 -Member $env:USERNAME";

    private static Func<bool>? _architectureSupportedOverride;

    public static bool IsCurrentArchitectureSupported() => _architectureSupportedOverride != null
        ? _architectureSupportedOverride()
        : RuntimeInformation.ProcessArchitecture != Architecture.Arm64 && RuntimeInformation.OSArchitecture != Architecture.Arm64;

    internal static bool IsPermissionDenied(int exitCode, string? stderr)
    {
        if (exitCode == AccessDeniedExitCode)
            return true;
        if (string.IsNullOrWhiteSpace(stderr))
            return false;
        return stderr.Contains("access denied", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("Performance Log Users", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("administrative privileges", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("0x80070005", StringComparison.OrdinalIgnoreCase);
    }

    internal static Exception CreateExitFailureException(int exitCode, string? stderr)
    {
        string trimmed = (stderr ?? string.Empty).Trim();
        string message = trimmed.Length > 0 ? trimmed : $"PresentMon exited with code {exitCode}.";
        return IsPermissionDenied(exitCode, trimmed)
            ? new PresentMonPermissionException(exitCode, message)
            : new InvalidOperationException(message);
    }

    internal static IDisposable OverrideArchitectureSupportForTesting(bool isSupported)
    {
        var prev = _architectureSupportedOverride;
        _architectureSupportedOverride = () => isSupported;
        return new ArchitectureRestoreScope(prev);
    }

    private sealed class ArchitectureRestoreScope(Func<bool>? previous) : IDisposable
    {
        public void Dispose() => _architectureSupportedOverride = previous;
    }

    internal static (string TimedArgument, TimeSpan Deadline) BuildTimedOptions(int durationSeconds)
    {
        int clamped = Math.Clamp(durationSeconds, 10, 600);
        return (clamped.ToString(CultureInfo.InvariantCulture), TimeSpan.FromSeconds(clamped + 15));
    }

    public static async Task<FrameCapture> RunAsync(string executable, int pid, string game, string? sessionId,
        IProgress<FrameStatistics?>? progress = null, CancellationToken cancellationToken = default,
        TextWriter? rawOutput = null, TextWriter? diagnostics = null, Action? startingSubmissionCapture = null,
        Action<FrameMetric>? firstFrame = null, DateTime? expectedStartTime = null, int durationSeconds = 30)
    {
        if (!IsCurrentArchitectureSupported())
            throw new PlatformNotSupportedException("PresentMon 2.6.0 x64 capture is not supported on Windows on ARM64.");

        using var target = Process.GetProcessById(pid);
        var started = target.StartTime;
        if (target.HasExited || (expectedStartTime.HasValue && started != expectedStartTime.Value))
            throw new InvalidOperationException("The selected game process is no longer running.");

        var displayed = await RunCaptureAsync(executable, pid, game, sessionId, FrameMetric.Displayed, progress, cancellationToken, rawOutput, diagnostics, firstFrame, durationSeconds);
        if (displayed.Statistics != null || !IsRunning(pid, started)) return displayed;
        startingSubmissionCapture?.Invoke();
        return await RunCaptureAsync(executable, pid, game, sessionId, FrameMetric.Submitted, progress, cancellationToken, rawOutput, diagnostics, firstFrame, durationSeconds);
    }

    private static bool IsRunning(int pid, DateTime started)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited && p.StartTime == started; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    private static async Task<FrameCapture> RunCaptureAsync(string executable, int pid, string game, string? sessionId,
        FrameMetric metric, IProgress<FrameStatistics?>? progress, CancellationToken cancellationToken,
        TextWriter? rawOutput, TextWriter? diagnostics, Action<FrameMetric>? firstFrame, int durationSeconds = 30)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (timedArg, timeout) = BuildTimedOptions(durationSeconds);
        var origin = Stopwatch.GetTimestamp();
        var start = DateTimeOffset.UtcNow;
        var traceName = $"Veloce-{Guid.NewGuid():N}";
        var command = CreateCommand(executable, "--process_id", pid.ToString(CultureInfo.InvariantCulture),
            "--session_name", traceName, "--v1_metrics", "--qpc_time", "--output_stdout", "--no_console_stats",
            "--no_track_input", "--timed", timedArg, "--terminate_after_timed", "--terminate_on_proc_exit");
        if (metric == FrameMetric.Submitted) { command.ArgumentList.Add("--no_track_gpu"); command.ArgumentList.Add("--no_track_display"); }
        if (diagnostics != null) command.ArgumentList.Add("--track_etw_status");

        using var process = Process.Start(command) ?? throw new InvalidOperationException("PresentMon did not start.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var errors = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            var result = await ReadAsync(process.StandardOutput, start, pid, game, sessionId, progress, deadline.Token, rawOutput, origin, metric, firstFrame).ConfigureAwait(false);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            var messages = (await errors.ConfigureAwait(false)).Trim();
            if (diagnostics != null) await diagnostics.WriteLineAsync(messages).ConfigureAwait(false);
            if (process.ExitCode != 0) throw CreateExitFailureException(process.ExitCode, messages);
            return result;
        }
        finally
        {
            _ = errors.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            try
            {
                if (!process.HasExited)
                {
                    var termInfo = CreateCommand(executable, "--session_name", traceName, "--terminate_existing_session");
                    termInfo.RedirectStandardOutput = false;
                    termInfo.RedirectStandardError = false;
                    using var terminator = Process.Start(termInfo);
                    using var stopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await process.WaitForExitAsync(stopDeadline.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } }
                    if (terminator != null)
                    {
                        try
                        {
                            if (!terminator.WaitForExit(1500) && !terminator.HasExited)
                                terminator.Kill(entireProcessTree: true);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
    }

    public static async Task<FrameCapture> ReadAsync(TextReader input, DateTimeOffset start, int pid, string game,
        string? sessionId, IProgress<FrameStatistics?>? progress = null, CancellationToken cancellationToken = default,
        TextWriter? rawOutput = null, long? qpcOrigin = null, FrameMetric metric = FrameMetric.Displayed, Action<FrameMetric>? firstFrame = null)
    {
        int rejectedRows = 0, pidCol = -1, chainCol = -1, timeCol = -1, intervalCol = -1, droppedCol = -1, maxIndex = -1, gpuCol = -1;
        var streams = new Dictionary<string, List<FrameSample>>();
        var refresh = Stopwatch.StartNew();
        bool usesQpc = false;

        while (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (rawOutput != null) await rawOutput.WriteLineAsync(line).ConfigureAwait(false);
            string cleanLine = line.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(cleanLine)) continue;
            var cols = SplitCsvLine(cleanLine);
            if (pidCol < 0)
            {
                pidCol = HeaderColumn(cols, "ProcessID");
                if (pidCol < 0) continue;
                chainCol = HeaderColumn(cols, "SwapChainAddress");
                timeCol = HeaderColumn(cols, "TimeInSeconds");
                if (timeCol < 0 && qpcOrigin.HasValue) { timeCol = HeaderColumn(cols, "TimeInQPC"); usesQpc = timeCol >= 0; }
                intervalCol = HeaderColumn(cols, metric == FrameMetric.Displayed ? "MsBetweenDisplayChange" : "MsBetweenPresents");
                droppedCol = HeaderColumn(cols, "Dropped");
                gpuCol = HeaderColumn(cols, "msGPUActive");
                if (chainCol < 0 || timeCol < 0 || intervalCol < 0 || droppedCol < 0)
                    throw new InvalidDataException("PresentMon CSV does not contain the requested display metrics.");
                maxIndex = new[] { pidCol, chainCol, timeCol, intervalCol, droppedCol }.Max();
                continue;
            }

            if (cols.Length <= maxIndex || !int.TryParse(cols[pidCol].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var recordedPid) || recordedPid != pid ||
                cols[droppedCol].Trim() != "0" || !TryNumber(cols[intervalCol], out var interval) || interval <= 0)
            {
                if (cols.Length <= maxIndex) rejectedRows++;
                continue;
            }

            double time;
            if (usesQpc)
            {
                if (!long.TryParse(cols[timeCol].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long qpc))
                {
                    rejectedRows++;
                    continue;
                }
                time = (double)(qpc - qpcOrigin!.Value) / Stopwatch.Frequency;
            }
            else if (!TryNumber(cols[timeCol], out time))
            {
                continue;
            }
            if (time < 0) continue;

            var chain = cols[chainCol];
            if (streams.Count == 0) firstFrame?.Invoke(metric);
            if (!streams.TryGetValue(chain, out var frames)) streams[chain] = frames = [];
            double? gpu = gpuCol >= 0 && gpuCol < cols.Length && TryNumber(cols[gpuCol], out double active) && active > 0 ? active : null;
            frames.Add(new(time, interval, gpu));

            if (progress != null && refresh.ElapsedMilliseconds >= 1000)
            {
                var primary = streams.Values.MaxBy(l => l.Count)!;
                double cutoff = primary[^1].TimeSeconds - 2;
                progress.Report(FrameStatistics.Calculate(primary.Where(f => f.TimeSeconds >= cutoff).ToArray()));
                refresh.Restart();
            }
        }

        if (streams.Count == 0) return new FrameCapture(start, game, sessionId, pid, string.Empty, [], null) { Metric = metric, RejectedRows = rejectedRows };
        var selected = streams.MaxBy(e => e.Value.Count);
        var samples = selected.Value?.ToArray() ?? [];
        return new FrameCapture(start, game, sessionId, pid, selected.Key ?? string.Empty, samples, FrameStatistics.Calculate(samples))
        {
            Metric = metric, CaptureId = Guid.NewGuid(), RejectedRows = rejectedRows
        };
    }

    internal static string[] SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                    else inQuotes = false;
                }
                else current.Append(c);
            }
            else
            {
                if (c == ',' ) { fields.Add(current.ToString()); current.Clear(); }
                else if (c == '"' && current.Length == 0) inQuotes = true;
                else current.Append(c);
            }
        }
        fields.Add(current.ToString());
        return [.. fields];
    }

    private static int HeaderColumn(string[] columns, string name) =>
        Array.FindIndex(columns, c => string.Equals(c.Trim(), name, StringComparison.OrdinalIgnoreCase));

    private static bool TryNumber(string value, out double result) =>
        double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);

    private static ProcessStartInfo CreateCommand(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }
}
