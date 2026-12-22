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
using Veloce.GameDetection;
using Veloce.GameDetection.Discovery;
using Veloce.Management;

namespace Veloce.App.Preload;

public enum PreloadStatus { NotStarted, Scanning, Ready, Failed, Stale }

public class PreloadModuleCache<T> : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public T? Data { get => field; set { field = value; OnPropertyChanged(); } }
    public PreloadStatus Status { get => field; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsLoading)); OnPropertyChanged(nameof(IsReady)); } } = PreloadStatus.NotStarted;
    public DateTime? LastUpdated { get => field; set { field = value; OnPropertyChanged(); OnPropertyChanged(nameof(LastUpdatedDisplay)); } }
    public string? ErrorMessage { get => field; set { field = value; OnPropertyChanged(); } }
    public bool IsLoading => Status == PreloadStatus.Scanning;
    public bool IsReady => Status == PreloadStatus.Ready;
    public string LastUpdatedDisplay => LastUpdated?.ToString("HH:mm:ss") ?? "--:--:--";
    protected void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class BackgroundPreloadManager : IDisposable
{
    private static BackgroundPreloadManager? _instance;
    public static bool HasInstance => Volatile.Read(ref _instance) != null;
    public static BackgroundPreloadManager Instance => _instance ??= new BackgroundPreloadManager();

    private readonly SemaphoreSlim _concurrencyThrottler = new(3, 3);
    private CancellationTokenSource? _preloadCts;
    private bool _disposed;
    private int _completedModules;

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

    public int TotalModules => 8;
    public int CompletedModules => _completedModules;
    public bool IsPreloadActive
    {
        get
        {
            var cts = Volatile.Read(ref _preloadCts);
            if (_completedModules >= TotalModules || cts == null) return false;
            try { return !cts.IsCancellationRequested; }
            catch (ObjectDisposedException) { return false; }
        }
    }

    public async Task StartPreloadAsync(SubsystemContainer container, CancellationToken externalToken = default)
    {
        if (_disposed) return;
        var nextCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        var prev = Interlocked.Exchange(ref _preloadCts, nextCts);
        try { prev?.Cancel(); prev?.Dispose(); } catch { }
        var token = nextCts.Token;
        _completedModules = 0;
        Logger.Info("[Preload] Starting non-blocking read-only system discovery...", "PreloadManager");

        (string Name, Func<Task> Work)[] jobs =
        [
            ("Debloat", () => PreloadDebloatAsync(container.DebloatManager, token)),
            ("Services", () => PreloadServicesAsync(container.ServiceManager, token)),
            ("Startup", () => PreloadStartupAsync(container.StartupManager, token)),
            ("Security", () => PreloadSecurityAsync(container.SecurityScanner, token)),
            ("Cleaner", () => PreloadCleanerAsync(container.CleanerEngine, token)),
            ("Snapshots", () => PreloadSnapshotsAsync(container.SnapshotEngine, token)),
            ("Logs", () => PreloadLogsAsync(token)),
            ("GameDiscovery", () => PreloadGamesAsync(container.DiscoveryEngine, container.GameRepo, token))
        ];
        await Task.WhenAll(jobs.Select(j => ExecuteBoundedTaskAsync(j.Name, j.Work, token)));
        Logger.Info($"[Preload] All read-only preloading tasks finished ({_completedModules}/{TotalModules} ready).", "PreloadManager");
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
            if (!_disposed && !token.IsCancellationRequested) await taskFunc();
        }
        catch (OperationCanceledException) { Logger.Info($"[Preload] Module {moduleName} cancelled.", "PreloadManager"); }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Logger.Error($"[Preload] Module {moduleName} error: {ex.Message}", "PreloadManager"); }
        finally
        {
            if (entered) { try { _concurrencyThrottler.Release(); } catch (ObjectDisposedException) { } }
            PreloadProgressChanged?.Invoke(moduleName, Interlocked.Increment(ref _completedModules), TotalModules);
        }
    }

    private static async Task PopulateAsync<T>(PreloadModuleCache<List<T>> cache, Func<Task<List<T>>>? load)
    {
        if (load == null) return;
        cache.Status = PreloadStatus.Scanning;
        try { cache.Data = await load(); cache.LastUpdated = DateTime.Now; cache.Status = PreloadStatus.Ready; }
        catch (Exception ex) { cache.ErrorMessage = ex.Message; cache.Status = PreloadStatus.Failed; }
    }

    public Task PreloadDebloatAsync(DebloatManager? m, CancellationToken _) => PopulateAsync(DebloatCache, m == null ? null : async () => (await m.ScanPackagesAsync()).Packages.ToList());
    public Task PreloadServicesAsync(ServiceManager? m, CancellationToken _) => PopulateAsync(ServiceCache, m == null ? null : async () => (await m.GetAllServicesAsync()).ToList());
    public Task PreloadStartupAsync(StartupManager? m, CancellationToken _) => PopulateAsync(StartupCache, m == null ? null : async () => (await m.GetStartupItemsAsync()).ToList());
    public Task PreloadSecurityAsync(SecurityScanner? m, CancellationToken _) => PopulateAsync(SecurityCache, m == null ? null : async () => (await m.ScanModulesAsync()).ToList());
    public Task PreloadCleanerAsync(CleanerEngine? m, CancellationToken _) => PopulateAsync(CleanerCache, m == null ? null : async () => (await m.ScanAllAsync()).ToList());
    public Task PreloadSnapshotsAsync(SnapshotEngine? e, CancellationToken _) => PopulateAsync(SnapshotCache, e == null ? null : () => Task.FromResult(e.GetAllSnapshots().ToList()));
    public Task PreloadLogsAsync(CancellationToken _) => PopulateAsync(LogCache, () => Task.FromResult(Logger.GetRecentLogs().Select(l => l.ToString()).ToList()));

    public async Task PreloadGamesAsync(GameDiscoveryEngine? discovery, GameProfileRepository? repo, CancellationToken token)
    {
        if (repo == null) return;
        GameDiscoveryCache.Status = PreloadStatus.Scanning;
        try
        {
            GameDiscoveryCache.Data = repo.GetAllProfiles().ToList();
            GameDiscoveryCache.LastUpdated = DateTime.Now;
            if (discovery != null && !token.IsCancellationRequested)
            {
                using var quickCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                quickCts.CancelAfter(TimeSpan.FromSeconds(3));
                try { discovery.MergeDiscoveredIntoRepository(await discovery.DiscoverAllGamesAsync(null, quickCts.Token), repo); }
                catch (OperationCanceledException) { }
            }
            GameDiscoveryCache.Data = repo.GetAllProfiles().ToList();
            GameDiscoveryCache.LastUpdated = DateTime.Now;
            GameDiscoveryCache.Status = PreloadStatus.Ready;
        }
        catch (Exception ex) { GameDiscoveryCache.ErrorMessage = ex.Message; GameDiscoveryCache.Status = PreloadStatus.Failed; }
    }

    public void Cancel() { try { _preloadCts?.Cancel(); } catch { } }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.CompareExchange(ref _instance, null, this);
        var cts = Interlocked.Exchange(ref _preloadCts, null);
        try { cts?.Cancel(); cts?.Dispose(); } catch { }
        _concurrencyThrottler.Dispose();
    }
}
