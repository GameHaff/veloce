using Veloce.Core.Metadata;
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

        protected virtual bool IsShuttingDown => false;

        protected void PostToUI(Action action)
        {
            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null)
                {
                    action();
                    return;
                }
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
                if (dispatcher.CheckAccess()) action();
                else dispatcher.BeginInvoke(action);
            }
            catch (Exception ex)
            {
                Logger.Error($"Dispatcher post warning: {ex.Message}", "ViewModelBase");
            }
        }

        protected async Task RunOnUIAsync(Action action)
        {
            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null)
                {
                    action();
                    return;
                }
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
                if (dispatcher.CheckAccess()) action();
                else await dispatcher.InvokeAsync(action);
            }
            catch (Exception ex)
            {
                Logger.Error($"Dispatcher async invocation warning: {ex.Message}", "ViewModelBase");
            }
        }

        protected void RunOnUI(Action action)
        {
            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null)
                {
                    action();
                    return;
                }
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
                if (dispatcher.CheckAccess()) action();
                else if (IsShuttingDown) dispatcher.BeginInvoke(action);
                else dispatcher.Invoke(action);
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
        private DiagnosticsViewModel? _diagnosticsViewModel;
        private int _shutdownStarted;
        private bool _disposed;
        protected override bool IsShuttingDown => Volatile.Read(ref _shutdownStarted) != 0;

        public DebloatViewModel DebloatVM => _debloatViewModel ??= CreateDebloatViewModel();
        public CleanerViewModel CleanerVM => _cleanerViewModel ??= CreateCleanerViewModel();
        public DiagnosticsViewModel DiagnosticsVM => _diagnosticsViewModel ??= CreateDiagnosticsViewModel();

        private DiagnosticsViewModel CreateDiagnosticsViewModel()
        {
            var vm = new DiagnosticsViewModel
            {
                NavigateAction = view => CurrentView = view,
                ApplySafePresetFunc = ApplySafeGamingPresetAsync
            };
            vm.ReportUpdated += report => RunOnUI(() =>
            {
                DiagnosticsBadgeText = report.SummaryState;
                OnPropertyChanged(nameof(DiagnosticsBadgeText));
            });
            vm.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName)) OnPropertyChanged(e.PropertyName);
            };
            return vm;
        }

        private string _diagnosticsBadgeText = "";
        public string DiagnosticsBadgeText
        {
            get => string.IsNullOrEmpty(_diagnosticsBadgeText) ? Loc["Diag_Summary_NotScanned"] : _diagnosticsBadgeText;
            private set => SetProperty(ref _diagnosticsBadgeText, value);
        }

        /// <summary>
        /// Applies only the "Safe Gaming Recommended" preset optimizers through
        /// BoostEngine (snapshot first, PowerBroker for the power plan,
        /// CoreParking excluded by the preset definition itself).
        /// </summary>
        public async Task<bool> ApplySafeGamingPresetAsync()
        {
            if (_snapshotEngine == null) return false;
            var preset = BoostPresets.Get(BoostPresetId.SafeGamingRecommended);
            IEnumerable<IOptimizer> optimizers = _boostEngine != null
                ? _boostEngine.Optimizers.Where(o => preset.ContainsOptimizer(o.Id)).ToList()
                : new IOptimizer[]
                {
                    new PowerPlanOptimizer(new BrokerPowerSchemeSetter()),
                    new ProcessPriorityOptimizer(),
                    new GameModeOptimizer(),
                    new RegistryOptimizer()
                };
            var scopedEngine = new BoostEngine(_snapshotEngine, optimizers);
            var summary = await scopedEngine.BoostAsync("Diagnostics", "", PerformanceProfileType.Gaming);
            return summary is { IsSuccessful: true, PersistenceFailed: false };
        }

        private DebloatViewModel CreateDebloatViewModel()
        {
            var vm = new DebloatViewModel { SetBusyAction = UpdatePageBusy };
            vm.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName)) OnPropertyChanged(e.PropertyName);
            };
            return vm;
        }

        private CleanerViewModel CreateCleanerViewModel()
        {
            var vm = new CleanerViewModel { SetBusyAction = UpdatePageBusy };
            vm.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName)) OnPropertyChanged(e.PropertyName);
            };
            return vm;
        }
        private ServiceManager? _serviceManager;
        private SecurityScanner? _securityScanner;
        private StartupManager? _startupManager;

        private readonly object _gamesLock = new();
        private readonly object _filteredGamesLock = new();
        private readonly object _snapshotsLock = new();
        private readonly object _logsLock = new();
        private readonly object _optimizersLock = new();
        private readonly object _servicesLock = new();
        private readonly object _securityLock = new();
        private readonly object _startupLock = new();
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
        private int _busyDepth;
        private bool _isBusy;
        private string _busyMessage = "";

        // Game Discovery & Filter
        private bool _isGameScanning;
        private string _discoveryStatusText = "";
        private string _currentGameFilter = "All";
        private string _gameSearchQuery = "";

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
        public ObservableCollection<AppxPackageItem> DebloatPackages => DebloatVM.DebloatPackages;
        public ICollectionView? DebloatItemsView => DebloatVM.DebloatItemsView;
        public string DebloatSearchResultText => DebloatVM.DebloatSearchResultText;

        public ObservableCollection<WindowsServiceItem> Services { get; } = new();
        public ObservableCollection<DetectedSecurityModule> SecurityModules { get; } = new();
        public ObservableCollection<StartupItem> StartupItems { get; } = new();
        public ObservableCollection<CleanerCategoryResult> CleanerResults => CleanerVM.CleanerResults;
        public ObservableCollection<OptimizationResult> LastBoostResults { get; } = new();

        private ItemExplanation? _selectedDrawerItem;
        private bool _isDrawerOpen;

        private string _servicesSearchQuery = "";
        private string _servicesFilter = "All";
        private string _startupSearchQuery = "";
        private string _startupFilter = "All";

                public ObservableCollection<WindowsServiceItem> FilteredServices { get; } = new();
        public ObservableCollection<StartupItem> FilteredStartupItems { get; } = new();
        public ObservableCollection<DetectedSecurityModule> FilteredSecurityModules { get; } = new();

        public ItemExplanation? SelectedDrawerItem { get => _selectedDrawerItem; set => SetProperty(ref _selectedDrawerItem, value); }
        public bool IsDrawerOpen { get => _isDrawerOpen; set => SetProperty(ref _isDrawerOpen, value); }

        public string DebloatSearchQuery { get => DebloatVM.DebloatSearchQuery; set => DebloatVM.DebloatSearchQuery = value; }
        public string DebloatFilter { get => ""; set { } }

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
        public ICommand SelectAllCleanerCommand => CleanerVM.SelectAllCleanerCommand;
        public ICommand DeselectAllCleanerCommand => CleanerVM.DeselectAllCleanerCommand;
        public ICommand ToggleCleanerItemCommand => CleanerVM.ToggleCleanerItemCommand;
        public ICommand SetDebloatFilterCommand => DebloatVM.SetDebloatFilterCommand;
        public ICommand SetServicesFilterCommand { get; }
        public ICommand SetStartupFilterCommand { get; }


        public string CurrentView 
        { 
            get => _currentView; 
            set 
            { 
                if (SetProperty(ref _currentView, value)) 
                {
                    if (value != "Snapshots") SetSessionDetails(null);
                    else RefreshSessionHistory();
                    UpdateTelemetryDemand();
                    _ = LoadPageDataAsync(value);
                    OnPropertyChanged(nameof(CurrentViewTitle)); 
                } 
            } 
        }
        public string CurrentViewTitle => CurrentView switch
        {
            "Dashboard" => Loc["Nav_Dashboard"],
            "Performance" => Loc["Perf_Title"],
            "ScheduledTasks" => Loc["Task_Title"],
            "Boost" => Loc["Ui_Automation"],
            "Games" => Loc["Ui_GameLibrary"],
            "Optimizer" => Loc["Nav_Optimizer"],
            "Cleaner" => Loc["Nav_Cleaner"],
            "Debloat" => Loc["Nav_Debloat"],
            "Services" => Loc["Nav_Services"],
            "Security" => Loc["Nav_Security"],
            "Startup" => Loc["Nav_Startup"],
            "Diagnostics" => Loc["Nav_Diagnostics"],
            "Snapshots" => Loc["Nav_Snapshots"],
            "Logs" => Loc["Ui_Activity"],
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

        private double? _cpuClockGhz;
        public double? CpuClockGhz { get => _cpuClockGhz; private set => SetProperty(ref _cpuClockGhz, value); }
        private double? _dashboardGpuUsage;
        private double? _dashboardCpuUsage;
        public double? DashboardCpuUsage { get => _dashboardCpuUsage; private set => SetProperty(ref _dashboardCpuUsage, value); }
        public double? DashboardGpuUsage { get => _dashboardGpuUsage; private set => SetProperty(ref _dashboardGpuUsage, value); }

        // Dashboard disk / network telemetry (task 1): fixed-length 30-sample
        // rolling buffers, updated only on the UI thread (see OnTelemetryUpdated).
        private const int TelemetrySparklineSamples = 30;
        private readonly Queue<double> _diskUsageSamples = new();
        private readonly Queue<double> _downloadSamples = new();
        private readonly Queue<double> _uploadSamples = new();
        private double _dashboardDiskUsagePercent;
        private double _networkDownloadMbps;
        private double _networkUploadMbps;
        private string _diskDetails = string.Empty;
        private List<double> _diskUsageSparkline = new();
        private List<double> _networkDownloadSparkline = new();
        private List<double> _networkUploadSparkline = new();

        public double DashboardDiskUsagePercent { get => _dashboardDiskUsagePercent; private set => SetProperty(ref _dashboardDiskUsagePercent, value); }
        public double NetworkDownloadMbps { get => _networkDownloadMbps; private set => SetProperty(ref _networkDownloadMbps, value); }
        public double NetworkUploadMbps { get => _networkUploadMbps; private set => SetProperty(ref _networkUploadMbps, value); }
        public string DiskDetails { get => _diskDetails; private set => SetProperty(ref _diskDetails, value); }
        public List<double> DiskUsageSparkline { get => _diskUsageSparkline; private set => SetProperty(ref _diskUsageSparkline, value); }
        public List<double> NetworkDownloadSparkline { get => _networkDownloadSparkline; private set => SetProperty(ref _networkDownloadSparkline, value); }
        public List<double> NetworkUploadSparkline { get => _networkUploadSparkline; private set => SetProperty(ref _networkUploadSparkline, value); }

        private List<double> PushTelemetrySample(Queue<double> buffer, double value)
        {
            buffer.Enqueue(value);
            while (buffer.Count > TelemetrySparklineSamples) buffer.Dequeue();
            // A fresh list reference is required: SparklineControl.Values is a
            // DependencyProperty with AffectsRender, so mutating the same list
            // would not trigger a redraw.
            return buffer.ToList();
        }
        public bool IsGameDetectionEnabled => !App.IsSafeMode && _gameDetectionEngine?.IsMonitoring == true;
        public GameProfile? DetectedGame => _gameDetectionEngine?.ActiveGameProfile;
        public IEnumerable<GameProfile> DashboardGames => Games
            .OrderByDescending(game => game.Id == DetectedGame?.Id)
            .ThenByDescending(game => game.LastPlayed)
            .ThenByDescending(game => game.LastDiscoveredAt)
            .Take(4).ToArray();
        public IEnumerable<string> DashboardActivity => RecentLogs.Take(3).ToArray();
        public DashboardRestore DashboardRestoreState => DashboardRestore.From(Snapshots);
        public string DashboardRestoreStatus => DashboardRestoreState.GetStatus(Loc);
        public DashboardSession DashboardFlow => DashboardSession.Describe(Loc, CurrentState, App.IsSafeMode,
            IsGameDetectionEnabled, false,
            Config.EnableAutoRestore && DetectedGame?.AutoRestore == true && _activeGameSession?.Snapshot?.IsActive == true,
            DetectedGame?.Name, DashboardRestoreState);

        private void RefreshDashboardState()
        {
            if (_hardwareEngine != null)
            {
                _hardwareEngine.ForegroundGameActive = DetectedGame != null;
                RunOnUI(UpdateTelemetryDemand);
            }
            OnPropertyChanged(nameof(IsGameDetectionEnabled));
            OnPropertyChanged(nameof(DetectedGame));
            RefreshCaptureTargets();
            OnPropertyChanged(nameof(DashboardGames));
            OnPropertyChanged(nameof(DashboardFlow));
        }

        private void RefreshDashboardSnapshots()
        {
            OnPropertyChanged(nameof(DashboardRestoreState));
            OnPropertyChanged(nameof(DashboardRestoreStatus));
            OnPropertyChanged(nameof(DashboardFlow));
            RefreshGameSessionDisplay();
        }

        public ICommand OpenDashboardGameCommand { get; }

        internal void OpenGameSearch(string query)
        {
            CurrentGameFilter = "All";
            GameSearchQuery = query;
            ApplyGameFilters();
            CurrentView = "Games";
        }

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

        public CleanerStage CleanerStage => CleanerVM.CleanerStage;
        public string CleanableBytesFormatted => CleanerVM.CleanableBytesFormatted;
        public string FreedBytesFormatted => CleanerVM.FreedBytesFormatted;

        public bool HasErrorMessage { get => _hasErrorMessage; set => SetProperty(ref _hasErrorMessage, value); }
        public string ErrorTitle { get => _errorTitle; set => SetProperty(ref _errorTitle, value); }
        public string ErrorSummary { get => _errorSummary; set => SetProperty(ref _errorSummary, value); }
        public string ErrorDetails { get => _errorDetails; set => SetProperty(ref _errorDetails, value); }
        public bool SettingsSavedNoticeVisible { get => _settingsSavedNoticeVisible; set => SetProperty(ref _settingsSavedNoticeVisible, value); }
        public bool IsSafeModeActive => App.IsSafeMode;
        public string VersionDisplay => "v2.0.0";
        public string DeploymentDisplay => File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Veloce.dll")) ? "Framework Release" : "Standalone Single-File";

        public AppConfig Config => ConfigurationManager.Current;

        public string DebloatLastUpdated { get => DebloatVM.DebloatLastUpdated; set => DebloatVM.DebloatLastUpdated = value; }
        private readonly HashSet<string> _loadedPages = new(StringComparer.Ordinal);
        private bool _pageDataReady;
        public string ServicesLastUpdated { get; private set; } = "--:--:--";
        public string StartupLastUpdated { get; private set; } = "--:--:--";
        public string SecurityLastUpdated { get; private set; } = "--:--:--";
        public string CleanerLastUpdated { get => CleanerVM.CleanerLastUpdated; set => CleanerVM.CleanerLastUpdated = value; }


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
        public ICommand RestoreSingleOptimizerCommand { get; }

        // Cleaner Commands
        public ICommand ScanCleanerCommand => CleanerVM.ScanCleanerCommand;
        public ICommand ExecuteCleanCommand => CleanerVM.ExecuteCleanCommand;

        // Game Profile & Discovery Commands
        public ICommand ScanGamesCommand { get; }
        public ICommand CancelScanGamesCommand { get; }
        public ICommand FilterGamesCommand { get; }
        public ICommand AddGameCommand { get; }
        public ICommand DeleteGameCommand { get; }
        public ICommand ToggleAutoBoostCommand { get; }

        // Debloat & Services & Startup Commands
        public ICommand RefreshDebloatCommand => DebloatVM.RefreshDebloatCommand;
        private ICommand? _removeDebloatPackageCommand;
        public ICommand RemoveDebloatPackageCommand => _removeDebloatPackageCommand ??= new RelayCommand<AppxPackageItem>(async p => { if (p != null) await DebloatVM.RemoveDebloatPackageAsync(p); });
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

        public MainViewModel() : this(null, null) { }

        internal MainViewModel(SnapshotEngine? snapshots, BoostEngine? boostEngine)
        {
            _snapshotEngine = snapshots;
            _boostEngine = boostEngine;
            if (!string.IsNullOrWhiteSpace(Config.Theme))
                _selectedTheme = Config.Theme;
            RecentLogs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(DashboardActivity));

            // Register Cross-Thread Collection Synchronization
            BindingOperations.EnableCollectionSynchronization(Games, _gamesLock);
            BindingOperations.EnableCollectionSynchronization(FilteredGames, _filteredGamesLock);
            BindingOperations.EnableCollectionSynchronization(Snapshots, _snapshotsLock);
            BindingOperations.EnableCollectionSynchronization(RecentLogs, _logsLock);
            BindingOperations.EnableCollectionSynchronization(Optimizers, _optimizersLock);
            BindingOperations.EnableCollectionSynchronization(OptimizerCards, _optimizerCardsLock);

            BindingOperations.EnableCollectionSynchronization(Services, _servicesLock);
            BindingOperations.EnableCollectionSynchronization(SecurityModules, _securityLock);
            BindingOperations.EnableCollectionSynchronization(StartupItems, _startupLock);
            BindingOperations.EnableCollectionSynchronization(LastBoostResults, _boostResultsLock);
            
            BindingOperations.EnableCollectionSynchronization(FilteredServices, _servicesLock);
            BindingOperations.EnableCollectionSynchronization(FilteredStartupItems, _startupLock);
            BindingOperations.EnableCollectionSynchronization(FilteredSecurityModules, _securityLock);

            _stateMachine = new VeloceStateMachine();

            // Wire Navigation & General Commands
            NavigateCommand = new RelayCommand(p =>
            {
                SetSessionDetails(null);
                CurrentView = p?.ToString() ?? "Dashboard";
            });
            OpenLastSessionCommand = new RelayCommand(_ =>
            {
                SetSessionDetails(LastGameSession?.Id);
                CurrentView = "Snapshots";
            });
            CloseSessionDetailsCommand = new RelayCommand(_ => SetSessionDetails(null));
            DismissFirstRunCommand = new RelayCommand(_ => IsFirstRun = false);
            DismissErrorCommand = new RelayCommand(_ => HasErrorMessage = false);

            // Wire Core Optimization Commands
            OneClickBoostCommand = new RelayCommand(async _ => await ExecuteOneClickBoostAsync());
            OneClickCleanCommand = new RelayCommand(async _ => await ExecuteOneClickCleanAsync());
            OneClickRestoreCommand = new RelayCommand(async _ => await ExecuteOneClickRestoreAsync());

            StartBoostCommand = new RelayCommand(async p => await ExecuteBoostForProfileAsync(p as GameProfile));
            StopRestoreCommand = new RelayCommand(async _ => await ExecuteRestoreAsync());
            RestoreSingleOptimizerCommand = new RelayCommand<IOptimizer>(async o => await RestoreSingleOptimizerAsync(o));

            // Wire Game Catalog Commands
            ScanGamesCommand = new RelayCommand(async _ => await ScanGamesAsync());
            CancelScanGamesCommand = new RelayCommand(_ => CancelGameScan());
            FilterGamesCommand = new RelayCommand(p => SetGameFilter(p?.ToString() ?? "All"));
            OpenDashboardGameCommand = new RelayCommand<GameProfile>(game => { if (game != null) OpenGameSearch(game.Name); });
            AddGameCommand = new RelayCommand(_ => AddNewGameManually());
            DeleteGameCommand = new RelayCommand<GameProfile>(p => DeleteGame(p));
            ToggleAutoBoostCommand = new RelayCommand<GameProfile>(p => ToggleAutoBoost(p));

            // Wire Management Commands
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
            SetServicesFilterCommand = new RelayCommand(p => ServicesFilter = p?.ToString() ?? "All");
            SetStartupFilterCommand = new RelayCommand(p => StartupFilter = p?.ToString() ?? "All");

            SwitchLanguageCommand = new RelayCommand(p => SwitchLanguage(p?.ToString() ?? "ko-KR"));

            if (snapshots != null)
            {
                ReloadSnapshots();
                return;
            }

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
                var container = await BackgroundInitializationManager.InitializeSubsystemsAsync();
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

                if (_hardwareEngine != null)
                    _hardwareEngine.TelemetryUpdated += OnTelemetryUpdated;
                RunOnUI(UpdateTelemetryDemand);
                _stateMachine.StateChanged += OnStateChanged;

                if (!App.IsSafeMode && _gameDetectionEngine != null)
                {
                    _gameDetectionEngine.GameStarted += (prof, proc, session) => RunOnUI(() => { RefreshDashboardState(); _ = OnGameStartedAsync(prof, proc, session); });
                    _gameDetectionEngine.GameExited += (prof, session) => RunOnUI(() => { RefreshDashboardState(); _ = OnGameExitedAsync(prof, session); });
                    _gameDetectionEngine.MonitoringChanged += () => RunOnUI(RefreshDashboardState);
                }

                RefreshDashboardState();

                Loc.LanguageChanged += OnLanguageChanged;

                // Populate UI collections
                ReloadGameProfiles();
                ReloadSnapshots();
                ReloadOptimizers();
                RefreshLogs();

                // Check crash recovery
                if (_recoveryEngine != null && _recoveryEngine.HasUnfinishedSessions(out _))
                {
                    await RunOnUIAsync(() => HasUnfinishedSessions = true);
                    if (_snapshotEngine?.HasUnreadableSnapshots == true) AddLog(Loc["Experiment_Journal"]);
                    _stateMachine.TransitionTo(OptimizationState.RecoveryRequired);
                }
                await RunOnUIAsync(() =>
                {
                    if (!App.IsSafeMode) ApplyMonitoringSettings();
                    RefreshDashboardState();
                    HardwareSummary = $"{Environment.ProcessorCount} Cores | Windows {Environment.OSVersion.Version.Major} (Build {Environment.OSVersion.Version.Build})";
                    UpdateStatusDisplay();
                });
                await QueryActivePowerPlanAsync();

                await RunOnUIAsync(() =>
                {
                    _pageDataReady = true;
                    _ = LoadPageDataAsync(CurrentView);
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
                if (_collectCaptureHardware)
                    _captureHardware.Add(new(new DateTimeOffset(data.Timestamp),
                        data.IsCpuSupported ? data.CpuUsagePercent : null, data.IsGpuSupported ? data.GpuUsagePercent : null,
                        data.RamTotalGb > 0 ? data.RamUsedGb : null, data.RamTotalGb > 0 ? data.RamTotalGb : null,
                        data.CommitUsedGb, data.CommitLimitGb, data.OnBattery));
                if (!_telemetryVisible || CurrentView != "Dashboard") return;
                DashboardCpuUsage = data.IsCpuSupported ? data.CpuUsagePercent : null;
                if (data.IsCpuSupported) CpuUsage = data.CpuUsagePercent;
                CpuClockGhz = data.CpuSpeedGhz > 0 ? data.CpuSpeedGhz : null;
                RamUsage = data.RamUsagePercent;
                GpuUsage = data.GpuUsagePercent;
                DashboardGpuUsage = data.IsGpuSupported ? data.GpuUsagePercent : null;

                CpuDetails = data.IsCpuSupported ? $"{data.CpuName} ({data.CpuUsagePercent:F0}%)" : data.CpuName;
                RamDetails = $"{data.RamUsedGb:F1} GB / {data.RamTotalGb:F1} GB";
                GpuDetails = data.IsGpuSupported ? $"{data.GpuName} ({data.GpuUsagePercent:F0}%)" : data.GpuName;

                // Disk / network telemetry (task 1): UI thread only, so the
                // fixed-length rolling buffers are never touched from the
                // timer thread.
                DashboardDiskUsagePercent = data.SystemDriveUsagePercent;
                DiskDetails = string.Format(Loc["Dash_DiskDetails"], data.SystemDriveFreeGb, data.SystemDriveUsagePercent);
                NetworkDownloadMbps = data.NetworkDownloadMbps;
                NetworkUploadMbps = data.NetworkUploadMbps;
                DiskUsageSparkline = PushTelemetrySample(_diskUsageSamples, data.SystemDriveUsagePercent);
                NetworkDownloadSparkline = PushTelemetrySample(_downloadSamples, data.NetworkDownloadMbps);
                NetworkUploadSparkline = PushTelemetrySample(_uploadSamples, data.NetworkUploadMbps);
            });
        }

        private void OnStateChanged(OptimizationState oldState, OptimizationState newState, string? detail)
        {
            RunOnUI(() =>
            {
                CurrentState = newState;
                ActiveGameName = _stateMachine.ActiveGameName ?? detail ?? "";
                UpdateStatusDisplay();
                OnPropertyChanged(nameof(DashboardFlow));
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

        public async Task ExecuteOneClickBoostAsync()
        {
            var target = DetectedGame ?? Games.FirstOrDefault(g => g.IsExecutableFound) ?? Games.FirstOrDefault();
            if (target != null)
            {
                await ExecuteBoostForProfileAsync(target);
            }
            else
            {
                await ExecuteBoostForProfileAsync(new GameProfile { Name = "Global Gaming", ProcessName = "System", ProfileType = SelectedPresetDefinition.ProfileType });
            }
        }

        public async Task ExecuteOneClickCleanAsync()
        {
            CurrentView = "Cleaner";
            await CleanerVM.ScanCleanerAsync();
        }

        public async Task ExecuteOneClickRestoreAsync()
        {
            await ExecuteRestoreAsync();
        }

        public Task ExecuteBoostForProfileAsync(GameProfile? profile)
        {
            CurrentView = "Performance";
            if (_gameDetectionEngine?.GetActiveTarget() is { } game && game.Profile.Id == profile?.Id)
                SelectedCaptureSessionId = game.SessionId;
            return Task.CompletedTask;
        }

        public Task ExecuteRestoreAsync() => RestoreSnapshotsAsync();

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
                    AutoRestore = true,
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
                        RiskLevel = cln.RiskLevel ?? "",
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
                    DisplayName = Loc["Detail_LoadErrorTitle"],
                    RoleDescription = Loc["Detail_LoadErrorBody"],
                    ImpactDescription = ex.Message
                };
                IsDrawerOpen = true;
            }
        }

        

        

        private void ApplyServicesFilters() =>
            ApplyFilters(_servicesLock, Services, FilteredServices, ServicesSearchQuery,
                (service, query) => MatchesQuery(query, service.DisplayName, service.ServiceName, service.RoleDescription),
                service => ServicesFilter switch
                {
                    "Running" => service.IsRunning,
                    "Stopped" => !service.IsRunning,
                    "Protected" => service.IsProtected,
                    "Optimizable" => service.IsOptimizable,
                    _ => true
                });

        private void ApplyStartupFilters() =>
            ApplyFilters(_startupLock, StartupItems, FilteredStartupItems, StartupSearchQuery,
                (item, query) => MatchesQuery(query, item.Name, item.Command, item.Publisher),
                item => StartupFilter switch
                {
                    "Enabled" => item.IsEnabled,
                    "Disabled" => !item.IsEnabled,
                    _ => true
                });

        private static bool MatchesQuery(string query, string? first, string? second, string? third) =>
            first?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
            second?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
            third?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

        private void ApplyFilters<T>(object gate, IEnumerable<T> source, ObservableCollection<T> destination,
            string query, Func<T, string, bool> matches, Func<T, bool> isIncluded) => RunOnUI(() =>
        {
            lock (gate)
            {
                var trimmed = query.Trim();
                destination.Clear();
                foreach (var item in source)
                    if ((trimmed.Length == 0 || matches(item, trimmed)) && isIncluded(item)) destination.Add(item);
            }
        });

        private async Task LoadPageDataAsync(string page)
        {
            if (page == "Performance")
            {
                await LoadGraphicsAdaptersAsync();
                return;
            }
            if (!_pageDataReady || page is not ("Games" or "Services" or "Startup" or "Security" or "Debloat") ||
                !_loadedPages.Add(page)) return;

            try
            {
                switch (page)
                {
                    case "Games": await ScanGamesAsync(); break;
                    case "Services": await RefreshServicesAsync(); break;
                    case "Startup": await RefreshStartupAsync(); break;
                    case "Security": await RefreshSecurityAsync(); break;
                    case "Debloat": await DebloatVM.RefreshDebloatAsync(); break;
                }
            }
            catch (Exception ex)
            {
                _loadedPages.Remove(page);
                Logger.Warning($"Could not load {page}: {ex.Message}", "MainViewModel");
            }
        }

        private void BeginBusy(string message)
        {
            Interlocked.Increment(ref _busyDepth);
            RunOnUI(() =>
            {
                if (Volatile.Read(ref _busyDepth) > 0)
                {
                    if (!string.IsNullOrEmpty(message))
                        BusyMessage = message;
                    IsBusy = true;
                }
            });
        }

        private void EndBusy()
        {
            int depth = Interlocked.Decrement(ref _busyDepth);
            if (depth < 0)
            {
                Interlocked.CompareExchange(ref _busyDepth, 0, depth);
                depth = 0;
            }
            RunOnUI(() =>
            {
                if (Volatile.Read(ref _busyDepth) == 0)
                {
                    IsBusy = false;
                    BusyMessage = string.Empty;
                }
            });
        }

        private void UpdatePageBusy(bool isBusy, string message)
        {
            if (isBusy) BeginBusy(message);
            else EndBusy();
        }

        public async Task RefreshServicesAsync()
        {
            if (_serviceManager == null) return;
            BeginBusy(string.Empty);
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
                    ApplyServicesFilters();
                    ServicesLastUpdated = DateTime.Now.ToString("HH:mm:ss");
                    OnPropertyChanged(nameof(ServicesLastUpdated));
                });
            }
            finally { EndBusy(); }
        }

        public async Task StopServiceAsync(WindowsServiceItem? service)
        {
            if (service == null || _serviceManager == null) return;
            BeginBusy(string.Empty);
            try
            {
                var (success, msg) = await _serviceManager.StopServiceAsync(service);
                AddLog($"[Service] Stop {service.ServiceName}: {msg}");
                await RefreshServicesAsync();
                if (!success)
                {
                    ShowError(Loc["Service_ControlTitle"], Loc["Service_StopFailedSummary"], msg);
                }
            }
            finally { EndBusy(); }
        }

        public async Task StartServiceAsync(WindowsServiceItem? service)
        {
            if (service == null || _serviceManager == null) return;
            BeginBusy(string.Empty);
            try
            {
                var (success, msg) = await _serviceManager.StartServiceAsync(service);
                AddLog($"[Service] Start {service.ServiceName}: {msg}");
                await RefreshServicesAsync();
                if (!success)
                {
                    ShowError(Loc["Service_ControlTitle"], Loc["Service_StartFailedSummary"], msg);
                }
            }
            finally { EndBusy(); }
        }

        public async Task RefreshSecurityAsync()
        {
            if (_securityScanner == null) return;
            BeginBusy(string.Empty);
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
                    SecurityLastUpdated = DateTime.Now.ToString("HH:mm:ss");
                    OnPropertyChanged(nameof(SecurityLastUpdated));
                });
            }
            finally { EndBusy(); }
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
            BeginBusy(string.Empty);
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
                    ApplyStartupFilters();
                    StartupLastUpdated = DateTime.Now.ToString("HH:mm:ss");
                    OnPropertyChanged(nameof(StartupLastUpdated));
                });
            }
            finally { EndBusy(); }
        }

        public async Task ToggleStartupItemAsync(StartupItem? item)
        {
            if (item == null || _startupManager == null) return;
            BeginBusy(string.Empty);
            try
            {
                var (success, msg) = await _startupManager.ToggleStartupItemAsync(item);
                AddLog($"[Startup] Toggle {item.Name}: {msg}");
                await RefreshStartupAsync();
                if (!success)
                {
                    ShowError(Loc["Startup_ControlTitle"], Loc["Startup_ToggleFailedSummary"], msg);
                }
            }
            finally { EndBusy(); }
        }

        public Task RestoreSingleOptimizerAsync(IOptimizer? optimizer) =>
            optimizer == null ? Task.CompletedTask : RestoreSnapshotsAsync(optimizer: optimizer);

        public Task RestoreSnapshotAsync(SnapshotRecord? snapshot) =>
            snapshot == null ? Task.CompletedTask : RestoreSnapshotsAsync(snapshot.Id);

        public Task RestoreAllSnapshotsAsync() => RestoreSnapshotsAsync();

        public Task RecoverCrashSessionAsync() => RestoreSnapshotsAsync();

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
                RefreshDashboardState();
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
                    foreach (var s in ReadSnapshots().OrderByDescending(s => s.CreatedAt))
                    {
                        Snapshots.Add(s);
                    }
                }
                RefreshDashboardSnapshots();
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
                var snapshots = _snapshotEngine == null
                    ? Array.Empty<SnapshotRecord>()
                    : ReadSnapshots().ToArray();
                lock (_optimizerCardsLock)
                {
                    OptimizerCards.Clear();
                    foreach (var o in _boostEngine.Optimizers)
                    {
                        var card = new OptimizerCardViewModel(o);
                        card.RefreshStatus(snapshots);
                        OptimizerCards.Add(card);
                    }
                }
            });
            _ = RefreshOptimizerStatusesAsync();
        }

        public void RefreshLogs()
        {
            var snapshot = Logger.GetRecentLogs();
            RunOnUI(() =>
            {
                lock (_logsLock)
                {
                    RecentLogs.Clear();
                    foreach (var l in snapshot)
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
            if (sfd.ShowDialog() != true) return;

            try
            {
                string[] snapshot;
                lock (_logsLock)
                {
                    snapshot = RecentLogs.ToArray();
                }
                File.WriteAllLines(sfd.FileName, snapshot);
                AddLog(string.Format(Loc["Logs_ExportSuccess"], sfd.FileName));
            }
            catch (Exception ex)
            {
                string msg = string.Format(Loc["Logs_ExportFailed"], ex.Message);
                Logger.Error($"Log export failed: {ex.Message}", "MainViewModel");
                ShowError(Loc["Dialog_Error_Title"], msg, ex.Message);
            }
        }

        public void SaveSettings()
        {
            if (!TryPrepareMonitoringSettings()) return;
            ConfigurationManager.Save(Config);
            if (!App.IsSafeMode) ApplyMonitoringSettings();
            RefreshDashboardState();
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
                OnPropertyChanged(nameof(Loc));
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

        private void OnLanguageChanged() => PostToUI(() =>
        {
            UpdateStatusDisplay();
            OnPropertyChanged(nameof(Loc));
            OnPropertyChanged(nameof(FrameStatisticsDisplay));
            OnPropertyChanged(nameof(LiveFrameDisplay));
            OnPropertyChanged(nameof(CaptureStatus));
            OnPropertyChanged(nameof(CaptureComparisonText));
            OnPropertyChanged(nameof(BoostBenchmarkStatus));
            OnPropertyChanged(nameof(BoostBenchmarkResultDisplay));
            OnPropertyChanged(nameof(MonitoringText));
            OnPropertyChanged(nameof(CaptureEvidence));
            OnPropertyChanged(nameof(SessionPerformanceDisplay));
            OnPropertyChanged(nameof(GraphicsAdaptersDisplay));
            OnPropertyChanged(nameof(ScheduledTaskRows));
            OnPropertyChanged(nameof(ScheduledTaskDetails));
            RebuildBoostPresetOptions();
            RefreshOptimizerCardsLocalized();
            OnPropertyChanged(nameof(SelectedPresetItemCountText));
            OnPropertyChanged(nameof(SelectedPresetCaution));
            OnPropertyChanged(nameof(HasSelectedPresetCaution));
            RefreshDashboardSnapshots();
        });

        public async Task ShutdownAsync()
        {
            if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;

            try
            {
                await ShutdownCoreAsync(TimeSpan.FromSeconds(3));
            }
            catch (Exception ex)
            {
                Logger.Error($"Shutdown error: {ex.Message}", "MainViewModel");
            }
            finally
            {
                try { Logger.Flush(TimeSpan.FromSeconds(2)); } catch { }
            }
        }

        public void ShutdownForSessionEnd(TimeSpan timeout)
        {
            if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;

            try
            {
                Task.Run(() => ShutdownCoreAsync(TimeSpan.FromSeconds(1))).Wait(timeout);
            }
            catch (Exception ex)
            {
                Logger.Error($"Session ending shutdown error: {ex.Message}", "MainViewModel");
            }
            finally
            {
                try { Logger.Flush(TimeSpan.FromSeconds(1)); } catch { }
            }
        }

        private async Task ShutdownCoreAsync(TimeSpan captureTimeout)
        {
            try { await StopActiveCaptureForShutdownAsync(captureTimeout); }
            catch (Exception ex) { Logger.Error($"Shutdown capture stop error: {ex.Message}", "MainViewModel"); }

            try { _discoveryCts?.Cancel(); } catch { }
            try { Veloce.App.Preload.BackgroundPreloadManager.Instance.Cancel(); } catch { }
            try { PostToUI(() => _monitoringSchedule?.Stop()); } catch { }
            try { _gameDetectionEngine?.Stop(); } catch { }
            try { _hardwareEngine?.SetSamplingEnabled(false); } catch { }

            try
            {
                await RestoreExperimentPowerPlansAsync(forceShutdown: true);
            }
            catch (Exception ex)
            {
                Logger.Error($"Shutdown experiment power plan restore error: {ex.Message}", "MainViewModel");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Exchange(ref _shutdownStarted, 1);

            try { Loc.LanguageChanged -= OnLanguageChanged; } catch { }
            try { _stateMachine.StateChanged -= OnStateChanged; } catch { }
            try
            {
                if (_hardwareEngine != null)
                {
                    _hardwareEngine.TelemetryUpdated -= OnTelemetryUpdated;
                    _hardwareEngine.Dispose();
                }
            }
            catch { }
            try { _gameDetectionEngine?.Dispose(); } catch { }
            try { PostToUI(() => _monitoringSchedule?.Stop()); } catch { }
            try { _discoveryCts?.Cancel(); _discoveryCts?.Dispose(); } catch { }
            try { _optimizationGate.Dispose(); } catch { }
            try { Veloce.App.Preload.BackgroundPreloadManager.Instance.Dispose(); } catch { }
            GC.SuppressFinalize(this);
        }
    }
}

