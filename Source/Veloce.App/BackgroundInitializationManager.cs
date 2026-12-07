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

namespace Veloce.App
{
    public enum InitializationStage
    {
        Configuration,
        Localization,
        HardwareEngine,
        GameRepository,
        SnapshotEngine,
        CrashRecovery,
        BoostEngine,
        GameDetection,
        GameDiscovery,
        Cleaner,
        Management,
        Completed
    }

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
        public static Task<SubsystemContainer> InitializeSubsystemsAsync(
            IProgress<InitializationProgress>? progress = null)
        {
            var container = new SubsystemContainer();

            // Stage 1: Configuration
            try
            {
                progress?.Report(new InitializationProgress { Stage = InitializationStage.Configuration, Message = "Loading configuration" });
                var config = ConfigurationManager.Current;
                LogStage("1. Configuration", true);
            }
            catch (Exception ex)
            {
                LogStage($"1. Configuration failed (recovered): {ex.Message}", false);
            }

            // Stage 2: Localization
            try
            {
                progress?.Report(new InitializationProgress { Stage = InitializationStage.Localization, Message = "Loading localization" });
                var loc = LocalizationManager.Instance;
                LogStage("2. Localization", true);
            }
            catch (Exception ex)
            {
                LogStage($"2. Localization failed: {ex.Message}", false);
            }

            // Stage 3: Hardware Monitor Engine
            container.HardwareEngine = TryInitialize("3. Hardware Engine", InitializationStage.HardwareEngine,
                "Initializing hardware monitor", progress, () => new HardwareMonitorEngine())!;

            // Stage 4: Game Repository
            container.GameRepo = TryInitialize("4. Game Repository", InitializationStage.GameRepository,
                "Loading game repository", progress, () => new GameProfileRepository())!;

            // Stage 5: Snapshot Engine
            container.SnapshotEngine = TryInitialize("5. Snapshot Engine", InitializationStage.SnapshotEngine,
                "Loading snapshot engine", progress, () => new SnapshotEngine())!;

            // Stage 6: Crash Recovery
            container.RecoveryEngine = TryInitialize("6. Crash Recovery Engine", InitializationStage.CrashRecovery,
                "Checking session recovery", progress,
                () => container.SnapshotEngine != null ? new CrashRecoveryEngine(container.SnapshotEngine) : null!)!;

            // Stage 7: Boost Engine
            container.BoostEngine = TryInitialize("7. Boost Engine", InitializationStage.BoostEngine,
                "Loading boost optimizers", progress,
                () => container.SnapshotEngine != null ? new BoostEngine(container.SnapshotEngine) : null!)!;

            // Stage 8: Game Discovery & Detection Engine
            container.DiscoveryEngine = TryInitialize("8a. Game Discovery", InitializationStage.Completed,
                null, null, () => new GameDiscoveryEngine())!;
            container.GameDetectionEngine = TryInitialize("8b. Game Detection", InitializationStage.Completed,
                null, null, () => container.GameRepo != null ? new GameDetectionEngine(container.GameRepo) : null!)!;

            // Stage 9: Cleaner Engine
            container.CleanerEngine = TryInitialize("9. Cleaner Engine", InitializationStage.Completed,
                null, null, () => new CleanerEngine())!;

            // Stage 10: Management Subsystems (Debloat, Services, Security, Startup)
            container.DebloatManager = TryInitialize("10a. Debloat Manager", InitializationStage.Completed,
                null, null, () => new DebloatManager())!;
            container.ServiceManager = TryInitialize("10b. Service Manager", InitializationStage.Completed,
                null, null, () => new ServiceManager())!;
            container.SecurityScanner = TryInitialize("10c. Security Scanner", InitializationStage.Completed,
                null, null, () => new SecurityScanner())!;
            container.StartupManager = TryInitialize("10d. Startup Manager", InitializationStage.Completed,
                null, null, () => new StartupManager())!;

            progress?.Report(new InitializationProgress { Stage = InitializationStage.Completed, Message = "Subsystems ready" });
            LogStage("=== All Subsystems Initialized ===", true);
            return Task.FromResult(container);
        }

        private static T? TryInitialize<T>(string label, InitializationStage stage, string? statusMessage,
            IProgress<InitializationProgress>? progress, Func<T> factory) where T : class
        {
            try
            {
                if (statusMessage != null)
                    progress?.Report(new InitializationProgress { Stage = stage, Message = statusMessage });
                var instance = factory();
                LogStage(label, instance != null);
                return instance;
            }
            catch (Exception ex)
            {
                LogStage($"{label} failed: {ex.Message}", false);
                return null;
            }
        }

        private static void LogStage(string stage, bool success)
        {
            string msg = $"[INIT] {stage} (Success: {success})";
            Logger.Info(msg, "InitializationManager");
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce", "Logs");
                Directory.CreateDirectory(logDir);
                string startupLog = Path.Combine(logDir, "startup.log");
                File.AppendAllText(startupLog, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}\n");
            }
            catch { }
        }
    }
}
