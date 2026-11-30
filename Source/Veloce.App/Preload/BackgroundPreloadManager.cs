using Veloce.GameDetection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Cleaner;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.GameDetection.Discovery;
using Veloce.Management;

namespace Veloce.App.Preload
{
    public enum PreloadStatus
    {
        NotStarted,
        Scanning,
        Ready,
        Failed,
        Stale
    }

    public class PreloadModuleCache<T> : INotifyPropertyChanged
    {
        private T? _data;
        private PreloadStatus _status = PreloadStatus.NotStarted;
        private DateTime? _lastUpdated;
        private string? _errorMessage;

        public event PropertyChangedEventHandler? PropertyChanged;

        public T? Data
        {
            get => _data;
            set
            {
                _data = value;
                OnPropertyChanged();
            }
        }

        public PreloadStatus Status
        {
            get => _status;
            set
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsLoading));
                OnPropertyChanged(nameof(IsReady));
            }
        }

        public DateTime? LastUpdated
        {
            get => _lastUpdated;
            set
            {
                _lastUpdated = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LastUpdatedDisplay));
            }
        }

        public string? ErrorMessage
        {
            get => _errorMessage;
            set
            {
                _errorMessage = value;
                OnPropertyChanged();
            }
        }

        public bool IsLoading => Status == PreloadStatus.Scanning;
        public bool IsReady => Status == PreloadStatus.Ready;
        public string LastUpdatedDisplay => LastUpdated.HasValue ? LastUpdated.Value.ToString("HH:mm:ss") : "--:--:--";

        protected void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    public class BackgroundPreloadManager : IDisposable
    {
        private static BackgroundPreloadManager? _instance;
        public static BackgroundPreloadManager Instance => _instance ??= new BackgroundPreloadManager();

        private readonly SemaphoreSlim _concurrencyThrottler = new(3, 3);
        private CancellationTokenSource? _preloadCts;
        private bool _disposed;

        public PreloadModuleCache<List<AppxPackageItem>> DebloatCache { get; } = new();
        public PreloadModuleCache<List<WindowsServiceItem>> ServiceCache { get; } = new();
        public PreloadModuleCache<List<StartupItem>> StartupCache { get; } = new();
        public PreloadModuleCache<List<DetectedSecurityModule>> SecurityCache { get; } = new();
        public PreloadModuleCache<List<CleanerCategoryResult>> CleanerCache { get; } = new();
        public PreloadModuleCache<List<SnapshotRecord>> SnapshotCache { get; } = new();
        public PreloadModuleCache<List<string>> LogCache { get; } = new();
        public PreloadModuleCache<List<GameProfile>> GameDiscoveryCache { get; } = new();

        public event Action<string, int, int>? PreloadProgressChanged;
        public event Action? PreloadCompleted;

        private int _totalModules = 8;
        private int _completedModules = 0;

        public int TotalModules => _totalModules;
        public int CompletedModules => _completedModules;
        public bool IsPreloadActive => _completedModules < _totalModules && _preloadCts != null && !_preloadCts.IsCancellationRequested;

        public async Task StartPreloadAsync(SubsystemContainer container, CancellationToken externalToken = default)
        {
            _preloadCts?.Cancel();
            _preloadCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = _preloadCts.Token;

            _completedModules = 0;
            Logger.Info("[Preload] Starting non-blocking read-only system discovery...", "PreloadManager");

            var tasks = new List<Task>
            {
                ExecuteBoundedTaskAsync("Debloat", () => PreloadDebloatAsync(container.DebloatManager, token), token),
                ExecuteBoundedTaskAsync("Services", () => PreloadServicesAsync(container.ServiceManager, token), token),
                ExecuteBoundedTaskAsync("Startup", () => PreloadStartupAsync(container.StartupManager, token), token),
                ExecuteBoundedTaskAsync("Security", () => PreloadSecurityAsync(container.SecurityScanner, token), token),
                ExecuteBoundedTaskAsync("Cleaner", () => PreloadCleanerAsync(container.CleanerEngine, token), token),
                ExecuteBoundedTaskAsync("Snapshots", () => PreloadSnapshotsAsync(container.SnapshotEngine, token), token),
                ExecuteBoundedTaskAsync("Logs", () => PreloadLogsAsync(token), token),
                ExecuteBoundedTaskAsync("GameDiscovery", () => PreloadGamesAsync(container.DiscoveryEngine, container.GameRepo, token), token)
            };

            await Task.WhenAll(tasks);

            Logger.Info($"[Preload] All read-only preloading tasks finished ({_completedModules}/{_totalModules} ready).", "PreloadManager");
            PreloadCompleted?.Invoke();
        }

        private async Task ExecuteBoundedTaskAsync(string moduleName, Func<Task> taskFunc, CancellationToken token)
        {
            bool entered = false;
            try
            {
                await _concurrencyThrottler.WaitAsync(token);
                entered = true;
                if (token.IsCancellationRequested) return;

                await taskFunc();
            }
            catch (OperationCanceledException)
            {
                Logger.Info($"[Preload] Module {moduleName} cancelled.", "PreloadManager");
            }
            catch (Exception ex)
            {
                Logger.Error($"[Preload] Module {moduleName} error: {ex.Message}", "PreloadManager");
            }
            finally
            {
                if (entered) _concurrencyThrottler.Release();
                Interlocked.Increment(ref _completedModules);
                PreloadProgressChanged?.Invoke(moduleName, _completedModules, _totalModules);
            }
        }

        public async Task PreloadDebloatAsync(DebloatManager? debloatManager, CancellationToken token)
        {
            if (debloatManager == null) return;
            DebloatCache.Status = PreloadStatus.Scanning;
            try
            {
                var results = await debloatManager.ScanPackagesAsync();
                DebloatCache.Data = results.Packages.ToList();
                DebloatCache.LastUpdated = DateTime.Now;
                DebloatCache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                DebloatCache.ErrorMessage = ex.Message;
                DebloatCache.Status = PreloadStatus.Failed;
            }
        }

        public async Task PreloadServicesAsync(ServiceManager? serviceManager, CancellationToken token)
        {
            if (serviceManager == null) return;
            ServiceCache.Status = PreloadStatus.Scanning;
            try
            {
                var services = await serviceManager.GetAllServicesAsync();
                ServiceCache.Data = services.ToList();
                ServiceCache.LastUpdated = DateTime.Now;
                ServiceCache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                ServiceCache.ErrorMessage = ex.Message;
                ServiceCache.Status = PreloadStatus.Failed;
            }
        }

        public async Task PreloadStartupAsync(StartupManager? startupManager, CancellationToken token)
        {
            if (startupManager == null) return;
            StartupCache.Status = PreloadStatus.Scanning;
            try
            {
                var items = await startupManager.GetStartupItemsAsync();
                StartupCache.Data = items.ToList();
                StartupCache.LastUpdated = DateTime.Now;
                StartupCache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                StartupCache.ErrorMessage = ex.Message;
                StartupCache.Status = PreloadStatus.Failed;
            }
        }

        public async Task PreloadSecurityAsync(SecurityScanner? securityScanner, CancellationToken token)
        {
            if (securityScanner == null) return;
            SecurityCache.Status = PreloadStatus.Scanning;
            try
            {
                var mods = await securityScanner.ScanModulesAsync();
                SecurityCache.Data = mods.ToList();
                SecurityCache.LastUpdated = DateTime.Now;
                SecurityCache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                SecurityCache.ErrorMessage = ex.Message;
                SecurityCache.Status = PreloadStatus.Failed;
            }
        }

        public async Task PreloadCleanerAsync(CleanerEngine? cleanerEngine, CancellationToken token)
        {
            if (cleanerEngine == null) return;
            CleanerCache.Status = PreloadStatus.Scanning;
            try
            {
                var results = await cleanerEngine.ScanAllAsync();
                CleanerCache.Data = results.ToList();
                CleanerCache.LastUpdated = DateTime.Now;
                CleanerCache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                CleanerCache.ErrorMessage = ex.Message;
                CleanerCache.Status = PreloadStatus.Failed;
            }
        }

        public Task PreloadSnapshotsAsync(SnapshotEngine? snapshotEngine, CancellationToken token)
        {
            if (snapshotEngine == null) return Task.CompletedTask;
            SnapshotCache.Status = PreloadStatus.Scanning;
            try
            {
                var snaps = snapshotEngine.GetAllSnapshots();
                SnapshotCache.Data = snaps.ToList();
                SnapshotCache.LastUpdated = DateTime.Now;
                SnapshotCache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                SnapshotCache.ErrorMessage = ex.Message;
                SnapshotCache.Status = PreloadStatus.Failed;
            }
            return Task.CompletedTask;
        }

        public Task PreloadLogsAsync(CancellationToken token)
        {
            LogCache.Status = PreloadStatus.Scanning;
            try
            {
                var logs = Logger.RecentLogs.Select(l => l.ToString()).ToList();
                LogCache.Data = logs.ToList();
                LogCache.LastUpdated = DateTime.Now;
                LogCache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                LogCache.ErrorMessage = ex.Message;
                LogCache.Status = PreloadStatus.Failed;
            }
            return Task.CompletedTask;
        }

        public async Task PreloadGamesAsync(GameDiscoveryEngine? discoveryEngine, GameProfileRepository? repo, CancellationToken token)
        {
            if (repo == null) return;
            GameDiscoveryCache.Status = PreloadStatus.Scanning;
            try
            {
                // Instant load from repo first
                var initial = repo.GetAllProfiles().ToList();
                GameDiscoveryCache.Data = initial;
                GameDiscoveryCache.LastUpdated = DateTime.Now;

                if (discoveryEngine != null && !token.IsCancellationRequested)
                {
                    using var quickCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    quickCts.CancelAfter(TimeSpan.FromSeconds(3));
                    try
                    {
                        var discovered = await discoveryEngine.DiscoverAllGamesAsync(null, quickCts.Token);
                        foreach (var g in discovered)
                        {
                            repo.AddOrUpdateProfile(g);
                        }
                    }
                    catch (OperationCanceledException) { }
                }

                var all = repo.GetAllProfiles().ToList();
                GameDiscoveryCache.Data = all;
                GameDiscoveryCache.LastUpdated = DateTime.Now;
                GameDiscoveryCache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                GameDiscoveryCache.ErrorMessage = ex.Message;
                GameDiscoveryCache.Status = PreloadStatus.Ready;
            }
        }

        public void Cancel()
        {
            _preloadCts?.Cancel();
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _preloadCts?.Cancel();
                _preloadCts?.Dispose();
                _concurrencyThrottler.Dispose();
            }
        }
    }
}
