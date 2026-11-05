using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using Veloce.App.Preload;
using Veloce.Cleaner;
using Veloce.Core.Configuration;
using Veloce.Core.History;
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

namespace Veloce.App.ViewModels
{
    public class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                {
                    dispatcher.BeginInvoke(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName)));
                }
                else
                {
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
                }
            }
            catch { }
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        protected static void RunOnUI(Action action)
        {
            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null || dispatcher.CheckAccess())
                {
                    action();
                }
                else
                {
                    dispatcher.Invoke(action);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Dispatcher invocation warning: {ex.Message}", "ViewModelBase");
            }
        }
    }

    public class RelayCommand : ICommand
    {
        private readonly Action<object?> _execute;
        private readonly Predicate<object?>? _canExecute;

        public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public bool CanExecute(object? parameter) => _canExecute == null || _canExecute(parameter);
        public void Execute(object? parameter) => _execute(parameter);
        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }
    }

    public class RelayCommand<T> : ICommand
    {
        private readonly Action<T?> _execute;
        private readonly Predicate<T?>? _canExecute;

        public RelayCommand(Action<T?> execute, Predicate<T?>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public bool CanExecute(object? parameter) => _canExecute == null || (parameter is T t && _canExecute(t));
        public void Execute(object? parameter) => _execute(parameter is T t ? t : default);
        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }
    }

    public enum CleanerStage
    {
        ReadyToScan,
        Scanning,
        CleanableSummary,
        CleanCompleted
    }

    public class MainViewModel : ViewModelBase
    {
        private const int MaxLogLines = 300;
        private const string GlobalBoostName = "Global Gaming";

        public LocalizationManager Loc => LocalizationManager.Instance;

        private readonly VeloceStateMachine _stateMachine = new();
        // Serializes boost/restore so overlapping triggers (auto + manual + tray) cannot interleave snapshots.
        private readonly SemaphoreSlim _operationLock = new(1, 1);

        private HardwareMonitorEngine? _hardwareEngine;
        private GameProfileRepository? _gameRepo;
        private GameDetectionEngine? _gameDetectionEngine;
        private GameDiscoveryEngine? _discoveryEngine;
        private SnapshotEngine? _snapshotEngine;
        private CrashRecoveryEngine? _recoveryEngine;
        private BoostEngine? _boostEngine;
        private ServiceManager? _serviceManager;
        private SecurityScanner? _securityScanner;
        private StartupManager? _startupManager;

        public DebloatViewModel DebloatVM { get; } = new DebloatViewModel();
        public CleanerViewModel CleanerVM { get; } = new CleanerViewModel();

        private readonly object _gamesLock = new();
        private readonly object _filteredGamesLock = new();
        private readonly object _snapshotsLock = new();
        private readonly object _logsLock = new();
        private readonly object _optimizersLock = new();
        private readonly object _servicesLock = new();
        private readonly object _securityLock = new();
        private readonly object _startupLock = new();
        private readonly object _boostResultsLock = new();
        private BoostRecord? _lastBoost;
        private int _checkingBoostValues;

        private CancellationTokenSource? _discoveryCts;
        private string _currentView = "Dashboard";
        private OptimizationState _currentState = OptimizationState.Idle;
        private string _statusDisplay = "";
        private string _activeGameName = "";
        private string _currentPowerPlan = "Balanced";
        private string _hardwareSummary = "";

        private double _cpuUsage;
        private double _ramUsage;
        private double _gpuUsage;
        private string _cpuDetails = "Processor";
        private string _ramDetails = "Memory";
        private string _gpuDetails = "DirectX Adapter";

        private bool _hasUnfinishedSessions;
        private bool _isBusy;
        private string _busyMessage = "";

        private bool _isGameScanning;
        private string _discoveryStatusText = "";
        private string _currentGameFilter = "All";
        private string _gameSearchQuery = "";

        private bool _hasErrorMessage;
        private string _errorTitle = "";
        private string _errorSummary = "";
        private string _errorDetails = "";
        private bool _settingsSavedNoticeVisible;

        private ItemExplanation? _selectedDrawerItem;
        private bool _isDrawerOpen;

        private string _servicesSearchQuery = "";
        private string _servicesFilter = "All";
        private string _startupSearchQuery = "";
        private string _startupFilter = "All";
        private string _selectedTheme;

        /// <summary>Raised for tray balloon notifications: (title, message, isWarning).</summary>
        public event Action<string, string, bool>? NotificationRequested;

        public ObservableCollection<GameProfile> Games { get; } = new();
        public ObservableCollection<GameProfile> FilteredGames { get; } = new();
        public ObservableCollection<SnapshotRecord> Snapshots { get; } = new();
        public ObservableCollection<string> RecentLogs { get; } = new();
        public ObservableCollection<IOptimizer> Optimizers { get; } = new();
        public ObservableCollection<WindowsServiceItem> Services { get; } = new();
        public ObservableCollection<WindowsServiceItem> FilteredServices { get; } = new();
        public ObservableCollection<DetectedSecurityModule> SecurityModules { get; } = new();
        public ObservableCollection<StartupItem> StartupItems { get; } = new();
        public ObservableCollection<StartupItem> FilteredStartupItems { get; } = new();
        public ObservableCollection<OptimizationResult> LastBoostResults { get; } = new();
        /// <summary>What a boost will do with each optimizer (Boost screen).</summary>
        public ObservableCollection<BoostPlanItem> BoostPlan { get; } = new();

        public ObservableCollection<AppxPackageItem> DebloatPackages => DebloatVM.DebloatPackages;
        public ICollectionView? DebloatItemsView => DebloatVM.DebloatItemsView;
        public ObservableCollection<CleanerCategoryResult> CleanerResults => CleanerVM.CleanerResults;
        public ObservableCollection<string> AvailableThemes { get; } = new() { "Dark", "Light", "System" };

        // ---------------- Simple bindable properties ----------------

        private object? _drawerSource;
        public ItemExplanation? SelectedDrawerItem { get => _selectedDrawerItem; set => SetProperty(ref _selectedDrawerItem, value); }
        public bool IsDrawerOpen { get => _isDrawerOpen; set => SetProperty(ref _isDrawerOpen, value); }

        public string DebloatSearchQuery { get => DebloatVM.DebloatSearchQuery; set => DebloatVM.DebloatSearchQuery = value; }
        public string DebloatSearchResultText => DebloatVM.DebloatSearchResultText;

        public string ServicesSearchQuery
        {
            get => _servicesSearchQuery;
            set { if (SetProperty(ref _servicesSearchQuery, value)) ApplyServicesFilters(); }
        }

        public string ServicesFilter
        {
            get => _servicesFilter;
            set { if (SetProperty(ref _servicesFilter, value)) ApplyServicesFilters(); }
        }

        public string StartupSearchQuery
        {
            get => _startupSearchQuery;
            set { if (SetProperty(ref _startupSearchQuery, value)) ApplyStartupFilters(); }
        }

        public string StartupFilter
        {
            get => _startupFilter;
            set { if (SetProperty(ref _startupFilter, value)) ApplyStartupFilters(); }
        }

        public string CurrentView
        {
            get => _currentView;
            set
            {
                if (SetProperty(ref _currentView, value))
                {
                    OnPropertyChanged(nameof(CurrentViewTitle));
                    IsDrawerOpen = false;
                    if (value == "Boost")
                    {
                        RefreshBoostPlan();
                        _ = CheckBoostValuesAsync();
                    }
                }
            }
        }

        public string CurrentViewTitle => CurrentView switch
        {
            "Dashboard" => Loc["Nav_Dashboard"],
            "Boost" => Loc["Nav_Boost"],
            "Games" => Loc["Nav_Games"],
            "Optimizer" => Loc["Nav_Optimizer"],
            "Cleaner" => Loc["Nav_Cleaner"],
            "Debloat" => Loc["Nav_Debloat"],
            "Services" => Loc["Nav_Services"],
            "Security" => Loc["Nav_Security"],
            "Startup" => Loc["Nav_Startup"],
            "Snapshots" => Loc["Nav_Snapshots"],
            "Logs" => Loc["Nav_Logs"],
            "Settings" => Loc["Nav_Settings"],
            _ => CurrentView
        };

        public string CurrentPowerPlanDisplay
        {
            get
            {
                string plan = CurrentPowerPlan;
                if (plan.Contains("Ultimate", StringComparison.OrdinalIgnoreCase)) return Loc["PowerPlan_Ultimate"];
                if (plan.Contains("High", StringComparison.OrdinalIgnoreCase)) return Loc["PowerPlan_High"];
                if (plan.Contains("Balanced", StringComparison.OrdinalIgnoreCase)) return Loc["PowerPlan_Balanced"];
                if (plan.Contains("Saver", StringComparison.OrdinalIgnoreCase)) return Loc["PowerPlan_PowerSaver"];
                return plan;
            }
        }

        // Dashboard pills: the running game's settings, or the manual-boost default when no game runs.
        public string GamePriorityDisplay => ActiveGameProfile?.PriorityDisplay ?? "-";
        public string ProfileDisplay => Loc[GameProfile.GetProfileLocKey(EffectiveBoostProfile)];

        // ---------------- Boost screen ----------------

        private GameProfile? ActiveGameProfile => _gameDetectionEngine?.ActiveGameProfile;
        public bool HasActiveGame => ActiveGameProfile != null;

        /// <summary>Profile for a manual boost when no game is running (Config.DefaultPerformanceProfile).</summary>
        public PerformanceProfileType BoostProfile
        {
            get => Config.DefaultPerformanceProfile;
            set
            {
                if (Config.DefaultPerformanceProfile == value) return;
                Config.DefaultPerformanceProfile = value;
                ConfigurationManager.Save(Config);
                Logger.Info($"[Boost] Default profile set to {value}", "MainViewModel");
                OnPropertyChanged();
                RefreshBoostPlan();
            }
        }

        /// <summary>The profile the next boost uses: the running game's, otherwise the default.</summary>
        public PerformanceProfileType EffectiveBoostProfile => ActiveGameProfile?.ProfileType ?? Config.DefaultPerformanceProfile;

        public string BoostTargetDisplay => ActiveGameProfile?.Name ?? Loc["Boost_Target_System"];
        public string BoostProfileDescription => Loc[GameProfile.GetProfileLocKey(BoostProfile) + "_Desc"];
        public string BoostActiveGameNote => ActiveGameProfile is { } game
            ? string.Format(Loc["Boost_Profile_ActiveGameNote"], game.Name, Loc[GameProfile.GetProfileLocKey(game.ProfileType)])
            : string.Empty;
        public string BoostPlanSummary => string.Format(Loc["Boost_Plan_Summary"], BoostPlan.Count(i => i.WillApply), BoostPlan.Count(i => !i.WillApply));
        public bool HasLastBoost => _lastBoost != null;
        public string LastBoostSummary => _lastBoost is not { } r
            ? string.Empty
            : string.Format(Loc["Boost_LastSummary"], r.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                r.GameName == GlobalBoostName ? Loc["Boost_Target_SystemShort"] : r.GameName,
                Loc[GameProfile.GetProfileLocKey(r.Profile)], r.AppliedCount, r.SkippedCount, r.FailedCount);
        public bool IsCheckingBoostValues => Volatile.Read(ref _checkingBoostValues) != 0;

        public OptimizationState CurrentState { get => _currentState; set => SetProperty(ref _currentState, value); }
        public string StatusDisplay { get => _statusDisplay; set => SetProperty(ref _statusDisplay, value); }
        public string ActiveGameName { get => _activeGameName; set => SetProperty(ref _activeGameName, value); }

        public string CurrentPowerPlan
        {
            get => _currentPowerPlan;
            set { if (SetProperty(ref _currentPowerPlan, value)) OnPropertyChanged(nameof(CurrentPowerPlanDisplay)); }
        }

        public string HardwareSummary { get => _hardwareSummary; set => SetProperty(ref _hardwareSummary, value); }

        public double CpuUsage { get => _cpuUsage; set => SetProperty(ref _cpuUsage, value); }
        public double RamUsage { get => _ramUsage; set => SetProperty(ref _ramUsage, value); }
        public double GpuUsage { get => _gpuUsage; set => SetProperty(ref _gpuUsage, value); }
        public string CpuDetails { get => _cpuDetails; set => SetProperty(ref _cpuDetails, value); }
        public string RamDetails { get => _ramDetails; set => SetProperty(ref _ramDetails, value); }
        public string GpuDetails { get => _gpuDetails; set => SetProperty(ref _gpuDetails, value); }

        public bool HasUnfinishedSessions { get => _hasUnfinishedSessions; set => SetProperty(ref _hasUnfinishedSessions, value); }
        public bool IsBusy { get => _isBusy; set => SetProperty(ref _isBusy, value); }
        public string BusyMessage { get => _busyMessage; set => SetProperty(ref _busyMessage, value); }

        public bool IsGameScanning { get => _isGameScanning; set => SetProperty(ref _isGameScanning, value); }
        public string DiscoveryStatusText
        {
            get => string.IsNullOrEmpty(_discoveryStatusText) ? Loc["Games_Subtitle_Default"] : _discoveryStatusText;
            set => SetProperty(ref _discoveryStatusText, value);
        }
        public string CurrentGameFilter { get => _currentGameFilter; set => SetProperty(ref _currentGameFilter, value); }

        public string GameSearchQuery
        {
            get => _gameSearchQuery;
            set { if (SetProperty(ref _gameSearchQuery, value)) ApplyGameFilters(); }
        }

        public CleanerStage CleanerStage => CleanerVM.CleanerStage;
        public string CleanableBytesFormatted => CleanerVM.CleanableBytesFormatted;
        public string FreedBytesFormatted => CleanerVM.FreedBytesFormatted;

        public bool HasErrorMessage { get => _hasErrorMessage; set => SetProperty(ref _hasErrorMessage, value); }
        public string ErrorTitle { get => _errorTitle; set => SetProperty(ref _errorTitle, value); }
        public string ErrorSummary { get => _errorSummary; set => SetProperty(ref _errorSummary, value); }
        public string ErrorDetails { get => _errorDetails; set => SetProperty(ref _errorDetails, value); }
        public bool SettingsSavedNoticeVisible { get => _settingsSavedNoticeVisible; set => SetProperty(ref _settingsSavedNoticeVisible, value); }

        public bool IsSafeModeActive => App.IsSafeMode;
        public string VersionDisplay => App.VersionString;
        public string DeploymentDisplay => File.Exists(Path.Combine(AppContext.BaseDirectory, "Veloce.dll")) ? "Framework Release" : "Standalone Single-File";

        public AppConfig Config => ConfigurationManager.Current;

        public string SelectedTheme
        {
            get => _selectedTheme;
            set
            {
                if (SetProperty(ref _selectedTheme, value))
                {
                    Config.Theme = value;
                    ConfigurationManager.Save(Config);
                    App.ApplyTheme(value);
                }
            }
        }

        public BackgroundPreloadManager Preload => BackgroundPreloadManager.Instance;

        public string DebloatLastUpdated => DebloatVM.DebloatLastUpdated;
        public string CleanerLastUpdated => CleanerVM.CleanerLastUpdated;
        public string ServicesLastUpdated => Preload.ServiceCache.LastUpdatedDisplay;
        public string StartupLastUpdated => Preload.StartupCache.LastUpdatedDisplay;
        public string SecurityLastUpdated => Preload.SecurityCache.LastUpdatedDisplay;
        public string SnapshotsLastUpdated => Preload.SnapshotCache.LastUpdatedDisplay;
        public string LogsLastUpdated => Preload.LogCache.LastUpdatedDisplay;

        // ---------------- Commands ----------------

        public ICommand NavigateCommand { get; }
        public ICommand DismissErrorCommand { get; }
        public ICommand OpenDrawerCommand { get; }
        public ICommand CloseDrawerCommand { get; }

        public ICommand OneClickBoostCommand { get; }
        public ICommand OneClickCleanCommand { get; }
        public ICommand OneClickRestoreCommand { get; }
        public ICommand StartBoostCommand { get; }
        public ICommand StopRestoreCommand { get; }
        public ICommand ApplySingleOptimizerCommand { get; }
        public ICommand RestoreSingleOptimizerCommand { get; }

        public ICommand ScanCleanerCommand => CleanerVM.ScanCleanerCommand;
        public ICommand ExecuteCleanCommand => CleanerVM.ExecuteCleanCommand;
        public ICommand SelectAllCleanerCommand => CleanerVM.SelectAllCleanerCommand;
        public ICommand DeselectAllCleanerCommand => CleanerVM.DeselectAllCleanerCommand;
        public ICommand ToggleCleanerItemCommand => CleanerVM.ToggleCleanerItemCommand;

        public ICommand ScanGamesCommand { get; }
        public ICommand CancelScanGamesCommand { get; }
        public ICommand FilterGamesCommand { get; }
        public ICommand AddGameCommand { get; }
        public ICommand DeleteGameCommand { get; }
        public ICommand ToggleAutoBoostCommand { get; }
        public ICommand CycleGameProfileCommand { get; }
        public ICommand CheckBoostValuesCommand { get; }

        public ICommand RefreshDebloatCommand => DebloatVM.RefreshDebloatCommand;
        public ICommand SetDebloatFilterCommand => DebloatVM.SetDebloatFilterCommand;
        public ICommand RemoveDebloatPackageCommand { get; }
        public ICommand RefreshServicesCommand { get; }
        public ICommand StopServiceCommand { get; }
        public ICommand StartServiceCommand { get; }
        public ICommand SetServicesFilterCommand { get; }
        public ICommand RefreshSecurityCommand { get; }
        public ICommand LaunchUninstallerCommand { get; }
        public ICommand VerifySecurityModuleCommand { get; }
        public ICommand RefreshStartupCommand { get; }
        public ICommand ToggleStartupItemCommand { get; }
        public ICommand SetStartupFilterCommand { get; }

        public ICommand RestoreSnapshotCommand { get; }
        public ICommand RestoreAllSnapshotsCommand { get; }
        public ICommand RecoverCrashSessionCommand { get; }
        public ICommand RefreshLogsCommand { get; }
        public ICommand ClearLogsCommand { get; }
        public ICommand ExportLogsCommand { get; }
        public ICommand OpenLogFolderCommand { get; }
        public ICommand SaveSettingsCommand { get; }
        public ICommand SwitchLanguageCommand { get; }

        public MainViewModel()
        {
            BindingOperations.EnableCollectionSynchronization(Games, _gamesLock);
            BindingOperations.EnableCollectionSynchronization(FilteredGames, _filteredGamesLock);
            BindingOperations.EnableCollectionSynchronization(Snapshots, _snapshotsLock);
            BindingOperations.EnableCollectionSynchronization(RecentLogs, _logsLock);
            BindingOperations.EnableCollectionSynchronization(Optimizers, _optimizersLock);
            BindingOperations.EnableCollectionSynchronization(Services, _servicesLock);
            BindingOperations.EnableCollectionSynchronization(FilteredServices, _servicesLock);
            BindingOperations.EnableCollectionSynchronization(SecurityModules, _securityLock);
            BindingOperations.EnableCollectionSynchronization(StartupItems, _startupLock);
            BindingOperations.EnableCollectionSynchronization(FilteredStartupItems, _startupLock);
            BindingOperations.EnableCollectionSynchronization(LastBoostResults, _boostResultsLock);

            _selectedTheme = AvailableThemes.Contains(Config.Theme) ? Config.Theme : "Dark";

            DebloatVM.SetBusyAction = (isBusy, msg) => RunOnUI(() => { IsBusy = isBusy; BusyMessage = msg; });
            CleanerVM.SetBusyAction = (isBusy, msg) => RunOnUI(() => { IsBusy = isBusy; BusyMessage = msg; });
            DebloatVM.ErrorAction = (title, summary, details) => ShowError(title, summary, details);
            DebloatVM.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DebloatViewModel.DebloatLastUpdated)) OnPropertyChanged(nameof(DebloatLastUpdated));
                if (e.PropertyName == nameof(DebloatViewModel.DebloatSearchResultText)) OnPropertyChanged(nameof(DebloatSearchResultText));
            };
            CleanerVM.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CleanerViewModel.CleanerStage)) OnPropertyChanged(nameof(CleanerStage));
                if (e.PropertyName == nameof(CleanerViewModel.CleanableBytesFormatted)) OnPropertyChanged(nameof(CleanableBytesFormatted));
                if (e.PropertyName == nameof(CleanerViewModel.FreedBytesFormatted)) OnPropertyChanged(nameof(FreedBytesFormatted));
                if (e.PropertyName == nameof(CleanerViewModel.CleanerLastUpdated)) OnPropertyChanged(nameof(CleanerLastUpdated));
            };

            NavigateCommand = new RelayCommand(p => CurrentView = p?.ToString() ?? "Dashboard");
            DismissErrorCommand = new RelayCommand(_ => HasErrorMessage = false);
            OpenDrawerCommand = new RelayCommand(OpenItemDrawer);
            CloseDrawerCommand = new RelayCommand(_ => IsDrawerOpen = false);

            OneClickBoostCommand = new RelayCommand(async _ => await ExecuteOneClickBoostAsync());
            OneClickCleanCommand = new RelayCommand(async _ => await ExecuteOneClickCleanAsync());
            OneClickRestoreCommand = new RelayCommand(async _ => await ExecuteRestoreAsync());
            StartBoostCommand = new RelayCommand(async p => await ExecuteBoostForProfileAsync(p as GameProfile));
            StopRestoreCommand = new RelayCommand(async _ => await ExecuteRestoreAsync());
            ApplySingleOptimizerCommand = new RelayCommand<IOptimizer>(async opt => await ApplySingleOptimizerAsync(opt));
            RestoreSingleOptimizerCommand = new RelayCommand<IOptimizer>(async opt => await RestoreSingleOptimizerAsync(opt));

            ScanGamesCommand = new RelayCommand(async _ => await ScanGamesAsync());
            CancelScanGamesCommand = new RelayCommand(_ => _discoveryCts?.Cancel());
            FilterGamesCommand = new RelayCommand(p => SetGameFilter(p?.ToString() ?? "All"));
            AddGameCommand = new RelayCommand(_ => AddNewGameManually());
            DeleteGameCommand = new RelayCommand<GameProfile>(DeleteGame);
            ToggleAutoBoostCommand = new RelayCommand<GameProfile>(ToggleAutoBoost);
            CycleGameProfileCommand = new RelayCommand<GameProfile>(CycleGameProfile);
            CheckBoostValuesCommand = new RelayCommand(async _ => await CheckBoostValuesAsync());

            RemoveDebloatPackageCommand = new RelayCommand<AppxPackageItem>(async p => { if (p != null) await DebloatVM.RemoveDebloatPackageAsync(p); });
            RefreshServicesCommand = new RelayCommand(async _ => await RefreshServicesAsync());
            StopServiceCommand = new RelayCommand<WindowsServiceItem>(async s => await StopServiceAsync(s));
            StartServiceCommand = new RelayCommand<WindowsServiceItem>(async s => await StartServiceAsync(s));
            SetServicesFilterCommand = new RelayCommand(p => ServicesFilter = p?.ToString() ?? "All");
            RefreshSecurityCommand = new RelayCommand(async _ => await RefreshSecurityAsync());
            LaunchUninstallerCommand = new RelayCommand<DetectedSecurityModule>(LaunchUninstaller);
            VerifySecurityModuleCommand = new RelayCommand<DetectedSecurityModule>(async m => await VerifySecurityModuleAsync(m));
            RefreshStartupCommand = new RelayCommand(async _ => await RefreshStartupAsync());
            ToggleStartupItemCommand = new RelayCommand<StartupItem>(async i => await ToggleStartupItemAsync(i));
            SetStartupFilterCommand = new RelayCommand(p => StartupFilter = p?.ToString() ?? "All");

            RestoreSnapshotCommand = new RelayCommand<SnapshotRecord>(async s => await RestoreSnapshotAsync(s));
            RestoreAllSnapshotsCommand = new RelayCommand(async _ => await ExecuteRestoreAsync());
            RecoverCrashSessionCommand = new RelayCommand(async _ => await RecoverCrashSessionAsync());
            RefreshLogsCommand = new RelayCommand(_ => RefreshLogs());
            ClearLogsCommand = new RelayCommand(_ => ClearLogs());
            ExportLogsCommand = new RelayCommand(_ => ExportLogs());
            OpenLogFolderCommand = new RelayCommand(_ => OpenLogFolder());
            SaveSettingsCommand = new RelayCommand(async _ => await SaveSettingsAsync());
            SwitchLanguageCommand = new RelayCommand(p => SwitchLanguage(p?.ToString() ?? "ko-KR"));

            LoadLastBoost();
            UpdateStatusDisplay();
            Logger.LogAdded += OnLogAdded;
            Loc.LanguageChanged += OnLanguageChanged;

            // Non-blocking background initialization after the first paint
            Task.Run(async () =>
            {
                await Task.Delay(100);
                await InitializeAsync();
            });
        }

        // ======================================================================
        // Initialization & shutdown
        // ======================================================================

        private async Task InitializeAsync()
        {
            try
            {
                var container = await BackgroundInitializationManager.InitializeSubsystemsAsync(null, App.IsSafeMode);
                _hardwareEngine = container.HardwareEngine;
                _gameRepo = container.GameRepo;
                _gameDetectionEngine = container.GameDetectionEngine;
                _discoveryEngine = container.DiscoveryEngine;
                _snapshotEngine = container.SnapshotEngine;
                _recoveryEngine = container.RecoveryEngine;
                _boostEngine = container.BoostEngine;
                _serviceManager = container.ServiceManager;
                _securityScanner = container.SecurityScanner;
                _startupManager = container.StartupManager;

                _hardwareEngine.TelemetryUpdated += OnTelemetryUpdated;
                _stateMachine.StateChanged += OnStateChanged;

                if (!App.IsSafeMode)
                {
                    _gameDetectionEngine.GameStarted += (prof, proc) => RunOnUI(() => OnGameStarted(prof, proc));
                    _gameDetectionEngine.GameExited += prof => RunOnUI(() => OnGameExited(prof));
                }

                ReloadGameProfiles();
                ReloadSnapshots();
                ReloadOptimizers();
                RefreshLogs();

                if (_recoveryEngine.HasUnfinishedSessions(out var unfinished) && unfinished.Count > 0)
                {
                    HasUnfinishedSessions = true;
                    _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
                }

                HardwareSummary = $"{Environment.ProcessorCount} Threads | {Veloce.Core.WindowsVersionInfo.GetDisplayName(Environment.OSVersion.Version)} (Build {Environment.OSVersion.Version.Build})";
                UpdateStatusDisplay();
                await QueryActivePowerPlanAsync();

                Preload.PreloadProgressChanged += (mod, _, _) => RunOnUI(() => OnPreloadModuleCompleted(mod));
                Preload.PreloadCompleted += () => RunOnUI(() =>
                {
                    OnPropertyChanged(nameof(ServicesLastUpdated));
                    OnPropertyChanged(nameof(StartupLastUpdated));
                    OnPropertyChanged(nameof(SecurityLastUpdated));
                    OnPropertyChanged(nameof(SnapshotsLastUpdated));
                    OnPropertyChanged(nameof(LogsLastUpdated));
                });

                _ = Task.Run(() => Preload.StartPreloadAsync(container));

                // Keep the logon task in sync with the current executable location.
                if (Config.AutoStartWithWindows && !App.IsSafeMode)
                {
                    string exePath = App.ExecutablePath;
                    _ = Task.Run(() => AutoStartManager.Apply(true, exePath));
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Subsystem initialization warning: {ex.Message}", "MainViewModel");
            }
        }

        /// <summary>
        /// Stops background engines and restores every active boost. Must not depend on the UI thread
        /// (it is also called while Windows is ending the session).
        /// </summary>
        public async Task ShutdownAsync()
        {
            Logger.LogAdded -= OnLogAdded;
            try { Preload.Cancel(); } catch { }
            try { _gameDetectionEngine?.Stop(); } catch { }
            try { _hardwareEngine?.Stop(); } catch { }

            if (_boostEngine == null || _snapshotEngine == null) return;

            bool lockTaken = await _operationLock.WaitAsync(TimeSpan.FromSeconds(10));
            try
            {
                foreach (var snapshot in _snapshotEngine.GetAllSnapshots().Where(s => s.IsActive && !s.IsRestored))
                {
                    Logger.Info($"Restoring active snapshot [{snapshot.Id}] before exit", "MainViewModel");
                    await _boostEngine.RestoreSnapshotAsync(snapshot);
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Restore on exit failed: {ex.Message}", "MainViewModel");
            }
            finally
            {
                if (lockTaken) _operationLock.Release();
            }

            try { _gameDetectionEngine?.Dispose(); } catch { }
            try { _hardwareEngine?.Dispose(); } catch { }
        }

        // ======================================================================
        // Telemetry, state & status
        // ======================================================================

        private void OnTelemetryUpdated(HardwareTelemetryData data)
        {
            RunOnUI(() =>
            {
                CpuUsage = data.CpuUsagePercent;
                RamUsage = data.RamUsagePercent;
                GpuUsage = data.GpuUsagePercent;

                CpuDetails = $"{data.CpuName} ({data.CpuUsagePercent:F0}%)";
                RamDetails = $"{data.RamUsedGb:F1} GB / {data.RamTotalGb:F1} GB";
                GpuDetails = string.IsNullOrEmpty(data.GpuName) ? "DirectX GPU" : $"{data.GpuName} ({data.GpuUsagePercent:F0}%)";
            });
        }

        private void OnStateChanged(OptimizationState oldState, OptimizationState newState, string description)
        {
            RunOnUI(() =>
            {
                CurrentState = newState;
                ActiveGameName = _stateMachine.ActiveGameName;
                UpdateStatusDisplay();
                // The running game decides the target, profile and priority shown on Dashboard and Boost.
                RefreshBoostPlan();
            });
        }

        private void OnLanguageChanged()
        {
            RunOnUI(() =>
            {
                UpdateStatusDisplay();
                OnPropertyChanged(nameof(Loc));
                OnPropertyChanged(nameof(CurrentViewTitle));
                OnPropertyChanged(nameof(CurrentPowerPlanDisplay));
                OnPropertyChanged(nameof(GamePriorityDisplay));
                OnPropertyChanged(nameof(ProfileDisplay));
                OnPropertyChanged(nameof(DiscoveryStatusText));
                RelocalizeScannedItems();
                RelocalizeBoostScreen();
                ApplyServicesFilters();
                ApplyStartupFilters();
                ApplyGameFilters();

                // The drawer holds a snapshot built in the previous language; rebuild it from its source.
                if (IsDrawerOpen && _drawerSource != null) OpenItemDrawer(_drawerSource);
            });
        }

        /// <summary>
        /// Scanned items (services, startup apps, security modules, packages, cleaner results) carry
        /// their descriptions as plain strings filled in the language active at scan time. Refill them
        /// in the current language; the filter calls that follow rebuild the visible lists.
        /// </summary>
        private void RelocalizeScannedItems()
        {
            lock (_servicesLock)
            {
                foreach (var s in Services) ServiceManager.ApplyLocalizedTexts(s);
            }
            lock (_startupLock)
            {
                foreach (var i in StartupItems) StartupManager.ApplyLocalizedTexts(i);
            }
            lock (_securityLock)
            {
                var modules = SecurityModules.ToList();
                foreach (var m in modules) SecurityScanner.ApplyLocalizedTexts(m);
                SecurityModules.Clear();
                foreach (var m in modules) SecurityModules.Add(m);
            }
            DebloatVM.RelocalizeItems();
            CleanerVM.RelocalizeItems();
        }

        private void UpdateStatusDisplay()
        {
            if (App.IsSafeMode)
            {
                StatusDisplay = Loc["App_SafeMode_Banner"];
                return;
            }

            string game = string.IsNullOrEmpty(ActiveGameName) ? "" : $" ({ActiveGameName})";
            StatusDisplay = CurrentState switch
            {
                OptimizationState.Idle => Loc["State_Idle"],
                OptimizationState.Detecting => $"{Loc["State_Detecting"]}{game}",
                OptimizationState.Snapshotting => Loc["State_Snapshotting"],
                OptimizationState.Boosting => Loc["State_Boosting"],
                OptimizationState.BoostActive => $"{Loc["State_BoostActive"]}{game}",
                OptimizationState.Restoring => Loc["State_Restoring"],
                OptimizationState.Restored => Loc["State_Restored"],
                OptimizationState.Error => Loc["State_Error"],
                OptimizationState.RecoveryRequired => Loc["State_RecoveryRequired"],
                _ => Loc["State_Idle"]
            };
        }

        // ======================================================================
        // Boost & restore
        // ======================================================================

        private async void OnGameStarted(GameProfile profile, Process process)
        {
            try
            {
                if (App.IsSafeMode || _boostEngine == null) return;
                if (!Config.EnableAutoBoost || !profile.AutoBoost || !profile.IsEnabled)
                {
                    Logger.Info($"[Auto-Boost] {profile.Name} detected, auto boost disabled for this game or globally.", "MainViewModel");
                    return;
                }

                await RunBoostAsync(profile.Name, process.ProcessName, profile.ProfileType, process, isAutomatic: true);
            }
            catch (Exception ex)
            {
                _stateMachine.TransitionTo(OptimizationState.Error, profile.Name);
                ShowError(Loc["Err_Boost_Title"], Loc["State_Error"], ex.Message);
            }
        }

        private async void OnGameExited(GameProfile profile)
        {
            try
            {
                if (App.IsSafeMode || _boostEngine == null || _snapshotEngine == null) return;
                if (!Config.EnableAutoRestore || !profile.AutoRestore)
                {
                    Logger.Info($"[Auto-Restore] {profile.Name} exited, auto restore disabled. Boost remains active.", "MainViewModel");
                    return;
                }

                var snapshots = _snapshotEngine.GetActiveUnrestoredSnapshots()
                    .Where(s => s.GameName == profile.Name)
                    .ToList();
                if (snapshots.Count == 0) return;

                bool ok = await RunRestoreAsync(snapshots, profile.Name);
                NotificationRequested?.Invoke("Veloce",
                    ok ? string.Format(Loc["Notify_Restored"], profile.Name) : Loc["Err_Restore_Partial"], !ok);
            }
            catch (Exception ex)
            {
                _stateMachine.TransitionTo(OptimizationState.Error, profile.Name);
                ShowError(Loc["Err_Restore_Title"], Loc["State_Error"], ex.Message);
            }
        }

        public async Task ExecuteOneClickBoostAsync()
        {
            // Prefer the game that is running right now; otherwise apply a global gaming boost.
            var activeProfile = _gameDetectionEngine?.ActiveGameProfile;
            if (activeProfile != null)
            {
                await ExecuteBoostForProfileAsync(activeProfile);
            }
            else
            {
                await ExecuteBoostForProfileAsync(new GameProfile
                {
                    Name = GlobalBoostName,
                    ProcessName = "System",
                    ProfileType = Config.DefaultPerformanceProfile
                });
            }
        }

        public async Task ExecuteOneClickCleanAsync()
        {
            CurrentView = "Cleaner";
            await CleanerVM.ScanCleanerAsync();
        }

        public async Task ExecuteBoostForProfileAsync(GameProfile? profile)
        {
            if (profile == null || _boostEngine == null) return;

            Process? process = FindRunningProcess(profile);
            try
            {
                await RunBoostAsync(profile.Name, profile.ProcessName, profile.ProfileType, process, isAutomatic: false);
            }
            finally
            {
                // Only dispose processes we looked up ourselves, never the detection engine's tracked one.
                if (process != null && !ReferenceEquals(process, _gameDetectionEngine?.ActiveGameProcess))
                {
                    process.Dispose();
                }
            }
        }

        private Process? FindRunningProcess(GameProfile profile)
        {
            var tracked = _gameDetectionEngine?.ActiveGameProcess;
            if (tracked != null && _gameDetectionEngine?.ActiveGameProfile?.Id == profile.Id)
            {
                return tracked;
            }

            if (string.IsNullOrWhiteSpace(profile.ProcessName) || profile.ProcessName == "System") return null;
            try
            {
                var matches = Process.GetProcessesByName(profile.ProcessName);
                var first = matches.FirstOrDefault();
                foreach (var p in matches.Where(p => !ReferenceEquals(p, first))) p.Dispose();
                return first;
            }
            catch
            {
                return null;
            }
        }

        private async Task RunBoostAsync(string gameName, string processName, PerformanceProfileType profileType, Process? process, bool isAutomatic)
        {
            if (_boostEngine == null) return;

            if (!await _operationLock.WaitAsync(0))
            {
                Logger.Warning($"Boost for '{gameName}' ignored: another boost/restore is in progress.", "MainViewModel");
                return;
            }

            try
            {
                if (CurrentState == OptimizationState.BoostActive)
                {
                    Logger.Info($"Boost for '{gameName}' skipped: a boost is already active.", "MainViewModel");
                    return;
                }

                IsBusy = !isAutomatic;
                BusyMessage = Loc["State_Boosting"];
                if (isAutomatic) _stateMachine.TransitionTo(OptimizationState.Detecting, gameName);
                _stateMachine.TransitionTo(OptimizationState.Snapshotting, gameName);
                _stateMachine.TransitionTo(OptimizationState.Boosting, gameName);

                // Optimizers call blocking Win32 APIs / powercfg; keep the UI thread responsive.
                var engine = _boostEngine;
                var summary = await Task.Run(() => engine.BoostAsync(gameName, processName, profileType, process));

                RunOnUI(() =>
                {
                    lock (_boostResultsLock)
                    {
                        LastBoostResults.Clear();
                        foreach (var r in summary.Results) LastBoostResults.Add(r);
                    }
                    RecordLastBoost(summary);
                });

                if (summary.IsSuccessful && !summary.PersistenceFailed)
                {
                    _stateMachine.TransitionTo(OptimizationState.BoostActive, gameName);
                    Logger.Info($"[{(isAutomatic ? "Auto-Boost" : "Manual Boost")}] {gameName}: {summary.AppliedCount} applied, {summary.SkippedCount} skipped", "MainViewModel");
                    NotificationRequested?.Invoke("Veloce", string.Format(Loc["Notify_BoostApplied"], gameName, summary.AppliedCount), false);
                }
                else
                {
                    // BoostEngine already rolled back; surface the failure and return to a clean state.
                    _stateMachine.TransitionTo(OptimizationState.Error, gameName);
                    string details = string.Join(Environment.NewLine, summary.Results
                        .Where(r => r.Status == OptimizerStatus.Failed)
                        .Select(r => $"{r.OptimizerName}: {r.Message}"));
                    ShowError(Loc["Err_Boost_Title"], string.Format(Loc["Notify_BoostFailed"], gameName), details);
                    NotificationRequested?.Invoke("Veloce", string.Format(Loc["Notify_BoostFailed"], gameName), true);

                    bool needsRecovery = summary.Snapshot?.RecoveryRequired == true;
                    HasUnfinishedSessions = needsRecovery;
                    _stateMachine.TransitionTo(needsRecovery ? OptimizationState.RecoveryRequired : OptimizationState.Idle);
                }

                ReloadSnapshots();
                await QueryActivePowerPlanAsync();
                if (CurrentView == "Boost") _ = CheckBoostValuesAsync();
            }
            finally
            {
                IsBusy = false;
                _operationLock.Release();
            }
        }

        public async Task ExecuteRestoreAsync()
        {
            if (_snapshotEngine == null) return;
            var snapshots = _snapshotEngine.GetActiveUnrestoredSnapshots();
            bool ok = await RunRestoreAsync(snapshots, null, showBusy: true);
            if (!ok)
            {
                ShowError(Loc["Err_Restore_Title"], Loc["Err_Restore_Partial"], string.Empty);
            }
        }

        public async Task RecoverCrashSessionAsync()
        {
            await ExecuteRestoreAsync();
        }

        public async Task RestoreSnapshotAsync(SnapshotRecord? snapshot)
        {
            if (snapshot == null) return;
            bool ok = await RunRestoreAsync(new List<SnapshotRecord> { snapshot }, null, showBusy: true);
            if (!ok)
            {
                ShowError(Loc["Err_Restore_Title"], Loc["Err_Restore_Partial"], string.Empty);
            }
        }

        /// <summary>Restores the given snapshots newest-first. Returns true when everything was restored.</summary>
        private async Task<bool> RunRestoreAsync(List<SnapshotRecord> snapshots, string? gameName, bool showBusy = false)
        {
            if (_boostEngine == null || _snapshotEngine == null) return false;

            await _operationLock.WaitAsync();
            try
            {
                IsBusy = showBusy;
                BusyMessage = Loc["State_Restoring"];
                _stateMachine.TransitionTo(OptimizationState.Restoring, gameName ?? "");

                bool allOk = true;
                var engine = _boostEngine;
                foreach (var s in snapshots.OrderByDescending(s => s.CreatedAt))
                {
                    allOk &= await Task.Run(() => engine.RestoreSnapshotAsync(s));
                }

                bool stillPending = _snapshotEngine.GetActiveUnrestoredSnapshots().Any();
                HasUnfinishedSessions = stillPending && !allOk;

                if (allOk && !stillPending)
                {
                    _stateMachine.TransitionTo(OptimizationState.Restored);
                    _stateMachine.TransitionTo(OptimizationState.Idle);
                }
                else if (allOk)
                {
                    // Other boosts (e.g. a manual global boost) remain active.
                    _stateMachine.TransitionTo(OptimizationState.Restored);
                    _stateMachine.TransitionTo(OptimizationState.Idle);
                    _stateMachine.TransitionTo(OptimizationState.Boosting);
                    _stateMachine.TransitionTo(OptimizationState.BoostActive);
                }
                else
                {
                    _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
                }

                Logger.Info($"[Restore] {snapshots.Count} snapshot(s) processed. Success: {allOk}", "MainViewModel");
                ReloadSnapshots();
                await QueryActivePowerPlanAsync();
                if (CurrentView == "Boost") _ = CheckBoostValuesAsync();
                return allOk;
            }
            catch (Exception ex)
            {
                _stateMachine.TransitionTo(OptimizationState.Error);
                Logger.Error($"Restore failed: {ex.Message}", "MainViewModel");
                return false;
            }
            finally
            {
                IsBusy = false;
                _operationLock.Release();
            }
        }

        public async Task ApplySingleOptimizerAsync(IOptimizer? opt)
        {
            if (opt == null || _snapshotEngine == null) return;

            await _operationLock.WaitAsync();
            try
            {
                var snapshot = _snapshotEngine.CreateSnapshot($"Manual: {opt.Name}", opt.Id, PerformanceProfileType.Gaming);
                // Persist before mutating, exactly like the boost pipeline, so a crash stays recoverable.
                if (!_snapshotEngine.SaveSnapshot(snapshot)) return;

                var res = await opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming, _gameDetectionEngine?.ActiveGameProcess);
                if (snapshot.Items.Any(i => i.IsMutated))
                {
                    _snapshotEngine.SaveSnapshot(snapshot);
                }
                else
                {
                    _snapshotEngine.DeleteSnapshot(snapshot.Id);
                }

                Logger.Info($"[Optimizer] {opt.Name}: {res.StatusDisplay} - {res.Message}", "MainViewModel");
                if (res.Status == OptimizerStatus.Failed)
                {
                    ShowError(opt.Name, res.StatusDisplay, res.Message);
                }
                ReloadSnapshots();
                await QueryActivePowerPlanAsync();
            }
            finally
            {
                _operationLock.Release();
            }
        }

        public async Task RestoreSingleOptimizerAsync(IOptimizer? opt)
        {
            if (opt == null || _snapshotEngine == null) return;

            await _operationLock.WaitAsync();
            try
            {
                var snapshots = _snapshotEngine.GetActiveUnrestoredSnapshots()
                    .Where(s => s.Items.Any(i => i.Category == opt.Id && i.IsMutated))
                    .ToList();

                foreach (var s in snapshots)
                {
                    var res = await opt.RestoreAsync(s);
                    if (res.Status == OptimizerStatus.Failed)
                    {
                        ShowError(opt.Name, res.StatusDisplay, res.Message);
                        continue;
                    }

                    foreach (var item in s.Items.Where(i => i.Category == opt.Id)) item.IsMutated = false;
                    if (!s.Items.Any(i => i.IsMutated))
                    {
                        s.IsActive = false;
                        s.IsRestored = true;
                        s.RecoveryRequired = false;
                        s.RestoredAt = DateTime.UtcNow;
                    }
                    _snapshotEngine.SaveSnapshot(s);
                }

                Logger.Info($"[Optimizer] {opt.Name} restored ({snapshots.Count} snapshot(s)).", "MainViewModel");
                ReloadSnapshots();
                await QueryActivePowerPlanAsync();
            }
            finally
            {
                _operationLock.Release();
            }
        }

        private async Task QueryActivePowerPlanAsync()
        {
            try
            {
                var opt = _boostEngine?.Optimizers.OfType<PowerPlanOptimizer>().FirstOrDefault();
                if (opt != null)
                {
                    string plan = await opt.QueryCurrentValueAsync();
                    RunOnUI(() => CurrentPowerPlan = plan);
                }
            }
            catch { }
        }

        // ======================================================================
        // Game catalog
        // ======================================================================

        public async Task ScanGamesAsync()
        {
            if (IsGameScanning || _discoveryEngine == null || _gameRepo == null) return;
            IsGameScanning = true;
            _discoveryCts = new CancellationTokenSource();
            DiscoveryStatusText = Loc["Common_Scanning"];

            try
            {
                var progress = new Progress<DiscoveryProgress>(report =>
                {
                    if (!report.IsFinished)
                    {
                        DiscoveryStatusText = string.Format(Loc["Games_ScanProgress"], report.CurrentLauncher, report.TotalDiscoveredSoFar);
                    }
                });

                var results = await _discoveryEngine.DiscoverAllGamesAsync(progress, _discoveryCts.Token);
                if (_discoveryCts.IsCancellationRequested)
                {
                    DiscoveryStatusText = Loc["Games_ScanCancelled"];
                    return;
                }

                _discoveryEngine.MergeDiscoveredIntoRepository(results, _gameRepo);
                ReloadGameProfiles();
                DiscoveryStatusText = string.Format(Loc["Games_ScanComplete"], results.Count);
            }
            catch (OperationCanceledException)
            {
                DiscoveryStatusText = Loc["Games_ScanCancelled"];
            }
            catch (Exception ex)
            {
                DiscoveryStatusText = string.Format(Loc["Games_ScanError"], ex.Message);
            }
            finally
            {
                IsGameScanning = false;
                _discoveryCts?.Dispose();
                _discoveryCts = null;
            }
        }

        public void SetGameFilter(string filter)
        {
            CurrentGameFilter = filter;
            ApplyGameFilters();
        }

        private void ApplyGameFilters()
        {
            RunOnUI(() =>
            {
                lock (_filteredGamesLock)
                {
                    FilteredGames.Clear();
                    IEnumerable<GameProfile> query;
                    lock (_gamesLock) query = Games.ToList();

                    if (!string.IsNullOrWhiteSpace(GameSearchQuery))
                    {
                        query = query.Where(g => g.Name.Contains(GameSearchQuery, StringComparison.OrdinalIgnoreCase) ||
                                                 g.ProcessName.Contains(GameSearchQuery, StringComparison.OrdinalIgnoreCase));
                    }

                    query = CurrentGameFilter switch
                    {
                        "Auto" => query.Where(g => g.DiscoverySource == "AutoDiscovered"),
                        "Manual" => query.Where(g => g.DiscoverySource == "Manual"),
                        "Missing" => query.Where(g => !g.IsExecutableFound),
                        _ => query
                    };

                    foreach (var g in query.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)) FilteredGames.Add(g);
                }
            });
        }

        public void AddNewGameManually()
        {
            if (_gameRepo == null) return;
            var ofd = new OpenFileDialog
            {
                Filter = "Executable Files (*.exe)|*.exe",
                Title = Loc["Games_AddGame"]
            };

            if (ofd.ShowDialog() != true) return;

            string path = ofd.FileName;
            string name = Path.GetFileNameWithoutExtension(path);
            var profile = new GameProfile
            {
                Name = name,
                ProcessName = name,
                ExecutablePath = path,
                Launcher = "Manual",
                DiscoverySource = "Manual",
                InstallationDirectory = Path.GetDirectoryName(path) ?? "",
                AutoBoost = true,
                AutoRestore = true,
                IsCustom = true,
                Priority = ProcessPriorityLevel.High,
                ProfileType = PerformanceProfileType.Gaming
            };
            _gameRepo.AddOrUpdateProfile(profile);
            ReloadGameProfiles();
            Logger.Info($"[Game Catalog] Added game manually: {profile.Name}", "MainViewModel");
        }

        public void DeleteGame(GameProfile? profile)
        {
            if (profile == null || _gameRepo == null) return;
            _gameRepo.DeleteProfile(profile.Id);
            ReloadGameProfiles();
            Logger.Info($"[Game Catalog] Removed game: {profile.Name}", "MainViewModel");
        }

        public void ToggleAutoBoost(GameProfile? profile)
        {
            if (profile == null || _gameRepo == null) return;
            profile.AutoBoost = !profile.AutoBoost;
            _gameRepo.AddOrUpdateProfile(profile);
            ReloadGameProfiles();
            Logger.Info($"[Game Catalog] Auto-boost for {profile.Name}: {(profile.AutoBoost ? "ENABLED" : "DISABLED")}", "MainViewModel");
        }

        public void ReloadGameProfiles()
        {
            if (_gameRepo == null) return;
            var profiles = _gameRepo.GetAllProfiles();
            RunOnUI(() =>
            {
                lock (_gamesLock)
                {
                    Games.Clear();
                    foreach (var p in profiles) Games.Add(p);
                }
                ApplyGameFilters();
            });
        }

        // ======================================================================
        // Detail drawer
        // ======================================================================

        public void OpenItemDrawer(object? item)
        {
            if (item == null) return;
            _drawerSource = item;

            try
            {
                bool isKr = Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
                string noDesc = isKr ? "설명이 제공되지 않습니다." : "No description available.";
                string unknown = isKr ? "알 수 없음" : "Unknown";

                SelectedDrawerItem = item switch
                {
                    AppxPackageItem pkg => new ItemExplanation
                    {
                        Identifier = pkg.Name,
                        DisplayName = pkg.Name,
                        Publisher = pkg.Publisher,
                        Category = string.IsNullOrWhiteSpace(pkg.Category) ? (isKr ? "Windows 기본 앱" : "Windows Built-in App") : pkg.Category,
                        RoleDescription = string.IsNullOrWhiteSpace(pkg.RoleDescription) ? noDesc : pkg.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(pkg.ImpactDescription) ? unknown : pkg.ImpactDescription,
                        RecommendationText = pkg.RecommendationText,
                        RiskText = pkg.RiskText,
                        RiskLevel = pkg.RiskLevel,
                        RecommendationCode = pkg.RecommendationCode,
                        IsProtected = pkg.IsProtected,
                        // Same source as the list: curated entry, Windows-provided text, or generic.
                        SourceInfo = ExplanationMetadataRepository.GetDebloatExplanation(pkg.Name, null, pkg.SystemInfo).SourceInfo
                    },
                    WindowsServiceItem svc => new ItemExplanation
                    {
                        Identifier = svc.ServiceName,
                        DisplayName = string.IsNullOrWhiteSpace(svc.DisplayName) ? svc.ServiceName : svc.DisplayName,
                        // Curated entries say Microsoft Windows; others show the binary's company when known.
                        Publisher = ExplanationMetadataRepository.GetServiceExplanation(svc.ServiceName, null, svc.SystemInfo).Publisher,
                        Category = isKr ? "시스템 서비스" : "System Service",
                        RoleDescription = string.IsNullOrWhiteSpace(svc.RoleDescription) ? noDesc : svc.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(svc.ImpactDescription) ? unknown : svc.ImpactDescription,
                        RecommendationText = svc.RecommendationText,
                        RiskText = svc.RiskText,
                        RiskLevel = svc.IsProtected ? "Protected" : "Low",
                        RecommendationCode = svc.RecommendationCode,
                        IsProtected = svc.IsProtected,
                        SourceInfo = ExplanationMetadataRepository.GetServiceExplanation(svc.ServiceName, null, svc.SystemInfo).SourceInfo + " | " +
                            (isKr ? $"시작 유형: {svc.StartTypeDisplay} | 상태: {svc.StatusDisplay}" : $"Start Type: {svc.StartType} | Status: {svc.Status}")
                    },
                    StartupItem st => new ItemExplanation
                    {
                        Identifier = st.Name,
                        DisplayName = st.Name,
                        Publisher = st.Publisher,
                        Category = isKr ? "시작 프로그램" : "Startup App",
                        RoleDescription = string.IsNullOrWhiteSpace(st.RoleDescription) ? noDesc : st.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(st.ImpactDescription) ? unknown : st.ImpactDescription,
                        RecommendationText = st.RecommendationText,
                        RiskText = st.RiskText,
                        RiskLevel = st.RiskLevel,
                        RecommendationCode = st.RecommendationCode,
                        IsProtected = st.IsProtected,
                        SourceInfo = $"{ExplanationMetadataRepository.GetStartupExplanation(st.Name, null, st.SystemInfo).SourceInfo} | {st.LocationDisplay} | {st.Command}"
                    },
                    DetectedSecurityModule sec => new ItemExplanation
                    {
                        Identifier = sec.Name,
                        DisplayName = sec.Name,
                        Publisher = sec.Vendor,
                        Category = isKr ? "보안 & 그리드 모듈" : "Security & Grid Module",
                        RoleDescription = string.IsNullOrWhiteSpace(sec.RoleDescription) ? noDesc : sec.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(sec.ImpactDescription) ? unknown : sec.ImpactDescription,
                        RecommendationText = sec.RecommendationText,
                        RiskText = sec.RiskText,
                        RiskLevel = sec.RiskLevel,
                        RecommendationCode = sec.RecommendationCode,
                        IsProtected = false,
                        SourceInfo = sec.DetectedPath
                    },
                    CleanerCategoryResult cln => new ItemExplanation
                    {
                        Identifier = cln.CategoryName,
                        DisplayName = cln.DisplayName,
                        Publisher = "Veloce Cleaner",
                        Category = isKr ? "저장공간 정리" : "Disk Cleanup",
                        RoleDescription = string.IsNullOrWhiteSpace(cln.RoleDescription) ? noDesc : cln.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(cln.ImpactDescription) ? unknown : cln.ImpactDescription,
                        RecommendationText = cln.Recommendation,
                        RiskText = cln.RiskLevel,
                        RiskLevel = cln.RiskLevel,
                        RecommendationCode = "Optional",
                        IsProtected = false,
                        SourceInfo = $"{cln.SizeDisplay} ({cln.FileCount})"
                    },
                    _ => null
                };

                IsDrawerOpen = SelectedDrawerItem != null;
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to open detail drawer: {ex.Message}", "MainViewModel");
                SelectedDrawerItem = new ItemExplanation
                {
                    DisplayName = Loc["Common_Error"],
                    RoleDescription = Loc["Drawer_Error_Desc"],
                    ImpactDescription = ex.Message
                };
                IsDrawerOpen = true;
            }
        }

        // ======================================================================
        // Services, startup & security
        // ======================================================================

        private void ApplyServicesFilters()
        {
            RunOnUI(() =>
            {
                lock (_servicesLock)
                {
                    var q = ServicesSearchQuery.Trim();
                    IEnumerable<WindowsServiceItem> list = Services.ToList();

                    if (!string.IsNullOrEmpty(q))
                    {
                        list = list.Where(s => s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                               s.ServiceName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                               s.RoleDescription.Contains(q, StringComparison.OrdinalIgnoreCase));
                    }

                    list = ServicesFilter switch
                    {
                        "Running" => list.Where(s => s.IsRunning),
                        "Stopped" => list.Where(s => !s.IsRunning),
                        "Protected" => list.Where(s => s.IsProtected),
                        "Optimizable" => list.Where(s => s.IsOptimizable),
                        _ => list
                    };

                    FilteredServices.Clear();
                    foreach (var item in list) FilteredServices.Add(item);
                }
            });
        }

        private void ApplyStartupFilters()
        {
            RunOnUI(() =>
            {
                lock (_startupLock)
                {
                    var q = StartupSearchQuery.Trim();
                    IEnumerable<StartupItem> list = StartupItems.ToList();

                    if (!string.IsNullOrEmpty(q))
                    {
                        list = list.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                               i.Command.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                               i.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase));
                    }

                    if (StartupFilter == "Enabled") list = list.Where(i => i.IsEnabled);
                    else if (StartupFilter == "Disabled") list = list.Where(i => !i.IsEnabled);

                    FilteredStartupItems.Clear();
                    foreach (var item in list) FilteredStartupItems.Add(item);
                }
            });
        }

        private void SetServices(IEnumerable<WindowsServiceItem> services)
        {
            RunOnUI(() =>
            {
                lock (_servicesLock)
                {
                    Services.Clear();
                    foreach (var s in services) Services.Add(s);
                }
                ApplyServicesFilters();
            });
        }

        private void SetStartupItems(IEnumerable<StartupItem> items)
        {
            RunOnUI(() =>
            {
                lock (_startupLock)
                {
                    StartupItems.Clear();
                    foreach (var i in items) StartupItems.Add(i);
                }
                ApplyStartupFilters();
            });
        }

        private void SetSecurityModules(IEnumerable<DetectedSecurityModule> modules)
        {
            RunOnUI(() =>
            {
                lock (_securityLock)
                {
                    SecurityModules.Clear();
                    foreach (var m in modules) SecurityModules.Add(m);
                }
            });
        }

        private void OnPreloadModuleCompleted(string moduleName)
        {
            switch (moduleName)
            {
                case "Debloat":
                    if (Preload.DebloatCache.Data != null) DebloatVM.LoadPackages(Preload.DebloatCache.Data);
                    break;

                case "Services":
                    if (Preload.ServiceCache.Data != null) SetServices(Preload.ServiceCache.Data);
                    OnPropertyChanged(nameof(ServicesLastUpdated));
                    break;

                case "Startup":
                    if (Preload.StartupCache.Data != null) SetStartupItems(Preload.StartupCache.Data);
                    OnPropertyChanged(nameof(StartupLastUpdated));
                    break;

                case "Security":
                    if (Preload.SecurityCache.Data != null) SetSecurityModules(Preload.SecurityCache.Data);
                    OnPropertyChanged(nameof(SecurityLastUpdated));
                    break;

                case "Cleaner":
                    if (Preload.CleanerCache.Data != null) CleanerVM.LoadResults(Preload.CleanerCache.Data);
                    break;

                case "Snapshots":
                    ReloadSnapshots();
                    OnPropertyChanged(nameof(SnapshotsLastUpdated));
                    break;

                case "Logs":
                    OnPropertyChanged(nameof(LogsLastUpdated));
                    break;

                case "GameDiscovery":
                    ReloadGameProfiles();
                    break;
            }
        }

        public async Task RefreshServicesAsync()
        {
            if (_serviceManager == null) return;
            IsBusy = true;
            BusyMessage = Loc["Common_Scanning"];
            try
            {
                SetServices(await _serviceManager.GetAllServicesAsync());
                Preload.ServiceCache.LastUpdated = DateTime.Now;
                OnPropertyChanged(nameof(ServicesLastUpdated));
            }
            finally { IsBusy = false; }
        }

        public async Task StopServiceAsync(WindowsServiceItem? service)
        {
            if (service == null || _serviceManager == null) return;
            IsBusy = true;
            BusyMessage = Loc["Common_Working"];
            try
            {
                var (success, msg) = await _serviceManager.StopServiceAsync(service);
                Logger.Info($"[Service] Stop {service.ServiceName}: {msg}", "MainViewModel");
                if (!success) ShowError(Loc["Err_Service_Title"], service.DisplayName, msg);
            }
            finally { IsBusy = false; }
            await RefreshServicesAsync();
        }

        public async Task StartServiceAsync(WindowsServiceItem? service)
        {
            if (service == null || _serviceManager == null) return;
            IsBusy = true;
            BusyMessage = Loc["Common_Working"];
            try
            {
                var (success, msg) = await _serviceManager.StartServiceAsync(service);
                Logger.Info($"[Service] Start {service.ServiceName}: {msg}", "MainViewModel");
                if (!success) ShowError(Loc["Err_Service_Title"], service.DisplayName, msg);
            }
            finally { IsBusy = false; }
            await RefreshServicesAsync();
        }

        public async Task RefreshSecurityAsync()
        {
            if (_securityScanner == null) return;
            IsBusy = true;
            BusyMessage = Loc["Common_Scanning"];
            try
            {
                SetSecurityModules(await _securityScanner.ScanModulesAsync());
                Preload.SecurityCache.LastUpdated = DateTime.Now;
                OnPropertyChanged(nameof(SecurityLastUpdated));
            }
            finally { IsBusy = false; }
        }

        public void LaunchUninstaller(DetectedSecurityModule? mod)
        {
            if (mod == null || _securityScanner == null) return;
            _securityScanner.LaunchOfficialUninstaller(mod);
        }

        public async Task VerifySecurityModuleAsync(DetectedSecurityModule? mod)
        {
            if (mod == null || _securityScanner == null) return;
            await _securityScanner.VerifyUninstallationAsync(mod);
            await RefreshSecurityAsync();
        }

        public async Task RefreshStartupAsync()
        {
            if (_startupManager == null) return;
            IsBusy = true;
            BusyMessage = Loc["Common_Scanning"];
            try
            {
                SetStartupItems(await _startupManager.GetStartupItemsAsync());
                Preload.StartupCache.LastUpdated = DateTime.Now;
                OnPropertyChanged(nameof(StartupLastUpdated));
            }
            finally { IsBusy = false; }
        }

        public async Task ToggleStartupItemAsync(StartupItem? item)
        {
            if (item == null || _startupManager == null) return;
            var (success, msg) = await _startupManager.ToggleStartupItemAsync(item);
            Logger.Info($"[Startup] Toggle {item.Name}: {msg}", "MainViewModel");
            if (!success) ShowError(Loc["Err_Startup_Title"], item.Name, msg);
            await RefreshStartupAsync();
        }

        // ======================================================================
        // Snapshots, logs & settings
        // ======================================================================

        public void ReloadSnapshots()
        {
            if (_snapshotEngine == null) return;
            var snapshots = _snapshotEngine.GetAllSnapshots();
            RunOnUI(() =>
            {
                lock (_snapshotsLock)
                {
                    Snapshots.Clear();
                    foreach (var s in snapshots) Snapshots.Add(s);
                }
            });
        }

        public void ReloadOptimizers()
        {
            if (_boostEngine == null) return;
            RunOnUI(() =>
            {
                lock (_optimizersLock)
                {
                    Optimizers.Clear();
                    foreach (var o in _boostEngine.Optimizers) Optimizers.Add(o);
                }

                BoostPlan.Clear();
                foreach (var o in _boostEngine.Optimizers) BoostPlan.Add(new BoostPlanItem(o, OnBoostPlanItemToggled));
                RefreshBoostPlan();
            });
        }

        // ======================================================================
        // Boost screen: plan, profile, current values, last result
        // ======================================================================

        public void RefreshBoostPlan()
        {
            RunOnUI(() =>
            {
                var profile = EffectiveBoostProfile;
                foreach (var item in BoostPlan) item.Refresh(profile);
                OnPropertyChanged(nameof(BoostPlanSummary));
                OnPropertyChanged(nameof(BoostProfile));
                OnPropertyChanged(nameof(EffectiveBoostProfile));
                OnPropertyChanged(nameof(BoostProfileDescription));
                OnPropertyChanged(nameof(HasActiveGame));
                OnPropertyChanged(nameof(BoostTargetDisplay));
                OnPropertyChanged(nameof(BoostActiveGameNote));
                OnPropertyChanged(nameof(ProfileDisplay));
                OnPropertyChanged(nameof(GamePriorityDisplay));
            });
        }

        private void OnBoostPlanItemToggled(BoostPlanItem item, bool enabled)
        {
            BoostPolicy.SetEnabled(item.Id, Config, enabled);
            ConfigurationManager.Save(Config);
            Logger.Info($"[Boost] {item.Id} {(enabled ? "enabled" : "disabled")}", "MainViewModel");
            // Settings binds the same switches through Config; make it re-read them.
            OnPropertyChanged(nameof(Config));
            RefreshBoostPlan();
        }

        /// <summary>Reads each optimizer's current system value (read-only queries) for the Boost screen.</summary>
        public async Task CheckBoostValuesAsync()
        {
            if (Interlocked.Exchange(ref _checkingBoostValues, 1) == 1) return;
            OnPropertyChanged(nameof(IsCheckingBoostValues));
            try
            {
                foreach (var item in BoostPlan.ToList())
                {
                    string value;
                    if (item.Id == "ProcessPriority")
                    {
                        // Priority is applied to the game process only.
                        value = ActiveGameProfile?.PriorityDisplay ?? Loc["Boost_Plan_PriorityPerGame"];
                    }
                    else
                    {
                        try { value = await Task.Run(() => item.Optimizer.QueryCurrentValueAsync()); }
                        catch { value = Loc["Boost_Plan_ValueUnknown"]; }
                    }
                    RunOnUI(() => item.CurrentValue = value);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _checkingBoostValues, 0);
                OnPropertyChanged(nameof(IsCheckingBoostValues));
            }
        }

        private void LoadLastBoost()
        {
            _lastBoost = BoostHistoryStore.Load();
            if (_lastBoost == null) return;
            lock (_boostResultsLock)
            {
                LastBoostResults.Clear();
                foreach (var r in _lastBoost.ToResults()) LastBoostResults.Add(r);
            }
        }

        private void RecordLastBoost(BoostSummary summary)
        {
            _lastBoost = BoostRecord.FromSummary(summary);
            BoostHistoryStore.Save(_lastBoost);
            OnPropertyChanged(nameof(HasLastBoost));
            OnPropertyChanged(nameof(LastBoostSummary));
        }

        private void RelocalizeBoostScreen()
        {
            foreach (var item in BoostPlan) item.RefreshTexts();
            // Result rows compute their status text from the language; re-add them so they re-read it.
            lock (_boostResultsLock)
            {
                var results = LastBoostResults.ToList();
                LastBoostResults.Clear();
                foreach (var r in results) LastBoostResults.Add(r);
            }
            OnPropertyChanged(nameof(LastBoostSummary));
            RefreshBoostPlan();
            if (CurrentView == "Boost") _ = CheckBoostValuesAsync();
        }

        public void CycleGameProfile(GameProfile? profile)
        {
            if (profile == null || _gameRepo == null) return;
            var choices = BoostPolicy.SelectableProfiles;
            int index = -1;
            for (int i = 0; i < choices.Count; i++) if (choices[i] == profile.ProfileType) index = i;
            profile.ProfileType = choices[(index + 1) % choices.Count];
            _gameRepo.AddOrUpdateProfile(profile);
            ReloadGameProfiles();
            RefreshBoostPlan();
            Logger.Info($"[Game Catalog] Profile for {profile.Name}: {profile.ProfileType}", "MainViewModel");
        }

        private void OnLogAdded(LogEntry entry)
        {
            if (entry.Level == LogLevel.Debug) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            // BeginInvoke: never block the logging thread on the UI.
            dispatcher.BeginInvoke(() =>
            {
                lock (_logsLock)
                {
                    RecentLogs.Insert(0, entry.ToString());
                    while (RecentLogs.Count > MaxLogLines) RecentLogs.RemoveAt(RecentLogs.Count - 1);
                }
            });
        }

        public void RefreshLogs()
        {
            var entries = Logger.GetRecentEntries();
            RunOnUI(() =>
            {
                lock (_logsLock)
                {
                    RecentLogs.Clear();
                    foreach (var l in Enumerable.Reverse(entries).Where(e => e.Level != LogLevel.Debug).Take(MaxLogLines))
                    {
                        RecentLogs.Add(l.ToString());
                    }
                }
            });
        }

        public void ClearLogs()
        {
            Logger.ClearRecentEntries();
            RunOnUI(() =>
            {
                lock (_logsLock) RecentLogs.Clear();
            });
        }

        public void ExportLogs()
        {
            var sfd = new SaveFileDialog
            {
                Filter = "Log Files (*.log)|*.log|Text Files (*.txt)|*.txt",
                FileName = $"veloce-audit-{DateTime.Now:yyyyMMdd-HHmmss}.log"
            };
            if (sfd.ShowDialog() != true) return;

            try
            {
                List<string> lines;
                lock (_logsLock) lines = RecentLogs.Reverse().ToList();
                File.WriteAllLines(sfd.FileName, lines);
            }
            catch (Exception ex)
            {
                ShowError(Loc["Common_Error"], Loc["Dialog_OpFailed_Text"], ex.Message);
            }
        }

        private void OpenLogFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = Logger.GetLogDirectory(), UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to open log folder: {ex.Message}", "MainViewModel");
            }
        }

        public async Task SaveSettingsAsync()
        {
            var config = Config;
            ConfigurationManager.Save(config);

            string exePath = App.ExecutablePath;
            bool autoStartOk = await Task.Run(() => AutoStartManager.Apply(config.AutoStartWithWindows, exePath));
            if (!autoStartOk)
            {
                ShowError(Loc["Common_Error"], Loc["Settings_AutoStart"], Loc["Dialog_AdminRequired_Text"]);
            }

            SettingsSavedNoticeVisible = true;
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                RunOnUI(() => SettingsSavedNoticeVisible = false);
            });
        }

        public void SwitchLanguage(string lang)
        {
            Loc.CurrentLanguage = lang;
            Config.Language = lang;
            ConfigurationManager.Save(Config);
        }

        private void ShowError(string title, string summary, string details)
        {
            Logger.Warning($"{title}: {summary} {details}".Trim(), "MainViewModel");
            RunOnUI(() =>
            {
                ErrorTitle = title;
                ErrorSummary = summary;
                ErrorDetails = details;
                HasErrorMessage = true;
            });
        }
    }
}
