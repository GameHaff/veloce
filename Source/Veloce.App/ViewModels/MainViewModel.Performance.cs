using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Veloce.Core.Configuration;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;
using Veloce.Native;
using Veloce.Optimization.Optimizers;
using Veloce.Performance;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private static readonly HashSet<string> AdHocExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost",
        "ApplicationFrameHost", "LockApp", "Taskmgr", "TextInputHost", "sihost", "svchost", "conhost", "WindowsTerminal"
    };

    private CancellationTokenSource? _captureCancellation;
    private Task? _captureTask;
    private CancellationTokenSource? _presentMonInstallCts;
    private Task<string?>? _presentMonInstallTask;
    private readonly object _autoCaptureLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _autoCaptureTimers = [];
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
    private readonly FrameCaptureStore _frameCaptureStore = new(VeloceDataPaths.PerformanceDirectory);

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

    public sealed record CaptureTarget(string SessionId, string Label)
    {
        public override string ToString() => Label;
    }
    public IReadOnlyList<CaptureTarget> CaptureTargets { get; private set; } = [];
    public bool HasCaptureTargets => CaptureTargets.Count > 0;
    public string? SelectedCaptureSessionId { get; set => SetProperty(ref field, value); }
    public string CaptureScenario { get; set => SetProperty(ref field, value); } = string.Empty;
    public FrameStatistics? FrameStatistics
    {
        get => field;
        private set
        {
            if (SetProperty(ref field, value))
                Notify(nameof(FrameStatisticsDisplay), nameof(HasFrameStatistics), nameof(PrimaryFrameMetrics), nameof(SecondaryFrameMetrics), nameof(LiveFrameDisplay));
        }
    }

    private void RefreshCaptureTargets()
    {
        if (IsCapturingFrames) return;
        var targets = _gameDetectionEngine?.GetActiveSessions().Select(g => new CaptureTarget(g.SessionId, $"{g.Profile.Name} · {(string.IsNullOrEmpty(g.Profile.ExecutablePath) ? g.Profile.ProcessName : Path.GetFileName(g.Profile.ExecutablePath))}")).ToArray() ?? [];
        if (CaptureTargets.SequenceEqual(targets)) return;
        CaptureTargets = targets;
        Notify(nameof(CaptureTargets), nameof(HasCaptureTargets));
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
    public RelayCommand OpenPresentMonDownloadCommand => field ??= new RelayCommand(_ => { if (!IsPresentMonArchitectureSupported) { ShowCaptureStatus("Perf_Arm64Unsupported"); return; } try { using var _p = Process.Start(new ProcessStartInfo(PresentMonInstaller.OfficialReleasePageUrl) { UseShellExecute = true }); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { ShowCaptureStatus("Perf_Error", ex.Message); } }, _ => IsPresentMonArchitectureSupported);
    public RelayCommand InstallPresentMonCommand => field ??= new RelayCommand(async _ => await EnsurePresentMonInstalledAsync(forceReinstall: IsPresentMonReady), _ => CanInstallPresentMon);
    public RelayCommand BrowsePresentMonCommand => field ??= new RelayCommand(async _ => await BrowsePresentMonAsync(), _ => CanInstallPresentMon);

    private static Func<bool>? _presentMonPermissionOverride;
    private bool _presentMonPermissionDeniedAtRuntime;

    internal static IDisposable OverridePresentMonPermissionForTesting(bool hasPermission)
    {
        var previous = _presentMonPermissionOverride;
        _presentMonPermissionOverride = () => hasPermission;
        return new PermissionOverrideScope(previous);
    }

    private sealed class PermissionOverrideScope(Func<bool>? previous) : IDisposable
    {
        public void Dispose() => _presentMonPermissionOverride = previous;
    }

    private static bool DetectPresentMonCapturePermission()
    {
        if (_presentMonPermissionOverride != null)
            return _presentMonPermissionOverride();
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            if (principal.IsInRole(WindowsBuiltInRole.Administrator))
                return true;
            var perfLogUsersSid = new SecurityIdentifier(WellKnownSidType.BuiltinPerformanceLoggingUsersSid, null);
            return identity.Groups?.Contains(perfLogUsersSid) == true || principal.IsInRole(perfLogUsersSid);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    public bool IsPresentMonArchitectureSupported => PresentMonCapture.IsCurrentArchitectureSupported();
    public bool IsPresentMonUnsupportedOnArm64 => !PresentMonCapture.IsCurrentArchitectureSupported();
    public bool HasPresentMonCapturePermission => !_presentMonPermissionDeniedAtRuntime && DetectPresentMonCapturePermission();
    public bool NeedsPresentMonPermissionGuidance => IsPresentMonArchitectureSupported && !HasPresentMonCapturePermission;
    public string PresentMonPermissionSetupCommandText => PresentMonCapture.PerformanceLogUsersSetupCommand;
    public RelayCommand CopyPresentMonPermissionCommand => field ??= new RelayCommand(_ => CopyPresentMonPermissionSetupCommand());

    private void CopyPresentMonPermissionSetupCommand()
    {
        try
        {
            Clipboard.SetText(PresentMonCapture.PerformanceLogUsersSetupCommand);
            ShowCaptureStatus("Perf_PermissionCmdCopied");
            AddLog(Loc["Perf_PermissionCmdCopied"]);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ThreadStateException)
        {
            Logger.Warning($"Failed to copy PresentMon setup command: {ex.Message}", "Performance");
            ShowCaptureStatus("Perf_Error", ex.Message);
        }
    }

    internal void HandlePresentMonPermissionDenied(PresentMonPermissionException ex, bool triggeredByHotkey, bool triggeredByAuto)
    {
        _presentMonPermissionDeniedAtRuntime = true;
        Notify(nameof(HasPresentMonCapturePermission), nameof(NeedsPresentMonPermissionGuidance));
        Logger.Warning($"PresentMon ETW permission denied (ExitCode={ex.ExitCode}): {ex.Message}", "Performance");
        ShowCaptureStatus("Perf_PermissionRequired");
        AddLog(Loc["Perf_PermissionRequired"]);
        if (triggeredByHotkey || triggeredByAuto)
            NotifyIfEnabled("Veloce", Loc["Perf_PermissionNotify"]);
    }

    public bool IsPresentMonReady => IsPresentMonArchitectureSupported && ResolvePresentMonPath() != null;
    public bool CanInstallPresentMon => IsPresentMonArchitectureSupported && !IsDownloadingPresentMon && !IsCapturingFrames;

    public bool IsDownloadingPresentMon
    {
        get => field;
        private set
        {
            if (SetProperty(ref field, value))
            {
                Notify(nameof(CanInstallPresentMon), nameof(PresentMonStatusDisplay));
                PostToUI(CommandManager.InvalidateRequerySuggested);
            }
        }
    }

    public double PresentMonDownloadProgress
    {
        get => field;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(PresentMonStatusDisplay));
        }
    }

    public bool IsPresentMonDownloadIndeterminate
    {
        get => field;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(PresentMonStatusDisplay));
        }
    } = true;

    public string PresentMonStatusDisplay
    {
        get
        {
            if (!IsPresentMonArchitectureSupported) return Loc["Perf_Arm64Unsupported"];
            if (IsDownloadingPresentMon)
                return IsPresentMonDownloadIndeterminate ? Loc["Perf_DownloadingPresentMon"] : string.Format(Loc["Perf_DownloadingPercent"], PresentMonDownloadProgress);
            return ResolvePresentMonPath() != null ? Loc["Perf_PresentMonReadyDetail"] : Loc["Perf_PresentMonNotInstalled"];
        }
    }

    public string PresentMonActionText => Loc[IsPresentMonReady ? "Perf_ReinstallPresentMon" : "Perf_InstallPresentMon"];

    internal Func<bool, bool>? ApplyCaptureHotkeyPreference { get; set; }
    public bool IsCaptureHotkeyRegistered { get; private set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(CaptureHotkeyStatusText)); } }
    public string CaptureHotkeyLabel => GlobalHotkeyManager.DefaultCaptureHotkeyLabel;

    public bool EnableCaptureHotkey
    {
        get => Config.EnableCaptureHotkey;
        set
        {
            if (Config.EnableCaptureHotkey == value) return;
            Config.EnableCaptureHotkey = value;
            ConfigurationManager.Save(Config);
            SyncCaptureHotkeyRegistration();
            Notify(nameof(EnableCaptureHotkey), nameof(CaptureHotkeyStatusText));
        }
    }

    internal void SyncCaptureHotkeyRegistration()
    {
        if (App.IsSafeMode || !Config.EnableCaptureHotkey)
        {
            ApplyCaptureHotkeyPreference?.Invoke(false);
            IsCaptureHotkeyRegistered = false;
        }
        else
        {
            IsCaptureHotkeyRegistered = ApplyCaptureHotkeyPreference?.Invoke(true) == true;
        }
        OnPropertyChanged(nameof(CaptureHotkeyStatusText));
    }

    public string CaptureHotkeyStatusText
    {
        get
        {
            if (App.IsSafeMode) return Loc["Perf_HotkeySafeMode"];
            if (!Config.EnableCaptureHotkey) return Loc["Perf_HotkeyDisabled"];
            return IsCaptureHotkeyRegistered
                ? string.Format(Loc["Perf_HotkeyActiveDynamic"], FormatDurationText(CaptureDurationSeconds))
                : Loc["Perf_HotkeyConflict"];
        }
    }

    public bool EnableAutoPerformanceCapture
    {
        get => Config.EnableAutoPerformanceCapture;
        set
        {
            if (Config.EnableAutoPerformanceCapture == value) return;
            Config.EnableAutoPerformanceCapture = value;
            ConfigurationManager.Save(Config);
            if (!value) CancelAllAutoPerformanceCaptures();
            Notify(nameof(EnableAutoPerformanceCapture), nameof(AutoCaptureHintText));
        }
    }

    public int AutoCaptureDelaySeconds
    {
        get => Math.Clamp(Config.AutoCaptureDelaySeconds, 10, 300);
        set
        {
            int clamped = Math.Clamp(value, 10, 300);
            if (Config.AutoCaptureDelaySeconds == clamped) return;
            Config.AutoCaptureDelaySeconds = clamped;
            ConfigurationManager.Save(Config);
            Notify(nameof(AutoCaptureDelaySeconds), nameof(AutoCaptureHintText), nameof(IsAutoCaptureDelay30), nameof(IsAutoCaptureDelay60), nameof(IsAutoCaptureDelay120));
        }
    }

    public bool IsAutoCaptureDelay30 => AutoCaptureDelaySeconds == 30;
    public bool IsAutoCaptureDelay60 => AutoCaptureDelaySeconds == 60;
    public bool IsAutoCaptureDelay120 => AutoCaptureDelaySeconds == 120;

    public RelayCommand SetAutoCaptureDelayCommand => field ??= new RelayCommand(p =>
    {
        if (p is int sec) AutoCaptureDelaySeconds = sec;
        else if (int.TryParse(p?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
            AutoCaptureDelaySeconds = parsed;
    });

    public int CaptureDurationSeconds
    {
        get => Math.Clamp(Config.CaptureDurationSeconds, 10, 600);
        set
        {
            int clamped = Math.Clamp(value, 10, 600);
            if (Config.CaptureDurationSeconds == clamped)
            {
                OnPropertyChanged(nameof(CaptureDurationInput));
                return;
            }
            Config.CaptureDurationSeconds = clamped;
            ConfigurationManager.Save(Config);
            Notify(nameof(CaptureDurationSeconds), nameof(CaptureDurationInput),
                nameof(IsCaptureDuration30), nameof(IsCaptureDuration60), nameof(IsCaptureDuration180), nameof(IsCaptureDuration300),
                nameof(CaptureDescriptionText), nameof(QuickStartCaptureText), nameof(CaptureHotkeyStatusText), nameof(AutoCaptureHintText));
        }
    }

    public string CaptureDurationInput
    {
        get => CaptureDurationSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
                CaptureDurationSeconds = parsed;
            else
                OnPropertyChanged(nameof(CaptureDurationInput));
        }
    }

    public bool IsCaptureDuration30 => CaptureDurationSeconds == 30;
    public bool IsCaptureDuration60 => CaptureDurationSeconds == 60;
    public bool IsCaptureDuration180 => CaptureDurationSeconds == 180;
    public bool IsCaptureDuration300 => CaptureDurationSeconds == 300;

    public RelayCommand SetCaptureDurationCommand => field ??= new RelayCommand(p =>
    {
        if (p is int sec) CaptureDurationSeconds = sec;
        else if (int.TryParse(p?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
            CaptureDurationSeconds = parsed;
    });

    private string FormatDurationText(int seconds)
    {
        int clamped = Math.Clamp(seconds, 10, 600);
        bool ko = Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        return clamped % 60 == 0
            ? (ko ? $"{clamped / 60}분" : $"{clamped / 60}m")
            : (ko ? $"{clamped}초" : $"{clamped}s");
    }

    public string CaptureDescriptionText => string.Format(Loc["Perf_DescriptionDynamic"], FormatDurationText(CaptureDurationSeconds));
    public string QuickStartCaptureText => string.Format(Loc["Perf_QuickStartDynamic"], FormatDurationText(CaptureDurationSeconds));
    public string AutoCaptureHintText => IsPresentMonReady
        ? string.Format(Loc["Perf_AutoCaptureHintDynamic"], AutoCaptureDelaySeconds, FormatDurationText(CaptureDurationSeconds))
        : string.Format(Loc["Perf_AutoCaptureNeedsTool"], AutoCaptureDelaySeconds);

    private void NotifyPresentMonState() =>
        Notify(nameof(IsPresentMonReady), nameof(CanInstallPresentMon), nameof(PresentMonStatusDisplay), nameof(PresentMonActionText), nameof(AutoCaptureHintText));

    private string? ResolvePresentMonPath()
    {
        static bool IsSafePath(string full) => !PowerBrokerProtocol.HasReparsePointInPath(full);

        string? resolved = PresentMonInstaller.ResolveInstalledPath(
            _presentMonPath,
            null,
            null,
            IsSafePath);
        if (resolved != null)
            return resolved;

        resolved = PresentMonInstaller.ResolveInstalledPath(
            Config.PresentMonPath,
            VeloceDataPaths.ToolsDirectory,
            AppDomain.CurrentDomain.BaseDirectory,
            IsSafePath);
        if (resolved != null)
            _presentMonPath = resolved;
        return resolved;
    }

    private void PersistPresentMonPath(string? path)
    {
        _presentMonPath = path;
        Config.PresentMonPath = path ?? string.Empty;
        ConfigurationManager.Save(Config);
        NotifyPresentMonState();
    }

    private async Task BrowsePresentMonAsync()
    {
        if (!IsPresentMonArchitectureSupported) { ShowCaptureStatus("Perf_Arm64Unsupported"); return; }
        var dialog = new OpenFileDialog { Title = Loc["Perf_Choose"], Filter = "PresentMon (PresentMon*.exe)|PresentMon*.exe" };
        if (dialog.ShowDialog() != true) return;
        string path = Path.GetFullPath(dialog.FileName);
        if (PowerBrokerProtocol.HasReparsePointInPath(path)) { ShowCaptureStatus("Experiment_Collector"); return; }
        try
        {
            bool valid = await PresentMonInstaller.VerifySha256Async(path).ConfigureAwait(false);
            if (!valid) { ShowCaptureStatus("Experiment_Collector"); return; }
            PersistPresentMonPath(path);
            ShowCaptureStatus("Perf_PresentMonInstalled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowCaptureStatus("Perf_Error", ex.Message);
        }
    }

    internal Task<string?> EnsurePresentMonInstalledAsync(bool forceReinstall = false, CancellationToken externalCt = default)
    {
        if (!IsPresentMonArchitectureSupported)
        {
            ShowCaptureStatus("Perf_Arm64Unsupported");
            return Task.FromResult<string?>(null);
        }
        if (_presentMonInstallTask is { IsCompleted: false } existingTask)
            return existingTask;
        if (!forceReinstall && ResolvePresentMonPath() is { } existing)
            return Task.FromResult<string?>(existing);

        return _presentMonInstallTask = RunPresentMonInstallAsync(externalCt);
    }

    private async Task<string?> RunPresentMonInstallAsync(CancellationToken externalCt)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        _presentMonInstallCts = linked;
        IsDownloadingPresentMon = true;
        IsPresentMonDownloadIndeterminate = true;
        PresentMonDownloadProgress = 0;
        ShowCaptureStatus("Perf_DownloadingPresentMon");
        try
        {
            string toolsDir = VeloceDataPaths.ToolsDirectory;
            if (PowerBrokerProtocol.HasReparsePointInPath(toolsDir))
                throw new InvalidDataException("Tools directory cannot traverse a reparse point.");
            string destination = Path.Combine(toolsDir, PresentMonInstaller.OfficialFileName);
            var progress = new Progress<double?>(ratio =>
            {
                if (!IsDownloadingPresentMon) return;
                if (ratio is { } r && double.IsFinite(r))
                {
                    IsPresentMonDownloadIndeterminate = false;
                    PresentMonDownloadProgress = Math.Clamp(r * 100d, 0d, 100d);
                }
                else
                {
                    IsPresentMonDownloadIndeterminate = true;
                }
            });
            string installed = await PresentMonInstaller.DownloadAndVerifyAsync(destination, progress, linked.Token).ConfigureAwait(false);
            PersistPresentMonPath(installed);
            ShowCaptureStatus("Perf_PresentMonInstalled");
            AddLog(Loc["Perf_PresentMonInstalled"]);
            return installed;
        }
        catch (OperationCanceledException)
        {
            ShowCaptureStatus("Perf_Cancelled");
            return null;
        }
        catch (Exception ex)
        {
            Logger.Warning($"PresentMon automatic download failed: {ex.Message}", "Performance");
            ShowCaptureStatus("Perf_DownloadFailed", ex.Message);
            return null;
        }
        finally
        {
            if (ReferenceEquals(_presentMonInstallCts, linked))
                _presentMonInstallCts = null;
            _presentMonInstallTask = null;
            IsDownloadingPresentMon = false;
            IsPresentMonDownloadIndeterminate = true;
            PresentMonDownloadProgress = 0;
            NotifyPresentMonState();
            PostToUI(CommandManager.InvalidateRequerySuggested);
        }
    }

    internal void CancelPresentMonInstall()
    {
        try { _presentMonInstallCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    internal void ScheduleAutoPerformanceCapture(GameProfile profile, GameSessionRecord session)
    {
        if (App.IsSafeMode || _disposed || IsShuttingDown || !Config.EnableAutoPerformanceCapture || !IsPresentMonArchitectureSupported || !IsPresentMonReady)
            return;

        CancellationTokenSource cts;
        lock (_autoCaptureLock)
        {
            if (_autoCaptureTimers.ContainsKey(session.Id)) return;
            cts = new CancellationTokenSource();
            _autoCaptureTimers[session.Id] = cts;
        }

        int delaySeconds = AutoCaptureDelaySeconds;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested || _disposed || IsShuttingDown || !Config.EnableAutoPerformanceCapture)
                    return;
                bool active;
                lock (_sessionStateLock) active = _gameSessions.ContainsKey(session.Id);
                if (!active || IsCapturingFrames) return;
                await StartFrameCaptureAsync(benchmarkTrial: false, explicitSessionId: session.Id, triggeredByAuto: true, allowDownload: false).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                bool shouldDispose = false;
                lock (_autoCaptureLock)
                {
                    if (_autoCaptureTimers.TryGetValue(session.Id, out var current) && ReferenceEquals(current, cts))
                    {
                        _autoCaptureTimers.Remove(session.Id);
                        shouldDispose = true;
                    }
                }
                if (shouldDispose) cts.Dispose();
            }
        });
    }

    internal void CancelAutoPerformanceCapture(string sessionId)
    {
        CancellationTokenSource? cts = null;
        lock (_autoCaptureLock)
        {
            if (_autoCaptureTimers.Remove(sessionId, out var found))
                cts = found;
        }
        if (cts != null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }

    internal void CancelAllAutoPerformanceCaptures()
    {
        CancellationTokenSource[] toCancel;
        lock (_autoCaptureLock)
        {
            toCancel = _autoCaptureTimers.Values.ToArray();
            _autoCaptureTimers.Clear();
        }
        foreach (var cts in toCancel)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }

    internal Task ToggleHotkeyCaptureAsync()
    {
        if (IsCapturingFrames)
        {
            TryIgnore(() => _captureCancellation?.Cancel());
            NotifyIfEnabled("Veloce", Loc["Perf_Cancelled"]);
            return Task.CompletedTask;
        }
        return StartFrameCaptureAsync(benchmarkTrial: false, triggeredByHotkey: true);
    }

    private static int TryGetForegroundProcessId()
    {
        try
        {
            IntPtr hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid > 0 && pid <= int.MaxValue ? (int)pid : 0;
        }
        catch (DllNotFoundException)
        {
            return 0;
        }
    }

    private static (Process Process, string DisplayName, string? ExePath)? TryResolveAdHocForegroundProcess()
    {
        int pid = TryGetForegroundProcessId();
        if (pid <= 0 || pid == Environment.ProcessId) return null;
        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid);
            if (process.HasExited) { process.Dispose(); return null; }
            if (AdHocExcludedProcesses.Contains(process.ProcessName)) { process.Dispose(); return null; }
            string? exePath = TryGetProcessExecutablePath(process);
            string displayName = string.IsNullOrWhiteSpace(process.MainWindowTitle) ? process.ProcessName : process.MainWindowTitle;
            var result = (process, displayName, exePath);
            process = null;
            return result;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    internal void SetTelemetryVisibility(bool visible) { _telemetryVisible = visible; UpdateTelemetryDemand(); }
    internal int ResolveTelemetryIntervalMs() => Math.Clamp(Config.HardwareMonitoringIntervalMs, 500, 10000);
    private void UpdateTelemetryDemand() => _hardwareEngine?.SetSamplingEnabled(IsCapturingFrames || (_telemetryVisible && CurrentView == "Dashboard"), ResolveTelemetryIntervalMs());
    public int HardwareMonitoringIntervalMs
    {
        get => ResolveTelemetryIntervalMs();
        set
        {
            int clamped = Math.Clamp(value, 500, 10000);
            if (Config.HardwareMonitoringIntervalMs == clamped) return;
            Config.HardwareMonitoringIntervalMs = clamped;
            ConfigurationManager.Save(Config);
            UpdateTelemetryDemand();
            Notify(nameof(HardwareMonitoringIntervalMs),
                nameof(IsTelemetryInterval500), nameof(IsTelemetryInterval1000), nameof(IsTelemetryInterval2000),
                nameof(IsTelemetryInterval5000), nameof(IsTelemetryInterval10000));
        }
    }
    public bool IsTelemetryInterval500 => HardwareMonitoringIntervalMs == 500;
    public bool IsTelemetryInterval1000 => HardwareMonitoringIntervalMs == 1000;
    public bool IsTelemetryInterval2000 => HardwareMonitoringIntervalMs == 2000;
    public bool IsTelemetryInterval5000 => HardwareMonitoringIntervalMs == 5000;
    public bool IsTelemetryInterval10000 => HardwareMonitoringIntervalMs == 10000;
    public ICommand SetTelemetryIntervalCommand => field ??= new RelayCommand(p =>
    {
        if (p is int ms) HardwareMonitoringIntervalMs = ms;
        else if (int.TryParse(p?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
            HardwareMonitoringIntervalMs = parsed;
    });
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
    public bool HasFrameStatistics => FrameStatistics != null;
    public IReadOnlyList<string> PrimaryFrameMetrics => FrameStatistics is { } s
        ? [string.Format(Loc["Perf_MetricAvgFps"], s.AverageFps), string.Format(Loc["Perf_MetricOnePercentLow"], FormatLow(s.OnePercentLow)), string.Format(Loc["Perf_MetricPointOnePercentLow"], FormatLow(s.PointOnePercentLow))]
        : [];
    public IReadOnlyList<string> SecondaryFrameMetrics => FrameStatistics is { } s
        ? [string.Format(Loc["Perf_MetricP95"], s.P95Ms), string.Format(Loc["Perf_MetricP99"], s.P99Ms), string.Format(Loc["Perf_MetricP999"], s.P999Ms), string.Format(Loc["Perf_MetricLongFrames"], s.LongFrameTimes.Length)]
        : [];
    internal void SetFrameStatisticsForTesting(FrameStatistics? stats) => FrameStatistics = stats;
    public string CaptureStatus => Loc[_captureMessage ?? "Perf_Idle"] + (_captureError == null ? "" : Environment.NewLine + _captureError);
    public string CaptureComparisonText => _comparison is not { } r ? string.Empty
        : Loc[!r.MatchingConditions ? "Perf_CompareReference" : r.ChangedOptimization ? "Perf_CompareScenario" : "Perf_CompareSameBoost"] + Environment.NewLine +
          string.Format(Loc["Perf_CompareMetrics"], FormatDelta(r.AverageFpsDelta), FormatDelta(r.OnePercentLowDelta), FormatDelta(r.PointOnePercentLowDelta), FormatDelta(r.P95DeltaMs), FormatDelta(r.P99DeltaMs), FormatDelta(r.CpuDelta), FormatDelta(r.GpuDelta), FormatDelta(r.RamDeltaGb));

    public RelayCommand StartFrameCaptureCommand => field ??= new RelayCommand(async _ => await StartFrameCaptureAsync(), _ => IsPresentMonArchitectureSupported && !IsDownloadingPresentMon);
    public RelayCommand StopFrameCaptureCommand => field ??= new RelayCommand(async _ => { if (_captureCancellation is { } cts) { TryIgnore(cts.Cancel); return; } await RestoreExperimentPowerPlansAsync(); });
    public RelayCommand ExportFrameCaptureCommand => field ??= new RelayCommand(async _ => await ExportFrameCaptureAsync());
    public RelayCommand SaveCaptureBaselineCommand => field ??= new RelayCommand(async _ => await SaveCaptureBaselineAsync());
    public RelayCommand CaptureBenchmarkTrialCommand => field ??= new RelayCommand(async _ => await StartFrameCaptureAsync(benchmarkTrial: true), _ => !IsCapturingFrames && !IsDownloadingPresentMon && _boostBenchmark.Phase != BoostBenchmarkPhase.Complete && IsPresentMonArchitectureSupported);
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

    private Task StartFrameCaptureAsync(bool benchmarkTrial = false, string? explicitSessionId = null, bool triggeredByHotkey = false, bool triggeredByAuto = false, bool allowDownload = true) =>
        _captureTask is { IsCompleted: false } || _captureCancellation != null
            ? Task.CompletedTask
            : (_captureTask = RunFrameCaptureCoreAsync(benchmarkTrial, explicitSessionId, triggeredByHotkey, triggeredByAuto, allowDownload));

    private (GameProfile Profile, Process Process, string SessionId)? FindDetectedTargetForHotkey()
    {
        if (App.IsSafeMode || _gameDetectionEngine == null) return null;
        int fgPid = TryGetForegroundProcessId();
        var sessions = _gameDetectionEngine.GetActiveSessions();
        if (fgPid > 0)
        {
            foreach (var (_, sessionId) in sessions)
            {
                if (_gameDetectionEngine.GetActiveTarget(sessionId) is { } target && target.Process.Id == fgPid)
                    return target;
            }
        }
        if (SelectedCaptureSessionId is { } selected && _gameDetectionEngine.GetActiveTarget(selected) is { } selectedTarget)
            return selectedTarget;
        return _gameDetectionEngine.GetActiveTarget();
    }

    private async Task RunFrameCaptureCoreAsync(bool benchmarkTrial, string? explicitSessionId, bool triggeredByHotkey, bool triggeredByAuto, bool allowDownload)
    {
        if (!IsPresentMonArchitectureSupported) { ShowCaptureStatus("Perf_Arm64Unsupported"); return; }

        ActiveGameSession? active = null;
        GameProfile? profile = null;
        Process? detectedProcess = null;
        Process? adHocProcess = null;
        string displayName;
        bool isAdHoc = false;

        try
        {
            (GameProfile Profile, Process Process, string SessionId)? detectedTarget = null;
            if (!App.IsSafeMode)
            {
                if (explicitSessionId != null)
                {
                    detectedTarget = _gameDetectionEngine?.GetActiveTarget(explicitSessionId);
                }
                else if (triggeredByHotkey)
                {
                    detectedTarget = FindDetectedTargetForHotkey();
                }
                else
                {
                    RefreshCaptureTargets();
                    if (SelectedCaptureSessionId is { } selected)
                        detectedTarget = _gameDetectionEngine?.GetActiveTarget(selected);
                }
            }

            if (detectedTarget is { } dt)
            {
                bool hasActiveSession;
                lock (_sessionStateLock) hasActiveSession = _gameSessions.TryGetValue(dt.SessionId, out active);
                if (!hasActiveSession || active == null)
                {
                    ShowCaptureStatus("Perf_NoGame");
                    if (triggeredByHotkey) NotifyIfEnabled("Veloce", Loc["Perf_NoGame"]);
                    return;
                }
                profile = dt.Profile;
                detectedProcess = dt.Process;
                displayName = profile.Name;
            }
            else if (triggeredByHotkey && !benchmarkTrial && TryResolveAdHocForegroundProcess() is { } adHoc)
            {
                isAdHoc = true;
                adHocProcess = adHoc.Process;
                displayName = adHoc.DisplayName;
            }
            else
            {
                ShowCaptureStatus("Perf_NoGame");
                if (triggeredByHotkey) NotifyIfEnabled("Veloce", Loc["Perf_NoGame"]);
                return;
            }

            var trialPhase = _boostBenchmark.Phase;
            if (benchmarkTrial)
            {
                if (trialPhase == BoostBenchmarkPhase.Complete) return;
                if (string.IsNullOrWhiteSpace(CaptureScenario)) { UpdateBoostBenchmark("Bench_MissingScenario"); return; }
                UpdateBoostBenchmark();
            }

            string? presentMonPath = ResolvePresentMonPath();
            if (presentMonPath == null)
            {
                if (!allowDownload)
                {
                    ShowCaptureStatus("Perf_PresentMonNotInstalled");
                    return;
                }
                presentMonPath = await EnsurePresentMonInstalledAsync(forceReinstall: false).ConfigureAwait(false);
                if (presentMonPath == null)
                {
                    if (triggeredByHotkey) NotifyIfEnabled("Veloce", Loc["Perf_DownloadFailed"]);
                    return;
                }
            }

            using var cancellation = new CancellationTokenSource();
            _captureCancellation = cancellation;
            lock (_captureHardwareLock) { _captureHardware.Clear(); _collectCaptureHardware = true; }
            UpdateTelemetryDemand();
            Notify(nameof(IsCapturingFrames), nameof(CanInstallPresentMon));
            PostToUI(CommandManager.InvalidateRequerySuggested);
            int captureDuration = CaptureDurationSeconds;
            FrameStatistics = null;
            ShowCaptureStatus("Perf_WaitingForFrames");
            if (triggeredByHotkey)
                NotifyIfEnabled("Veloce", string.Format(Loc["Perf_HotkeyStartedDynamic"], displayName, FormatDurationText(captureDuration), GlobalHotkeyManager.DefaultCaptureHotkeyLabel));

            try
            {
                using var live = isAdHoc ? adHocProcess : OpenDetectedProcess(detectedProcess!);
                if (isAdHoc) adHocProcess = null; // ownership transferred to live

                if (live is not { HasExited: false })
                {
                    ShowCaptureStatus("Perf_NoGame");
                    return;
                }

                if (!isAdHoc)
                {
                    bool stillActive;
                    lock (_sessionStateLock) stillActive = _gameSessions.ContainsKey(active!.Session.Id);
                    if (!stillActive) { ShowCaptureStatus("Perf_NoGame"); return; }
                }

                string? collectorHash;
                using (var collector = new FileStream(presentMonPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    collectorHash = Convert.ToHexString(await SHA256.HashDataAsync(collector, cancellation.Token));
                if (!collectorHash.Equals(PresentMonInstaller.OfficialSha256, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(Config.PresentMonPath, presentMonPath, StringComparison.OrdinalIgnoreCase))
                        PersistPresentMonPath(null);
                    else
                    {
                        _presentMonPath = null;
                        NotifyPresentMonState();
                    }
                    ShowCaptureStatus("Experiment_Collector");
                    return;
                }

                long optVer = Interlocked.Read(ref _optimizationOperationVersion);
                string[]? optimization = null;
                CaptureConditions? conditions = null;
                string? environment = null;
                Guid powerPlan = Guid.Empty;

                if (!isAdHoc)
                {
                    string? exePath = !string.IsNullOrWhiteSpace(profile!.ExecutablePath) && File.Exists(profile.ExecutablePath) ? profile.ExecutablePath : TryGetProcessExecutablePath(live);
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) { ShowCaptureStatus("Perf_NoGame"); return; }
                    var binary = new FileInfo(exePath);
                    optimization = benchmarkTrial ? ReadBenchmarkOptimization(active!, trialPhase) : ReadAppliedOptimization();
                    if (optimization == null) { UpdateBoostBenchmark(trialPhase == BoostBenchmarkPhase.Baseline ? "Bench_OffRequired" : "Bench_OnRequired"); ShowCaptureStatus("Perf_Idle"); return; }
                    environment = ReadCaptureEnvironment();
                    powerPlan = PowerPlanOptimizer.GetActiveSchemeGuid();
                    conditions = new CaptureConditions(profile.Id, binary.FullName, binary.Length, binary.LastWriteTimeUtc, CaptureScenario.Trim(), optimization, CollectorIdentity: collectorHash, EnvironmentIdentity: environment,
                        PowerPlan: powerPlan.ToString("D"), OriginalPowerPlan: active!.Snapshot is { IsActive: true, IsPowerPlanExperiment: true } tr ? tr.Items.SingleOrDefault(i => i.Category == "PowerPlan")?.BeforeValue : null,
                        CaptureDurationSeconds: captureDuration);
                }

                IProgress<string> phase = new Progress<string>(key => { if (_collectCaptureHardware && ReferenceEquals(_captureCancellation, cancellation)) ShowCaptureStatus(key); });
                var captured = await PresentMonCapture.RunAsync(presentMonPath, live.Id, displayName, isAdHoc ? null : active!.Session.Id,
                    new Progress<FrameStatistics?>(stats => { if (_collectCaptureHardware && ReferenceEquals(_captureCancellation, cancellation)) FrameStatistics = stats; }),
                    cancellation.Token, startingSubmissionCapture: () => phase.Report("Perf_InProgressSubmitted"),
                    firstFrame: m => phase.Report(m == FrameMetric.Submitted ? "Perf_CollectingSubmitted" : "Perf_InProgress"), expectedStartTime: live.StartTime,
                    durationSeconds: captureDuration);

                CaptureHardwareSample[] capturedHardware;
                lock (_captureHardwareLock)
                {
                    _collectCaptureHardware = false;
                    capturedHardware = _captureHardware.Where(s => s.Time >= captured.StartedAt).ToArray();
                }

                FrameCapture capture;
                if (isAdHoc || conditions == null || optimization == null)
                {
                    capture = captured with { Hardware = capturedHardware };
                }
                else
                {
                    var curOpt = benchmarkTrial ? ReadBenchmarkOptimization(active!, trialPhase) : ReadAppliedOptimization();
                    bool unstable = curOpt == null || !optimization.SequenceEqual(curOpt, StringComparer.Ordinal);
                    if (benchmarkTrial)
                    {
                        var binary = new FileInfo(conditions.ExecutablePath);
                        unstable |= Interlocked.Read(ref _optimizationOperationVersion) != optVer || live.HasExited || !binary.Exists || binary.Length != conditions.ExecutableSize || binary.LastWriteTimeUtc != conditions.ExecutableModifiedUtc ||
                            environment == null || environment != ReadCaptureEnvironment() || powerPlan == Guid.Empty || powerPlan != PowerPlanOptimizer.GetActiveSchemeGuid() || (trialPhase == BoostBenchmarkPhase.Boosted && !optimization[0].EndsWith(powerPlan.ToString("D"), StringComparison.OrdinalIgnoreCase));
                    }
                    capture = captured with { ExperimentId = benchmarkTrial ? _boostBenchmark.ExperimentId : null, TrialNumber = benchmarkTrial ? _boostBenchmark.CompletedTrials + 1 : null, Conditions = conditions with { ChangedDuringCapture = unstable }, Hardware = capturedHardware };
                    await _frameCaptureStore.SaveAsync(capture);
                    if (benchmarkTrial) { var outcome = _boostBenchmark.Accept(capture); UpdateBoostBenchmark(outcome == BoostBenchmarkAcceptance.Accepted ? null : $"Bench_{outcome}"); }
                }

                _latestCapture = capture;
                _comparison = null;
                FrameStatistics = capture.Statistics;
                Notify(nameof(CaptureComparisonText), nameof(FrameTimePoints), nameof(HasFrameCapture), nameof(CaptureEvidence));

                if (!isAdHoc && profile != null)
                {
                    RefreshSessionHistory();
                    try { if (await _frameCaptureStore.ReadBaselineAsync(profile.Id) is { } baseline) { _comparison = CaptureComparison.Compare(baseline, capture); OnPropertyChanged(nameof(CaptureComparisonText)); } }
                    catch (Exception ex) { Logger.Warning($"Failed to read baseline capture: {ex.Message}", "Performance"); }
                    if (SessionDetails?.GameSession?.Id == capture.SessionId) LoadSessionPerformance(capture.SessionId);
                }

                string statusKey = capture.Statistics == null ? "Perf_NoFramesCaptured" : capture.Metric == FrameMetric.Submitted ? "Perf_CompleteSubmitted" : "Perf_Complete";
                ShowCaptureStatus(statusKey);
                if (triggeredByHotkey || triggeredByAuto)
                {
                    string message = capture.Statistics is { } s
                        ? string.Format(Loc["Perf_NotifyComplete"], displayName, s.AverageFps, FormatLow(s.OnePercentLow))
                        : Loc["Perf_NoFramesCaptured"];
                    NotifyIfEnabled("Veloce", message);
                }
            }
            catch (OperationCanceledException) { ShowCaptureStatus(cancellation.IsCancellationRequested ? "Perf_Cancelled" : "Perf_Error"); await RestoreExperimentPowerPlansAsync(); }
            catch (PresentMonPermissionException ex)
            {
                HandlePresentMonPermissionDenied(ex, triggeredByHotkey, triggeredByAuto);
                await RestoreExperimentPowerPlansAsync();
            }
            catch (Exception ex) { ShowCaptureStatus("Perf_Error", ex.Message); await RestoreExperimentPowerPlansAsync(); }
            finally
            {
                if (ReferenceEquals(_captureCancellation, cancellation)) _captureCancellation = null;
                _captureTask = null;
                lock (_captureHardwareLock) { _collectCaptureHardware = false; _captureHardware.Clear(); }
                RefreshCaptureTargets(); UpdateTelemetryDemand(); Notify(nameof(IsCapturingFrames), nameof(CanInstallPresentMon), nameof(LiveFrameDisplay)); PostToUI(CommandManager.InvalidateRequerySuggested);
            }
        }
        finally
        {
            adHocProcess?.Dispose();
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
