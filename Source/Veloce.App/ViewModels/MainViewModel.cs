using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using Veloce.App.Controls;
using Veloce.Cleaner;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.Core.State;
using Veloce.GameDetection;
using Veloce.GameDetection.Discovery;
using Veloce.Hardware;
using Veloce.Management;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;

namespace Veloce.App.ViewModels;

public class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        try
        {
            var disp = Application.Current?.Dispatcher;
            if (disp != null)
            {
                if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
                if (!disp.CheckAccess()) { disp.BeginInvoke(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName))); return; }
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
        {
            Logger.Error($"PropertyChanged dispatch warning: {ex.Message}", "ViewModelBase");
        }
    }

    protected void Notify(params string[] names) { foreach (var n in names) OnPropertyChanged(n); }

    protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value)) return false;
        storage = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected virtual bool IsShuttingDown => false;

    private static void DispatchCore(Action action, bool postOnly, bool shutdownBeginInvoke)
    {
        try
        {
            var disp = Application.Current?.Dispatcher;
            if (disp == null) { action(); return; }
            if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            if (disp.CheckAccess()) action();
            else if (postOnly || shutdownBeginInvoke) disp.BeginInvoke(action);
            else disp.Invoke(action);
        }
        catch (Exception ex) { Logger.Error($"Dispatcher invocation warning: {ex.Message}", "ViewModelBase"); }
    }

    protected void PostToUI(Action action) => DispatchCore(action, postOnly: true, shutdownBeginInvoke: false);
    protected void RunOnUI(Action action) => DispatchCore(action, postOnly: false, shutdownBeginInvoke: IsShuttingDown);

    protected async Task RunOnUIAsync(Action action)
    {
        try
        {
            var disp = Application.Current?.Dispatcher;
            if (disp == null) { action(); return; }
            if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            if (disp.CheckAccess()) action();
            else if (IsShuttingDown) _ = disp.BeginInvoke(action);
            else await disp.InvokeAsync(action);
        }
        catch (Exception ex) { Logger.Error($"Dispatcher async invocation warning: {ex.Message}", "ViewModelBase"); }
    }
}

public class RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null) : ICommand
{
    private readonly Action<object?> _execute = execute ?? throw new ArgumentNullException(nameof(execute));
    public bool CanExecute(object? parameter) => canExecute == null || canExecute(parameter);
    public void Execute(object? parameter) => _execute(parameter);
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
}

public class RelayCommand<T>(Action<T?> execute, Predicate<T?>? canExecute = null) : ICommand
{
    private readonly Action<T?> _execute = execute ?? throw new ArgumentNullException(nameof(execute));
    public bool CanExecute(object? parameter) => canExecute == null || (parameter is T t && canExecute(t));
    public void Execute(object? parameter) => _execute(parameter is T t ? t : default);
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
}

public enum CleanerStage { ReadyToScan, Scanning, CleanableSummary, CleanCompleted }

public partial class MainViewModel : ViewModelBase, IDisposable
{
    public LocalizationManager Loc => LocalizationManager.Instance;

    private readonly VeloceStateMachine _stateMachine;
    private HardwareMonitorEngine? _hardwareEngine;
    private GameProfileRepository? _gameRepo;
    private GameDetectionEngine? _gameDetectionEngine;
    private GameDiscoveryEngine? _discoveryEngine;
    private SnapshotEngine? _snapshotEngine;
    private CrashRecoveryEngine? _recoveryEngine;
    private BoostEngine? _boostEngine;
    private DebloatViewModel? _debloatViewModel;
    private CleanerViewModel? _cleanerViewModel;
    private ServiceManager? _serviceManager;
    private SecurityScanner? _securityScanner;
    private StartupManager? _startupManager;
    private int _shutdownStarted, _busyDepth, _settingsNoticeVersion;
    private bool _disposed, _pageDataReady;
    protected override bool IsShuttingDown => Volatile.Read(ref _shutdownStarted) != 0;

    public DebloatViewModel DebloatVM => _debloatViewModel ??= InitChild(new DebloatViewModel { SetBusyAction = UpdatePageBusy, ShowErrorAction = ShowError });
    public CleanerViewModel CleanerVM => _cleanerViewModel ??= InitChild(new CleanerViewModel { SetBusyAction = UpdatePageBusy });

    private T InitChild<T>(T vm) where T : INotifyPropertyChanged
    {
        vm.PropertyChanged += (_, e) => { if (!string.IsNullOrEmpty(e.PropertyName)) OnPropertyChanged(e.PropertyName); };
        return vm;
    }

    private readonly object _gamesLock = new(), _filteredGamesLock = new(), _snapshotsLock = new(), _logsLock = new(),
        _optimizersLock = new(), _servicesLock = new(), _securityLock = new(), _startupLock = new(), _boostResultsLock = new();
    private CancellationTokenSource? _discoveryCts;
    private readonly HashSet<string> _loadedPages = new(StringComparer.Ordinal);
    private string _selectedTheme = "Dark";

    public ObservableCollection<GameProfile> Games { get; } = [];
    public ObservableCollection<GameProfile> FilteredGames { get; } = [];
    public ObservableCollection<SnapshotRecord> Snapshots { get; } = [];
    public ObservableCollection<string> RecentLogs { get; } = [];
    public ObservableCollection<IOptimizer> Optimizers { get; } = [];
    public ObservableCollection<AppxPackageItem> DebloatPackages => DebloatVM.DebloatPackages;
    public ICollectionView? DebloatItemsView => DebloatVM.DebloatItemsView;
    public string DebloatSearchResultText => DebloatVM.DebloatSearchResultText;
    public string CurrentDebloatFilter => DebloatVM.CurrentDebloatFilter;
    public ObservableCollection<WindowsServiceItem> Services { get; } = [];
    public ObservableCollection<DetectedSecurityModule> SecurityModules { get; } = [];
    public ObservableCollection<StartupItem> StartupItems { get; } = [];
    public ObservableCollection<CleanerCategoryResult> CleanerResults => CleanerVM.CleanerResults;
    public ObservableCollection<OptimizationResult> LastBoostResults { get; } = [];
    public ObservableCollection<WindowsServiceItem> FilteredServices { get; } = [];
    public ObservableCollection<StartupItem> FilteredStartupItems { get; } = [];
    public ObservableCollection<string> AvailableThemes { get; } = ["Dark", "Light", "System"];

    public ItemExplanation? SelectedDrawerItem
    {
        get => field;
        set
        {
            if (!SetProperty(ref field, value)) return;
            if (value == null && IsDrawerOpen) IsDrawerOpen = false;
        }
    }
    public bool IsDrawerOpen { get => field; set => SetProperty(ref field, value && SelectedDrawerItem != null); }
    public string DebloatSearchQuery { get => DebloatVM.DebloatSearchQuery; set => DebloatVM.DebloatSearchQuery = value; }
    public string DebloatFilter { get => DebloatVM.CurrentDebloatFilter; set { if (DebloatVM.SetDebloatFilterCommand.CanExecute(value)) DebloatVM.SetDebloatFilterCommand.Execute(value); } }
    public string ServicesSearchQuery { get; set { if (SetProperty(ref field, value)) ApplyServicesFilters(); } } = "";
    public string ServicesFilter { get; set { if (SetProperty(ref field, value)) ApplyServicesFilters(); } } = "All";
    public string StartupSearchQuery { get; set { if (SetProperty(ref field, value)) ApplyStartupFilters(); } } = "";
    public string StartupFilter { get; set { if (SetProperty(ref field, value)) ApplyStartupFilters(); } } = "All";

    public string CurrentView
    {
        get => field;
        set
        {
            if (!SetProperty(ref field, value)) return;
            if (IsDrawerOpen) IsDrawerOpen = false;
            if (value != "Snapshots") SetSessionDetails(null); else RefreshSessionHistory();
            UpdateTelemetryDemand();
            _ = LoadPageDataAsync(value);
            OnPropertyChanged(nameof(CurrentViewTitle));
        }
    } = "Dashboard";

    public string CurrentViewTitle => CurrentView switch
    {
        "Dashboard" => Loc["Nav_Dashboard"], "Performance" => Loc["Perf_Title"], "ScheduledTasks" => Loc["Task_Title"],
        "Boost" => Loc["Ui_Automation"], "Games" => Loc["Ui_GameLibrary"], "Optimizer" => Loc["Nav_Optimizer"],
        "Cleaner" => Loc["Nav_Cleaner"], "Debloat" => Loc["Nav_Debloat"], "Services" => Loc["Nav_Services"],
        "Security" => Loc["Nav_Security"], "Startup" => Loc["Nav_Startup"], "Snapshots" => Loc["Nav_Snapshots"],
        "Logs" => Loc["Ui_Activity"], "Settings" => Loc["Nav_Settings"], _ => CurrentView
    };

    public string CurrentPowerPlanDisplay
    {
        get
        {
            if (!Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)) return CurrentPowerPlan;
            if (CurrentPowerPlan.Contains("High", StringComparison.OrdinalIgnoreCase) || CurrentPowerPlan.Contains("고성능")) return Loc["PowerPlan_High"];
            if (CurrentPowerPlan.Contains("Balanced", StringComparison.OrdinalIgnoreCase) || CurrentPowerPlan.Contains("균형")) return Loc["PowerPlan_Balanced"];
            if (CurrentPowerPlan.Contains("Saver", StringComparison.OrdinalIgnoreCase) || CurrentPowerPlan.Contains("절전")) return Loc["PowerPlan_PowerSaver"];
            if (CurrentPowerPlan.Contains("Ultimate", StringComparison.OrdinalIgnoreCase) || CurrentPowerPlan.Contains("최고")) return Loc["PowerPlan_Ultimate"];
            return CurrentPowerPlan;
        }
    }

    public string GamePriorityDisplay => Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? Loc["Priority_High"] : "High";
    public string ProfileDisplay => Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? Loc["Profile_Gaming"] : "Gaming";
    public OptimizationState CurrentState { get; set => SetProperty(ref field, value); } = OptimizationState.Idle;
    public string StatusDisplay { get; set => SetProperty(ref field, value); } = "SYSTEM READY";
    public string ActiveGameName { get; set => SetProperty(ref field, value); } = "";
    public string CurrentPowerPlan { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(CurrentPowerPlanDisplay)); } } = "Balanced";
    public bool IsFirstRun { get; set => SetProperty(ref field, value); }
    public string HardwareSummary { get; set => SetProperty(ref field, value); } = "Scanning hardware...";
    public double CpuUsage { get; set => SetProperty(ref field, value); }
    public double RamUsage { get; set => SetProperty(ref field, value); }
    public double GpuUsage { get; set => SetProperty(ref field, value); }
    public string CpuDetails { get; set => SetProperty(ref field, value); } = "Processor";
    public string RamDetails { get; set => SetProperty(ref field, value); } = "Memory";
    public string GpuDetails { get; set => SetProperty(ref field, value); } = "DirectX Adapter";
    public double? CpuClockGhz { get; private set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(HasCpuClockGhz)); } }
    public bool HasCpuClockGhz => CpuClockGhz.HasValue;
    public double? DashboardCpuUsage { get; private set => SetProperty(ref field, value); }
    public double? DashboardGpuUsage { get; private set => SetProperty(ref field, value); }
    private readonly Queue<double> _cpuHistory = new(64), _ramHistory = new(64), _gpuHistory = new(64);
    public List<double>? CpuSparklineValues { get; private set => SetProperty(ref field, value); }
    public List<double>? RamSparklineValues { get; private set => SetProperty(ref field, value); }
    public List<double>? GpuSparklineValues { get; private set => SetProperty(ref field, value); }
    private static List<double> AppendTelemetrySample(Queue<double> buffer, double value)
    {
        double clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;
        if (buffer.Count >= 60) buffer.Dequeue();
        buffer.Enqueue(clamped);
        return new List<double>(buffer);
    }
    public bool IsGameDetectionEnabled => !App.IsSafeMode && _gameDetectionEngine?.IsMonitoring == true;
    public GameProfile? DetectedGame => _gameDetectionEngine?.ActiveGameProfile;
    public IEnumerable<GameProfile> DashboardGames => Games.OrderByDescending(g => g.Id == DetectedGame?.Id).ThenByDescending(g => g.LastPlayed).ThenByDescending(g => g.LastDiscoveredAt).Take(4).ToArray();
    internal static bool IsInternalDiagnosticLog(string entry) =>
        string.IsNullOrWhiteSpace(entry)
        || entry.Contains("[DEBUG]", StringComparison.OrdinalIgnoreCase)
        || entry.Contains("[ThemeSnapshot]", StringComparison.Ordinal)
        || entry.Contains("[BOOT]", StringComparison.Ordinal)
        || entry.Contains("Applied theme:", StringComparison.Ordinal);
    public IEnumerable<string> DashboardActivity => RecentLogs.Where(l => !IsInternalDiagnosticLog(l)).Take(3).ToArray();
    public bool HasDashboardActivity => RecentLogs.Any(l => !IsInternalDiagnosticLog(l));
    public DashboardRestore DashboardRestoreState => DashboardRestore.From(Snapshots);
    public string DashboardRestoreStatus => DashboardRestoreState.GetStatus(Loc);
    public bool IsLobbyWaiting => !App.IsSafeMode && _gameDetectionEngine?.IsAnySessionInLobby == true;
    public DashboardSession DashboardFlow => DashboardSession.Describe(Loc, CurrentState, App.IsSafeMode, IsGameDetectionEnabled, false,
        Config.EnableAutoRestore && DetectedGame?.AutoRestore == true && _activeGameSession?.Snapshot?.IsActive == true, DetectedGame?.Name, DashboardRestoreState, IsLobbyWaiting);

    public bool HasUnfinishedSessions { get; set { if (SetProperty(ref field, value)) Notify(nameof(HasRecoveryBanner), nameof(RecoveryReasonText)); } }
    public bool HasRecoveryBanner => CurrentState == OptimizationState.RecoveryRequired || HasUnfinishedSessions;
    public string RecoveryReasonText
    {
        get
        {
            if (_snapshotEngine?.HasUnreadableSnapshots == true)
                return Loc["Recovery_Reason_Unreadable"];
            var snaps = _snapshotEngine != null ? ReadSnapshots().ToArray() : [];
            if (snaps.FirstOrDefault(s => s.RecoveryRequired) is { } failed)
                return string.Format(Loc["Recovery_Reason_FailedRestore"], failed.GameName, failed.Items.Count(i => i.NeedsRestore));
            if (snaps.FirstOrDefault(s => !s.IsPersistent && s.IsActive && !s.IsRestored && s.Items.Any(i => i.NeedsRestore)) is { } unclosed && HasUnfinishedSessions)
                return string.Format(Loc["Recovery_Reason_UnclosedSession"], unclosed.GameName, unclosed.Items.Count(i => i.NeedsRestore));
            return string.Empty;
        }
    }
    public int LobbyIdleRestoreMinutes
    {
        get => Config.LobbyIdleRestoreMinutes <= 0 ? 0 : Math.Clamp(Config.LobbyIdleRestoreMinutes, 5, 240);
        set
        {
            int normalized = value <= 0 ? 0 : Math.Clamp(value, 5, 240);
            if (Config.LobbyIdleRestoreMinutes == normalized) return;
            Config.LobbyIdleRestoreMinutes = normalized;
            if (_gameDetectionEngine != null) _gameDetectionEngine.LobbyIdleRestoreMinutes = normalized;
            ConfigurationManager.Save(Config);
            Notify(nameof(LobbyIdleRestoreMinutes), nameof(IsLobbyIdle30), nameof(IsLobbyIdle60), nameof(IsLobbyIdleOff));
        }
    }
    public bool IsLobbyIdle30 => LobbyIdleRestoreMinutes == 30;
    public bool IsLobbyIdle60 => LobbyIdleRestoreMinutes == 60;
    public bool IsLobbyIdleOff => LobbyIdleRestoreMinutes == 0;
    public ICommand SetLobbyIdleRestoreMinutesCommand => field ??= new RelayCommand(p =>
    {
        if (p is int m) LobbyIdleRestoreMinutes = m;
        else if (int.TryParse(p?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
            LobbyIdleRestoreMinutes = parsed;
    });
    internal Action<string>? SetTrayTooltipAction { get; set; }
    private void UpdateTrayTooltip()
    {
        string tip = IsLobbyWaiting && _gameDetectionEngine?.LobbyGameProfile is { } lobbyGame
            ? string.Format(Loc["Tray_TooltipLobbyWaiting"], lobbyGame.Name)
            : "Veloce";
        SetTrayTooltipAction?.Invoke(tip);
    }
    public bool IsBusy { get; set => SetProperty(ref field, value); }
    public string BusyMessage { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(BusyDisplayMessage)); } } = "";
    public string BusyDisplayMessage => string.IsNullOrWhiteSpace(BusyMessage)
        ? Loc["Common_Loading"]
        : BusyMessage.Contains("...", StringComparison.Ordinal) || BusyMessage.EndsWith('…')
            ? BusyMessage
            : string.Format(Loc["Common_BusyFormat"], BusyMessage);
    public bool IsLastBoostResultsEmpty => LastBoostResults.Count == 0;
    public bool IsDebloatScanning => DebloatVM.IsDebloatScanning;
    public bool IsDebloatPackagesEmpty => DebloatVM.IsDebloatPackagesEmpty;
    private bool _hasScannedSecurity;
    public bool IsSecurityReadyToScan => !_hasScannedSecurity && SecurityModules.Count == 0;
    public bool IsSecurityEmpty => _hasScannedSecurity && SecurityModules.Count == 0;
    public bool IsGameScanning { get; set => SetProperty(ref field, value); }
    private int? _lastScannedGameCount;
    public string DiscoveryStatusText { get; set => SetProperty(ref field, value); } = "";
    public string CurrentGameFilter { get; set => SetProperty(ref field, value); } = "All";
    public string GameSearchQuery { get; set { if (SetProperty(ref field, value)) ApplyGameFilters(); } } = "";
    public CleanerStage CleanerStage => CleanerVM.CleanerStage;
    public bool IsCleanerReadyToScan => CleanerVM.IsCleanerReadyToScan;
    public bool IsCleanerScanning => CleanerVM.IsCleanerScanning;
    public bool IsCleanerEmpty => CleanerVM.IsCleanerEmpty;
    public string CleanableBytesFormatted => CleanerVM.CleanableBytesFormatted;
    public string FreedBytesFormatted => CleanerVM.FreedBytesFormatted;
    public long SkippedFilesCount => CleanerVM.SkippedFilesCount;
    public string CleanerFreedSummary => CleanerVM.CleanerFreedSummary;
    public bool HasErrorMessage { get; set => SetProperty(ref field, value); }
    public string ErrorTitle { get; set => SetProperty(ref field, value); } = "";
    public string ErrorSummary { get; set => SetProperty(ref field, value); } = "";
    public string ErrorDetails { get; set => SetProperty(ref field, value); } = "";
    private string? _activeErrorTitleKey;
    private string _activeErrorTitleRaw = "";
    private string? _activeErrorSummaryKey;
    private string _activeErrorSummaryRaw = "";
    private string? _activeErrorDetailsKey;
    private string _activeErrorDetailsRaw = "";
    private string[]? _activeErrorDetailsArgs;
    private CancellationTokenSource? _updateCheckCts;
    private Veloce.Core.Updates.UpdateCheckStatus? _lastUpdateCheckStatus;
    internal Func<string, CancellationToken, Task<Veloce.Core.Updates.UpdateCheckOutcome>>? UpdateCheckerOverride { get; set; }
    public bool HasUpdateAvailable { get; private set => SetProperty(ref field, value); }
    public bool IsCheckingForUpdates
    {
        get => field;
        private set
        {
            if (SetProperty(ref field, value))
            {
                Notify(nameof(CheckForUpdatesButtonText), nameof(UpdateStatusMessage), nameof(HasUpdateStatusMessage));
                PostToUI(CommandManager.InvalidateRequerySuggested);
            }
        }
    }
    public bool UpdateIsPrerelease { get; private set { if (SetProperty(ref field, value)) { OnPropertyChanged(nameof(UpdateBannerMessage)); OnPropertyChanged(nameof(UpdateStatusMessage)); } } }
    public string UpdateLatestVersion { get; private set { if (SetProperty(ref field, value)) { OnPropertyChanged(nameof(UpdateBannerMessage)); OnPropertyChanged(nameof(UpdateStatusMessage)); } } } = "";
    public string UpdateReleaseUrl { get; private set; } = "";
    public string UpdateBannerMessage => string.IsNullOrEmpty(UpdateLatestVersion) ? string.Empty : string.Format(Loc[UpdateIsPrerelease ? "Update_AvailablePrereleaseBanner" : "Update_AvailableBanner"], UpdateLatestVersion);
    public string UpdateChannelDisplay => Veloce.Core.Updates.GitHubReleaseUpdateChecker.IsPrereleaseVersion(VersionDisplay) ? Loc["Update_Channel_Prerelease"] : Loc["Update_Channel_Stable"];
    public string CheckForUpdatesButtonText => IsCheckingForUpdates ? Loc["Update_CheckingBtn"] : Loc["Update_CheckNowBtn"];
    public string UpdateStatusMessage => IsCheckingForUpdates
        ? Loc["Update_CheckingStatus"]
        : _lastUpdateCheckStatus switch
        {
            Veloce.Core.Updates.UpdateCheckStatus.UpdateAvailable => UpdateBannerMessage,
            Veloce.Core.Updates.UpdateCheckStatus.UpToDate => string.Format(Loc["Update_UpToDate"], VersionDisplay),
            Veloce.Core.Updates.UpdateCheckStatus.Failed => Loc["Update_CheckFailed"],
            _ => string.Empty
        };
    public bool HasUpdateStatusMessage => !string.IsNullOrEmpty(UpdateStatusMessage);
    public bool SettingsSavedNoticeVisible { get; set => SetProperty(ref field, value); }
    private (GameMonitoringMode Mode, TimeOnly Start, TimeOnly End, bool AutoRestore, bool Notifications, bool StartMinimized) _savedSettingsSnapshot;
    public bool HasUnsavedSettings { get; set => SetProperty(ref field, value); }
    public bool IsSafeModeActive => App.IsSafeMode;
    public string VersionDisplay => "v2.0.0-rc.4";
    public string DeploymentDisplay => File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Veloce.dll")) ? "Framework Release" : "Standalone Single-File";
    public AppConfig Config => ConfigurationManager.Current;
    public string DebloatLastUpdated { get => DebloatVM.DebloatLastUpdated; set => DebloatVM.DebloatLastUpdated = value; }
    public string ServicesLastUpdated { get; private set; } = "--:--:--";
    public string StartupLastUpdated { get; private set; } = "--:--:--";
    public string SecurityLastUpdated { get; private set; } = "--:--:--";
    public string CleanerLastUpdated { get => CleanerVM.CleanerLastUpdated; set => CleanerVM.CleanerLastUpdated = value; }
    public string SelectedTheme
    {
        get => _selectedTheme;
        set { if (!string.IsNullOrWhiteSpace(value) && SetProperty(ref _selectedTheme, value)) { Config.Theme = value; ConfigurationManager.Save(Config); App.ApplyTheme(_selectedTheme); } }
    }
    public string SelectedUiAnimationMode
    {
        get => MotionSettings.NormalizeMode(Config.UiAnimationMode);
        set
        {
            string normalized = MotionSettings.NormalizeMode(value);
            if (string.Equals(MotionSettings.NormalizeMode(Config.UiAnimationMode), normalized, StringComparison.Ordinal)) return;
            Config.UiAnimationMode = normalized;
            ConfigurationManager.Save(Config);
            Motion.Settings.SetMode(normalized);
            Notify(nameof(SelectedUiAnimationMode), nameof(IsUiAnimationSystem), nameof(IsUiAnimationOn), nameof(IsUiAnimationOff));
        }
    }
    public bool IsUiAnimationSystem => string.Equals(SelectedUiAnimationMode, "System", StringComparison.Ordinal);
    public bool IsUiAnimationOn => string.Equals(SelectedUiAnimationMode, "On", StringComparison.Ordinal);
    public bool IsUiAnimationOff => string.Equals(SelectedUiAnimationMode, "Off", StringComparison.Ordinal);
    public bool IsKoreanLanguage => Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
    public bool IsEnglishLanguage => !IsKoreanLanguage;

    public ICommand NavigateCommand => field ??= new RelayCommand(p => { SetSessionDetails(null); CurrentView = p?.ToString() ?? "Dashboard"; });
    public ICommand OpenLastSessionCommand => field ??= new RelayCommand(_ => { SetSessionDetails(LastGameSession?.Id); CurrentView = "Snapshots"; });
    public ICommand CloseSessionDetailsCommand => field ??= new RelayCommand(_ => SetSessionDetails(null));
    public ICommand DismissFirstRunCommand => field ??= new RelayCommand(_ => IsFirstRun = false);
    public ICommand DismissErrorCommand => field ??= new RelayCommand(_ => HasErrorMessage = false);
    public ICommand DismissUpdateCommand => field ??= new RelayCommand(_ => HasUpdateAvailable = false);
    public ICommand OpenUpdateReleaseCommand => field ??= new RelayCommand(_ => OpenUpdateReleasePage(), _ => !string.IsNullOrWhiteSpace(UpdateReleaseUrl));
    public ICommand CheckForUpdatesCommand => field ??= new RelayCommand(async _ => await CheckForUpdatesAsync(userInitiated: true), _ => !IsCheckingForUpdates);
    public ICommand OpenDrawerCommand => field ??= new RelayCommand(OpenItemDrawer);
    public ICommand CloseDrawerCommand => field ??= new RelayCommand(_ => IsDrawerOpen = false);
    public ICommand SelectAllCleanerCommand => CleanerVM.SelectAllCleanerCommand;
    public ICommand DeselectAllCleanerCommand => CleanerVM.DeselectAllCleanerCommand;
    public ICommand ToggleCleanerItemCommand => CleanerVM.ToggleCleanerItemCommand;
    public ICommand ScanCleanerCommand => CleanerVM.ScanCleanerCommand;
    public ICommand ExecuteCleanCommand => CleanerVM.ExecuteCleanCommand;
    public ICommand SetDebloatFilterCommand => DebloatVM.SetDebloatFilterCommand;
    public ICommand RefreshDebloatCommand => DebloatVM.RefreshDebloatCommand;
    public ICommand RemoveDebloatPackageCommand => field ??= new RelayCommand<AppxPackageItem>(async p => { if (p != null) await DebloatVM.RemoveDebloatPackageAsync(p); });
    public ICommand SetServicesFilterCommand => field ??= new RelayCommand(p => ServicesFilter = p?.ToString() ?? "All");
    public ICommand SetStartupFilterCommand => field ??= new RelayCommand(p => StartupFilter = p?.ToString() ?? "All");
    public ICommand OneClickBoostCommand => field ??= new RelayCommand(async _ => await ExecuteOneClickBoostAsync());
    public ICommand OneClickCleanCommand => field ??= new RelayCommand(async _ => await ExecuteOneClickCleanAsync());
    public ICommand OneClickRestoreCommand => field ??= new RelayCommand(async _ => await ExecuteOneClickRestoreAsync());
    public ICommand StartBoostCommand => field ??= new RelayCommand(async p => await ExecuteBoostForProfileAsync(p as GameProfile));
    public ICommand StopRestoreCommand => field ??= new RelayCommand(async _ => await ExecuteRestoreAsync());
    public ICommand RestoreSingleOptimizerCommand => field ??= new RelayCommand<IOptimizer>(async o => await RestoreSingleOptimizerAsync(o));
    public ICommand ScanGamesCommand => field ??= new RelayCommand(async _ => await ScanGamesAsync());
    public ICommand CancelScanGamesCommand => field ??= new RelayCommand(_ => CancelGameScan());
    public ICommand FilterGamesCommand => field ??= new RelayCommand(p => SetGameFilter(p?.ToString() ?? "All"));
    public ICommand OpenDashboardGameCommand => field ??= new RelayCommand<GameProfile>(g => { if (g != null) OpenGameSearch(g.Name); });
    public ICommand AddGameCommand => field ??= new RelayCommand(_ => AddNewGameManually());
    public ICommand DeleteGameCommand => field ??= new RelayCommand<GameProfile>(DeleteGame);
    public ICommand ToggleAutoBoostCommand => field ??= new RelayCommand<GameProfile>(ToggleAutoBoost);
    public ICommand RefreshServicesCommand => field ??= new RelayCommand(async _ => await RefreshServicesAsync());
    public ICommand StopServiceCommand => field ??= new RelayCommand<WindowsServiceItem>(async s => await StopServiceAsync(s));
    public ICommand StartServiceCommand => field ??= new RelayCommand<WindowsServiceItem>(async s => await StartServiceAsync(s));
    public ICommand RefreshSecurityCommand => field ??= new RelayCommand(async _ => await RefreshSecurityAsync());
    public ICommand LaunchUninstallerCommand => field ??= new RelayCommand<DetectedSecurityModule>(LaunchUninstaller, m => m?.HasOfficialUninstaller == true);
    public ICommand VerifySecurityModuleCommand => field ??= new RelayCommand<DetectedSecurityModule>(async m => await VerifySecurityModuleAsync(m));
    public ICommand RefreshStartupCommand => field ??= new RelayCommand(async _ => await RefreshStartupAsync());
    public ICommand ToggleStartupItemCommand => field ??= new RelayCommand<StartupItem>(async i => await ToggleStartupItemAsync(i));
    public ICommand RestoreSnapshotCommand => field ??= new RelayCommand<SnapshotRecord>(async s => await RestoreSnapshotAsync(s));
    public ICommand RestoreAllSnapshotsCommand => field ??= new RelayCommand(async _ => await RestoreAllSnapshotsAsync());
    public ICommand RecoverCrashSessionCommand => field ??= new RelayCommand(async _ => await RecoverCrashSessionAsync());
    public ICommand RefreshLogsCommand => field ??= new RelayCommand(_ => RefreshLogs());
    public ICommand ClearLogsCommand => field ??= new RelayCommand(_ => ClearLogs());
    public ICommand ExportLogsCommand => field ??= new RelayCommand(_ => ExportLogs());
    public ICommand SaveSettingsCommand => field ??= new RelayCommand(_ => SaveSettings());
    public ICommand SwitchLanguageCommand => field ??= new RelayCommand(p => SwitchLanguage(p?.ToString() ?? "ko-KR"));
    public ICommand SetUiAnimationModeCommand => field ??= new RelayCommand(p => SelectedUiAnimationMode = p?.ToString() ?? "System");

    public MainViewModel() : this(null, null) { }

    internal MainViewModel(SnapshotEngine? snapshots, BoostEngine? boostEngine)
    {
        _snapshotEngine = snapshots; _boostEngine = boostEngine;
        if (!string.IsNullOrWhiteSpace(Config.Theme)) _selectedTheme = Config.Theme;
        Motion.Settings.SetMode(Config.UiAnimationMode);
        RecentLogs.CollectionChanged += (_, _) => Notify(nameof(DashboardActivity), nameof(HasDashboardActivity));
        LastBoostResults.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsLastBoostResultsEmpty));
        DiscoveryStatusText = Loc["Games_Subtitle"];
        foreach (var (col, gate) in new (IEnumerable, object)[]
        {
            (Games, _gamesLock), (FilteredGames, _filteredGamesLock), (Snapshots, _snapshotsLock), (RecentLogs, _logsLock),
            (Optimizers, _optimizersLock), (Services, _servicesLock), (SecurityModules, _securityLock), (StartupItems, _startupLock),
            (LastBoostResults, _boostResultsLock), (FilteredServices, _servicesLock), (FilteredStartupItems, _startupLock),
            (OptimizerCards, _optimizerCardsLock), (FilteredOptimizerCards, _optimizerCardsLock),
            (SessionOptimizerCards, _optimizerCardsLock), (ChangeHistoryEntries, _recoveryLock), (LegacyBackupEntries, _recoveryLock)
        }) BindingOperations.EnableCollectionSynchronization(col, gate);

        _stateMachine = new VeloceStateMachine();
        _stateMachine.StateChanged += OnStateChanged;
        UpdateStatusDisplay();
        CaptureSavedSettingsSnapshot();
        if (snapshots != null) { ReloadSnapshots(); ReloadOptimizers(); ReloadRecoveryLedgers(); return; }
        Task.Run(async () => { await Task.Delay(100); await InitializeAsync(); });
    }

    private async Task InitializeAsync()
    {
        try
        {
            var c = await BackgroundInitializationManager.InitializeSubsystemsAsync().ConfigureAwait(false);
            if (_disposed || IsShuttingDown)
            {
                TryIgnore(() => c.HardwareEngine?.Dispose());
                TryIgnore(() => c.GameDetectionEngine?.Dispose());
                return;
            }
            (_hardwareEngine, _gameRepo, _gameDetectionEngine, _discoveryEngine, _snapshotEngine, _recoveryEngine, _boostEngine, _serviceManager, _securityScanner, _startupManager) =
                (c.HardwareEngine, c.GameRepo, c.GameDetectionEngine, c.DiscoveryEngine, c.SnapshotEngine, c.RecoveryEngine, c.BoostEngine, c.ServiceManager, c.SecurityScanner, c.StartupManager);
            if (_hardwareEngine != null) _hardwareEngine.TelemetryUpdated += OnTelemetryUpdated;
            RunOnUI(UpdateTelemetryDemand);
            if (!App.IsSafeMode && _gameDetectionEngine != null)
            {
                _gameDetectionEngine.LobbyIdleRestoreMinutes = Config.LobbyIdleRestoreMinutes;
                _gameDetectionEngine.GameStarted += (p, proc, s) => RunOnUI(() => { RefreshDashboardState(); UpdateTrayTooltip(); _ = OnGameStartedAsync(p, proc, s); });
                _gameDetectionEngine.GameExited += (p, s) => RunOnUI(() => { RefreshDashboardState(); UpdateTrayTooltip(); _ = OnGameExitedAsync(p, s); });
                _gameDetectionEngine.GameEnteredLobby += (p, s) => RunOnUI(() => { RefreshDashboardState(); UpdateTrayTooltip(); AddLog(string.Format(Loc["Session_LobbyWaitingLog"], p.Name)); });
                _gameDetectionEngine.GameRejoinedFromLobby += (p, proc, s) => RunOnUI(() => { RefreshDashboardState(); UpdateTrayTooltip(); _ = OnGameRejoinedFromLobbyAsync(p, proc, s); });
                _gameDetectionEngine.LobbyIdleTimeoutExpired += (p, s) => RunOnUI(() => { var msg = string.Format(Loc["Session_LobbyTimeoutRestored"], p.Name); AddLog(msg); NotifyIfEnabled("Veloce", msg); });
                _gameDetectionEngine.MonitoringChanged += () => RunOnUI(() => { RefreshDashboardState(); UpdateTrayTooltip(); });
            }
            RefreshDashboardState(); Loc.LanguageChanged += OnLanguageChanged;
            ReloadGameProfiles(); ReloadSnapshots(); ReloadOptimizers(); RefreshLogs();
            if (_recoveryEngine != null && _recoveryEngine.HasUnfinishedSessions(out _))
            {
                await RunOnUIAsync(() => HasUnfinishedSessions = true);
                if (_snapshotEngine?.HasUnreadableSnapshots == true) AddLog(Loc["Experiment_Journal"]);
                _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
            }
            await RunOnUIAsync(() =>
            {
                if (_disposed || IsShuttingDown) return;
                if (!App.IsSafeMode) ApplyMonitoringSettings();
                RefreshDashboardState();
                HardwareSummary = $"{Environment.ProcessorCount} Cores | Windows {Environment.OSVersion.Version.Major} (Build {Environment.OSVersion.Version.Build})";
                UpdateStatusDisplay();
            });
            await QueryActivePowerPlanAsync().ConfigureAwait(false);
            if (_disposed || IsShuttingDown)
            {
                TryIgnore(() => _hardwareEngine?.Dispose());
                TryIgnore(() => _gameDetectionEngine?.Dispose());
                return;
            }
            await RunOnUIAsync(() => { if (!_disposed && !IsShuttingDown) { _pageDataReady = true; _ = LoadPageDataAsync(CurrentView); } });
            if (!App.IsSafeMode && !_disposed && !IsShuttingDown) _ = CheckForUpdatesAsync();
        }
        catch (Exception ex) { Logger.Error($"Subsystem initialization warning: {ex.Message}", "MainViewModel"); }
    }

    private void RefreshDashboardState()
    {
        if (_hardwareEngine != null) { _hardwareEngine.ForegroundGameActive = DetectedGame != null; RunOnUI(UpdateTelemetryDemand); }
        RefreshCaptureTargets();
        Notify(nameof(IsGameDetectionEnabled), nameof(IsLobbyWaiting), nameof(DetectedGame), nameof(DashboardGames), nameof(DashboardFlow), nameof(HasRecoveryBanner), nameof(RecoveryReasonText));
    }

    private void RefreshDashboardSnapshots() { Notify(nameof(DashboardRestoreState), nameof(DashboardRestoreStatus), nameof(DashboardFlow)); RefreshGameSessionDisplay(); }
    internal void OpenGameSearch(string query) { CurrentGameFilter = "All"; GameSearchQuery = query; ApplyGameFilters(); CurrentView = "Games"; }

    private void OnTelemetryUpdated(HardwareTelemetryData data)
    {
        if (_disposed || IsShuttingDown) return;
        double? safeCpu = data.IsCpuSupported && double.IsFinite(data.CpuUsagePercent) ? Math.Clamp(data.CpuUsagePercent, 0, 100) : null;
        double? safeGpu = data.IsGpuSupported && double.IsFinite(data.GpuUsagePercent) ? Math.Clamp(data.GpuUsagePercent, 0, 100) : null;
        double safeRamUsage = double.IsFinite(data.RamUsagePercent) ? Math.Clamp(data.RamUsagePercent, 0, 100) : 0;
        double? safeCpuClock = double.IsFinite(data.CpuSpeedGhz) && data.CpuSpeedGhz > 0 ? data.CpuSpeedGhz : null;
        double safeRamUsed = double.IsFinite(data.RamUsedGb) && data.RamUsedGb >= 0 ? data.RamUsedGb : 0;
        double safeRamTotal = double.IsFinite(data.RamTotalGb) && data.RamTotalGb > 0 ? data.RamTotalGb : 0;

        if (_collectCaptureHardware)
            RecordCaptureHardwareSample(new(new DateTimeOffset(data.Timestamp), safeCpu, safeGpu,
                safeRamTotal > 0 ? safeRamUsed : null, safeRamTotal > 0 ? safeRamTotal : null, data.CommitUsedGb, data.CommitLimitGb, data.OnBattery));

        PostToUI(() =>
        {
            if (_disposed || IsShuttingDown || !_telemetryVisible || CurrentView != "Dashboard") return;
            DashboardCpuUsage = safeCpu;
            if (safeCpu.HasValue) { CpuUsage = safeCpu.Value; CpuSparklineValues = AppendTelemetrySample(_cpuHistory, safeCpu.Value); }
            CpuClockGhz = safeCpuClock;
            RamUsage = safeRamUsage;
            GpuUsage = safeGpu ?? 0;
            RamSparklineValues = AppendTelemetrySample(_ramHistory, safeRamUsage);
            DashboardGpuUsage = safeGpu;
            if (safeGpu.HasValue) GpuSparklineValues = AppendTelemetrySample(_gpuHistory, safeGpu.Value);
            CpuDetails = safeCpu.HasValue ? $"{data.CpuName} ({safeCpu.Value:F0}%)" : data.CpuName;
            RamDetails = $"{safeRamUsed:F1} GB / {safeRamTotal:F1} GB";
            GpuDetails = safeGpu.HasValue ? $"{data.GpuName} ({safeGpu.Value:F0}%)" : data.GpuName;
        });
    }

    private void OnStateChanged(OptimizationState _, OptimizationState newState, string? detail) => RunOnUI(() =>
    { CurrentState = newState; ActiveGameName = _stateMachine.ActiveGameName ?? detail ?? ""; UpdateStatusDisplay(); Notify(nameof(DashboardFlow), nameof(HasRecoveryBanner), nameof(RecoveryReasonText)); });

    private void UpdateStatusDisplay() => StatusDisplay = App.IsSafeMode ? Loc["App_SafeMode_Banner"] : CurrentState switch
    {
        OptimizationState.Detecting => $"{Loc["State_Detecting"]}: {ActiveGameName}", OptimizationState.Snapshotting => Loc["State_Snapshotting"],
        OptimizationState.Boosting => Loc["State_Boosting"], OptimizationState.BoostActive => $"{Loc["State_BoostActive"]} ({ActiveGameName})",
        OptimizationState.Restoring => Loc["State_Restoring"], OptimizationState.Restored => Loc["State_Restored"],
        OptimizationState.Error => Loc["State_Error"], OptimizationState.RecoveryRequired => Loc["State_RecoveryRequired"], _ => Loc["State_Idle"]
    };

    public Task ExecuteOneClickBoostAsync() => ExecuteBoostForProfileAsync(
        DetectedGame ?? Games.FirstOrDefault(g => g.IsExecutableFound) ?? Games.FirstOrDefault() ?? new GameProfile { Name = "Global Gaming", ProcessName = "System", ProfileType = PerformanceProfileType.Gaming });
    public async Task ExecuteOneClickCleanAsync() { _loadedPages.Add("Cleaner"); CurrentView = "Cleaner"; if (!CleanerVM.IsOperating) await CleanerVM.ScanCleanerAsync(); }
    public Task ExecuteOneClickRestoreAsync() => ExecuteRestoreAsync();
    public Task ExecuteBoostForProfileAsync(GameProfile? profile) => ExecuteBoostForProfileAsync(profile, selectedOptimizerIds: null);

    public async Task ExecuteBoostForProfileAsync(GameProfile? profile, IReadOnlyCollection<string>? selectedOptimizerIds)
    {
        var target = profile ?? new GameProfile { Name = "Global Gaming", ProcessName = "System", ProfileType = Config.DefaultPerformanceProfile, PowerPlanGuid = Config.DefaultPowerPlanGuid, Priority = Config.DefaultProcessPriority };
        if (selectedOptimizerIds == null) CurrentView = "Boost";
        await RunSessionBoostForProfileAsync(target, selectedOptimizerIds);
    }

    public Task ExecuteRestoreAsync() => RestoreSnapshotsAsync();

    private void RefreshDiscoveryStatusForLanguage()
    {
        if (IsGameScanning) return;
        DiscoveryStatusText = _lastScannedGameCount is int count
            ? string.Format(Loc["Games_ScanComplete"], count)
            : Loc["Games_Subtitle"];
    }

    public async Task ScanGamesAsync()
    {
        if (IsGameScanning || _discoveryEngine == null || _gameRepo == null) return;
        IsGameScanning = true; using var cts = new CancellationTokenSource(); _discoveryCts = cts; DiscoveryStatusText = Loc["Games_ScanBtn"];
        try
        {
            var results = await _discoveryEngine.DiscoverAllGamesAsync(new Progress<DiscoveryProgress>(r => RunOnUI(() => DiscoveryStatusText = string.Format(Loc["Games_ScanProgress"], r.CurrentLauncher, r.TotalDiscoveredSoFar))), cts.Token);
            _discoveryEngine.MergeDiscoveredIntoRepository(results, _gameRepo);
            ReloadGameProfiles();
            _lastScannedGameCount = results.Count;
            DiscoveryStatusText = string.Format(Loc["Games_ScanComplete"], results.Count);
        }
        catch (OperationCanceledException) { DiscoveryStatusText = Loc["Games_CancelScanBtn"]; }
        catch (Exception ex) { DiscoveryStatusText = string.Format(Loc["Games_ScanError"], ex.Message); }
        finally { if (ReferenceEquals(_discoveryCts, cts)) _discoveryCts = null; IsGameScanning = false; }
    }

    public void CancelGameScan() => TryIgnore(() => _discoveryCts?.Cancel());
    public void SetGameFilter(string filter) { CurrentGameFilter = filter; ApplyGameFilters(); }

    private void ApplyGameFilters() => ApplyFilters(_filteredGamesLock, Games, FilteredGames, GameSearchQuery,
        (g, q) => MatchesQuery(q, g.Name, g.ProcessName, null),
        g => CurrentGameFilter switch { "Auto" => g.DiscoverySource == "AutoDiscovered", "Manual" => g.DiscoverySource == "Manual", "Missing" => !g.IsExecutableFound, _ => true });

    public void AddNewGameManually()
    {
        if (_gameRepo == null) return;
        var ofd = new OpenFileDialog { Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*", Title = Loc["Games_AddGame"] };
        if (ofd.ShowDialog() != true) return;
        string path = ofd.FileName, name = Path.GetFileNameWithoutExtension(path);
        var profile = new GameProfile { Name = name, ProcessName = name, ExecutablePath = path, Launcher = "Manual", DiscoverySource = "Manual", InstallationDirectory = Path.GetDirectoryName(path) ?? "", AutoRestore = true, ProfileType = PerformanceProfileType.Gaming };
        _gameRepo.AddOrUpdateProfile(profile); ReloadGameProfiles(); AddLog($"[Game Catalog] Added game manually: {profile.Name}");
    }

    public void DeleteGame(GameProfile? profile) { if (profile != null && _gameRepo != null) { _gameRepo.DeleteProfile(profile.Id); ReloadGameProfiles(); AddLog($"[Game Catalog] Removed game: {profile.Name}"); } }

    public void ToggleAutoBoost(GameProfile? profile)
    {
        if (profile == null || _gameRepo == null) return;
        profile.AutoBoost = !profile.AutoBoost; _gameRepo.AddOrUpdateProfile(profile); ReloadGameProfiles();
        AddLog($"[Game Catalog] Auto-boost for {profile.Name}: {(profile.AutoBoost ? "ENABLED" : "DISABLED")}");
    }

    private static ItemExplanation BuildExp(string id, string disp, string pub, string cat, string role, string impact, string rec = "", string riskText = "", string riskLevel = "Low", string code = "Keep", bool isProt = false, string src = "", string target = "", string cur = "", string tgt = "", bool elev = false, bool reboot = false, object? model = null, bool canRem = false) => new()
    {
        Identifier = id, DisplayName = disp, Publisher = pub, Category = cat, RoleDescription = role, ImpactDescription = impact, RecommendationText = rec, RiskText = riskText,
        RiskLevel = riskLevel, RecommendationCode = code, IsProtected = isProt, SourceInfo = src, TechnicalTarget = target, CurrentValueDisplay = cur, TargetValueDisplay = tgt,
        RequiresElevation = elev, RequiresReboot = reboot, SourceModel = model, CanUnclassifiedAppRemove = canRem
    };

    public void OpenItemDrawer(object? item)
    {
        if (item == null) return;
        try
        {
            bool isKr = Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            string FallbackRole(string? s) => string.IsNullOrWhiteSpace(s) ? (isKr ? "설명이 제공되지 않습니다." : "No description available.") : s;
            string FallbackImpact(string? s) => string.IsNullOrWhiteSpace(s) ? (isKr ? "알 수 없음" : "Unknown") : s;
            SelectedDrawerItem = item switch
            {
                ItemExplanation exp => exp,
                AppxPackageItem pkg => BuildExp(pkg.Name ?? "", pkg.Name ?? "", pkg.Publisher ?? "", pkg.Category ?? (isKr ? "Windows 기본 앱" : "Windows Built-in App"), FallbackRole(pkg.RoleDescription), FallbackImpact(pkg.ImpactDescription),
                    pkg.RecommendationText ?? "", pkg.RiskText ?? "", pkg.RiskLevel, pkg.RecommendationCode ?? "Keep", pkg.IsProtected, isKr ? "AppX 패키지 메타데이터" : "AppX Package Metadata", pkg.PackageFullName ?? "", model: pkg, canRem: pkg.CanRemoveWithConsent),
                WindowsServiceItem svc => BuildExp(svc.ServiceName ?? "", string.IsNullOrWhiteSpace(svc.DisplayName) ? (svc.ServiceName ?? "") : svc.DisplayName, "Microsoft Windows", isKr ? "시스템 서비스" : "System Service", FallbackRole(svc.RoleDescription), FallbackImpact(svc.ImpactDescription),
                    svc.RecommendationText ?? "", svc.RiskText ?? "", svc.IsProtected ? "Protected" : "Low", svc.RecommendationCode ?? "Keep", svc.IsProtected, isKr ? $"시작 유형: {svc.StartTypeDisplay} | 상태: {svc.StatusDisplay}" : $"Start Type: {svc.StartType} | Status: {svc.Status}",
                    svc.ServiceName ?? "", $"{svc.StartTypeDisplay} ({svc.StatusDisplay})", svc.HasBackup ? $"{svc.BackupOriginalStartType} ({svc.BackupOriginalStatus})" : (isKr ? "수동 (중지)" : "Manual (Stopped)"), elev: svc.RequiresElevation, model: svc),
                StartupItem st => BuildExp(st.Name ?? "", st.Name ?? "", st.Publisher ?? "", isKr ? "시작 프로그램" : "Startup App", FallbackRole(st.RoleDescription), FallbackImpact(st.ImpactDescription),
                    st.RecommendationText ?? "", st.RiskText ?? "", st.RiskLevel, st.RecommendationCode ?? "Keep", st.IsProtected, st.LocationDisplay ?? "", string.IsNullOrWhiteSpace(st.Command) ? (st.Location ?? "") : st.Command, elev: st.RequiresElevation, model: st),
                DetectedSecurityModule sec => BuildExp(sec.Name ?? "", sec.Name ?? "", sec.Vendor ?? "", isKr ? "보안 & 그리드 모듈" : "Security & Grid Module", FallbackRole(sec.RoleDescription), FallbackImpact(sec.ImpactDescription),
                    sec.RecommendationText ?? "", sec.RiskText ?? "", sec.RiskLevel, sec.RecommendationCode ?? "Remove", src: sec.DetectedPath ?? ""),
                CleanerCategoryResult cln => BuildExp(cln.CategoryName ?? "", cln.DisplayName ?? "", "Veloce Cleaner", isKr ? "저장공간 정리" : "Disk Cleanup", FallbackRole(cln.RoleDescription), FallbackImpact(cln.ImpactDescription),
                    cln.Recommendation ?? "", cln.RiskLevel ?? "", cln.RiskLevel ?? "", "Optional", src: cln.SizeDisplay ?? ""),
                OptimizerCardViewModel card => BuildExp(card.Id, card.Name, "Veloce Optimization Engine", card.ScopeDisplay, card.Description,
                    card.IsAudit ? (isKr ? "읽기 전용 감사 모듈이며 시스템 설정을 변경하지 않습니다." : "Read-only audit module; never modifies system settings.") : (isKr ? "변경 전 현재 값을 스냅샷에 저장하며 스냅샷/복원 버튼으로 언제든 되돌릴 수 있습니다." : "Persists the original value to a snapshot before changing so you can restore anytime."),
                    card.IsAudit ? card.LastAuditMessage : card.LiveStatusDisplay, card.RiskLevelDisplay, card.RiskLevel.ToString(), card.IsAudit ? "Keep" : "Optional", card.IsAudit, card.CategoryKey, card.TechnicalTarget, card.CurrentValueDisplay, card.TargetValueDisplay, card.RequiresElevation, card.RequiresReboot, card),
                _ => null
            };
            IsDrawerOpen = SelectedDrawerItem != null;
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to open detail drawer: {ex.Message}", "MainViewModel");
            SelectedDrawerItem = new ItemExplanation { DisplayName = Loc["Detail_LoadErrorTitle"], RoleDescription = Loc["Detail_LoadErrorBody"], ImpactDescription = ex.Message };
            IsDrawerOpen = true;
        }
    }

    private void ApplyServicesFilters() => ApplyFilters(_servicesLock, Services, FilteredServices, ServicesSearchQuery,
        (s, q) => MatchesQuery(q, s.DisplayName, s.ServiceName, s.RoleDescription),
        s => ServicesFilter switch { "Running" => s.IsRunning, "Stopped" => !s.IsRunning, "Protected" => s.IsProtected, "Optimizable" => s.IsOptimizable, _ => true });

    private void ApplyStartupFilters() => ApplyFilters(_startupLock, StartupItems, FilteredStartupItems, StartupSearchQuery,
        (i, q) => MatchesQuery(q, i.Name, i.Command, i.Publisher), i => StartupFilter switch { "Enabled" => i.IsEnabled, "Disabled" => !i.IsEnabled, _ => true });

    private static bool MatchesQuery(string query, string? a, string? b, string? c) =>
        a?.Contains(query, StringComparison.OrdinalIgnoreCase) == true || b?.Contains(query, StringComparison.OrdinalIgnoreCase) == true || c?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    private void ApplyFilters<T>(object gate, IEnumerable<T> src, ObservableCollection<T> dst, string query, Func<T, string, bool> matches, Func<T, bool> inc) =>
        ReplaceCollection(gate, dst, src.Where(item => { var q = query.Trim(); return (q.Length == 0 || matches(item, q)) && inc(item); }));

    private void ReplaceCollection<T>(object gate, ObservableCollection<T> dst, IEnumerable<T> items, Action? after = null) => RunOnUI(() =>
    { lock (gate) { dst.Clear(); foreach (var i in items) dst.Add(i); } after?.Invoke(); });

    private async Task LoadPageDataAsync(string page)
    {
        if (page == "Performance") { await LoadGraphicsAdaptersAsync(); return; }
        if (page is "Optimizer" or "Boost") { await RefreshOptimizerStatesAsync(); return; }
        if (page == "Snapshots") { ReloadRecoveryLedgers(); return; }
        if (!_pageDataReady || page is not ("Games" or "Services" or "Startup" or "Security" or "Debloat" or "Cleaner" or "ScheduledTasks") || !_loadedPages.Add(page)) return;
        try { await (page switch { "Games" => ScanGamesAsync(), "Services" => RefreshServicesAsync(), "Startup" => RefreshStartupAsync(), "Security" => RefreshSecurityAsync(), "Debloat" => DebloatVM.RefreshDebloatAsync(), "Cleaner" => CleanerVM.ScanCleanerAsync(), "ScheduledTasks" => RefreshScheduledTasksAsync(), _ => Task.CompletedTask }); }
        catch (Exception ex) { _loadedPages.Remove(page); Logger.Warning($"Could not load {page}: {ex.Message}", "MainViewModel"); }
    }

    private void BeginBusy(string msg) { Interlocked.Increment(ref _busyDepth); RunOnUI(() => { if (Volatile.Read(ref _busyDepth) > 0) { if (!string.IsNullOrEmpty(msg)) BusyMessage = msg; IsBusy = true; } }); }
    private void EndBusy() { int depth = Interlocked.Decrement(ref _busyDepth); if (depth < 0) Interlocked.CompareExchange(ref _busyDepth, 0, depth); RunOnUI(() => { if (Volatile.Read(ref _busyDepth) == 0) { IsBusy = false; BusyMessage = string.Empty; } }); }
    private void UpdatePageBusy(bool busy, string msg) { if (busy) BeginBusy(msg); else EndBusy(); }
    private async Task RunBusyAsync(Func<Task> action, string message = "") { BeginBusy(message); try { await action(); } finally { EndBusy(); } }

    public Task RefreshServicesAsync() => _serviceManager == null ? Task.CompletedTask : RunBusyAsync(async () =>
    { var list = await _serviceManager.GetAllServicesAsync(); ReplaceCollection(_servicesLock, Services, list, () => { ApplyServicesFilters(); ServicesLastUpdated = DateTime.Now.ToString("HH:mm:ss"); OnPropertyChanged(nameof(ServicesLastUpdated)); }); }, Loc["Services_Title"]);

    public Task StopServiceAsync(WindowsServiceItem? s) => ControlServiceAsync(s, true);
    public Task StartServiceAsync(WindowsServiceItem? s) => ControlServiceAsync(s, false);

    private Task ControlServiceAsync(WindowsServiceItem? svc, bool stop) => svc == null || _serviceManager == null ? Task.CompletedTask : RunBusyAsync(async () =>
    {
        var (ok, msg) = stop ? await _serviceManager.StopServiceAsync(svc) : await _serviceManager.StartServiceAsync(svc);
        AddLog($"[Service] {(stop ? "Stop" : "Start")} {svc.ServiceName}: {msg}");
        await RefreshServicesAsync();
        if (!ok) ShowError(Loc["Service_ControlTitle"], Loc[stop ? "Service_StopFailedSummary" : "Service_StartFailedSummary"], msg);
    }, Loc["Service_ControlTitle"]);

    public Task RefreshSecurityAsync() => _securityScanner == null ? Task.CompletedTask : RunBusyAsync(async () =>
    { var mods = await _securityScanner.ScanModulesAsync(); ReplaceCollection(_securityLock, SecurityModules, mods, () => { _hasScannedSecurity = true; SecurityLastUpdated = DateTime.Now.ToString("HH:mm:ss"); Notify(nameof(SecurityLastUpdated), nameof(IsSecurityReadyToScan), nameof(IsSecurityEmpty)); }); }, Loc["Nav_Security"]);

    public void LaunchUninstaller(DetectedSecurityModule? mod) { if (mod != null && _securityScanner != null && !_securityScanner.LaunchOfficialUninstaller(mod)) ShowError(mod.Name, Loc["Common_Error"], Loc["Security_UninstallBtn"]); }
    public async Task VerifySecurityModuleAsync(DetectedSecurityModule? mod) { if (mod != null && _securityScanner != null) { await _securityScanner.VerifyUninstallationAsync(mod); await RefreshSecurityAsync(); } }

    public Task RefreshStartupAsync() => _startupManager == null ? Task.CompletedTask : RunBusyAsync(async () =>
    { var items = await _startupManager.GetStartupItemsAsync(); ReplaceCollection(_startupLock, StartupItems, items, () => { ApplyStartupFilters(); StartupLastUpdated = DateTime.Now.ToString("HH:mm:ss"); OnPropertyChanged(nameof(StartupLastUpdated)); }); }, Loc["Startup_Title"]);

    public Task ToggleStartupItemAsync(StartupItem? item) => item == null || _startupManager == null ? Task.CompletedTask : RunBusyAsync(async () =>
    {
        var (ok, msg) = await _startupManager.ToggleStartupItemAsync(item);
        AddLog($"[Startup] Toggle {item.Name}: {msg}");
        await RefreshStartupAsync();
        if (!ok) ShowError(Loc["Startup_ControlTitle"], Loc["Startup_ToggleFailedSummary"], msg);
    }, Loc["Startup_ControlTitle"]);

    public Task RestoreSingleOptimizerAsync(IOptimizer? optimizer) => optimizer == null ? Task.CompletedTask : RestoreSnapshotsAsync(optimizer: optimizer);
    public Task RestoreSnapshotAsync(SnapshotRecord? snapshot) => snapshot == null ? Task.CompletedTask : RestoreSnapshotsAsync(snapshot.Id);
    public Task RestoreAllSnapshotsAsync() => RestoreSnapshotsAsync();
    public Task RecoverCrashSessionAsync() => RestoreSnapshotsAsync();
    public void ReloadGameProfiles()
    {
        if (_gameRepo == null) return;
        string? prevId = SelectedBoostProfile?.Id;
        var all = _gameRepo.GetAllProfiles();
        ReplaceCollection(_gamesLock, Games, all, () =>
        {
            ApplyGameFilters();
            if (prevId != null)
                SelectedBoostProfile = Games.FirstOrDefault(g => string.Equals(g.Id, prevId, StringComparison.OrdinalIgnoreCase));
            RefreshDashboardState();
        });
    }
    public void ReloadSnapshots() { if (_snapshotEngine != null) ReplaceCollection(_snapshotsLock, Snapshots, ReadSnapshots().OrderByDescending(s => s.CreatedAt), RefreshDashboardSnapshots); }
    public void ReloadOptimizers() { if (_boostEngine != null) { ReplaceCollection(_optimizersLock, Optimizers, _boostEngine.Optimizers); RebuildOptimizerCards(); } }
    public void RefreshLogs() => ReplaceCollection(_logsLock, RecentLogs, Logger.GetRecentLogs().Select(l => l.ToString()));
    public void ClearLogs() => RunOnUI(() => { lock (_logsLock) RecentLogs.Clear(); });

    public void ExportLogs()
    {
        var sfd = new SaveFileDialog { Filter = "Text Files (*.txt)|*.txt|Log Files (*.log)|*.log", FileName = $"veloce-audit-{DateTime.Now:yyyyMMdd-HHmmss}.log" };
        if (sfd.ShowDialog() != true) return;
        try { string[] snap; lock (_logsLock) snap = [.. RecentLogs]; File.WriteAllLines(sfd.FileName, snap); AddLog(string.Format(Loc["Logs_ExportSuccess"], sfd.FileName)); }
        catch (Exception ex) { Logger.Error($"Log export failed: {ex.Message}", "MainViewModel"); ShowError(Loc["Dialog_Error_Title"], string.Format(Loc["Logs_ExportFailed"], ex.Message), ex.Message); }
    }

    private void CaptureSavedSettingsSnapshot()
    {
        _savedSettingsSnapshot = (Config.MonitoringMode, Config.MonitoringStart, Config.MonitoringEnd,
            Config.EnableAutoRestore, Config.EnableNotifications, Config.StartMinimizedToTray);
        HasUnsavedSettings = false;
    }

    public void RefreshUnsavedSettingsState()
    {
        var saved = _savedSettingsSnapshot;
        string savedStart = saved.Start.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        string savedEnd = saved.End.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        bool dirty = (GameMonitoringMode)MonitoringModeIndex != saved.Mode
            || !string.Equals((MonitoringStartText ?? string.Empty).Trim(), savedStart, StringComparison.Ordinal)
            || !string.Equals((MonitoringEndText ?? string.Empty).Trim(), savedEnd, StringComparison.Ordinal)
            || Config.EnableAutoRestore != saved.AutoRestore
            || Config.EnableNotifications != saved.Notifications
            || Config.StartMinimizedToTray != saved.StartMinimized;
        HasUnsavedSettings = dirty;
    }

    public void SaveSettings()
    {
        if (!TryPrepareMonitoringSettings()) return;
        ConfigurationManager.Save(Config);
        if (_gameDetectionEngine != null) _gameDetectionEngine.LobbyIdleRestoreMinutes = Config.LobbyIdleRestoreMinutes;
        CaptureSavedSettingsSnapshot();
        if (!App.IsSafeMode) ApplyMonitoringSettings();
        RefreshDashboardState(); SettingsSavedNoticeVisible = true;
        int version = Interlocked.Increment(ref _settingsNoticeVersion);
        _ = Task.Delay(3000).ContinueWith(_ => PostToUI(() => { if (!_disposed && !IsShuttingDown && Volatile.Read(ref _settingsNoticeVersion) == version) SettingsSavedNoticeVisible = false; }));
    }

    public void SwitchLanguage(string lang)
    {
        Loc.CurrentLanguage = lang; Config.Language = lang; ConfigurationManager.Save(Config);
        RunOnUI(() =>
        {
            UpdateStatusDisplay();
            UpdateTrayTooltip();
            RefreshDiscoveryStatusForLanguage();
            RefreshLocalizedErrorBanner();
            RefreshLocalizedBoostResults();
            Notify(nameof(Loc), nameof(CurrentViewTitle), nameof(StatusDisplay), nameof(BusyDisplayMessage), nameof(HardwareSummary), nameof(CleanableBytesFormatted), nameof(FreedBytesFormatted), nameof(SkippedFilesCount), nameof(CleanerFreedSummary),
                nameof(DiscoveryStatusText), nameof(ActiveGameName), nameof(CurrentPowerPlanDisplay), nameof(GamePriorityDisplay), nameof(ProfileDisplay), nameof(VersionDisplay), nameof(DeploymentDisplay), nameof(BatchApplySummaryText), nameof(ExperimentPowerStatus),
                nameof(ScheduledTaskRows), nameof(ScheduledTasksSortOptions), nameof(ScheduledTasksCountText), nameof(ScheduledTaskDetails),
                nameof(PresentMonStatusDisplay), nameof(PresentMonActionText), nameof(CaptureHotkeyStatusText), nameof(AutoCaptureHintText), nameof(CaptureDescriptionText), nameof(QuickStartCaptureText),
                nameof(RecoveryReasonText), nameof(HasRecoveryBanner), nameof(DashboardFlow), nameof(UpdateBannerMessage),
                nameof(UpdateStatusMessage), nameof(HasUpdateStatusMessage), nameof(UpdateChannelDisplay), nameof(CheckForUpdatesButtonText),
                nameof(IsKoreanLanguage), nameof(IsEnglishLanguage));
            ApplyServicesFilters(); ApplyStartupFilters(); ApplyGameFilters(); NotifyLocalizedCardsAndLedgers();
            if (_boostEngine != null && _snapshotEngine != null) _ = RefreshOptimizerStatesAsync();
        });
    }

    private void NotifyLocalizedCardsAndLedgers() { lock (_optimizerCardsLock) { foreach (var card in OptimizerCards) card.NotifyLocalizedProperties(); } DebloatVM.RefreshLocalizedText(); DebloatVM.RefreshHistory(); ReloadRecoveryLedgers(); }
    private async Task QueryActivePowerPlanAsync() { try { if (_boostEngine?.Optimizers.OfType<PowerPlanOptimizer>().FirstOrDefault() is { } opt) CurrentPowerPlan = await opt.QueryCurrentValueAsync().ConfigureAwait(false); } catch { } }
    private void AddLog(string msg) { Logger.Info(msg, "App"); RunOnUI(() => { lock (_logsLock) { RecentLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {msg}"); if (RecentLogs.Count > 50) RecentLogs.RemoveAt(RecentLogs.Count - 1); } }); }
    private void ShowError(string title, string summary, string details) => ShowLocalizedError(null, title, null, summary, null, details);
    internal void ShowLocalizedError(string? titleKey, string rawTitle, string? summaryKey, string rawSummary, string? detailsKey, string rawDetails, string[]? detailsArgs = null) => RunOnUI(() =>
    {
        _activeErrorTitleKey = titleKey;
        _activeErrorTitleRaw = rawTitle ?? string.Empty;
        _activeErrorSummaryKey = summaryKey;
        _activeErrorSummaryRaw = rawSummary ?? string.Empty;
        _activeErrorDetailsKey = detailsKey;
        _activeErrorDetailsRaw = rawDetails ?? string.Empty;
        _activeErrorDetailsArgs = detailsArgs;
        ApplyLocalizedErrorText();
        HasErrorMessage = true;
    });

    private void ApplyLocalizedErrorText()
    {
        ErrorTitle = !string.IsNullOrWhiteSpace(_activeErrorTitleKey) ? Loc[_activeErrorTitleKey] : _activeErrorTitleRaw;
        ErrorSummary = !string.IsNullOrWhiteSpace(_activeErrorSummaryKey) ? Loc[_activeErrorSummaryKey] : _activeErrorSummaryRaw;
        ErrorDetails = OptimizationMessageLocalizer.Localize(_activeErrorDetailsRaw, _activeErrorDetailsKey, _activeErrorDetailsArgs);
    }

    private void RefreshLocalizedErrorBanner()
    {
        if (HasErrorMessage)
            ApplyLocalizedErrorText();
    }

    private void RefreshLocalizedBoostResults()
    {
        OptimizationResult[] snapshot;
        lock (_boostResultsLock)
        {
            if (LastBoostResults.Count == 0) return;
            snapshot = LastBoostResults.ToArray();
        }
        ReplaceCollection(_boostResultsLock, LastBoostResults, snapshot);
    }
    internal Action<string, string>? NotifyUserAction { get; set; }
    private void NotifyIfEnabled(string title, string message) { if (Config.EnableNotifications && !string.IsNullOrWhiteSpace(message)) PostToUI(() => NotifyUserAction?.Invoke(title, message)); }

    internal async Task CheckForUpdatesAsync(bool userInitiated = false)
    {
        using var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _updateCheckCts, cts);
        if (previous != null) TryIgnore(() => previous.Cancel());

        if (userInitiated)
        {
            Logger.Info($"Checking for updates (current={VersionDisplay})...", "Updates");
            RunOnUI(() => IsCheckingForUpdates = true);
        }

        try
        {
            var outcome = UpdateCheckerOverride != null
                ? await UpdateCheckerOverride(VersionDisplay, cts.Token).ConfigureAwait(false)
                : await Veloce.Core.Updates.GitHubReleaseUpdateChecker
                    .CheckForUpdateDetailedAsync(VersionDisplay, cts.Token)
                    .ConfigureAwait(false);

            if (cts.IsCancellationRequested || _disposed || IsShuttingDown) return;

            if (outcome.Status == Veloce.Core.Updates.UpdateCheckStatus.UpdateAvailable && outcome.Update != null)
            {
                var update = outcome.Update;
                Logger.Info($"Update available: {update.LatestVersion} (prerelease={update.IsPrerelease}, url={update.ReleaseUrl})", "Updates");
                RunOnUI(() =>
                {
                    if (_disposed || IsShuttingDown) return;
                    UpdateLatestVersion = update.LatestVersion;
                    UpdateReleaseUrl = update.ReleaseUrl;
                    UpdateIsPrerelease = update.IsPrerelease;
                    HasUpdateAvailable = true;
                    _lastUpdateCheckStatus = Veloce.Core.Updates.UpdateCheckStatus.UpdateAvailable;
                    Notify(nameof(UpdateStatusMessage), nameof(HasUpdateStatusMessage));
                    CommandManager.InvalidateRequerySuggested();
                });
            }
            else if (userInitiated)
            {
                if (outcome.Status == Veloce.Core.Updates.UpdateCheckStatus.UpToDate)
                    Logger.Info($"Application is up to date ({VersionDisplay}).", "Updates");
                else
                    Logger.Warning($"Manual update check failed for {VersionDisplay}.", "Updates");

                RunOnUI(() =>
                {
                    if (_disposed || IsShuttingDown) return;
                    if (outcome.Status == Veloce.Core.Updates.UpdateCheckStatus.UpToDate)
                        HasUpdateAvailable = false;
                    _lastUpdateCheckStatus = outcome.Status;
                    Notify(nameof(UpdateStatusMessage), nameof(HasUpdateStatusMessage));
                    CommandManager.InvalidateRequerySuggested();
                });
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _updateCheckCts, null, cts);
            if (userInitiated)
                RunOnUI(() => IsCheckingForUpdates = false);
        }
    }

    private void OpenUpdateReleasePage()
    {
        if (string.IsNullOrWhiteSpace(UpdateReleaseUrl) || !UpdateReleaseUrl.StartsWith("https://github.com/GameHaff/veloce/", StringComparison.OrdinalIgnoreCase))
            return;
        try { using var _p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateReleaseUrl) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { AddLog(ex.Message); }
    }

    private void OnLanguageChanged() => PostToUI(() =>
    {
        if (_disposed || IsShuttingDown) return;
        UpdateStatusDisplay();
        UpdateTrayTooltip();
        RefreshDiscoveryStatusForLanguage();
        RefreshLocalizedErrorBanner();
        RefreshLocalizedBoostResults();
        Notify(nameof(Loc), nameof(CurrentViewTitle), nameof(BusyDisplayMessage), nameof(DiscoveryStatusText), nameof(CurrentPowerPlanDisplay), nameof(GamePriorityDisplay), nameof(ProfileDisplay),
            nameof(FrameStatisticsDisplay), nameof(HasFrameStatistics), nameof(PrimaryFrameMetrics), nameof(SecondaryFrameMetrics), nameof(LiveFrameDisplay), nameof(CaptureStatus), nameof(CaptureComparisonText), nameof(BoostBenchmarkStatus),
            nameof(BoostBenchmarkResultDisplay), nameof(MonitoringText), nameof(CaptureEvidence), nameof(SessionPerformanceDisplay), nameof(GraphicsAdaptersDisplay),
            nameof(ScheduledTaskRows), nameof(ScheduledTasksSortOptions), nameof(ScheduledTasksCountText), nameof(ScheduledTaskDetails), nameof(BatchApplySummaryText), nameof(ExperimentPowerStatus), nameof(SkippedFilesCount), nameof(CleanerFreedSummary),
            nameof(PresentMonStatusDisplay), nameof(PresentMonActionText), nameof(CaptureHotkeyStatusText), nameof(AutoCaptureHintText), nameof(CaptureDescriptionText), nameof(QuickStartCaptureText),
            nameof(RecoveryReasonText), nameof(HasRecoveryBanner), nameof(DashboardFlow), nameof(UpdateBannerMessage),
            nameof(UpdateStatusMessage), nameof(HasUpdateStatusMessage), nameof(UpdateChannelDisplay), nameof(CheckForUpdatesButtonText));
        NotifyLocalizedCardsAndLedgers(); RefreshDashboardSnapshots();
        if (_boostEngine != null && _snapshotEngine != null) _ = RefreshOptimizerStatesAsync();
    });

    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;
        try { await ShutdownCoreAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch (Exception ex) { Logger.Error($"Shutdown error: {ex.Message}", "MainViewModel"); }
        finally { TryIgnore(() => Logger.Flush(TimeSpan.FromSeconds(2))); }
    }

    public void ShutdownForSessionEnd(TimeSpan timeout)
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;
        try { Task.Run(() => ShutdownCoreAsync(TimeSpan.FromSeconds(1))).Wait(timeout); } catch (Exception ex) { Logger.Error($"Session ending shutdown error: {ex.Message}", "MainViewModel"); }
        finally { TryIgnore(() => Logger.Flush(TimeSpan.FromSeconds(1))); }
    }

    private async Task ShutdownCoreAsync(TimeSpan captureTimeout)
    {
        try { await StopActiveCaptureForShutdownAsync(captureTimeout).ConfigureAwait(false); } catch (Exception ex) { Logger.Error($"Shutdown capture stop error: {ex.Message}", "MainViewModel"); }
        TryIgnore(CancelAllAutoPerformanceCaptures);
        TryIgnore(CancelPresentMonInstall);
        TryIgnore(() => _updateCheckCts?.Cancel());
        TryIgnore(CancelSessionHistoryLoad);
        TryIgnore(() => _discoveryCts?.Cancel());
        TryIgnore(() => { if (Preload.BackgroundPreloadManager.HasInstance) Preload.BackgroundPreloadManager.Instance.Cancel(); });
        TryIgnore(() => PostToUI(StopMonitoringSchedule));
        TryIgnore(() => _gameDetectionEngine?.Stop());
        TryIgnore(() => _hardwareEngine?.SetSamplingEnabled(false));
        try { await RestoreExperimentPowerPlansAsync(forceShutdown: true).ConfigureAwait(false); } catch (Exception ex) { Logger.Error($"Shutdown experiment power plan restore error: {ex.Message}", "MainViewModel"); }
    }

    private static void TryIgnore(Action action) { try { action(); } catch { } }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Interlocked.Exchange(ref _shutdownStarted, 1);
        TryIgnore(CancelAllAutoPerformanceCaptures);
        TryIgnore(CancelPresentMonInstall);
        TryIgnore(() => _updateCheckCts?.Cancel());
        TryIgnore(() => Loc.LanguageChanged -= OnLanguageChanged);
        TryIgnore(() => _stateMachine.StateChanged -= OnStateChanged);
        TryIgnore(() => { if (_hardwareEngine != null) { _hardwareEngine.TelemetryUpdated -= OnTelemetryUpdated; _hardwareEngine.Dispose(); } });
        TryIgnore(() => _gameDetectionEngine?.Dispose());
        TryIgnore(CancelSessionHistoryLoad);
        TryIgnore(() => PostToUI(StopMonitoringSchedule));
        TryIgnore(() => { _discoveryCts?.Cancel(); _discoveryCts?.Dispose(); });
        TryIgnore(() => _optimizationGate.Dispose());
        TryIgnore(() => { if (Preload.BackgroundPreloadManager.HasInstance) Preload.BackgroundPreloadManager.Instance.Dispose(); });
        GC.SuppressFinalize(this);
    }
}
