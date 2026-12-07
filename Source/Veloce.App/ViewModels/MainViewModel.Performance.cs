using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Veloce.Core.Logging;
using Veloce.Optimization.Optimizers;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Models;
using Veloce.Performance;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private CancellationTokenSource? _captureCancellation;
    private Task? _captureTask;
    private FrameCapture? _latestCapture;
    private CaptureComparison? _comparison;
    private BoostBenchmark _boostBenchmark = new();
    private string? _boostBenchmarkIssue;
    private readonly List<CaptureHardwareSample> _captureHardware = [];
    private bool _collectCaptureHardware;
    private volatile bool _telemetryVisible;
    private string? _presentMonPath;
    private string? _captureMessage;
    private string? _captureError;
    private string _captureScenario = string.Empty;
    private FrameStatistics? _frameStatistics;
    private SessionPerformanceSummary? _selectedSessionPerformance;
    private IReadOnlyList<Veloce.Native.DxgiAdapterInfo> _graphicsAdapters = [];
    private bool _graphicsLoaded;
    private string? _selectedCaptureSessionId;
    public sealed record CaptureTarget(string SessionId, string Label);
    public IReadOnlyList<CaptureTarget> CaptureTargets { get; private set; } = [];
    public string? SelectedCaptureSessionId
    {
        get => _selectedCaptureSessionId;
        set => SetProperty(ref _selectedCaptureSessionId, value);
    }

    private void RefreshCaptureTargets()
    {
        if (IsCapturingFrames) return;
        var targets = _gameDetectionEngine?.GetActiveSessions()
            .Select(game => new CaptureTarget(game.SessionId,
                $"{game.Profile.Name} · {(string.IsNullOrEmpty(game.Profile.ExecutablePath)
                    ? game.Profile.ProcessName : Path.GetFileName(game.Profile.ExecutablePath))}")).ToArray() ?? [];
        if (CaptureTargets.SequenceEqual(targets)) return;
        var chosen = targets.FirstOrDefault(target => target.SessionId == SelectedCaptureSessionId) ?? targets.FirstOrDefault();
        CaptureTargets = targets;
        OnPropertyChanged(nameof(CaptureTargets));
        _selectedCaptureSessionId = chosen?.SessionId;
        OnPropertyChanged(nameof(SelectedCaptureSessionId));
    }
    private readonly FrameCaptureStore _frameCaptureStore = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce", "Performance"));

    public string SessionPerformanceDisplay => _selectedSessionPerformance is { } summary
        ? string.Format(Loc[summary.Metric == FrameMetric.Submitted ? "Perf_SessionSubmitted" : "Perf_Session"],
            summary.Statistics.AverageFps, summary.Statistics.Count)
        : string.Empty;
    public string CaptureEvidence
    {
        get
        {
            if (_latestCapture?.Statistics == null) return string.Empty;
            var result = _latestCapture.Metric == FrameMetric.Submitted ? Loc["Perf_Submitted"] : DescribeEvidence(_latestCapture.Evidence);
            if (_latestCapture.CommitPressure is { } memory)
                result += Environment.NewLine + string.Format(Loc["Perf_CommitPressure"], memory.HighCommitWindows,
                    memory.LongFrameWindows, memory.TypicalHighCommitWindows, memory.TypicalWindows);
            return result;
        }
    }
    public string CaptureScenario { get => _captureScenario; set => SetProperty(ref _captureScenario, value); }

    public string GraphicsAdaptersDisplay => _graphicsAdapters.Count == 0 ? Loc["Graphics_NoAdapter"] :
        string.Join(Environment.NewLine, _graphicsAdapters.Select(adapter => string.Format(Loc["Graphics_Adapter"],
            adapter.VendorId switch { 0x10DE => "NVIDIA", 0x1002 => "AMD", 0x8086 => "Intel", _ => Loc["Session_Unknown"] },
            adapter.Name, adapter.DedicatedVideoMemoryBytes == 0 ? Loc["Session_Unknown"] :
                (adapter.DedicatedVideoMemoryBytes / (1024d * 1024 * 1024)).ToString("F1") + " GB")));

    private async Task LoadGraphicsAdaptersAsync()
    {
        if (_graphicsLoaded) return;
        _graphicsLoaded = true;
        try
        {
            _graphicsAdapters = await Task.Run(() => Veloce.Native.DxgiAdapterInfo.Enumerate()
                .Where(adapter => !adapter.IsSoftware).ToArray());
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            AddLog(ex.Message);
        }
        OnPropertyChanged(nameof(GraphicsAdaptersDisplay));
    }

    private RelayCommand? _openWindowsGraphicsCommand;
    public RelayCommand OpenWindowsGraphicsCommand => _openWindowsGraphicsCommand ??= new RelayCommand(_ =>
    {
        try { using var settings = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:display-advancedgraphics") { UseShellExecute = true }); }
        catch (InvalidOperationException ex) { AddLog(ex.Message); }
        catch (System.ComponentModel.Win32Exception ex) { AddLog(ex.Message); }
    });

    private RelayCommand? _openPresentMonDownloadCommand;
    public RelayCommand OpenPresentMonDownloadCommand => _openPresentMonDownloadCommand ??= new RelayCommand(_ =>
    {
        if (!IsPresentMonArchitectureSupported)
        {
            ShowCaptureStatus("Perf_Arm64Unsupported");
            return;
        }
        try
        {
            using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowCaptureStatus("Perf_Error", ex.Message);
        }
    }, _ => IsPresentMonArchitectureSupported);

    public bool IsPresentMonArchitectureSupported => PresentMonCapture.IsCurrentArchitectureSupported();
    public bool IsPresentMonUnsupportedOnArm64 => !PresentMonCapture.IsCurrentArchitectureSupported();

    internal void SetTelemetryVisibility(bool visible)
    {
        _telemetryVisible = visible;
        UpdateTelemetryDemand();
    }

    private void UpdateTelemetryDemand()
    {
        var interval = Math.Clamp(Config.HardwareMonitoringIntervalMs, 1000, 10000);
        var enabled = IsCapturingFrames || (_telemetryVisible && CurrentView == "Dashboard");
        if (!IsCapturingFrames && DetectedGame == null) interval = 10000;
        _hardwareEngine?.SetSamplingEnabled(enabled, interval);
    }

    private string DescribeEvidence(FrameEvidence? evidence) =>
        evidence is { GpuWorkIsCandidate: true }
            ? string.Format(Loc["Perf_GpuCandidate"], evidence.LongFrames,
                evidence.TypicalGpuShare, evidence.LongFrameGpuShare)
            : Loc["Perf_CauseUnknown"];

    private void LoadSessionPerformance(string? id)
    {
        try { _selectedSessionPerformance = id == null ? null : _frameCaptureStore.ReadSummary(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _selectedSessionPerformance = null;
            AddLog(ex.Message);
        }
        OnPropertyChanged(nameof(SessionPerformanceDisplay));
    }

    public bool IsCapturingFrames => _captureCancellation != null;
    public string LiveFrameDisplay => _collectCaptureHardware && FrameStatistics is { } stats
        ? string.Format(Loc["Perf_LiveFps"], stats.AverageFps) : string.Empty;
    public bool HasFrameCapture => _latestCapture?.Frames.Length > 0;
    public PointCollection FrameTimePoints
    {
        get
        {
            var points = new PointCollection();
            if (_latestCapture is not { Frames.Length: > 1 } capture) return points;
            var frames = capture.Frames;
            var origin = frames[0].TimeSeconds;
            var duration = Math.Max(0.001, frames[^1].TimeSeconds - origin);
            var maximum = frames.Max(frame => frame.DisplayIntervalMs);
            if (maximum <= 0) return points;
            var bucketSize = (int)Math.Ceiling(frames.Length / 300d);
            foreach (var bucket in frames.Chunk(bucketSize))
            {
                var longest = bucket.MaxBy(frame => frame.DisplayIntervalMs)!;
                points.Add(new Point(600 * (longest.TimeSeconds - origin) / duration,
                    132 * (1 - longest.DisplayIntervalMs / maximum)));
            }
            points.Freeze();
            return points;
        }
    }
    public FrameStatistics? FrameStatistics
    {
        get => _frameStatistics;
        private set
        {
            if (SetProperty(ref _frameStatistics, value))
            {
                OnPropertyChanged(nameof(FrameStatisticsDisplay));
                OnPropertyChanged(nameof(LiveFrameDisplay));
            }
        }
    }

    public string FrameStatisticsDisplay => FrameStatistics is { } stats
        ? string.Format(Loc["Perf_Stats"], stats.AverageFps, FormatLow(stats.OnePercentLow),
            FormatLow(stats.PointOnePercentLow), stats.P95Ms, stats.P99Ms, stats.P999Ms, stats.LongFrameTimes.Length)
        : Loc["Perf_NoFrames"];

    public string CaptureStatus => Loc[_captureMessage ?? "Perf_Idle"] +
        (_captureError == null ? "" : Environment.NewLine + _captureError);
    public string CaptureComparisonText
    {
        get
        {
            if (_comparison is not { } result) return string.Empty;
            var quality = Loc[!result.MatchingConditions ? "Perf_CompareReference" : result.ChangedOptimization
                ? "Perf_CompareScenario" : "Perf_CompareSameBoost"];
            return quality + Environment.NewLine + string.Format(Loc["Perf_CompareMetrics"],
                FormatDelta(result.AverageFpsDelta), FormatDelta(result.OnePercentLowDelta),
                FormatDelta(result.PointOnePercentLowDelta), FormatDelta(result.P95DeltaMs), FormatDelta(result.P99DeltaMs),
                FormatDelta(result.CpuDelta), FormatDelta(result.GpuDelta), FormatDelta(result.RamDeltaGb));
        }
    }

    private RelayCommand? _startFrameCaptureCommand;
    public RelayCommand StartFrameCaptureCommand => _startFrameCaptureCommand ??= new RelayCommand(
        async _ => await StartFrameCaptureAsync(),
        _ => IsPresentMonArchitectureSupported);

    private RelayCommand? _stopFrameCaptureCommand;
    public RelayCommand StopFrameCaptureCommand => _stopFrameCaptureCommand ??= new RelayCommand(async _ =>
    {
        if (_captureCancellation != null)
        {
            _captureCancellation.Cancel();
            return;
        }
        await RestoreExperimentPowerPlansAsync();
    });

    private RelayCommand? _exportFrameCaptureCommand;
    public RelayCommand ExportFrameCaptureCommand => _exportFrameCaptureCommand ??= new RelayCommand(async _ => await ExportFrameCaptureAsync());

    private RelayCommand? _saveCaptureBaselineCommand;
    public RelayCommand SaveCaptureBaselineCommand => _saveCaptureBaselineCommand ??= new RelayCommand(async _ => await SaveCaptureBaselineAsync());

    private RelayCommand? _captureBenchmarkTrialCommand;
    public RelayCommand CaptureBenchmarkTrialCommand => _captureBenchmarkTrialCommand ??= new RelayCommand(async _ => await StartFrameCaptureAsync(benchmarkTrial: true),
        _ => !IsCapturingFrames && _boostBenchmark.Phase != BoostBenchmarkPhase.Complete && IsPresentMonArchitectureSupported);

    private RelayCommand? _resetBoostBenchmarkCommand;
    public RelayCommand ResetBoostBenchmarkCommand => _resetBoostBenchmarkCommand ??= new RelayCommand(async _ =>
    {
        await RestoreExperimentPowerPlansAsync();
        _boostBenchmark = new();
        UpdateBoostBenchmark();
    }, _ => !IsCapturingFrames && (_boostBenchmark.BaselineCount > 0 || _boostBenchmarkIssue != null));

    public string BoostBenchmarkStatus
    {
        get
        {
            var progress = string.Format(Loc["Bench_Progress"], _boostBenchmark.CompletedTrials, BoostBenchmark.TotalTrials);
            var step = Loc[_boostBenchmark.Phase switch
            {
                BoostBenchmarkPhase.Baseline => "Bench_OffStep",
                BoostBenchmarkPhase.Boosted => "Bench_OnStep",
                _ => "Bench_Complete"
            }];
            return $"{progress}{Environment.NewLine}{step}" + (_boostBenchmarkIssue == null
                ? string.Empty : Environment.NewLine + Loc[_boostBenchmarkIssue]);
        }
    }

    public string BoostBenchmarkResultDisplay
    {
        get
        {
            if (_boostBenchmark.GetResult() is not { } result) return string.Empty;
            var metric = Loc[result.Metric == FrameMetric.Submitted ? "Bench_Submission" : "Bench_Display"];
            var average = FormatBenchmarkMetric(Loc["Bench_Average"], result.AverageFps);
            var low = result.OnePercentLow is { } value
                ? FormatBenchmarkMetric("1% Low", value) : Loc["Bench_MissingLow"];
            return string.Join(Environment.NewLine, metric, average, low,
                string.Format(Loc["Experiment_Paired"], result.BaselineDriftP99Ms,
                    result.PairedP99DeltaMs[0], result.PairedP99DeltaMs[1]),
                Loc[result.PossibleRegression ? "Experiment_Regression" : "Experiment_Inconclusive"], Loc["Bench_Limits"]);
        }
    }

    private string FormatBenchmarkMetric(string label, BoostBenchmarkMetric metric) =>
        string.Format(Loc["Bench_Metric"], label, metric.Baseline.Mean, metric.Baseline.Minimum, metric.Baseline.Maximum,
            metric.Boosted.Mean, metric.Boosted.Minimum, metric.Boosted.Maximum, FormatDelta(metric.Delta),
            Loc[metric.Direction switch
            {
                BoostBenchmarkDirection.Higher => "Bench_Higher",
                BoostBenchmarkDirection.Lower => "Bench_Lower",
                _ => "Bench_Unclear"
            }]);

    private void UpdateBoostBenchmark(string? issue = null)
    {
        _boostBenchmarkIssue = issue;
        OnPropertyChanged(nameof(BoostBenchmarkStatus));
        OnPropertyChanged(nameof(BoostBenchmarkResultDisplay));
        CommandManager.InvalidateRequerySuggested();
    }

    private string FormatLow(double? fps) => fps?.ToString("F1") ?? Loc["Session_Unknown"];
    private string FormatDelta(double? value) => value?.ToString("+0.0;-0.0;0.0") ?? Loc["Session_Unknown"];

    private string[] ReadAppliedOptimization() => _gameSessions.Values.Select(active => active.Snapshot)
        .OfType<Veloce.Core.Models.SnapshotRecord>().Where(snapshot => snapshot.IsActive)
        .SelectMany(snapshot => snapshot.ChangedItems).Where(item => item.AfterActualValue != null)
        .Select(item => $"{item.Category} / {item.TargetName} = {item.AfterActualValue}")
        .Order(StringComparer.Ordinal).ToArray();

    private string[]? ReadBenchmarkOptimization(ActiveGameSession active, BoostBenchmarkPhase phase)
    {
        if (_optimizationGate.CurrentCount == 0 || HasUnfinishedSessions || _gameSessions.Count != 1 || active.Ended ||
            _stateMachine.CurrentState is OptimizationState.Error or OptimizationState.RecoveryRequired ||
            !_gameSessions.ContainsKey(active.Session.Id) || _gameDetectionEngine?.ActiveSessionId != active.Session.Id)
            return null;
        var snapshots = ReadSnapshots().ToArray();
        if (snapshots.Any(snapshot => snapshot.RecoveryRequired || (snapshot.IsActive && !snapshot.IsPersisted))) return null;
        var activeSnapshots = snapshots.Where(snapshot => snapshot.IsActive && snapshot.Items.Any(item => item.NeedsRestore)).ToArray();
        if (phase == BoostBenchmarkPhase.Baseline)
            return !_snapshotEngine!.HasUnreadableSnapshots && activeSnapshots.Length == 0 ? [] : null;
        if (activeSnapshots.Length != 1 || activeSnapshots[0] is not { ApplyFailed: false, RecoveryRequired: false, IsPersisted: true, IsPowerPlanExperiment: true } snapshot ||
            snapshot.GameSession?.Id != active.Session.Id)
            return null;
        var changes = snapshot.Items.Where(item => item.NeedsRestore).ToArray();
        if (changes.Length != 1 || changes[0].Category != "PowerPlan" || changes.Any(item => item.Status != OptimizerStatus.Success || item.AfterActualValue == null)) return null;
        return changes.Select(item => $"{item.Category} / {item.TargetName}: {item.BeforeValue} → {item.AfterActualValue}")
            .Order(StringComparer.Ordinal).ToArray();
    }

    private void ShowCaptureStatus(string key, string? error = null)
    {
        _captureMessage = key;
        _captureError = error;
        OnPropertyChanged(nameof(CaptureStatus));
    }

    private Task StartFrameCaptureAsync(bool benchmarkTrial = false)
    {
        if (!IsPresentMonArchitectureSupported)
        {
            ShowCaptureStatus("Perf_Arm64Unsupported");
            return Task.CompletedTask;
        }
        if (_captureTask is { IsCompleted: false } || _captureCancellation != null) return Task.CompletedTask;
        var task = RunFrameCaptureCoreAsync(benchmarkTrial);
        _captureTask = task;
        return task;
    }

    private async Task RunFrameCaptureCoreAsync(bool benchmarkTrial)
    {
        if (!IsPresentMonArchitectureSupported)
        {
            ShowCaptureStatus("Perf_Arm64Unsupported");
            return;
        }
        if (App.IsSafeMode || SelectedCaptureSessionId is not { } selected ||
            _gameDetectionEngine?.GetActiveTarget(selected) is not { } detected ||
            !_gameSessions.TryGetValue(detected.SessionId, out var active))
        {
            ShowCaptureStatus("Perf_NoGame");
            return;
        }
        var (profile, target, _) = detected;

        var trialPhase = _boostBenchmark.Phase;
        if (benchmarkTrial)
        {
            if (trialPhase == BoostBenchmarkPhase.Complete) return;
            if (string.IsNullOrWhiteSpace(CaptureScenario))
            {
                UpdateBoostBenchmark("Bench_MissingScenario");
                return;
            }
            UpdateBoostBenchmark();
        }

        if (_presentMonPath == null || !File.Exists(_presentMonPath))
        {
            var dialog = new OpenFileDialog
            {
                Title = Loc["Perf_Choose"],
                Filter = "PresentMon (PresentMon*.exe)|PresentMon*.exe"
            };
            if (dialog.ShowDialog() != true) return;
            _presentMonPath = dialog.FileName;
        }

        using var cancellation = new CancellationTokenSource();
        _captureCancellation = cancellation;
        _captureHardware.Clear();
        _collectCaptureHardware = true;
        UpdateTelemetryDemand();
        OnPropertyChanged(nameof(IsCapturingFrames));
        CommandManager.InvalidateRequerySuggested();
        FrameStatistics = null;
        ShowCaptureStatus("Perf_WaitingForFrames");
        try
        {
            using var live = OpenDetectedProcess(target);
            if (live is not { HasExited: false } || !_gameSessions.ContainsKey(active.Session.Id))
            {
                ShowCaptureStatus("Perf_NoGame");
                return;
            }
            string? executablePath = !string.IsNullOrWhiteSpace(profile.ExecutablePath) && File.Exists(profile.ExecutablePath)
                ? profile.ExecutablePath
                : TryGetProcessExecutablePath(live);
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            {
                ShowCaptureStatus("Perf_NoGame");
                return;
            }
            var binary = new FileInfo(executablePath);
            long optimizationVersion = Interlocked.Read(ref _optimizationOperationVersion);
            var optimization = benchmarkTrial ? ReadBenchmarkOptimization(active, trialPhase) : ReadAppliedOptimization();
            if (optimization == null)
            {
                UpdateBoostBenchmark(trialPhase == BoostBenchmarkPhase.Baseline ? "Bench_OffRequired" : "Bench_OnRequired");
                ShowCaptureStatus("Perf_Idle");
                return;
            }
            // Hold a read handle to prevent changing or replacing the selected collector during execution.
            using var collector = new FileStream(_presentMonPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var collectorHash = Convert.ToHexString(await SHA256.HashDataAsync(collector, cancellation.Token));
            if (!string.Equals(collectorHash, "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF", StringComparison.Ordinal))
            {
                _presentMonPath = null;
                ShowCaptureStatus("Experiment_Collector");
                return;
            }
            string? environment = ReadCaptureEnvironment();
            Guid powerPlan = PowerPlanOptimizer.GetActiveSchemeGuid();
            var conditions = new CaptureConditions(profile.Id, binary.FullName, binary.Length, binary.LastWriteTimeUtc,
                CaptureScenario.Trim(), optimization, CollectorIdentity: collectorHash, EnvironmentIdentity: environment, PowerPlan: powerPlan.ToString("D"),
                OriginalPowerPlan: active.Snapshot is { IsActive: true, IsPowerPlanExperiment: true } trial
                    ? trial.Items.SingleOrDefault(item => item.Category == "PowerPlan")?.BeforeValue : null);
            IProgress<string> phase = new Progress<string>(key =>
            {
                if (_collectCaptureHardware && ReferenceEquals(_captureCancellation, cancellation))
                    ShowCaptureStatus(key);
            });
            var captured = await PresentMonCapture.RunAsync(_presentMonPath, live.Id, profile.Name, active.Session.Id,
                new Progress<FrameStatistics?>(statistics =>
                {
                    if (_collectCaptureHardware && ReferenceEquals(_captureCancellation, cancellation))
                        FrameStatistics = statistics;
                }), cancellation.Token,
                startingSubmissionCapture: () => phase.Report("Perf_InProgressSubmitted"),
                firstFrame: metric => phase.Report(
                    metric == FrameMetric.Submitted ? "Perf_CollectingSubmitted" : "Perf_InProgress"),
                expectedStartTime: live.StartTime);
            _collectCaptureHardware = false;
            var currentOptimization = benchmarkTrial
                ? ReadBenchmarkOptimization(active, trialPhase) : ReadAppliedOptimization();
            bool unstable = currentOptimization == null || !optimization.SequenceEqual(currentOptimization, StringComparer.Ordinal);
            if (benchmarkTrial)
            {
                binary.Refresh();
                unstable |= Interlocked.Read(ref _optimizationOperationVersion) != optimizationVersion || live.HasExited ||
                    !binary.Exists || binary.Length != conditions.ExecutableSize || binary.LastWriteTimeUtc != conditions.ExecutableModifiedUtc ||
                    environment == null || environment != ReadCaptureEnvironment() ||
                    powerPlan == Guid.Empty || powerPlan != PowerPlanOptimizer.GetActiveSchemeGuid() ||
                    (trialPhase == BoostBenchmarkPhase.Boosted && !optimization[0].EndsWith(powerPlan.ToString("D"), StringComparison.OrdinalIgnoreCase));
            }
            var capture = captured with
            {
                ExperimentId = benchmarkTrial ? _boostBenchmark.ExperimentId : null,
                TrialNumber = benchmarkTrial ? _boostBenchmark.CompletedTrials + 1 : null,
                Conditions = conditions with { ChangedDuringCapture = unstable },
                Hardware = _captureHardware.Where(sample => sample.Time >= captured.StartedAt).ToArray()
            };
            await _frameCaptureStore.SaveAsync(capture);
            if (benchmarkTrial)
            {
                var outcome = _boostBenchmark.Accept(capture);
                UpdateBoostBenchmark(outcome == BoostBenchmarkAcceptance.Accepted ? null : $"Bench_{outcome}");
            }
            _latestCapture = capture;
            _comparison = null;
            FrameStatistics = capture.Statistics;
            OnPropertyChanged(nameof(CaptureComparisonText));
            OnPropertyChanged(nameof(FrameTimePoints));
            OnPropertyChanged(nameof(HasFrameCapture));
            OnPropertyChanged(nameof(CaptureEvidence));
            RefreshSessionHistory();
            try
            {
                if (await _frameCaptureStore.ReadBaselineAsync(profile.Id) is { } baseline)
                {
                    _comparison = Veloce.Performance.CaptureComparison.Compare(baseline, capture);
                    OnPropertyChanged(nameof(CaptureComparisonText));
                }
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to read baseline capture: {ex.Message}", "Performance");
            }
            if (SessionDetails?.GameSession?.Id == capture.SessionId) LoadSessionPerformance(capture.SessionId);
            ShowCaptureStatus(capture.Statistics == null ? "Perf_NoFrames" :
                capture.Metric == FrameMetric.Submitted ? "Perf_CompleteSubmitted" : "Perf_Complete");
        }
        catch (OperationCanceledException)
        {
            ShowCaptureStatus(cancellation.IsCancellationRequested ? "Perf_Cancelled" : "Perf_Error");
            await RestoreExperimentPowerPlansAsync();
        }
        catch (Exception ex)
        {
            ShowCaptureStatus("Perf_Error", ex.Message);
            await RestoreExperimentPowerPlansAsync();
        }
        finally
        {
            if (ReferenceEquals(_captureCancellation, cancellation)) _captureCancellation = null;
            _captureTask = null;
            _collectCaptureHardware = false;
            RefreshCaptureTargets();
            UpdateTelemetryDemand();
            OnPropertyChanged(nameof(IsCapturingFrames));
            CommandManager.InvalidateRequerySuggested();
            OnPropertyChanged(nameof(LiveFrameDisplay));
        }
    }

    private static string? ReadCaptureEnvironment()
    {
        if (!Veloce.Native.NativeMethods.GetSystemPowerStatus(out var power) || power.AcLineStatus > 1)
            return null;
        try
        {
            using var windows = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            using var display = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (windows?.GetValue("UBR") is not int revision || display == null) return null;
            var drivers = new List<string>();
            foreach (var name in display.GetSubKeyNames().Order(StringComparer.Ordinal))
            {
                using var device = display.OpenSubKey(name);
                if (device?.GetValue("DriverVersion") is string version)
                    drivers.Add($"{name}:{device.GetValue("MatchingDeviceId")}:{version}");
            }
            if (drivers.Count == 0) return null;
            return FormattableString.Invariant($"{Environment.OSVersion.Version}.{revision}|{power.AcLineStatus}|{SystemParameters.VirtualScreenWidth}x{SystemParameters.VirtualScreenHeight}|{string.Join(",", drivers)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private async Task SaveCaptureBaselineAsync()
    {
        if (IsCapturingFrames || _latestCapture is not { Statistics: not null, Conditions: not null } capture) return;
        try
        {
            await _frameCaptureStore.SaveBaselineAsync(capture);
            _comparison = null;
            OnPropertyChanged(nameof(CaptureComparisonText));
            ShowCaptureStatus("Perf_BaselineSaved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowCaptureStatus("Perf_Error", ex.Message);
        }
    }

    private async Task ExportFrameCaptureAsync()
    {
        var capture = _latestCapture;
        if (capture?.Statistics == null) return;
        var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "Veloce-frames.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await using var file = File.Create(dialog.FileName);
            await JsonSerializer.SerializeAsync(file, capture, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            ShowCaptureStatus("Perf_Error", ex.Message);
        }
    }

    private static string? TryGetProcessExecutablePath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch { return null; }
    }

    internal async Task StopActiveCaptureForShutdownAsync(TimeSpan timeout)
    {
        var cts = _captureCancellation;
        var task = _captureTask;
        try { cts?.Cancel(); } catch { }
        if (task == null || task.IsCompleted) return;
        try
        {
            await Task.WhenAny(task, Task.Delay(timeout));
        }
        catch { }
    }
}
