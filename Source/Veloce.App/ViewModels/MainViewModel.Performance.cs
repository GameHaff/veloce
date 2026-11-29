using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Performance;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private CancellationTokenSource? _captureCancellation;
    private FrameCapture? _latestCapture;
    private FrameCapture? _previousCapture;
    private string? _presentMonPath;
    private string? _captureMessage;
    private string? _captureError;
    private string? _latestCapturePath;
    private FrameStatistics? _frameStatistics;
    private SessionPerformanceSummary? _selectedSessionPerformance;
    private readonly FrameCaptureStore _frameCaptureStore = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce", "Performance"));

    public string SessionPerformanceDisplay => _selectedSessionPerformance is { } summary
        ? string.Format(Loc["Perf_Session"], summary.Statistics.AverageFps, summary.Statistics.Count)
        : string.Empty;
    public string CaptureEvidence => _latestCapture?.Statistics != null
        ? DescribeEvidence(_latestCapture.Evidence) : string.Empty;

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
            if (SetProperty(ref _frameStatistics, value)) OnPropertyChanged(nameof(FrameStatisticsDisplay));
        }
    }

    public string FrameStatisticsDisplay => FrameStatistics is { } stats
        ? string.Format(Loc["Perf_Stats"], stats.AverageFps, FormatLow(stats.OnePercentLow),
            FormatLow(stats.PointOnePercentLow), stats.P95Ms, stats.P99Ms, stats.P999Ms, stats.LongFrameTimes.Length)
        : Loc["Perf_NoFrames"];

    public string CaptureStatus => Loc[_captureMessage ?? "Perf_Idle"] +
        (_captureError == null ? "" : Environment.NewLine + _captureError);
    public string CaptureComparison => CanCompareCaptures()
        ? string.Format(Loc["Perf_Comparison"], _latestCapture!.Statistics!.AverageFps - _previousCapture!.Statistics!.AverageFps)
        : string.Empty;

    public RelayCommand StartFrameCaptureCommand => new(async _ => await StartFrameCaptureAsync());
    public RelayCommand StopFrameCaptureCommand => new(_ => _captureCancellation?.Cancel());
    public RelayCommand ExportFrameCaptureCommand => new(async _ => await ExportFrameCaptureAsync());

    private string FormatLow(double? fps) => fps?.ToString("F1") ?? Loc["Session_Unknown"];

    private bool CanCompareCaptures() => _previousCapture?.Statistics != null && _latestCapture?.Statistics != null &&
        _previousCapture.Game == _latestCapture.Game;

    private void ShowCaptureStatus(string key, string? error = null)
    {
        _captureMessage = key;
        _captureError = error;
        OnPropertyChanged(nameof(CaptureStatus));
    }

    private async Task StartFrameCaptureAsync()
    {
        if (_captureCancellation != null) return;
        var sessionId = _gameDetectionEngine?.ActiveSessionId;
        var active = sessionId == null ? null : _gameSessions.GetValueOrDefault(sessionId);
        var target = _gameDetectionEngine?.ActiveGameProcess;
        var profile = _gameDetectionEngine?.ActiveGameProfile;
        if (active == null || profile == null || target == null || App.IsSafeMode)
        {
            ShowCaptureStatus("Perf_NoGame");
            return;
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
        OnPropertyChanged(nameof(IsCapturingFrames));
        FrameStatistics = null;
        ShowCaptureStatus("Perf_InProgress");
        try
        {
            using var live = OpenDetectedProcess(target);
            if (live is not { HasExited: false } || !_gameSessions.ContainsKey(active.Session.Id))
            {
                ShowCaptureStatus("Perf_NoGame");
                return;
            }
            var capture = await PresentMonCapture.RunAsync(_presentMonPath, live.Id, profile.Name, active.Session.Id,
                new Progress<FrameStatistics?>(statistics => { if (IsCapturingFrames) FrameStatistics = statistics; }), cancellation.Token);
            _previousCapture = string.Equals(_latestCapturePath, profile.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                ? _latestCapture : null;
            _latestCapture = capture;
            _latestCapturePath = profile.ExecutablePath;
            FrameStatistics = capture.Statistics;
            OnPropertyChanged(nameof(CaptureComparison));
            OnPropertyChanged(nameof(FrameTimePoints));
            OnPropertyChanged(nameof(HasFrameCapture));
            OnPropertyChanged(nameof(CaptureEvidence));
            await _frameCaptureStore.SaveAsync(capture);
            if (SessionDetails?.GameSession?.Id == capture.SessionId) LoadSessionPerformance(capture.SessionId);
            ShowCaptureStatus(capture.Statistics == null ? "Perf_NoFrames" : "Perf_Complete");
        }
        catch (OperationCanceledException)
        {
            ShowCaptureStatus(cancellation.IsCancellationRequested ? "Perf_Cancelled" : "Perf_Error");
        }
        catch (Exception ex)
        {
            ShowCaptureStatus("Perf_Error", ex.Message);
        }
        finally
        {
            _captureCancellation = null;
            OnPropertyChanged(nameof(IsCapturingFrames));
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
}
