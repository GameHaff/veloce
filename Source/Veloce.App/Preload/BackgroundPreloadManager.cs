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
            if (_disposed) return;

            var nextCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var previousCts = Interlocked.Exchange(ref _preloadCts, nextCts);
            try { previousCts?.Cancel(); } catch { }
            try { previousCts?.Dispose(); } catch { }
            var token = nextCts.Token;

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
            if (_disposed || token.IsCancellationRequested) return;
            bool entered = false;
            try
            {
                await _concurrencyThrottler.WaitAsync(token);
                entered = true;
                if (_disposed || token.IsCancellationRequested) return;

                await taskFunc();
            }
            catch (OperationCanceledException)
            {
                Logger.Info($"[Preload] Module {moduleName} cancelled.", "PreloadManager");
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                Logger.Error($"[Preload] Module {moduleName} error: {ex.Message}", "PreloadManager");
            }
            finally
            {
                if (entered)
                {
                    try { _concurrencyThrottler.Release(); } catch (ObjectDisposedException) { }
                }
                Interlocked.Increment(ref _completedModules);
                PreloadProgressChanged?.Invoke(moduleName, _completedModules, _totalModules);
            }
        }

        private static async Task PopulateAsync<T>(PreloadModuleCache<List<T>> cache, Func<Task<List<T>>>? load)
        {
            if (load == null) return;
            cache.Status = PreloadStatus.Scanning;
            try
            {
                cache.Data = await load();
                cache.LastUpdated = DateTime.Now;
                cache.Status = PreloadStatus.Ready;
            }
            catch (Exception ex)
            {
                cache.ErrorMessage = ex.Message;
                cache.Status = PreloadStatus.Failed;
            }
        }

        public Task PreloadDebloatAsync(DebloatManager? debloatManager, CancellationToken token) =>
            PopulateAsync(DebloatCache, debloatManager == null ? null :
                async () => (await debloatManager.ScanPackagesAsync()).Packages.ToList());

        public Task PreloadServicesAsync(ServiceManager? serviceManager, CancellationToken token) =>
            PopulateAsync(ServiceCache, serviceManager == null ? null :
                async () => (await serviceManager.GetAllServicesAsync()).ToList());

        public Task PreloadStartupAsync(StartupManager? startupManager, CancellationToken token) =>
            PopulateAsync(StartupCache, startupManager == null ? null :
                async () => (await startupManager.GetStartupItemsAsync()).ToList());

        public Task PreloadSecurityAsync(SecurityScanner? securityScanner, CancellationToken token) =>
            PopulateAsync(SecurityCache, securityScanner == null ? null :
                async () => (await securityScanner.ScanModulesAsync()).ToList());

        public Task PreloadCleanerAsync(CleanerEngine? cleanerEngine, CancellationToken token) =>
            PopulateAsync(CleanerCache, cleanerEngine == null ? null :
                async () => (await cleanerEngine.ScanAllAsync()).ToList());

        public Task PreloadSnapshotsAsync(SnapshotEngine? snapshotEngine, CancellationToken token) =>
            PopulateAsync(SnapshotCache, snapshotEngine == null ? null :
                () => Task.FromResult(snapshotEngine.GetAllSnapshots().ToList()));

        public Task PreloadLogsAsync(CancellationToken token) =>
            PopulateAsync(LogCache, () => Task.FromResult(Logger.GetRecentLogs().Select(log => log.ToString()).ToList()));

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
                        discoveryEngine.MergeDiscoveredIntoRepository(discovered, repo);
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
                GameDiscoveryCache.Status = PreloadStatus.Failed;
            }
        }

        public void Cancel()
        {
            try { _preloadCts?.Cancel(); } catch { }
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                var cts = Interlocked.Exchange(ref _preloadCts, null);
                try { cts?.Cancel(); } catch { }
                try { cts?.Dispose(); } catch { }
                _concurrencyThrottler.Dispose();
            }
        }
    }
}
