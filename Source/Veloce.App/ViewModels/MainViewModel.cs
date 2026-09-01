using Veloce.Core.Metadata;
using Veloce.App.Preload;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using Veloce.Cleaner;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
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
                if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
                {
                    Application.Current.Dispatcher.BeginInvoke(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName)));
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

        protected void RunOnUI(Action action)
        {
            try
            {
                if (Application.Current?.Dispatcher == null || Application.Current.Dispatcher.CheckAccess())
                {
                    action();
                }
                else
                {
                    Application.Current.Dispatcher.Invoke(action);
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
        public LocalizationManager Loc => LocalizationManager.Instance;

        private readonly VeloceStateMachine _stateMachine;
        private HardwareMonitorEngine? _hardwareEngine;
        private GameProfileRepository? _gameRepo;
        private GameDetectionEngine? _gameDetectionEngine;
        private GameDiscoveryEngine? _discoveryEngine;
        private SnapshotEngine? _snapshotEngine;
        private CrashRecoveryEngine? _recoveryEngine;
        private BoostEngine? _boostEngine;
        public DebloatViewModel DebloatVM { get; } = new DebloatViewModel();
        public CleanerViewModel CleanerVM { get; } = new CleanerViewModel();
        private ServiceManager? _serviceManager;
        private SecurityScanner? _securityScanner;
        private StartupManager? _startupManager;

        private readonly object _gamesLock = new();
        private readonly object _filteredGamesLock = new();
        private readonly object _snapshotsLock = new();
        private readonly object _logsLock = new();
        private readonly object _optimizersLock = new();
        private readonly object _debloatLock = new();
        private readonly object _servicesLock = new();
        private readonly object _securityLock = new();
        private readonly object _startupLock = new();
        private readonly object _cleanerLock = new();
        private readonly object _boostResultsLock = new();

        private CancellationTokenSource? _discoveryCts;
        private string _currentView = "Dashboard";
        private OptimizationState _currentState = OptimizationState.Idle;
        private string _statusDisplay = "SYSTEM READY";
        private string _activeGameName = "";
        private string _currentPowerPlan = "Balanced";
        private bool _isFirstRun = false;
        private string _hardwareSummary = "Scanning hardware...";

        private double _cpuUsage;
        private double _ramUsage;
        private double _gpuUsage;
        private string _cpuDetails = "Processor";
        private string _ramDetails = "Memory";
        private string _gpuDetails = "DirectX Adapter";

        private bool _hasUnfinishedSessions;
        private bool _isBusy;
        private string _busyMessage = "";

        // Game Discovery & Filter
        private bool _isGameScanning;
        private string _discoveryStatusText = "";
        private string _currentGameFilter = "All";
        private string _gameSearchQuery = "";

        private CleanerStage _cleanerStage = CleanerStage.ReadyToScan;
        private string _cleanableBytesFormatted = "0 MB";
        private string _freedBytesFormatted = "0 MB";
        private long _cleanableBytes;

        private bool _hasErrorMessage;
        private string _errorTitle = "";
        private string _errorSummary = "";
        private string _errorDetails = "";
        private bool _settingsSavedNoticeVisible;

        public ObservableCollection<GameProfile> Games { get; } = new();
        public ObservableCollection<GameProfile> FilteredGames { get; } = new();
        public ObservableCollection<SnapshotRecord> Snapshots { get; } = new();
        public ObservableCollection<string> RecentLogs { get; } = new();
        public ObservableCollection<IOptimizer> Optimizers { get; } = new();
        public ObservableCollection<AppxPackageItem> DebloatPackages { get; } = new();

        private ICollectionView? _debloatItemsView;
        public ICollectionView? DebloatItemsView
        {
            get => _debloatItemsView;
            set => SetProperty(ref _debloatItemsView, value);
        }
        
        private int _debloatSearchResultCount;
        public string DebloatSearchResultText { get => _debloatSearchResultText; set => SetProperty(ref _debloatSearchResultText, value); }
        private string _debloatSearchResultText;
        public int DebloatSearchResultCount
        {
            get => _debloatSearchResultCount;
            set => SetProperty(ref _debloatSearchResultCount, value);
        }

        public ObservableCollection<WindowsServiceItem> Services { get; } = new();
        public ObservableCollection<DetectedSecurityModule> SecurityModules { get; } = new();
        public ObservableCollection<StartupItem> StartupItems { get; } = new();
        public ObservableCollection<CleanerCategoryResult> CleanerResults { get; } = new();
        public ObservableCollection<OptimizationResult> LastBoostResults { get; } = new();

        private ItemExplanation? _selectedDrawerItem;
        private bool _isDrawerOpen;

        private string _debloatSearchQuery = "";
        private string _debloatFilter = "All";
        private string _servicesSearchQuery = "";
        private string _servicesFilter = "All";
        private string _startupSearchQuery = "";
        private string _startupFilter = "All";

                public ObservableCollection<WindowsServiceItem> FilteredServices { get; } = new();
        public ObservableCollection<StartupItem> FilteredStartupItems { get; } = new();
        public ObservableCollection<DetectedSecurityModule> FilteredSecurityModules { get; } = new();

        public ItemExplanation? SelectedDrawerItem { get => _selectedDrawerItem; set => SetProperty(ref _selectedDrawerItem, value); }
        public bool IsDrawerOpen { get => _isDrawerOpen; set => SetProperty(ref _isDrawerOpen, value); }

        public string DebloatSearchQuery 
        { 
            get => _debloatSearchQuery; 
            set { if (SetProperty(ref _debloatSearchQuery, value)) ApplyDebloatFilters(); } 
        }
        public string DebloatFilter 
        { 
            get => _debloatFilter; 
            set { if (SetProperty(ref _debloatFilter, value)) ApplyDebloatFilters(); } 
        }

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

        public ICommand OpenDrawerCommand { get; }
        public ICommand CloseDrawerCommand { get; }
        public ICommand SelectAllCleanerCommand { get; }
        public ICommand DeselectAllCleanerCommand { get; }
        public ICommand ToggleCleanerItemCommand { get; }
        public ICommand SetDebloatFilterCommand { get; }
        public ICommand SetServicesFilterCommand { get; }
        public ICommand SetStartupFilterCommand { get; }


        public string CurrentView 
        { 
            get => _currentView; 
            set 
            { 
                if (SetProperty(ref _currentView, value)) 
                { 
                    OnPropertyChanged(nameof(CurrentViewTitle)); 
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
                if (Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase))
                {
                    if (CurrentPowerPlan.Contains("High", StringComparison.OrdinalIgnoreCase) || CurrentPowerPlan.Contains("고성능")) return Loc["PowerPlan_High"];
                    if (CurrentPowerPlan.Contains("Balanced", StringComparison.OrdinalIgnoreCase) || CurrentPowerPlan.Contains("균형")) return Loc["PowerPlan_Balanced"];
                    if (CurrentPowerPlan.Contains("Saver", StringComparison.OrdinalIgnoreCase) || CurrentPowerPlan.Contains("절전")) return Loc["PowerPlan_PowerSaver"];
                    if (CurrentPowerPlan.Contains("Ultimate", StringComparison.OrdinalIgnoreCase) || CurrentPowerPlan.Contains("최고")) return Loc["PowerPlan_Ultimate"];
                }
                return CurrentPowerPlan;
            }
        }
        public string GamePriorityDisplay => Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? Loc["Priority_High"] : "High";
        public string ProfileDisplay => Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? Loc["Profile_Gaming"] : "Gaming";
        public OptimizationState CurrentState { get => _currentState; set => SetProperty(ref _currentState, value); }
        public string StatusDisplay { get => _statusDisplay; set => SetProperty(ref _statusDisplay, value); }
        public string ActiveGameName { get => _activeGameName; set => SetProperty(ref _activeGameName, value); }
        public string CurrentPowerPlan { get => _currentPowerPlan; set => SetProperty(ref _currentPowerPlan, value); }
        public bool IsFirstRun { get => _isFirstRun; set => SetProperty(ref _isFirstRun, value); }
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
        public string DiscoveryStatusText { get => _discoveryStatusText; set => SetProperty(ref _discoveryStatusText, value); }
        public string CurrentGameFilter { get => _currentGameFilter; set => SetProperty(ref _currentGameFilter, value); }
        public string GameSearchQuery 
        { 
            get => _gameSearchQuery; 
            set 
            { 
                if (SetProperty(ref _gameSearchQuery, value)) 
                { 
                    ApplyGameFilters(); 
                } 
            } 
        }

        public CleanerStage CleanerStage { get => _cleanerStage; set => SetProperty(ref _cleanerStage, value); }
        public string CleanableBytesFormatted { get => _cleanableBytesFormatted; set => SetProperty(ref _cleanableBytesFormatted, value); }
        public string FreedBytesFormatted { get => _freedBytesFormatted; set => SetProperty(ref _freedBytesFormatted, value); }

        public bool HasErrorMessage { get => _hasErrorMessage; set => SetProperty(ref _hasErrorMessage, value); }
        public string ErrorTitle { get => _errorTitle; set => SetProperty(ref _errorTitle, value); }
        public string ErrorSummary { get => _errorSummary; set => SetProperty(ref _errorSummary, value); }
        public string ErrorDetails { get => _errorDetails; set => SetProperty(ref _errorDetails, value); }
        public bool SettingsSavedNoticeVisible { get => _settingsSavedNoticeVisible; set => SetProperty(ref _settingsSavedNoticeVisible, value); }
        public bool IsSafeModeActive => App.IsSafeMode;
        public string VersionDisplay => "v1.0.7";
        public string DeploymentDisplay => File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Veloce.dll")) ? "Framework Release" : "Standalone Single-File";

        public AppConfig Config => ConfigurationManager.Current;

        public BackgroundPreloadManager Preload => BackgroundPreloadManager.Instance;

        public string DebloatLastUpdated => Preload.DebloatCache.LastUpdatedDisplay;
        public string ServicesLastUpdated => Preload.ServiceCache.LastUpdatedDisplay;
        public string StartupLastUpdated => Preload.StartupCache.LastUpdatedDisplay;
        public string SecurityLastUpdated => Preload.SecurityCache.LastUpdatedDisplay;
        public string CleanerLastUpdated => Preload.CleanerCache.LastUpdatedDisplay;
        public string SnapshotsLastUpdated => Preload.SnapshotCache.LastUpdatedDisplay;
        public string LogsLastUpdated => Preload.LogCache.LastUpdatedDisplay;


        // Navigation & General Commands
        public ICommand NavigateCommand { get; }
        public ICommand DismissFirstRunCommand { get; }
        public ICommand DismissErrorCommand { get; }

        // Core Optimization Commands
        public ICommand OneClickBoostCommand { get; }
        public ICommand OneClickCleanCommand { get; }
        public ICommand OneClickRestoreCommand { get; }
        public ICommand StartBoostCommand { get; }
        public ICommand StopRestoreCommand { get; }
        public ICommand ApplySingleOptimizerCommand { get; }
        public ICommand RestoreSingleOptimizerCommand { get; }

        // Cleaner Commands
        public ICommand ScanCleanerCommand { get; }
        public ICommand ExecuteCleanCommand { get; }

        // Game Profile & Discovery Commands
        public ICommand ScanGamesCommand { get; }
        public ICommand CancelScanGamesCommand { get; }
        public ICommand FilterGamesCommand { get; }
        public ICommand AddGameCommand { get; }
        public ICommand DeleteGameCommand { get; }
        public ICommand ToggleAutoBoostCommand { get; }

        // Debloat & Services & Startup Commands
        public ICommand RefreshDebloatCommand { get; }
        public ICommand RemoveDebloatPackageCommand { get; }
        public ICommand RefreshServicesCommand { get; }
        public ICommand StopServiceCommand { get; }
        public ICommand StartServiceCommand { get; }
        public ICommand RefreshSecurityCommand { get; }
        public ICommand LaunchUninstallerCommand { get; }
        public ICommand VerifySecurityModuleCommand { get; }
        public ICommand RefreshStartupCommand { get; }
        public ICommand ToggleStartupItemCommand { get; }

        // Snapshots & Logs & Settings Commands
        public ICommand RestoreSnapshotCommand { get; }
        public ICommand RestoreAllSnapshotsCommand { get; }
        public ICommand RecoverCrashSessionCommand { get; }
        public ICommand RefreshLogsCommand { get; }
        public ICommand ClearLogsCommand { get; }
        public ICommand ExportLogsCommand { get; }
        public ICommand SaveSettingsCommand { get; }
                public ObservableCollection<string> AvailableThemes { get; } = new ObservableCollection<string> { "Dark", "Light", "System" };
        private string _selectedTheme = "Dark";
        public string SelectedTheme
        {
            get => _selectedTheme;
            set
            {
                if (SetProperty(ref _selectedTheme, value))
                {
                    Config.Theme = value;
                    ConfigurationManager.Save(Config);
                    App.ApplyTheme(_selectedTheme);
                }
            }
        }

public ICommand SwitchLanguageCommand { get; }

        public MainViewModel()
        {
            // Register Cross-Thread Collection Synchronization
            BindingOperations.EnableCollectionSynchronization(Games, _gamesLock);
            BindingOperations.EnableCollectionSynchronization(FilteredGames, _filteredGamesLock);
            BindingOperations.EnableCollectionSynchronization(Snapshots, _snapshotsLock);
            BindingOperations.EnableCollectionSynchronization(RecentLogs, _logsLock);
            BindingOperations.EnableCollectionSynchronization(Optimizers, _optimizersLock);
            
            BindingOperations.EnableCollectionSynchronization(DebloatPackages, _debloatLock);
            
            RunOnUI(() => 
            {
                DebloatItemsView = CollectionViewSource.GetDefaultView(DebloatPackages);
                if (DebloatItemsView != null)
                {
                    DebloatItemsView.Filter = DebloatFilterPredicate;
                }
            });

            BindingOperations.EnableCollectionSynchronization(Services, _servicesLock);
            BindingOperations.EnableCollectionSynchronization(SecurityModules, _securityLock);
            BindingOperations.EnableCollectionSynchronization(StartupItems, _startupLock);
            BindingOperations.EnableCollectionSynchronization(CleanerResults, _cleanerLock);
            BindingOperations.EnableCollectionSynchronization(LastBoostResults, _boostResultsLock);
            
            BindingOperations.EnableCollectionSynchronization(FilteredServices, _servicesLock);
            BindingOperations.EnableCollectionSynchronization(FilteredStartupItems, _startupLock);
            BindingOperations.EnableCollectionSynchronization(FilteredSecurityModules, _securityLock);

            _stateMachine = new VeloceStateMachine();

            // Wire Navigation & General Commands
            NavigateCommand = new RelayCommand(p => CurrentView = p?.ToString() ?? "Dashboard");
            DismissFirstRunCommand = new RelayCommand(_ => IsFirstRun = false);
            DismissErrorCommand = new RelayCommand(_ => HasErrorMessage = false);

            // Wire Core Optimization Commands
            OneClickBoostCommand = new RelayCommand(async _ => await ExecuteOneClickBoostAsync());
            OneClickCleanCommand = new RelayCommand(async _ => await ExecuteOneClickCleanAsync());
            OneClickRestoreCommand = new RelayCommand(async _ => await ExecuteOneClickRestoreAsync());

            StartBoostCommand = new RelayCommand(async p => await ExecuteBoostForProfileAsync(p as GameProfile));
            StopRestoreCommand = new RelayCommand(async _ => await ExecuteRestoreAsync());
            ApplySingleOptimizerCommand = new RelayCommand<IOptimizer>(async opt => await ApplySingleOptimizerAsync(opt));
            RestoreSingleOptimizerCommand = new RelayCommand<IOptimizer>(async opt => await RestoreSingleOptimizerAsync(opt));

            // Wire Cleaner Commands
            ScanCleanerCommand = new RelayCommand(async _ => await ScanCleanerAsync());
            ExecuteCleanCommand = new RelayCommand(async _ => await CleanStorageAsync());

            // Wire Game Catalog Commands
            ScanGamesCommand = new RelayCommand(async _ => await ScanGamesAsync());
            CancelScanGamesCommand = new RelayCommand(_ => CancelGameScan());
            FilterGamesCommand = new RelayCommand(p => SetGameFilter(p?.ToString() ?? "All"));
            AddGameCommand = new RelayCommand(_ => AddNewGameManually());
            DeleteGameCommand = new RelayCommand<GameProfile>(p => DeleteGame(p));
            ToggleAutoBoostCommand = new RelayCommand<GameProfile>(p => ToggleAutoBoost(p));

            // Wire Management Commands
            RefreshDebloatCommand = new RelayCommand(async _ => await RefreshDebloatAsync());
            RemoveDebloatPackageCommand = new RelayCommand<AppxPackageItem>(async p => await RemoveDebloatPackageAsync(p));
            RefreshServicesCommand = new RelayCommand(async _ => await RefreshServicesAsync());
            StopServiceCommand = new RelayCommand<WindowsServiceItem>(async s => await StopServiceAsync(s));
            StartServiceCommand = new RelayCommand<WindowsServiceItem>(async s => await StartServiceAsync(s));
            RefreshSecurityCommand = new RelayCommand(async _ => await RefreshSecurityAsync());
            LaunchUninstallerCommand = new RelayCommand<DetectedSecurityModule>(m => LaunchUninstaller(m));
            VerifySecurityModuleCommand = new RelayCommand<DetectedSecurityModule>(async m => await VerifySecurityModuleAsync(m));
            RefreshStartupCommand = new RelayCommand(async _ => await RefreshStartupAsync());
            ToggleStartupItemCommand = new RelayCommand<StartupItem>(async i => await ToggleStartupItemAsync(i));

            // Wire Snapshots & Settings Commands
            RestoreSnapshotCommand = new RelayCommand<SnapshotRecord>(async s => await RestoreSnapshotAsync(s));
            RestoreAllSnapshotsCommand = new RelayCommand(async _ => await RestoreAllSnapshotsAsync());
            RecoverCrashSessionCommand = new RelayCommand(async _ => await RecoverCrashSessionAsync());

            RefreshLogsCommand = new RelayCommand(_ => RefreshLogs());
            ClearLogsCommand = new RelayCommand(_ => ClearLogs());
            ExportLogsCommand = new RelayCommand(_ => ExportLogs());

            SaveSettingsCommand = new RelayCommand(_ => SaveSettings());

            OpenDrawerCommand = new RelayCommand(p => OpenItemDrawer(p));
            CloseDrawerCommand = new RelayCommand(_ => IsDrawerOpen = false);
            SelectAllCleanerCommand = new RelayCommand(_ => SetAllCleanerSelected(true));
            DeselectAllCleanerCommand = new RelayCommand(_ => SetAllCleanerSelected(false));
            ToggleCleanerItemCommand = new RelayCommand<CleanerCategoryResult>(item => ToggleCleanerItem(item));
            SetDebloatFilterCommand = new RelayCommand(p => DebloatFilter = p?.ToString() ?? "All");
            SetServicesFilterCommand = new RelayCommand(p => ServicesFilter = p?.ToString() ?? "All");
            SetStartupFilterCommand = new RelayCommand(p => StartupFilter = p?.ToString() ?? "All");

            SwitchLanguageCommand = new RelayCommand(p => SwitchLanguage(p?.ToString() ?? "ko-KR"));

            // Launch non-blocking background initialization after UI First Paint
            Task.Run(async () =>
            {
                await Task.Delay(100);
                await InitializeAsync();
            });
        }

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
                _cleanerEngine = container.CleanerEngine;
                _debloatManager = container.DebloatManager;
                _serviceManager = container.ServiceManager;
                _securityScanner = container.SecurityScanner;
                _startupManager = container.StartupManager;

                _hardwareEngine.TelemetryUpdated += OnTelemetryUpdated;
                _stateMachine.StateChanged += OnStateChanged;

                if (!App.IsSafeMode && _gameDetectionEngine != null)
                {
                    _gameDetectionEngine.GameStarted += (prof, proc) => RunOnUI(() => OnGameStarted(prof, proc));
                    _gameDetectionEngine.GameExited += prof => RunOnUI(() => OnGameExited(prof));
                }

                Loc.LanguageChanged += () => RunOnUI(() =>
                {
                    UpdateStatusDisplay();
                    OnPropertyChanged(nameof(Loc));
                });

                // Populate UI collections
                ReloadGameProfiles();
                ReloadSnapshots();
                ReloadOptimizers();
                RefreshLogs();

                // Check crash recovery
                if (_recoveryEngine.HasUnfinishedSessions(out var unfinished) && unfinished.Count > 0)
                {
                    HasUnfinishedSessions = true;
                    _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
                }

                HardwareSummary = $"{Environment.ProcessorCount} Cores | Windows {Environment.OSVersion.Version.Major} (Build {Environment.OSVersion.Version.Build})";
                UpdateStatusDisplay();
                await QueryActivePowerPlanAsync();

                // Wire and trigger background preload of all read-only subsystems
                Preload.PreloadProgressChanged += (mod, current, total) => RunOnUI(() =>
                {
                    OnPreloadModuleCompleted(mod);
                });

                Preload.PreloadCompleted += () => RunOnUI(() =>
                {
                    OnPropertyChanged(nameof(DebloatLastUpdated));
                    OnPropertyChanged(nameof(ServicesLastUpdated));
                    OnPropertyChanged(nameof(StartupLastUpdated));
                    OnPropertyChanged(nameof(SecurityLastUpdated));
                    OnPropertyChanged(nameof(CleanerLastUpdated));
                    OnPropertyChanged(nameof(SnapshotsLastUpdated));
                    OnPropertyChanged(nameof(LogsLastUpdated));
                });

                _ = Task.Run(async () =>
                {
                    await Preload.StartPreloadAsync(container);
                });
            }
            catch (Exception ex)
            {
                Logger.Error($"Subsystem initialization warning: {ex.Message}", "MainViewModel");
            }
        }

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

        private void OnStateChanged(OptimizationState oldState, OptimizationState newState, string? detail)
        {
            RunOnUI(() =>
            {
                CurrentState = newState;
                ActiveGameName = detail ?? "";
                UpdateStatusDisplay();
            });
        }

        private void UpdateStatusDisplay()
        {
            if (App.IsSafeMode)
            {
                StatusDisplay = Loc["App_SafeMode_Banner"];
                return;
            }

            StatusDisplay = CurrentState switch
            {
                OptimizationState.Idle => Loc["State_Idle"],
                OptimizationState.Detecting => $"{Loc["State_Detecting"]}: {ActiveGameName}",
                OptimizationState.Snapshotting => Loc["State_Snapshotting"],
                OptimizationState.Boosting => Loc["State_Boosting"],
                OptimizationState.BoostActive => $"{Loc["State_BoostActive"]} ({ActiveGameName})",
                OptimizationState.Restoring => Loc["State_Restoring"],
                OptimizationState.Restored => Loc["State_Restored"],
                OptimizationState.Error => Loc["State_Error"],
                OptimizationState.RecoveryRequired => Loc["State_RecoveryRequired"],
                _ => Loc["State_Idle"]
            };
        }

        private async void OnGameStarted(GameProfile profile, Process process)
        {
            try
            {
                if (!Config.EnableAutoBoost || App.IsSafeMode || _boostEngine == null) return;
                AddLog($"[Auto-Boost] {Loc["Dash_GameDetected"]}: {process.ProcessName} ({profile.Name})");
                _stateMachine.TransitionTo(OptimizationState.Snapshotting, profile.Name);
                _stateMachine.TransitionTo(OptimizationState.Boosting, profile.Name);
                var summary = await _boostEngine.BoostAsync(profile.Name, process.ProcessName, profile.ProfileType, process);
                _stateMachine.TransitionTo(OptimizationState.BoostActive, profile.Name);
                ReloadSnapshots();
            }
            catch (Exception ex)
            {
                _stateMachine.TransitionTo(OptimizationState.Error, profile.Name);
                ShowError("AUTO BOOST ERROR", Loc["State_Error"], ex.Message);
            }
        }

        private async void OnGameExited(GameProfile profile)
        {
            try
            {
                if (!Config.EnableAutoRestore || App.IsSafeMode || _boostEngine == null || _snapshotEngine == null) return;
                AddLog($"[Auto-Restore] {profile.Name} exited. Restoring system state.");
                _stateMachine.TransitionTo(OptimizationState.Restoring, profile.Name);
                var activeSnapshot = _snapshotEngine.GetAllSnapshots()
                    .OrderByDescending(s => s.CreatedAt)
                    .FirstOrDefault(s => s.IsActive && s.GameName == profile.Name);
                if (activeSnapshot != null)
                {
                    await _boostEngine.RestoreSnapshotAsync(activeSnapshot);
                }
                _stateMachine.TransitionTo(OptimizationState.Restored, profile.Name);
                _stateMachine.TransitionTo(OptimizationState.Idle);
                ReloadSnapshots();
            }
            catch (Exception ex)
            {
                _stateMachine.TransitionTo(OptimizationState.Error, profile.Name);
                ShowError("AUTO RESTORE ERROR", Loc["State_Error"], ex.Message);
            }
        }

        public async Task ExecuteOneClickBoostAsync()
        {
            var target = Games.FirstOrDefault(g => g.IsExecutableFound) ?? Games.FirstOrDefault();
            if (target != null)
            {
                await ExecuteBoostForProfileAsync(target);
            }
            else
            {
                await ExecuteBoostForProfileAsync(new GameProfile { Name = "Global Gaming", ProcessName = "System", ProfileType = PerformanceProfileType.Gaming });
            }
        }

        public async Task ExecuteOneClickCleanAsync()
        {
            CurrentView = "Cleaner";
            await ScanCleanerAsync();
        }

        public async Task ExecuteOneClickRestoreAsync()
        {
            await ExecuteRestoreAsync();
        }

        public async Task ExecuteBoostForProfileAsync(GameProfile? profile)
        {
            if (profile == null || _boostEngine == null) return;
            IsBusy = true;
            BusyMessage = Loc["State_Boosting"];
            _stateMachine.TransitionTo(OptimizationState.Snapshotting, profile.Name);
            _stateMachine.TransitionTo(OptimizationState.Boosting, profile.Name);
            try
            {
                var summary = await _boostEngine.BoostAsync(profile.Name, profile.ProcessName, profile.ProfileType);
                RunOnUI(() =>
                {
                    lock (_boostResultsLock)
                    {
                        LastBoostResults.Clear();
                        foreach (var r in summary.Results) LastBoostResults.Add(r);
                    }
                });
                _stateMachine.TransitionTo(OptimizationState.BoostActive, profile.Name);
                ReloadSnapshots();
                AddLog($"[Manual Boost] Successfully boosted for {profile.Name}");
            }
            catch (Exception ex)
            {
                _stateMachine.TransitionTo(OptimizationState.Error, profile.Name);
                ShowError("BOOST ERROR", Loc["State_Error"], ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public async Task ExecuteRestoreAsync()
        {
            if (_boostEngine == null || _snapshotEngine == null) return;
            IsBusy = true;
            BusyMessage = Loc["State_Restoring"];
            _stateMachine.TransitionTo(OptimizationState.Restoring);
            try
            {
                var snapshots = _snapshotEngine.GetAllSnapshots().Where(s => s.IsActive).ToList();
                foreach (var s in snapshots)
                {
                    await _boostEngine.RestoreSnapshotAsync(s);
                }
                _stateMachine.TransitionTo(OptimizationState.Restored);
                _stateMachine.TransitionTo(OptimizationState.Idle);
                ReloadSnapshots();
                AddLog("[Restore] All active system optimizations restored.");
            }
            catch (Exception ex)
            {
                _stateMachine.TransitionTo(OptimizationState.Error);
                ShowError("RESTORE ERROR", Loc["State_Error"], ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public async Task ScanGamesAsync()
        {
            if (IsGameScanning || _discoveryEngine == null || _gameRepo == null) return;
            IsGameScanning = true;
            _discoveryCts = new CancellationTokenSource();
            DiscoveryStatusText = Loc["Games_ScanBtn"];

            try
            {
                var progress = new Progress<DiscoveryProgress>(report => RunOnUI(() =>
                {
                    DiscoveryStatusText = $"{report.CurrentLauncher}: {report.TotalDiscoveredSoFar} found";
                }));

                var results = await _discoveryEngine.DiscoverAllGamesAsync(progress, _discoveryCts.Token);
                _discoveryEngine.MergeDiscoveredIntoRepository(results, _gameRepo);
                ReloadGameProfiles();
                DiscoveryStatusText = $"Scan complete. {results.Count} games verified.";
            }
            catch (OperationCanceledException)
            {
                DiscoveryStatusText = Loc["Games_CancelScanBtn"];
            }
            catch (Exception ex)
            {
                DiscoveryStatusText = $"Scan error: {ex.Message}";
            }
            finally
            {
                IsGameScanning = false;
                _discoveryCts = null;
            }
        }

        public void CancelGameScan()
        {
            _discoveryCts?.Cancel();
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
                    var query = Games.AsEnumerable();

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

                    foreach (var g in query) FilteredGames.Add(g);
                }
            });
        }

        public void AddNewGameManually()
        {
            if (_gameRepo == null) return;
            var ofd = new OpenFileDialog
            {
                Filter = "Executable Files (*.exe)|*.exe|All Files (*.*)|*.*",
                Title = Loc["Games_AddGame"]
            };

            if (ofd.ShowDialog() == true)
            {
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
                    Priority = ProcessPriorityLevel.High,
                    ProfileType = PerformanceProfileType.Gaming
                };
                _gameRepo.AddOrUpdateProfile(profile);
                ReloadGameProfiles();
                AddLog($"[Game Catalog] Added game manually: {profile.Name}");
            }
        }

        public void DeleteGame(GameProfile? profile)
        {
            if (profile == null || _gameRepo == null) return;
            _gameRepo.DeleteProfile(profile.Id);
            ReloadGameProfiles();
            AddLog($"[Game Catalog] Removed game: {profile.Name}");
        }

        public void ToggleAutoBoost(GameProfile? profile)
        {
            if (profile == null || _gameRepo == null) return;
            profile.AutoBoost = !profile.AutoBoost;
            _gameRepo.AddOrUpdateProfile(profile);
            ReloadGameProfiles();
            AddLog($"[Game Catalog] Auto-boost for {profile.Name}: {(profile.AutoBoost ? "ENABLED" : "DISABLED")}");
        }

        
        
        public void OpenItemDrawer(object? item)
        {
            if (item == null) return;

            try
            {
                bool isKr = Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
                if (item is AppxPackageItem pkg)
                {
                    SelectedDrawerItem = new ItemExplanation
                    {
                        Identifier = pkg.Name ?? "",
                        DisplayName = pkg.Name ?? "",
                        Publisher = pkg.Publisher ?? "",
                        Category = pkg.Category ?? (isKr ? "Windows 기본 앱" : "Windows Built-in App"),
                        RoleDescription = string.IsNullOrWhiteSpace(pkg.RoleDescription) ? (isKr ? "설명이 제공되지 않습니다." : "No description available.") : pkg.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(pkg.ImpactDescription) ? (isKr ? "알 수 없음" : "Unknown") : pkg.ImpactDescription,
                        RecommendationText = pkg.RecommendationText ?? "",
                        RiskText = pkg.RiskText ?? "",
                        RiskLevel = pkg.RiskLevel,
                        RecommendationCode = pkg.RecommendationCode ?? "Keep",
                        IsProtected = pkg.IsProtected,
                        SourceInfo = isKr ? "AppX 패키지 메타데이터" : "AppX Package Metadata"
                    };
                }
                else if (item is WindowsServiceItem svc)
                {
                    SelectedDrawerItem = new ItemExplanation
                    {
                        Identifier = svc.ServiceName ?? "",
                        DisplayName = string.IsNullOrWhiteSpace(svc.DisplayName) ? (svc.ServiceName ?? "") : svc.DisplayName,
                        Publisher = "Microsoft Windows",
                        Category = isKr ? "시스템 서비스" : "System Service",
                        RoleDescription = string.IsNullOrWhiteSpace(svc.RoleDescription) ? (isKr ? "설명이 제공되지 않습니다." : "No description available.") : svc.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(svc.ImpactDescription) ? (isKr ? "알 수 없음" : "Unknown") : svc.ImpactDescription,
                        RecommendationText = svc.RecommendationText ?? "",
                        RiskText = svc.RiskText ?? "",
                        RiskLevel = svc.IsProtected ? "Protected" : "Low",
                        RecommendationCode = svc.RecommendationCode ?? "Keep",
                        IsProtected = svc.IsProtected,
                        SourceInfo = isKr ? $"시작 유형: {svc.StartTypeDisplay} | 상태: {svc.StatusDisplay}" : $"Start Type: {svc.StartType} | Status: {svc.Status}"
                    };
                }
                else if (item is StartupItem st)
                {
                    SelectedDrawerItem = new ItemExplanation
                    {
                        Identifier = st.Name ?? "",
                        DisplayName = st.Name ?? "",
                        Publisher = st.Publisher ?? "",
                        Category = isKr ? "시작 프로그램" : "Startup App",
                        RoleDescription = string.IsNullOrWhiteSpace(st.RoleDescription) ? (isKr ? "설명이 제공되지 않습니다." : "No description available.") : st.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(st.ImpactDescription) ? (isKr ? "알 수 없음" : "Unknown") : st.ImpactDescription,
                        RecommendationText = st.RecommendationText ?? "",
                        RiskText = st.RiskText ?? "",
                        RiskLevel = st.RiskLevel,
                        RecommendationCode = st.RecommendationCode ?? "Keep",
                        IsProtected = st.IsProtected,
                        SourceInfo = st.LocationDisplay ?? ""
                    };
                }
                else if (item is DetectedSecurityModule sec)
                {
                    SelectedDrawerItem = new ItemExplanation
                    {
                        Identifier = sec.Name ?? "",
                        DisplayName = sec.Name ?? "",
                        Publisher = sec.Vendor ?? "",
                        Category = isKr ? "보안 & 그리드 모듈" : "Security & Grid Module",
                        RoleDescription = string.IsNullOrWhiteSpace(sec.RoleDescription) ? (isKr ? "설명이 제공되지 않습니다." : "No description available.") : sec.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(sec.ImpactDescription) ? (isKr ? "알 수 없음" : "Unknown") : sec.ImpactDescription,
                        RecommendationText = sec.RecommendationText ?? "",
                        RiskText = sec.RiskText ?? "",
                        RiskLevel = sec.RiskLevel,
                        RecommendationCode = sec.RecommendationCode ?? "Remove",
                        IsProtected = false,
                        SourceInfo = sec.DetectedPath ?? ""
                    };
                }
                else if (item is CleanerCategoryResult cln)
                {
                    SelectedDrawerItem = new ItemExplanation
                    {
                        Identifier = cln.CategoryName ?? "",
                        DisplayName = cln.DisplayName ?? "",
                        Publisher = "Veloce Cleaner",
                        Category = isKr ? "저장공간 정리" : "Disk Cleanup",
                        RoleDescription = string.IsNullOrWhiteSpace(cln.RoleDescription) ? (isKr ? "설명이 제공되지 않습니다." : "No description available.") : cln.RoleDescription,
                        ImpactDescription = string.IsNullOrWhiteSpace(cln.ImpactDescription) ? (isKr ? "알 수 없음" : "Unknown") : cln.ImpactDescription,
                        RecommendationText = cln.Recommendation ?? "",
                        RiskText = cln.RiskLevel ?? "",
                        RiskLevel = cln.RiskLevel,
                        RecommendationCode = "Optional",
                        IsProtected = false,
                        SourceInfo = cln.SizeDisplay ?? ""
                    };
                }
                
                IsDrawerOpen = SelectedDrawerItem != null;
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to open detail drawer: {ex.Message}", "MainViewModel");
                SelectedDrawerItem = new ItemExplanation
                {
                    DisplayName = "?ㅻ쪟",
                    RoleDescription = "?쒕퉬???뺣낫瑜?遺덈윭?ㅼ? 紐삵뻽?듬땲??",
                    ImpactDescription = ex.Message
                };
                IsDrawerOpen = true;
            }
        }

        public void SetAllCleanerSelected(bool selected)
        {
            lock (_cleanerLock)
            {
                foreach (var item in CleanerResults)
                {
                    item.IsSelected = selected;
                }
            }
            RecalculateSelectedCleanerBytes();
        }

        public void ToggleCleanerItem(CleanerCategoryResult? item)
        {
            if (item == null) return;
            item.IsSelected = !item.IsSelected;
            RecalculateSelectedCleanerBytes();
        }

        public void RecalculateSelectedCleanerBytes()
        {
            lock (_cleanerLock)
            {
                _cleanableBytes = CleanerResults.Where(r => r.IsSelected).Sum(r => r.BytesTotal);
                CleanableBytesFormatted = FormatBytes(_cleanableBytes);
            }
        }

        
        
        private bool DebloatFilterPredicate(object obj)
        {
            if (obj is not AppxPackageItem p) return false;
            
            bool match = true;
            if (!string.IsNullOrWhiteSpace(DebloatSearchQuery))
            {
                var q = DebloatSearchQuery.Trim();
                match = (p.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (p.Publisher ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (p.Description ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (p.RoleDescription ?? "").Contains(q, StringComparison.OrdinalIgnoreCase);
            }
            
            if (match && !string.IsNullOrEmpty(DebloatFilter) && DebloatFilter != "All")
            {
                if (DebloatFilter.Contains("Keep") || DebloatFilter.Contains("유지 권장") || DebloatFilter.Contains("유지")) match = p.IsProtected || !p.IsRemovable;
                else if (DebloatFilter.Contains("Optional") || DebloatFilter.Contains("선택 사항")) match = p.IsRemovable;
                else if (DebloatFilter.Contains("Removal") || DebloatFilter.Contains("제거 고려")) match = p.IsRemovable;
                else if (DebloatFilter.Contains("Protected") || DebloatFilter.Contains("보호됨")) match = p.IsProtected;
                else if (DebloatFilter.Contains("Review") || DebloatFilter.Contains("확인 필요")) match = false;
            }
            return match;
        }


        private void ApplyDebloatFilters()
        {
            RunOnUI(() =>
            {
                DebloatItemsView?.Refresh();
                
                int count = 0;
                if (DebloatItemsView != null)
                {
                    foreach (var item in DebloatItemsView) count++;
                }
                DebloatSearchResultCount = count;
                if (count == 0) DebloatSearchResultText = Loc["Debloat_NoResults"];
                else DebloatSearchResultText = string.Format(Loc["Debloat_SearchResults"] ?? "{0} results", count);
            });
        }

        private void ApplyServicesFilters()
        {
            RunOnUI(() =>
            {
                lock (_servicesLock)
                {
                    FilteredServices.Clear();
                    var q = ServicesSearchQuery.Trim();
                    var list = Services.AsEnumerable();

                    if (!string.IsNullOrEmpty(q))
                    {
                        list = list.Where(s => s.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                               s.ServiceName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                               s.RoleDescription.Contains(q, StringComparison.OrdinalIgnoreCase));
                    }

                    if (ServicesFilter == "Running") list = list.Where(s => s.IsRunning);
                    else if (ServicesFilter == "Stopped") list = list.Where(s => !s.IsRunning);
                    else if (ServicesFilter == "Protected") list = list.Where(s => s.IsProtected);
                    else if (ServicesFilter == "Optimizable") list = list.Where(s => s.IsOptimizable);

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
                    FilteredStartupItems.Clear();
                    var q = StartupSearchQuery.Trim();
                    var list = StartupItems.AsEnumerable();

                    if (!string.IsNullOrEmpty(q))
                    {
                        list = list.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                               i.Command.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                               i.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase));
                    }

                    if (StartupFilter == "Enabled") list = list.Where(i => i.IsEnabled);
                    else if (StartupFilter == "Disabled") list = list.Where(i => !i.IsEnabled);

                    foreach (var item in list) FilteredStartupItems.Add(item);
                }
            });
        }

        private void OnPreloadModuleCompleted(string moduleName)
        {
            switch (moduleName)
            {
                case "Debloat":
                    if (Preload.DebloatCache.Data != null)
                    {
                        lock (_debloatLock)
                        {
                            DebloatPackages.Clear();
                            foreach (var p in Preload.DebloatCache.Data) DebloatPackages.Add(p);
                        ApplyDebloatFilters();
                        }
                        OnPropertyChanged(nameof(DebloatLastUpdated));
                    }
                    break;

                case "Services":
                    if (Preload.ServiceCache.Data != null)
                    {
                        lock (_servicesLock)
                        {
                            Services.Clear();
                            foreach (var s in Preload.ServiceCache.Data) Services.Add(s);
                        ApplyServicesFilters();
                        }
                        OnPropertyChanged(nameof(ServicesLastUpdated));
                    }
                    break;

                case "Startup":
                    if (Preload.StartupCache.Data != null)
                    {
                        lock (_startupLock)
                        {
                            StartupItems.Clear();
                            foreach (var i in Preload.StartupCache.Data) StartupItems.Add(i);
                        ApplyStartupFilters();
                        }
                        OnPropertyChanged(nameof(StartupLastUpdated));
                    }
                    break;

                case "Security":
                    if (Preload.SecurityCache.Data != null)
                    {
                        lock (_securityLock)
                        {
                            SecurityModules.Clear();
                            foreach (var m in Preload.SecurityCache.Data) SecurityModules.Add(m);
                        }
                        OnPropertyChanged(nameof(SecurityLastUpdated));
                    }
                    break;

                case "Cleaner":
                    if (Preload.CleanerCache.Data != null)
                    {
                        lock (_cleanerLock)
                        {
                            CleanerResults.Clear();
                            foreach (var r in Preload.CleanerCache.Data) CleanerResults.Add(r);
                        }
                        _cleanableBytes = CleanerResults.Sum(r => r.BytesTotal);
                        CleanableBytesFormatted = FormatBytes(_cleanableBytes);
                        CleanerStage = CleanerStage.CleanableSummary;
                        OnPropertyChanged(nameof(CleanerLastUpdated));
                    }
                    break;

                case "Snapshots":
                    ReloadSnapshots();
                    OnPropertyChanged(nameof(SnapshotsLastUpdated));
                    break;

                case "Logs":
                    RefreshLogs();
                    OnPropertyChanged(nameof(LogsLastUpdated));
                    break;

                case "GameDiscovery":
                    ReloadGameProfiles();
                    break;
            }
        }

        public async Task ScanCleanerAsync()
        {
            if (_cleanerEngine == null) return;
            IsBusy = true;
            CleanerStage = CleanerStage.Scanning;
            BusyMessage = Loc["Cleaner_ScanningState"];
            try
            {
                var scanResults = await _cleanerEngine.ScanAllAsync();
                _cleanableBytes = scanResults.Sum(r => r.BytesTotal);
                CleanableBytesFormatted = FormatBytes(_cleanableBytes);

                RunOnUI(() =>
                {
                    lock (_cleanerLock)
                    {
                        CleanerResults.Clear();
                        foreach (var r in scanResults) CleanerResults.Add(r);
                    }
                    CleanerStage = CleanerStage.CleanableSummary;
                });
            }
            catch (Exception ex)
            {
                CleanerStage = CleanerStage.ReadyToScan;
                ShowError("CLEANER SCAN ERROR", Loc["State_Error"], ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public async Task CleanStorageAsync()
        {
            if (_cleanerEngine == null) return;
            IsBusy = true;
            BusyMessage = Loc["Cleaner_Btn_Clean"];
            try
            {
                var selectedNames = CleanerResults.Where(r => r.IsSelected).Select(r => r.CategoryName).ToList();
                if (selectedNames.Count == 0)
                {
                    ShowError(Loc["Dialog_NoSelection_Title"], Loc["Dialog_NoSelection_Text"], Loc["Dialog_NoSelection_Text"]);
                    return;
                }

                var cleanSummary = await _cleanerEngine.CleanSelectedAsync(selectedNames);
                FreedBytesFormatted = cleanSummary.SizeDisplay;
                RunOnUI(() =>
                {
                    CleanerStage = CleanerStage.CleanCompleted;
                });
                AddLog($"[Cleaner] Cleaned {FreedBytesFormatted} across {cleanSummary.DeletedFiles} files (Selected: {selectedNames.Count} categories).");
            }
            catch (Exception ex)
            {
                ShowError("CLEAN ERROR", Loc["State_Error"], ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public async Task RefreshDebloatAsync()
        {
            if (_debloatManager == null) return;
            IsBusy = true;
            BusyMessage = Loc["Debloat_Title"];
            try
            {
                var packages = await _debloatManager.ScanPackagesAsync();
                RunOnUI(() =>
                {
                    lock (_debloatLock)
                    {
                        DebloatPackages.Clear();
                        foreach (var p in packages) DebloatPackages.Add(p);
                        ApplyDebloatFilters();
                    }
                });
            }
            finally { IsBusy = false; }
        }

        public async Task RemoveDebloatPackageAsync(AppxPackageItem? package)
        {
            if (package == null || _debloatManager == null) return;
            IsBusy = true;
            try
            {
                await _debloatManager.RemovePackageAsync(package);
                await RefreshDebloatAsync();
                AddLog($"[Debloat] Removed package {package.Name}");
            }
            finally { IsBusy = false; }
        }

        public async Task RefreshServicesAsync()
        {
            if (_serviceManager == null) return;
            IsBusy = true;
            try
            {
                var list = await _serviceManager.GetAllServicesAsync();
                RunOnUI(() =>
                {
                    lock (_servicesLock)
                    {
                        Services.Clear();
                        foreach (var s in list) Services.Add(s);
                    }
                });
            }
            finally { IsBusy = false; }
        }

        public async Task StopServiceAsync(WindowsServiceItem? service)
        {
            if (service == null || _serviceManager == null) return;
            IsBusy = true;
            try
            {
                var (success, msg) = await _serviceManager.StopServiceAsync(service);
                AddLog($"[Service] Stop {service.ServiceName}: {msg}");
                await RefreshServicesAsync();
                if (!success)
                {
                    ShowError("SERVICE CONTROL", "Cannot stop service", msg);
                }
            }
            finally { IsBusy = false; }
        }

        public async Task StartServiceAsync(WindowsServiceItem? service)
        {
            if (service == null || _serviceManager == null) return;
            IsBusy = true;
            try
            {
                var (success, msg) = await _serviceManager.StartServiceAsync(service);
                AddLog($"[Service] Start {service.ServiceName}: {msg}");
                await RefreshServicesAsync();
                if (!success)
                {
                    ShowError("SERVICE CONTROL", "Cannot start service", msg);
                }
            }
            finally { IsBusy = false; }
        }

        public async Task RefreshSecurityAsync()
        {
            if (_securityScanner == null) return;
            IsBusy = true;
            try
            {
                var mods = await _securityScanner.ScanModulesAsync();
                RunOnUI(() =>
                {
                    lock (_securityLock)
                    {
                        SecurityModules.Clear();
                        foreach (var m in mods) SecurityModules.Add(m);
                    }
                });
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
            try
            {
                var items = await _startupManager.GetStartupItemsAsync();
                RunOnUI(() =>
                {
                    lock (_startupLock)
                    {
                        StartupItems.Clear();
                        foreach (var i in items) StartupItems.Add(i);
                    }
                });
            }
            finally { IsBusy = false; }
        }

        public async Task ToggleStartupItemAsync(StartupItem? item)
        {
            if (item == null || _startupManager == null) return;
            IsBusy = true;
            try
            {
                var (success, msg) = await _startupManager.ToggleStartupItemAsync(item);
                AddLog($"[Startup] Toggle {item.Name}: {msg}");
                await RefreshStartupAsync();
                if (!success)
                {
                    ShowError("STARTUP CONTROL", "Cannot modify startup item", msg);
                }
            }
            finally { IsBusy = false; }
        }

        public async Task ApplySingleOptimizerAsync(IOptimizer? opt)
        {
            if (opt == null || _snapshotEngine == null) return;
            var snapshot = _snapshotEngine.CreateSnapshot("ManualApply", opt.Id, PerformanceProfileType.Gaming);
            var res = await opt.ApplyAsync(snapshot, PerformanceProfileType.Gaming);
            _snapshotEngine.SaveSnapshot(snapshot);
            ReloadSnapshots();
            AddLog($"[Optimizer] {opt.Name} applied: {res.Message}");
        }

        public async Task RestoreSingleOptimizerAsync(IOptimizer? opt)
        {
            if (opt == null || _snapshotEngine == null) return;
            var snapshots = _snapshotEngine.GetAllSnapshots().Where(s => s.Items.Any(i => i.Category == opt.Id)).ToList();
            foreach (var s in snapshots)
            {
                await opt.RestoreAsync(s);
            }
            AddLog($"[Optimizer] {opt.Name} restored.");
        }

        public async Task RestoreSnapshotAsync(SnapshotRecord? snapshot)
        {
            if (snapshot == null || _boostEngine == null) return;
            IsBusy = true;
            try
            {
                await _boostEngine.RestoreSnapshotAsync(snapshot);
                ReloadSnapshots();
                AddLog($"[Snapshot] Restored snapshot [{snapshot.Id.Substring(0, 8)}]");
            }
            finally { IsBusy = false; }
        }

        public async Task RestoreAllSnapshotsAsync()
        {
            await ExecuteRestoreAsync();
        }

        public async Task RecoverCrashSessionAsync()
        {
            if (_boostEngine == null || _snapshotEngine == null) return;
            IsBusy = true;
            try
            {
                var unrestored = _snapshotEngine.GetActiveUnrestoredSnapshots();
                foreach (var s in unrestored)
                {
                    await _boostEngine.RestoreSnapshotAsync(s);
                }
                HasUnfinishedSessions = false;
                _stateMachine.TransitionTo(OptimizationState.Idle);
                ReloadSnapshots();
                AddLog("[Recovery] All unfinished sessions successfully recovered.");
            }
            finally { IsBusy = false; }
        }

        public void ReloadGameProfiles()
        {
            if (_gameRepo == null) return;
            RunOnUI(() =>
            {
                lock (_gamesLock)
                {
                    Games.Clear();
                    foreach (var p in _gameRepo.GetAllProfiles())
                    {
                        Games.Add(p);
                    }
                }
                ApplyGameFilters();
            });
        }

        public void ReloadSnapshots()
        {
            if (_snapshotEngine == null) return;
            RunOnUI(() =>
            {
                lock (_snapshotsLock)
                {
                    Snapshots.Clear();
                    foreach (var s in _snapshotEngine.GetAllSnapshots().OrderByDescending(s => s.CreatedAt))
                    {
                        Snapshots.Add(s);
                    }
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
                    foreach (var o in _boostEngine.Optimizers)
                    {
                        Optimizers.Add(o);
                    }
                }
            });
        }

        public void RefreshLogs()
        {
            RunOnUI(() =>
            {
                lock (_logsLock)
                {
                    RecentLogs.Clear();
                    foreach (var l in Logger.RecentLogs)
                    {
                        RecentLogs.Add(l.ToString());
                    }
                }
            });
        }

        public void ClearLogs()
        {
            RunOnUI(() =>
            {
                lock (_logsLock)
                {
                    RecentLogs.Clear();
                }
            });
        }

        public void ExportLogs()
        {
            var sfd = new SaveFileDialog
            {
                Filter = "Text Files (*.txt)|*.txt|Log Files (*.log)|*.log",
                FileName = $"veloce-audit-{DateTime.Now:yyyyMMdd-HHmmss}.log"
            };
            if (sfd.ShowDialog() == true)
            {
                lock (_logsLock)
                {
                    File.WriteAllLines(sfd.FileName, RecentLogs);
                }
            }
        }

        public void SaveSettings()
        {
            ConfigurationManager.Save(Config);
            SettingsSavedNoticeVisible = true;
            Task.Run(async () =>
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
            RunOnUI(() =>
            {
                UpdateStatusDisplay();
                OnPropertyChanged(nameof(CurrentViewTitle));
                OnPropertyChanged(nameof(StatusDisplay));
                OnPropertyChanged(nameof(HardwareSummary));
                OnPropertyChanged(nameof(CleanableBytesFormatted));
                OnPropertyChanged(nameof(FreedBytesFormatted));
                OnPropertyChanged(nameof(DiscoveryStatusText));
                OnPropertyChanged(nameof(ActiveGameName));
                OnPropertyChanged(nameof(CurrentPowerPlanDisplay));
                OnPropertyChanged(nameof(GamePriorityDisplay));
                OnPropertyChanged(nameof(ProfileDisplay));
                OnPropertyChanged(nameof(VersionDisplay));
                OnPropertyChanged(nameof(DeploymentDisplay));
                ApplyDebloatFilters();
                ApplyServicesFilters();
                ApplyStartupFilters();
                ApplyGameFilters();
            });
        }

        private async Task QueryActivePowerPlanAsync()
        {
            try
            {
                if (_boostEngine == null) return;
                var opt = _boostEngine.Optimizers.OfType<PowerPlanOptimizer>().FirstOrDefault();
                if (opt != null)
                {
                    CurrentPowerPlan = await opt.QueryCurrentValueAsync();
                }
            }
            catch { }
        }

        private void AddLog(string msg)
        {
            Logger.Info(msg, "App");
            RunOnUI(() =>
            {
                lock (_logsLock)
                {
                    RecentLogs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {msg}");
                    if (RecentLogs.Count > 50) RecentLogs.RemoveAt(RecentLogs.Count - 1);
                }
            });
        }

        private void ShowError(string title, string summary, string details)
        {
            RunOnUI(() =>
            {
                ErrorTitle = title;
                ErrorSummary = summary;
                ErrorDetails = details;
                HasErrorMessage = true;
            });
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }
    }
}

