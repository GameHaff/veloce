using System;
using System.IO;
using System.Threading.Tasks;
using Veloce.Cleaner;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.GameDetection;
using Veloce.GameDetection.Discovery;
using Veloce.Hardware;
using Veloce.Management;
using Veloce.Optimization;

namespace Veloce.App;

public enum InitializationStage { Configuration, Localization, HardwareEngine, GameRepository, SnapshotEngine, CrashRecovery, BoostEngine, GameDetection, GameDiscovery, Cleaner, Management, Completed }

public class InitializationProgress
{
    public InitializationStage Stage { get; set; }
    public string Message { get; set; } = string.Empty;
    public bool IsSuccessful { get; set; } = true;
}

public class SubsystemContainer
{
    public HardwareMonitorEngine HardwareEngine { get; set; } = null!;
    public GameProfileRepository GameRepo { get; set; } = null!;
    public GameDetectionEngine GameDetectionEngine { get; set; } = null!;
    public GameDiscoveryEngine DiscoveryEngine { get; set; } = null!;
    public SnapshotEngine SnapshotEngine { get; set; } = null!;
    public CrashRecoveryEngine RecoveryEngine { get; set; } = null!;
    public BoostEngine BoostEngine { get; set; } = null!;
    public CleanerEngine CleanerEngine { get; set; } = null!;
    public DebloatManager DebloatManager { get; set; } = null!;
    public ServiceManager ServiceManager { get; set; } = null!;
    public SecurityScanner SecurityScanner { get; set; } = null!;
    public StartupManager StartupManager { get; set; } = null!;
}

public static class BackgroundInitializationManager
{
    public static Task<SubsystemContainer> InitializeSubsystemsAsync(IProgress<InitializationProgress>? progress = null)
    {
        var c = new SubsystemContainer();
        TryInitialize("1. Configuration", InitializationStage.Configuration, "Loading configuration", progress, () => ConfigurationManager.Current);
        TryInitialize("2. Localization", InitializationStage.Localization, "Loading localization", progress, () => LocalizationManager.Instance);
        c.HardwareEngine = TryInitialize("3. Hardware Engine", InitializationStage.HardwareEngine, "Initializing hardware monitor", progress, () => new HardwareMonitorEngine())!;
        c.GameRepo = TryInitialize("4. Game Repository", InitializationStage.GameRepository, "Loading game repository", progress, () => new GameProfileRepository())!;
        c.SnapshotEngine = TryInitialize("5. Snapshot Engine", InitializationStage.SnapshotEngine, "Loading snapshot engine", progress, () => new SnapshotEngine())!;
        c.RecoveryEngine = TryInitialize("6. Crash Recovery Engine", InitializationStage.CrashRecovery, "Checking session recovery", progress, () => c.SnapshotEngine != null ? new CrashRecoveryEngine(c.SnapshotEngine) : null!)!;
        c.BoostEngine = TryInitialize("7. Boost Engine", InitializationStage.BoostEngine, "Loading boost optimizers", progress, () => c.SnapshotEngine != null ? new BoostEngine(c.SnapshotEngine) : null!)!;
        c.DiscoveryEngine = TryInitialize("8a. Game Discovery", InitializationStage.Completed, null, null, () => new GameDiscoveryEngine())!;
        c.GameDetectionEngine = TryInitialize("8b. Game Detection", InitializationStage.Completed, null, null, () => c.GameRepo != null ? new GameDetectionEngine(c.GameRepo) : null!)!;
        c.CleanerEngine = TryInitialize("9. Cleaner Engine", InitializationStage.Completed, null, null, () => new CleanerEngine())!;
        c.DebloatManager = TryInitialize("10a. Debloat Manager", InitializationStage.Completed, null, null, () => new DebloatManager())!;
        c.ServiceManager = TryInitialize("10b. Service Manager", InitializationStage.Completed, null, null, () => new ServiceManager())!;
        c.SecurityScanner = TryInitialize("10c. Security Scanner", InitializationStage.Completed, null, null, () => new SecurityScanner())!;
        c.StartupManager = TryInitialize("10d. Startup Manager", InitializationStage.Completed, null, null, () => new StartupManager())!;
        progress?.Report(new InitializationProgress { Stage = InitializationStage.Completed, Message = "Subsystems ready" });
        LogStage("=== All Subsystems Initialized ===", true);
        return Task.FromResult(c);
    }

    private static T? TryInitialize<T>(string label, InitializationStage stage, string? statusMessage, IProgress<InitializationProgress>? progress, Func<T> factory) where T : class
    {
        try
        {
            if (statusMessage != null) progress?.Report(new InitializationProgress { Stage = stage, Message = statusMessage });
            var instance = factory();
            LogStage(label, instance != null);
            return instance;
        }
        catch (Exception ex) { LogStage($"{label} failed: {ex.Message}", false); return null; }
    }

    private static void LogStage(string stage, bool success)
    {
        string msg = $"[INIT] {stage} (Success: {success})";
        Logger.Info(msg, "InitializationManager");
        try
        {
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce", "Logs");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, "startup.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}\n");
        }
        catch { }
    }
}
