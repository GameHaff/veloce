using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Veloce.Core.Configuration;
using Veloce.Core.Models;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private DispatcherTimer? _monitoringSchedule;
    private GameMonitoringPolicy _appliedMonitoringPolicy;
    private int? _monitoringModeIndex;
    private string? _monitoringStartText;
    private string? _monitoringEndText;

    public GameMonitoringText MonitoringText => new(Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase));

    public int MonitoringModeIndex
    {
        get => _monitoringModeIndex ?? (Enum.IsDefined(Config.MonitoringMode) ? (int)Config.MonitoringMode : 0);
        set
        {
            if (!Enum.IsDefined((GameMonitoringMode)value) || _monitoringModeIndex == value) return;
            _monitoringModeIndex = value;
            Notify(nameof(MonitoringModeIndex), nameof(MonitoringUsesSchedule));
            RefreshUnsavedSettingsState();
        }
    }

    public bool MonitoringUsesSchedule => MonitoringModeIndex == (int)GameMonitoringMode.Scheduled;
    public string MonitoringStartText
    {
        get => _monitoringStartText ?? Config.MonitoringStart.ToString("HH:mm", CultureInfo.InvariantCulture);
        set { if (SetProperty(ref _monitoringStartText, value)) RefreshUnsavedSettingsState(); }
    }
    public string MonitoringEndText
    {
        get => _monitoringEndText ?? Config.MonitoringEnd.ToString("HH:mm", CultureInfo.InvariantCulture);
        set { if (SetProperty(ref _monitoringEndText, value)) RefreshUnsavedSettingsState(); }
    }

    public ICommand LaunchMonitoredGameCommand => field ??= new RelayCommand<GameProfile>(LaunchMonitoredGame,
        profile => !App.IsSafeMode && _gameDetectionEngine != null && profile is { IsEnabled: true, IsExecutableFound: true });

    private void SyncMonitoringSettingsFromConfig()
    {
        _monitoringModeIndex = null;
        _monitoringStartText = null;
        _monitoringEndText = null;
        Notify(nameof(MonitoringModeIndex), nameof(MonitoringUsesSchedule), nameof(MonitoringStartText), nameof(MonitoringEndText));
    }

    private void StopMonitoringSchedule()
    {
        if (_monitoringSchedule == null) return;
        _monitoringSchedule.Stop();
        _monitoringSchedule.Tick -= OnMonitoringScheduleTick;
        _monitoringSchedule = null;
    }

    private void OnMonitoringScheduleTick(object? sender, EventArgs e)
    {
        if (_disposed || IsShuttingDown)
        {
            StopMonitoringSchedule();
            return;
        }
        RefreshScheduledDiscovery();
    }

    private bool TryPrepareMonitoringSettings()
    {
        if (MonitoringUsesSchedule)
        {
            string[] formats = ["HH:mm", "H:mm"];
            if (!TimeOnly.TryParseExact((MonitoringStartText ?? string.Empty).Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
                !TimeOnly.TryParseExact((MonitoringEndText ?? string.Empty).Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) ||
                start == end)
            { ShowError(MonitoringText["Title"], MonitoringText["InvalidTime"], MonitoringText["TimeHelp"]); return false; }
            (Config.MonitoringStart, Config.MonitoringEnd) = (start, end);
        }
        Config.MonitoringMode = (GameMonitoringMode)MonitoringModeIndex;
        return true;
    }

    private void ApplyMonitoringSettings()
    {
        _appliedMonitoringPolicy = new(Config.MonitoringMode, Config.MonitoringStart, Config.MonitoringEnd);
        RefreshScheduledDiscovery();
        RunOnUI(() =>
        {
            StopMonitoringSchedule();
            if (_disposed || IsShuttingDown || App.IsSafeMode || _gameDetectionEngine == null || _appliedMonitoringPolicy.Mode != GameMonitoringMode.Scheduled) return;
            var disp = Application.Current?.Dispatcher;
            if (disp != null && (disp.HasShutdownStarted || disp.HasShutdownFinished)) return;
            _monitoringSchedule = disp != null
                ? new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, OnMonitoringScheduleTick, disp)
                : new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
            if (disp == null)
            {
                _monitoringSchedule.Tick += OnMonitoringScheduleTick;
                _monitoringSchedule.Start();
            }
        });
    }

    private void RefreshScheduledDiscovery() => _gameDetectionEngine?.SetDiscoveryEnabled(
        !App.IsSafeMode && _appliedMonitoringPolicy.AllowsDiscovery(TimeOnly.FromDateTime(DateTime.Now)));

    private void LaunchMonitoredGame(GameProfile? profile)
    {
        if (App.IsSafeMode || _gameDetectionEngine == null || profile is not { IsEnabled: true, IsExecutableFound: true }) return;
        Process? process = null;
        try
        {
            var file = Path.GetFullPath(profile.ExecutablePath);
            process = Process.Start(new ProcessStartInfo(file)
            {
                Arguments = profile.LaunchArguments ?? string.Empty, WorkingDirectory = Path.GetDirectoryName(file) ?? string.Empty, UseShellExecute = true
            });
            if (process == null || !_gameDetectionEngine.TrackLaunchedGame(profile, process))
            { ShowError(MonitoringText["Title"], MonitoringText["CouldNotWatch"], MonitoringText["HandoffHelp"]); return; }
            process = null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        { ShowError(MonitoringText["Title"], MonitoringText["CouldNotLaunch"], ex.Message); }
        finally { process?.Dispose(); }
    }
}

public sealed class GameMonitoringText(bool korean)
{
    public string this[string key] => (korean, key) switch
    {
        (true, "Title") => "게임 감시", (true, "Always") => "상시 감시",
        (true, "Scheduled") => "지정 시간에만 감시", (true, "LaunchOnly") => "벨로체에서 실행한 게임만 감시",
        (true, "Start") => "시작 시각", (true, "End") => "종료 시각",
        (true, "TimeHelp") => "Windows 현지 시각을 24시간제(HH:mm)로 입력하세요. 종료 시각이 더 이르면 다음 날 종료됩니다.",
        (true, "ScheduleHelp") => "감시 시간이 끝나도 이미 감지한 게임은 종료까지 추적합니다.",
        (true, "LaunchGame") => "실행 및 감시", (true, "InvalidTime") => "서로 다른 유효한 시작·종료 시각을 입력하세요.",
        (true, "CouldNotLaunch") => "게임을 실행할 수 없습니다.", (true, "CouldNotWatch") => "실행한 게임 프로세스를 확인하지 못했습니다.",
        (true, "HandoffHelp") => "런처가 별도 게임 프로세스를 시작하는 경우 해당 실행 파일을 직접 등록하거나 상시 감시를 사용하세요.",
        (_, "Title") => "Game monitoring", (_, "Always") => "Always monitor",
        (_, "Scheduled") => "Monitor during scheduled hours", (_, "LaunchOnly") => "Only games launched from Veloce",
        (_, "Start") => "Start time", (_, "End") => "End time",
        (_, "TimeHelp") => "Use Windows local time in 24-hour format (HH:mm). An earlier end time falls on the following day.",
        (_, "ScheduleHelp") => "Games already detected remain tracked until they exit.",
        (_, "LaunchGame") => "Launch and monitor", (_, "InvalidTime") => "Enter two different valid start and end times.",
        (_, "CouldNotLaunch") => "Veloce could not launch the game.", (_, "CouldNotWatch") => "Veloce could not verify the launched game process.",
        (_, "HandoffHelp") => "If the launcher starts a separate game process, register that executable directly or use always-on monitoring.",
        _ => key
    };
}
