using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Native;
using Veloce.Optimization.Optimizers;
using Veloce.Performance;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private CancellationTokenSource? _captureCancellation;
    private Task? _captureTask;
    private FrameCapture? _latestCapture;
    private CaptureComparison? _comparison;
    private BoostBenchmark _boostBenchmark = new();
    private string? _boostBenchmarkIssue, _presentMonPath, _captureMessage, _captureError;
    private readonly List<CaptureHardwareSample> _captureHardware = [];
    private readonly object _captureHardwareLock = new();
    private const int MaxCaptureHardwareSamples = 7200;
    private bool _collectCaptureHardware, _graphicsLoaded;
    private volatile bool _telemetryVisible;
    private SessionPerformanceSummary? _selectedSessionPerformance;
    private IReadOnlyList<DxgiAdapterInfo> _graphicsAdapters = [];
    private readonly FrameCaptureStore _frameCaptureStore = new(Veloce.Core.Storage.VeloceDataPaths.PerformanceDirectory);

    private void RecordCaptureHardwareSample(CaptureHardwareSample sample)
    {
        if (!_collectCaptureHardware) return;
        lock (_captureHardwareLock)
        {
            if (!_collectCaptureHardware) return;
            if (_captureHardware.Count >= MaxCaptureHardwareSamples)
                _captureHardware.RemoveAt(0);
            _captureHardware.Add(sample);
        }
    }

    public sealed record CaptureTarget(string SessionId, string Label);
    public IReadOnlyList<CaptureTarget> CaptureTargets { get; private set; } = [];
    public string? SelectedCaptureSessionId { get; set => SetProperty(ref field, value); }
    public string CaptureScenario { get; set => SetProperty(ref field, value); } = string.Empty;
    public FrameStatistics? FrameStatistics { get; private set { if (SetProperty(ref field, value)) Notify(nameof(FrameStatisticsDisplay), nameof(LiveFrameDisplay)); } }

    private void RefreshCaptureTargets()
    {
        if (IsCapturingFrames) return;
        var targets = _gameDetectionEngine?.GetActiveSessions().Select(g => new CaptureTarget(g.SessionId, $"{g.Profile.Name} · {(string.IsNullOrEmpty(g.Profile.ExecutablePath) ? g.Profile.ProcessName : Path.GetFileName(g.Profile.ExecutablePath))}")).ToArray() ?? [];
        if (CaptureTargets.SequenceEqual(targets)) return;
        CaptureTargets = targets; OnPropertyChanged(nameof(CaptureTargets));
        SelectedCaptureSessionId = (targets.FirstOrDefault(t => t.SessionId == SelectedCaptureSessionId) ?? targets.FirstOrDefault())?.SessionId;
    }

    public string SessionPerformanceDisplay => _selectedSessionPerformance is { } s ? string.Format(Loc[s.Metric == FrameMetric.Submitted ? "Perf_SessionSubmitted" : "Perf_Session"], s.Statistics.AverageFps, s.Statistics.Count) : string.Empty;

    public string CaptureEvidence
    {
        get
        {
            if (_latestCapture?.Statistics == null) return string.Empty;
            var res = _latestCapture.Metric == FrameMetric.Submitted ? Loc["Perf_Submitted"] :
                _latestCapture.Evidence is { GpuWorkIsCandidate: true } ev ? string.Format(Loc["Perf_GpuCandidate"], ev.LongFrames, ev.TypicalGpuShare, ev.LongFrameGpuShare) : Loc["Perf_CauseUnknown"];
            return _latestCapture.CommitPressure is { } m ? res + Environment.NewLine + string.Format(Loc["Perf_CommitPressure"], m.HighCommitWindows, m.LongFrameWindows, m.TypicalHighCommitWindows, m.TypicalWindows) : res;
        }
    }

    public string GraphicsAdaptersDisplay => _graphicsAdapters.Count == 0 ? Loc["Graphics_NoAdapter"] :
        string.Join(Environment.NewLine, _graphicsAdapters.Select(a => string.Format(Loc["Graphics_Adapter"],
            a.VendorId switch { 0x10DE => "NVIDIA", 0x1002 => "AMD", 0x8086 => "Intel", _ => Loc["Session_Unknown"] },
            a.Name, a.DedicatedVideoMemoryBytes == 0 ? Loc["Session_Unknown"] : (a.DedicatedVideoMemoryBytes / (1024d * 1024 * 1024)).ToString("F1") + " GB")));

    private async Task LoadGraphicsAdaptersAsync()
    {
        if (_graphicsLoaded) return;
        _graphicsLoaded = true;
        try { _graphicsAdapters = await Task.Run(() => DxgiAdapterInfo.Enumerate().Where(a => !a.IsSoftware).ToArray()); }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException) { AddLog(ex.Message); }
        OnPropertyChanged(nameof(GraphicsAdaptersDisplay));
    }

    public RelayCommand OpenWindowsGraphicsCommand => field ??= new RelayCommand(_ => { try { using var _p = Process.Start(new ProcessStartInfo("ms-settings:display-advancedgraphics") { UseShellExecute = true }); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { AddLog(ex.Message); } });
    public RelayCommand OpenPresentMonDownloadCommand => field ??= new RelayCommand(_ => { if (!IsPresentMonArchitectureSupported) { ShowCaptureStatus("Perf_Arm64Unsupported"); return; } try { using var _p = Process.Start(new ProcessStartInfo("https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0") { UseShellExecute = true }); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { ShowCaptureStatus("Perf_Error", ex.Message); } }, _ => IsPresentMonArchitectureSupported);
    public bool IsPresentMonArchitectureSupported => PresentMonCapture.IsCurrentArchitectureSupported();
    public bool IsPresentMonUnsupportedOnArm64 => !PresentMonCapture.IsCurrentArchitectureSupported();
    internal void SetTelemetryVisibility(bool visible) { _telemetryVisible = visible; UpdateTelemetryDemand(); }
    private void UpdateTelemetryDemand() => _hardwareEngine?.SetSamplingEnabled(IsCapturingFrames || (_telemetryVisible && CurrentView == "Dashboard"), IsCapturingFrames || DetectedGame != null ? Math.Clamp(Config.HardwareMonitoringIntervalMs, 1000, 10000) : 10000);
    private void LoadSessionPerformance(string? id) { try { _selectedSessionPerformance = id == null ? null : _frameCaptureStore.ReadSummary(id); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _selectedSessionPerformance = null; AddLog(ex.Message); } OnPropertyChanged(nameof(SessionPerformanceDisplay)); }
    public bool IsCapturingFrames => _captureCancellation != null;
    public string LiveFrameDisplay => _collectCaptureHardware && FrameStatistics is { } s ? string.Format(Loc["Perf_LiveFps"], s.AverageFps) : string.Empty;
    public bool HasFrameCapture => _latestCapture?.Frames.Length > 0;

    public PointCollection FrameTimePoints
    {
        get
        {
            var pts = new PointCollection();
            if (_latestCapture is not { Frames.Length: > 1 } capture) { pts.Freeze(); return pts; }
            var frames = capture.Frames.Where(f => double.IsFinite(f.TimeSeconds) && double.IsFinite(f.DisplayIntervalMs) && f.DisplayIntervalMs > 0).ToArray();
            if (frames.Length < 2) { pts.Freeze(); return pts; }
            double origin = frames[0].TimeSeconds;
            double duration = frames[^1].TimeSeconds - origin;
            if (!double.IsFinite(duration) || duration < 0.001) duration = 0.001;
            double max = frames.Max(f => f.DisplayIntervalMs);
            if (!double.IsFinite(max) || max <= 0) { pts.Freeze(); return pts; }
            int chunkSize = Math.Max(1, (int)Math.Ceiling(frames.Length / 300d));
            foreach (var bucket in frames.Chunk(chunkSize))
            {
                var longest = bucket.MaxBy(f => f.DisplayIntervalMs)!;
                double x = Math.Clamp(600.0 * (longest.TimeSeconds - origin) / duration, 0.0, 600.0);
                double y = Math.Clamp(132.0 * (1.0 - (longest.DisplayIntervalMs / max)), 0.0, 132.0);
                if (double.IsFinite(x) && double.IsFinite(y))
                    pts.Add(new Point(x, y));
            }
            pts.Freeze();
            return pts;
        }
    }

    public string FrameStatisticsDisplay => FrameStatistics is { } s ? string.Format(Loc["Perf_Stats"], s.AverageFps, FormatLow(s.OnePercentLow), FormatLow(s.PointOnePercentLow), s.P95Ms, s.P99Ms, s.P999Ms, s.LongFrameTimes.Length) : Loc["Perf_NoFrames"];
    public string CaptureStatus => Loc[_captureMessage ?? "Perf_Idle"] + (_captureError == null ? "" : Environment.NewLine + _captureError);
    public string CaptureComparisonText => _comparison is not { } r ? string.Empty
        : Loc[!r.MatchingConditions ? "Perf_CompareReference" : r.ChangedOptimization ? "Perf_CompareScenario" : "Perf_CompareSameBoost"] + Environment.NewLine +
          string.Format(Loc["Perf_CompareMetrics"], FormatDelta(r.AverageFpsDelta), FormatDelta(r.OnePercentLowDelta), FormatDelta(r.PointOnePercentLowDelta), FormatDelta(r.P95DeltaMs), FormatDelta(r.P99DeltaMs), FormatDelta(r.CpuDelta), FormatDelta(r.GpuDelta), FormatDelta(r.RamDeltaGb));

    public RelayCommand StartFrameCaptureCommand => field ??= new RelayCommand(async _ => await StartFrameCaptureAsync(), _ => IsPresentMonArchitectureSupported);
    public RelayCommand StopFrameCaptureCommand => field ??= new RelayCommand(async _ => { if (_captureCancellation is { } cts) { TryIgnore(cts.Cancel); return; } await RestoreExperimentPowerPlansAsync(); });
    public RelayCommand ExportFrameCaptureCommand => field ??= new RelayCommand(async _ => await ExportFrameCaptureAsync());
    public RelayCommand SaveCaptureBaselineCommand => field ??= new RelayCommand(async _ => await SaveCaptureBaselineAsync());
    public RelayCommand CaptureBenchmarkTrialCommand => field ??= new RelayCommand(async _ => await StartFrameCaptureAsync(benchmarkTrial: true), _ => !IsCapturingFrames && _boostBenchmark.Phase != BoostBenchmarkPhase.Complete && IsPresentMonArchitectureSupported);
    public RelayCommand ResetBoostBenchmarkCommand => field ??= new RelayCommand(async _ => { await RestoreExperimentPowerPlansAsync(); _boostBenchmark = new(); UpdateBoostBenchmark(); }, _ => !IsCapturingFrames && (_boostBenchmark.BaselineCount > 0 || _boostBenchmarkIssue != null));

    public string BoostBenchmarkStatus => $"{string.Format(Loc["Bench_Progress"], _boostBenchmark.CompletedTrials, BoostBenchmark.TotalTrials)}{Environment.NewLine}" +
        Loc[_boostBenchmark.Phase switch { BoostBenchmarkPhase.Baseline => "Bench_OffStep", BoostBenchmarkPhase.Boosted => "Bench_OnStep", _ => "Bench_Complete" }] + (_boostBenchmarkIssue == null ? string.Empty : Environment.NewLine + Loc[_boostBenchmarkIssue]);

    public string BoostBenchmarkResultDisplay => _boostBenchmark.GetResult() is not { } r ? string.Empty : string.Join(Environment.NewLine,
        Loc[r.Metric == FrameMetric.Submitted ? "Bench_Submission" : "Bench_Display"], FormatBenchmarkMetric(Loc["Bench_Average"], r.AverageFps),
        r.OnePercentLow is { } v ? FormatBenchmarkMetric("1% Low", v) : Loc["Bench_MissingLow"], string.Format(Loc["Experiment_Paired"], r.BaselineDriftP99Ms, r.PairedP99DeltaMs[0], r.PairedP99DeltaMs[1]),
        Loc[r.PossibleRegression ? "Experiment_Regression" : "Experiment_Inconclusive"], Loc["Bench_Limits"]);

    private string FormatBenchmarkMetric(string label, BoostBenchmarkMetric m) => string.Format(Loc["Bench_Metric"], label,
        m.Baseline.Mean, m.Baseline.Minimum, m.Baseline.Maximum, m.Boosted.Mean, m.Boosted.Minimum, m.Boosted.Maximum, FormatDelta(m.Delta),
        Loc[m.Direction switch { BoostBenchmarkDirection.Higher => "Bench_Higher", BoostBenchmarkDirection.Lower => "Bench_Lower", _ => "Bench_Unclear" }]);

    private void UpdateBoostBenchmark(string? issue = null) { _boostBenchmarkIssue = issue; Notify(nameof(BoostBenchmarkStatus), nameof(BoostBenchmarkResultDisplay)); PostToUI(CommandManager.InvalidateRequerySuggested); }
    private string FormatLow(double? fps) => fps?.ToString("F1") ?? Loc["Session_Unknown"];
    private string FormatDelta(double? v) => v?.ToString("+0.0;-0.0;0.0") ?? Loc["Session_Unknown"];

    private string[] ReadAppliedOptimization()
    {
        SnapshotRecord?[] snaps;
        lock (_sessionStateLock) snaps = _gameSessions.Values.Select(a => a.Snapshot).ToArray();
        return snaps.OfType<SnapshotRecord>().Where(s => s.IsActive).SelectMany(s => s.ChangedItems)
            .Where(i => i.AfterActualValue != null).Select(i => $"{i.Category} / {i.TargetName} = {i.AfterActualValue}").Order(StringComparer.Ordinal).ToArray();
    }

    private string[]? ReadBenchmarkOptimization(ActiveGameSession active, BoostBenchmarkPhase phase)
    {
        bool sessionOk;
        lock (_sessionStateLock)
            sessionOk = _gameSessions.Count == 1 && !active.Ended && _gameSessions.ContainsKey(active.Session.Id);
        if (_optimizationGate.CurrentCount == 0 || HasUnfinishedSessions || !sessionOk ||
            _stateMachine.CurrentState is OptimizationState.Error or OptimizationState.RecoveryRequired || _gameDetectionEngine?.ActiveSessionId != active.Session.Id)
            return null;
        var snapshots = ReadSnapshots().ToArray();
        if (snapshots.Any(s => s.RecoveryRequired || (s.IsActive && !s.IsPersisted))) return null;
        var activeSnaps = snapshots.Where(s => !s.IsPersistent && s.IsActive && s.Items.Any(i => i.NeedsRestore)).ToArray();
        if (phase == BoostBenchmarkPhase.Baseline) return !_snapshotEngine!.HasUnreadableSnapshots && activeSnaps.Length == 0 ? [] : null;
        if (activeSnaps.Length != 1 || activeSnaps[0] is not { ApplyFailed: false, RecoveryRequired: false, IsPersisted: true, IsPowerPlanExperiment: true } snap || snap.GameSession?.Id != active.Session.Id) return null;
        var changes = snap.Items.Where(i => i.NeedsRestore).ToArray();
        if (changes.Length != 1 || changes[0].Category != "PowerPlan" || changes.Any(i => i.Status != OptimizerStatus.Success || i.AfterActualValue == null)) return null;
        return changes.Select(i => $"{i.Category} / {i.TargetName}: {i.BeforeValue} → {i.AfterActualValue}").Order(StringComparer.Ordinal).ToArray();
    }

    private void ShowCaptureStatus(string key, string? error = null) { (_captureMessage, _captureError) = (key, error); OnPropertyChanged(nameof(CaptureStatus)); }
    private Task StartFrameCaptureAsync(bool benchmarkTrial = false) => _captureTask is { IsCompleted: false } || _captureCancellation != null ? Task.CompletedTask : (_captureTask = RunFrameCaptureCoreAsync(benchmarkTrial));

    private async Task RunFrameCaptureCoreAsync(bool benchmarkTrial)
    {
        if (!IsPresentMonArchitectureSupported) { ShowCaptureStatus("Perf_Arm64Unsupported"); return; }
        ActiveGameSession? active = null;
        var detectedTarget = App.IsSafeMode || SelectedCaptureSessionId is not { } selected ? null : _gameDetectionEngine?.GetActiveTarget(selected);
        bool hasActiveSession = false;
        if (detectedTarget is { } dtCheck)
            lock (_sessionStateLock) hasActiveSession = _gameSessions.TryGetValue(dtCheck.SessionId, out active);
        if (detectedTarget is not { } detected || !hasActiveSession || active == null) { ShowCaptureStatus("Perf_NoGame"); return; }
        var (profile, target, _) = detected;
        var trialPhase = _boostBenchmark.Phase;
        if (benchmarkTrial) { if (trialPhase == BoostBenchmarkPhase.Complete) return; if (string.IsNullOrWhiteSpace(CaptureScenario)) { UpdateBoostBenchmark("Bench_MissingScenario"); return; } UpdateBoostBenchmark(); }
        if (_presentMonPath == null || !File.Exists(_presentMonPath))
        {
            var dialog = new OpenFileDialog { Title = Loc["Perf_Choose"], Filter = "PresentMon (PresentMon*.exe)|PresentMon*.exe" };
            if (dialog.ShowDialog() != true) return;
            _presentMonPath = dialog.FileName;
        }

        using var cancellation = new CancellationTokenSource();
        _captureCancellation = cancellation;
        lock (_captureHardwareLock) { _captureHardware.Clear(); _collectCaptureHardware = true; }
        UpdateTelemetryDemand(); OnPropertyChanged(nameof(IsCapturingFrames)); PostToUI(CommandManager.InvalidateRequerySuggested);
        FrameStatistics = null; ShowCaptureStatus("Perf_WaitingForFrames");
        try
        {
            using var live = OpenDetectedProcess(target);
            bool stillActive;
            lock (_sessionStateLock) stillActive = _gameSessions.ContainsKey(active.Session.Id);
            if (live is not { HasExited: false } || !stillActive) { ShowCaptureStatus("Perf_NoGame"); return; }
            string? exePath = !string.IsNullOrWhiteSpace(profile.ExecutablePath) && File.Exists(profile.ExecutablePath) ? profile.ExecutablePath : TryGetProcessExecutablePath(live);
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) { ShowCaptureStatus("Perf_NoGame"); return; }
            var binary = new FileInfo(exePath);
            long optVer = Interlocked.Read(ref _optimizationOperationVersion);
            var optimization = benchmarkTrial ? ReadBenchmarkOptimization(active, trialPhase) : ReadAppliedOptimization();
            if (optimization == null) { UpdateBoostBenchmark(trialPhase == BoostBenchmarkPhase.Baseline ? "Bench_OffRequired" : "Bench_OnRequired"); ShowCaptureStatus("Perf_Idle"); return; }

            using var collector = new FileStream(_presentMonPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var collectorHash = Convert.ToHexString(await SHA256.HashDataAsync(collector, cancellation.Token));
            if (!collectorHash.Equals("B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF", StringComparison.Ordinal)) { _presentMonPath = null; ShowCaptureStatus("Experiment_Collector"); return; }

            string? environment = ReadCaptureEnvironment();
            Guid powerPlan = PowerPlanOptimizer.GetActiveSchemeGuid();
            var conditions = new CaptureConditions(profile.Id, binary.FullName, binary.Length, binary.LastWriteTimeUtc, CaptureScenario.Trim(), optimization, CollectorIdentity: collectorHash, EnvironmentIdentity: environment,
                PowerPlan: powerPlan.ToString("D"), OriginalPowerPlan: active.Snapshot is { IsActive: true, IsPowerPlanExperiment: true } tr ? tr.Items.SingleOrDefault(i => i.Category == "PowerPlan")?.BeforeValue : null);
            IProgress<string> phase = new Progress<string>(key => { if (_collectCaptureHardware && ReferenceEquals(_captureCancellation, cancellation)) ShowCaptureStatus(key); });
            var captured = await PresentMonCapture.RunAsync(_presentMonPath, live.Id, profile.Name, active.Session.Id,
                new Progress<FrameStatistics?>(stats => { if (_collectCaptureHardware && ReferenceEquals(_captureCancellation, cancellation)) FrameStatistics = stats; }),
                cancellation.Token, startingSubmissionCapture: () => phase.Report("Perf_InProgressSubmitted"),
                firstFrame: m => phase.Report(m == FrameMetric.Submitted ? "Perf_CollectingSubmitted" : "Perf_InProgress"), expectedStartTime: live.StartTime);
            CaptureHardwareSample[] capturedHardware;
            lock (_captureHardwareLock)
            {
                _collectCaptureHardware = false;
                capturedHardware = _captureHardware.Where(s => s.Time >= captured.StartedAt).ToArray();
            }

            var curOpt = benchmarkTrial ? ReadBenchmarkOptimization(active, trialPhase) : ReadAppliedOptimization();
            bool unstable = curOpt == null || !optimization.SequenceEqual(curOpt, StringComparer.Ordinal);
            if (benchmarkTrial)
            {
                binary.Refresh();
                unstable |= Interlocked.Read(ref _optimizationOperationVersion) != optVer || live.HasExited || !binary.Exists || binary.Length != conditions.ExecutableSize || binary.LastWriteTimeUtc != conditions.ExecutableModifiedUtc ||
                    environment == null || environment != ReadCaptureEnvironment() || powerPlan == Guid.Empty || powerPlan != PowerPlanOptimizer.GetActiveSchemeGuid() || (trialPhase == BoostBenchmarkPhase.Boosted && !optimization[0].EndsWith(powerPlan.ToString("D"), StringComparison.OrdinalIgnoreCase));
            }
            var capture = captured with { ExperimentId = benchmarkTrial ? _boostBenchmark.ExperimentId : null, TrialNumber = benchmarkTrial ? _boostBenchmark.CompletedTrials + 1 : null, Conditions = conditions with { ChangedDuringCapture = unstable }, Hardware = capturedHardware };
            await _frameCaptureStore.SaveAsync(capture);
            if (benchmarkTrial) { var outcome = _boostBenchmark.Accept(capture); UpdateBoostBenchmark(outcome == BoostBenchmarkAcceptance.Accepted ? null : $"Bench_{outcome}"); }
            _latestCapture = capture; _comparison = null; FrameStatistics = capture.Statistics;
            Notify(nameof(CaptureComparisonText), nameof(FrameTimePoints), nameof(HasFrameCapture), nameof(CaptureEvidence));
            RefreshSessionHistory();
            try { if (await _frameCaptureStore.ReadBaselineAsync(profile.Id) is { } baseline) { _comparison = CaptureComparison.Compare(baseline, capture); OnPropertyChanged(nameof(CaptureComparisonText)); } }
            catch (Exception ex) { Logger.Warning($"Failed to read baseline capture: {ex.Message}", "Performance"); }
            if (SessionDetails?.GameSession?.Id == capture.SessionId) LoadSessionPerformance(capture.SessionId);
            ShowCaptureStatus(capture.Statistics == null ? "Perf_NoFrames" : capture.Metric == FrameMetric.Submitted ? "Perf_CompleteSubmitted" : "Perf_Complete");
        }
        catch (OperationCanceledException) { ShowCaptureStatus(cancellation.IsCancellationRequested ? "Perf_Cancelled" : "Perf_Error"); await RestoreExperimentPowerPlansAsync(); }
        catch (Exception ex) { ShowCaptureStatus("Perf_Error", ex.Message); await RestoreExperimentPowerPlansAsync(); }
        finally
        {
            if (ReferenceEquals(_captureCancellation, cancellation)) _captureCancellation = null;
            _captureTask = null;
            lock (_captureHardwareLock) { _collectCaptureHardware = false; _captureHardware.Clear(); }
            RefreshCaptureTargets(); UpdateTelemetryDemand(); Notify(nameof(IsCapturingFrames), nameof(LiveFrameDisplay)); PostToUI(CommandManager.InvalidateRequerySuggested);
        }
    }

    internal static List<string> ReadDisplayDriverFingerprints(IEnumerable<string> subKeyNames, Func<string, (string? DeviceId, string? Version)> readSubKey) =>
        subKeyNames.Order(StringComparer.Ordinal).Select(n => { try { var (id, v) = readSubKey(n); return string.IsNullOrWhiteSpace(v) ? null : $"{n}:{id}:{v}"; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; } }).Where(x => x != null).ToList()!;

    private static string? ReadCaptureEnvironment()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var power) || power.AcLineStatus > 1) return null;
        try
        {
            using var windows = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            using var display = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (windows?.GetValue("UBR") is not int revision || display == null) return null;
            var drivers = ReadDisplayDriverFingerprints(display.GetSubKeyNames(), n => { using var d = display.OpenSubKey(n); return (d?.GetValue("MatchingDeviceId")?.ToString(), d?.GetValue("DriverVersion") as string); });
            return drivers.Count == 0 ? null : FormattableString.Invariant($"{Environment.OSVersion.Version}.{revision}|{power.AcLineStatus}|{SystemParameters.VirtualScreenWidth}x{SystemParameters.VirtualScreenHeight}|{string.Join(",", drivers)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private async Task SaveCaptureBaselineAsync()
    {
        if (IsCapturingFrames || _latestCapture is not { Statistics: not null, Conditions: not null } c) return;
        try { await _frameCaptureStore.SaveBaselineAsync(c); _comparison = null; OnPropertyChanged(nameof(CaptureComparisonText)); ShowCaptureStatus("Perf_BaselineSaved"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { ShowCaptureStatus("Perf_Error", ex.Message); }
    }

    private async Task ExportFrameCaptureAsync()
    {
        var c = _latestCapture;
        if (c?.Statistics == null) return;
        var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "Veloce-frames.json" };
        if (dialog.ShowDialog() != true) return;
        try { await using var file = File.Create(dialog.FileName); await JsonSerializer.SerializeAsync(file, c, new JsonSerializerOptions { WriteIndented = true }); }
        catch (Exception ex) { ShowErrorOrCaptureStatus(ex.Message); }
    }

    private void ShowErrorOrCaptureStatus(string message) => ShowCaptureStatus("Perf_Error", message);
    private static string? TryGetProcessExecutablePath(Process process) { try { return process.MainModule?.FileName; } catch { return null; } }
    internal async Task StopActiveCaptureForShutdownAsync(TimeSpan timeout) { try { _captureCancellation?.Cancel(); } catch { } if (_captureTask is { IsCompleted: false } task) try { await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false); } catch { } }
}
