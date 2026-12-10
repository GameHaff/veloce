using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Cleaner;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Optimization.Optimizers;

namespace Veloce.Management
{
    /// <summary>Disk free-space snapshot used by the storage check (injectable for tests).</summary>
    public readonly record struct DiskFreeInfo(double FreeGb, double TotalGb, double FreePercent, string DriveName);

    /// <summary>Gaming-setting snapshot used by the gaming check (injectable for tests).
    /// Core parking is detection only: the engine never changes it.</summary>
    public sealed class GamingOptimizationState
    {
        public bool IsPowerPlanOptimal { get; init; }
        public string PowerPlanName { get; init; } = "";
        public bool IsGameModeOn { get; init; }
        public bool IsHagsSupported { get; init; }
        public bool IsHagsEnabled { get; init; }
        public bool CoreParkingKnown { get; init; }
        public double CoreParkingMinCoresPercent { get; init; }
        public bool IsCoreParkingOptimal => !CoreParkingKnown || CoreParkingMinCoresPercent >= 100;
    }

    /// <summary>
    /// Runs the five independent diagnostic checks in parallel, isolating each
    /// check's failure so one broken module never aborts the whole report.
    /// This engine only reads state; it never changes registry, services or
    /// power settings itself. Fixes are executed by the ViewModel through the
    /// existing Cleaner / SecurityScanner / scoped BoostEngine paths.
    /// </summary>
    public sealed class SystemDiagnosticsEngine
    {
        public const double DiskFreeWarningPercent = 15;
        public const double DiskFreeWarningGb = 20;
        public const double DiskFreeCriticalPercent = 5;
        public const double DiskFreeCriticalGb = 5;
        public const long TempFilesThresholdBytes = 1024L * 1024L * 1024L;
        public const int StartupItemWarningThreshold = 10;

        public const string CheckSecurity = "Security";
        public const string CheckStorage = "Storage";
        public const string CheckTempFiles = "TempFiles";
        public const string CheckStartup = "Startup";
        public const string CheckGaming = "GamingOptimization";

        private static readonly string[] CheckIds = { CheckSecurity, CheckStorage, CheckTempFiles, CheckStartup, CheckGaming };

        private readonly Func<CancellationToken, Task<List<DetectedSecurityModule>>> _securityScan;
        private readonly Func<CancellationToken, Task<List<CleanerCategoryResult>>> _cleanerScan;
        private readonly Func<CancellationToken, Task<List<StartupItem>>> _startupGet;
        private readonly Func<CancellationToken, Task<DiskFreeInfo>> _diskGet;
        private readonly Func<CancellationToken, Task<GamingOptimizationState>> _gamingGet;

        private int _scanning;
        private Task<DiagnosticReport>? _currentTask;

        public event EventHandler<DiagnosticProgressEventArgs>? CheckCompleted;

        public bool IsScanning => Volatile.Read(ref _scanning) != 0;

        public SystemDiagnosticsEngine()
            : this(null, null, null, null, null)
        {
        }

        internal SystemDiagnosticsEngine(
            Func<CancellationToken, Task<List<DetectedSecurityModule>>>? securityScan,
            Func<CancellationToken, Task<List<CleanerCategoryResult>>>? cleanerScan,
            Func<CancellationToken, Task<List<StartupItem>>>? startupGet,
            Func<CancellationToken, Task<DiskFreeInfo>>? diskGet,
            Func<CancellationToken, Task<GamingOptimizationState>>? gamingGet)
        {
            var securityScanner = new SecurityScanner();
            var cleanerEngine = new CleanerEngine();
            var startupManager = new StartupManager();
            _securityScan = securityScan ?? (_ => securityScanner.ScanModulesAsync());
            _cleanerScan = cleanerScan ?? (_ => cleanerEngine.ScanAllAsync());
            _startupGet = startupGet ?? (_ => startupManager.GetStartupItemsAsync());
            _diskGet = diskGet ?? (_ => Task.FromResult(ReadSystemDriveFreeSpace()));
            _gamingGet = gamingGet ?? (_ => QueryGamingStateAsync());
        }

        /// <summary>
        /// Runs all checks in parallel. A second call while a scan is running
        /// returns the in-flight task instead of starting a duplicate scan.
        /// Cancellation is a normal stop: the report is returned with
        /// <see cref="DiagnosticReport.IsCancelled"/> set and no check error.
        /// </summary>
        public Task<DiagnosticReport> RunAllAsync(CancellationToken ct = default)
        {
            if (Interlocked.CompareExchange(ref _scanning, 1, 0) == 1 && _currentTask != null)
                return _currentTask;

            var task = RunAllCoreAsync(ct);
            _currentTask = task;
            _ = task.ContinueWith(_ => Interlocked.Exchange(ref _scanning, 0), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }

        private async Task<DiagnosticReport> RunAllCoreAsync(CancellationToken ct)
        {
            var issues = new List<DiagnosticIssue>();
            var errors = new List<DiagnosticCheckError>();
            var completed = 0;
            var lockObj = new object();

            async Task RunCheckAsync(string checkId, Func<CancellationToken, Task<List<DiagnosticIssue>>> check)
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var found = await check(ct).ConfigureAwait(false);
                    lock (lockObj) issues.AddRange(found);
                }
                catch (OperationCanceledException)
                {
                    // Normal stop, not an error: recorded on the report, not in CheckErrors.
                }
                catch (Exception ex)
                {
                    Logger.Error($"Diagnostics check {checkId} failed: {ex.Message}", "Diagnostics");
                    lock (lockObj) errors.Add(new DiagnosticCheckError { CheckId = checkId, Message = ex.Message });
                }
                finally
                {
                    int done = Interlocked.Increment(ref completed);
                    CheckCompleted?.Invoke(this, new DiagnosticProgressEventArgs
                    {
                        CheckId = checkId,
                        CompletedChecks = done,
                        TotalChecks = CheckIds.Length
                    });
                }
            }

            await Task.WhenAll(
                RunCheckAsync(CheckSecurity, CheckSecurityAsync),
                RunCheckAsync(CheckStorage, CheckStorageAsync),
                RunCheckAsync(CheckTempFiles, CheckTempFilesAsync),
                RunCheckAsync(CheckStartup, CheckStartupAsync),
                RunCheckAsync(CheckGaming, CheckGamingAsync)).ConfigureAwait(false);

            bool cancelled = ct.IsCancellationRequested;
            var sorted = issues
                .OrderBy(i => i.Severity switch
                {
                    DiagnosticSeverity.ActionRecommended => 0,
                    DiagnosticSeverity.Warning => 1,
                    _ => 2
                })
                .ThenBy(i => i.Category)
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .ToList();

            return new DiagnosticReport
            {
                CheckedAt = DateTimeOffset.Now,
                Issues = sorted,
                CheckErrors = errors,
                IsCancelled = cancelled,
                HasScanned = true
            };
        }

        private async Task<List<DiagnosticIssue>> CheckSecurityAsync(CancellationToken ct)
        {
            var modules = await _securityScan(ct).ConfigureAwait(false);
            var running = modules.Where(m => m.IsRunning).ToList();
            if (running.Count == 0)
                return new List<DiagnosticIssue> { OkIssue("Diag_Ok_Security", DiagnosticCategory.Security, "Diag_Ok_Security_Cause") };

            return running.Select(m => new DiagnosticIssue
            {
                Id = "Security_" + m.Name,
                Category = DiagnosticCategory.Security,
                Severity = DiagnosticSeverity.ActionRecommended,
                TitleKey = "Diag_Sec_Title",
                CauseKey = "Diag_Sec_Cause",
                ImpactKey = "Diag_Sec_Impact",
                FormatArgs = new object?[] { m.Name },
                FixActionId = "RunOfficialUninstaller",
                CanAutoFix = true,
                IsSafeForBatchFix = false,
                TargetView = "Security",
                FixTargetIds = new[] { m.Name }
            }).ToList();
        }

        private async Task<List<DiagnosticIssue>> CheckStorageAsync(CancellationToken ct)
        {
            var disk = await _diskGet(ct).ConfigureAwait(false);
            if (disk.TotalGb <= 0)
                return new List<DiagnosticIssue> { OkIssue("Diag_Ok_Storage", DiagnosticCategory.Storage, "Diag_Ok_Storage_Cause") };

            bool critical = disk.FreePercent < DiskFreeCriticalPercent || disk.FreeGb < DiskFreeCriticalGb;
            bool warning = disk.FreePercent < DiskFreeWarningPercent || disk.FreeGb < DiskFreeWarningGb;
            if (!warning)
                return new List<DiagnosticIssue> { OkIssue("Diag_Ok_Storage", DiagnosticCategory.Storage, "Diag_Ok_Storage_Cause") };

            return new List<DiagnosticIssue>
            {
                new DiagnosticIssue
                {
                    Id = "Storage_LowFreeSpace",
                    Category = DiagnosticCategory.Storage,
                    Severity = critical ? DiagnosticSeverity.ActionRecommended : DiagnosticSeverity.Warning,
                    TitleKey = "Diag_Disk_Title",
                    CauseKey = "Diag_Disk_Cause",
                    ImpactKey = "Diag_Disk_Impact",
                    FormatArgs = new object?[] { Math.Round(disk.FreeGb, 1), Math.Round(disk.FreePercent, 1) },
                    FixActionId = "OpenCleaner",
                    CanAutoFix = false,
                    IsSafeForBatchFix = false,
                    TargetView = "Cleaner"
                }
            };
        }

        private async Task<List<DiagnosticIssue>> CheckTempFilesAsync(CancellationToken ct)
        {
            var results = await _cleanerScan(ct).ConfigureAwait(false);
            // Only the default safe selection counts: modules that require an
            // explicit selection (Recycle Bin) and default-unselected modules
            // (shader cache) are excluded, per the plan.
            var safe = results.Where(r => !r.RequiresExplicitSelection && r.IsSelected).ToList();
            long totalBytes = safe.Sum(r => r.BytesTotal);
            if (totalBytes < TempFilesThresholdBytes)
                return new List<DiagnosticIssue> { OkIssue("Diag_Ok_TempFiles", DiagnosticCategory.TempFiles, "Diag_Ok_TempFiles_Cause") };

            return new List<DiagnosticIssue>
            {
                new DiagnosticIssue
                {
                    Id = "TempFiles_Accumulated",
                    Category = DiagnosticCategory.TempFiles,
                    Severity = DiagnosticSeverity.Warning,
                    TitleKey = "Diag_Temp_Title",
                    CauseKey = "Diag_Temp_Cause",
                    ImpactKey = "Diag_Temp_Impact",
                    FormatArgs = new object?[] { FormatBytes(totalBytes) },
                    FixActionId = "CleanTempFiles",
                    CanAutoFix = true,
                    IsSafeForBatchFix = true,
                    TargetView = "Cleaner",
                    FixTargetIds = safe.Select(r => r.CategoryName).ToArray()
                }
            };
        }

        private async Task<List<DiagnosticIssue>> CheckStartupAsync(CancellationToken ct)
        {
            var items = await _startupGet(ct).ConfigureAwait(false);
            int enabledCount = items.Count(i => i.IsEnabled);
            if (enabledCount <= StartupItemWarningThreshold)
                return new List<DiagnosticIssue> { OkIssue("Diag_Ok_Startup", DiagnosticCategory.Startup, "Diag_Ok_Startup_Cause") };

            return new List<DiagnosticIssue>
            {
                new DiagnosticIssue
                {
                    Id = "Startup_TooMany",
                    Category = DiagnosticCategory.Startup,
                    Severity = DiagnosticSeverity.Warning,
                    TitleKey = "Diag_Startup_Title",
                    CauseKey = "Diag_Startup_Cause",
                    ImpactKey = "Diag_Startup_Impact",
                    FormatArgs = new object?[] { enabledCount, StartupItemWarningThreshold },
                    FixActionId = "OpenStartup",
                    CanAutoFix = false,
                    IsSafeForBatchFix = false,
                    TargetView = "Startup"
                }
            };
        }

        private async Task<List<DiagnosticIssue>> CheckGamingAsync(CancellationToken ct)
        {
            var state = await _gamingGet(ct).ConfigureAwait(false);
            var found = new List<DiagnosticIssue>();

            if (!state.IsPowerPlanOptimal)
            {
                found.Add(new DiagnosticIssue
                {
                    Id = "Gaming_PowerPlan",
                    Category = DiagnosticCategory.GamingOptimization,
                    Severity = DiagnosticSeverity.Warning,
                    TitleKey = "Diag_Power_Title",
                    CauseKey = "Diag_Power_Cause",
                    ImpactKey = "Diag_Power_Impact",
                    FormatArgs = new object?[] { state.PowerPlanName },
                    FixActionId = "ApplySafeGamingPreset",
                    CanAutoFix = true,
                    IsSafeForBatchFix = true,
                    TargetView = "Optimizer",
                    FixTargetIds = BoostPresets.Get(BoostPresetId.SafeGamingRecommended).OptimizerIds
                });
            }

            if (!state.IsGameModeOn)
            {
                found.Add(new DiagnosticIssue
                {
                    Id = "Gaming_GameMode",
                    Category = DiagnosticCategory.GamingOptimization,
                    Severity = DiagnosticSeverity.Warning,
                    TitleKey = "Diag_GameMode_Title",
                    CauseKey = "Diag_GameMode_Cause",
                    ImpactKey = "Diag_GameMode_Impact",
                    FormatArgs = Array.Empty<object?>(),
                    FixActionId = "ApplySafeGamingPreset",
                    CanAutoFix = true,
                    IsSafeForBatchFix = true,
                    TargetView = "Optimizer",
                    FixTargetIds = BoostPresets.Get(BoostPresetId.SafeGamingRecommended).OptimizerIds
                });
            }

            if (state.IsHagsSupported && !state.IsHagsEnabled)
            {
                found.Add(new DiagnosticIssue
                {
                    Id = "Gaming_Hags",
                    Category = DiagnosticCategory.GamingOptimization,
                    Severity = DiagnosticSeverity.Warning,
                    TitleKey = "Diag_Hags_Title",
                    CauseKey = "Diag_Hags_Cause",
                    ImpactKey = "Diag_Hags_Impact",
                    FormatArgs = Array.Empty<object?>(),
                    // HAGS needs a manual change + reboot; no safe automatic fix exists.
                    FixActionId = null,
                    CanAutoFix = false,
                    IsSafeForBatchFix = false,
                    TargetView = "Optimizer"
                });
            }

            // Core parking: detection only. Never a fix target (Q7): the
            // optimizer bypasses the PowerBroker, so it stays out of the
            // preset and out of batch fixing entirely.
            if (!state.IsCoreParkingOptimal)
            {
                found.Add(new DiagnosticIssue
                {
                    Id = "Gaming_CoreParking",
                    Category = DiagnosticCategory.GamingOptimization,
                    Severity = DiagnosticSeverity.Warning,
                    TitleKey = "Diag_CoreParking_Title",
                    CauseKey = "Diag_CoreParking_Cause",
                    ImpactKey = "Diag_CoreParking_Impact",
                    FormatArgs = new object?[] { state.CoreParkingMinCoresPercent },
                    FixActionId = null,
                    CanAutoFix = false,
                    IsSafeForBatchFix = false,
                    TargetView = "Optimizer"
                });
            }

            if (found.Count == 0)
                found.Add(OkIssue("Diag_Ok_Gaming", DiagnosticCategory.GamingOptimization, "Diag_Ok_Gaming_Cause"));
            return found;
        }

        private static DiagnosticIssue OkIssue(string id, DiagnosticCategory category, string causeKey) => new()
        {
            Id = id,
            Category = category,
            Severity = DiagnosticSeverity.Ok,
            TitleKey = "Diag_Ok_Title",
            CauseKey = causeKey,
            ImpactKey = "Diag_Ok_Impact",
            CanAutoFix = false,
            IsSafeForBatchFix = false
        };

        internal static DiskFreeInfo ReadSystemDriveFreeSpace()
        {
            try
            {
                string? root = Path.GetPathRoot(Environment.SystemDirectory);
                if (string.IsNullOrEmpty(root)) root = "C:\\";
                var drive = new DriveInfo(root);
                if (!drive.IsReady || drive.TotalSize <= 0)
                    return new DiskFreeInfo(0, 0, 0, root);
                double freeGb = drive.AvailableFreeSpace / 1e9;
                double totalGb = drive.TotalSize / 1e9;
                double freePercent = 100.0 * drive.AvailableFreeSpace / drive.TotalSize;
                return new DiskFreeInfo(freeGb, totalGb, freePercent, root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new DiskFreeInfo(0, 0, 0, string.Empty);
            }
        }

        private static async Task<GamingOptimizationState> QueryGamingStateAsync()
        {
            string powerPlanName = "";
            bool powerOptimal = true;
            try
            {
                var powerPlan = new PowerPlanOptimizer();
                powerPlanName = await powerPlan.QueryCurrentValueAsync().ConfigureAwait(false);
                powerOptimal = powerPlanName.Contains("High", StringComparison.OrdinalIgnoreCase)
                    || powerPlanName.Contains("Ultimate", StringComparison.OrdinalIgnoreCase)
                    || powerPlanName.Contains("고성능", StringComparison.OrdinalIgnoreCase)
                    || powerPlanName.Contains("최고", StringComparison.OrdinalIgnoreCase);
            }
            catch { powerOptimal = true; }

            bool gameModeOn = true;
            try
            {
                var gameMode = new GameModeOptimizer();
                string value = await gameMode.QueryCurrentValueAsync().ConfigureAwait(false);
                gameModeOn = value.Contains("ON", StringComparison.OrdinalIgnoreCase);
            }
            catch { gameModeOn = true; }

            bool hagsSupported = false;
            bool hagsEnabled = false;
            try
            {
                var hags = new HagsOptimizer();
                hagsSupported = hags.IsSupported();
                if (hagsSupported)
                {
                    string value = await hags.QueryCurrentValueAsync().ConfigureAwait(false);
                    hagsEnabled = value.Contains("Enabled", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { hagsSupported = false; }

            bool coreParkingKnown = false;
            double coreParkingPercent = 0;
            try
            {
                var coreParking = new CoreParkingOptimizer();
                string value = await coreParking.QueryCurrentValueAsync().ConfigureAwait(false);
                // "Min Cores: 100%" — anything else means parking is active.
                const string prefix = "Min Cores:";
                int at = value.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    string rest = value[(at + prefix.Length)..].Trim().TrimEnd('%');
                    if (double.TryParse(rest, out double parsed))
                    {
                        coreParkingKnown = true;
                        coreParkingPercent = parsed;
                    }
                }
            }
            catch { coreParkingKnown = false; }

            return new GamingOptimizationState
            {
                IsPowerPlanOptimal = powerOptimal,
                PowerPlanName = powerPlanName,
                IsGameModeOn = gameModeOn,
                IsHagsSupported = hagsSupported,
                IsHagsEnabled = hagsEnabled,
                CoreParkingKnown = coreParkingKnown,
                CoreParkingMinCoresPercent = coreParkingPercent
            };
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024L * 1024L) return $"{bytes / 1024.0:0.0} KB";
            if (bytes < 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
        }
    }
}
