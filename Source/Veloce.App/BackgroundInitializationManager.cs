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
        public static async Task<SubsystemContainer> InitializeSubsystemsAsync(
            IProgress<InitializationProgress>? progress = null, 
            bool isSafeMode = false)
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
            try
            {
                progress?.Report(new InitializationProgress { Stage = InitializationStage.HardwareEngine, Message = "Initializing hardware monitor" });
                container.HardwareEngine = new HardwareMonitorEngine();
                await container.HardwareEngine.InitializeAsync();
                container.HardwareEngine.Start();
                LogStage("3. Hardware Engine", true);
            }
            catch (Exception ex)
            {
                container.HardwareEngine ??= new HardwareMonitorEngine();
                LogStage($"3. Hardware Engine warning: {ex.Message}", false);
            }

            // Stage 4: Game Repository
            try
            {
                progress?.Report(new InitializationProgress { Stage = InitializationStage.GameRepository, Message = "Loading game repository" });
                container.GameRepo = new GameProfileRepository();
                LogStage("4. Game Repository", true);
            }
            catch (Exception ex)
            {
                LogStage($"4. Game Repository warning: {ex.Message}", false);
                container.GameRepo = new GameProfileRepository();
            }

            // Stage 5: Snapshot Engine
            try
            {
                progress?.Report(new InitializationProgress { Stage = InitializationStage.SnapshotEngine, Message = "Loading snapshot engine" });
                container.SnapshotEngine = new SnapshotEngine();
                LogStage("5. Snapshot Engine", true);
            }
            catch (Exception ex)
            {
                LogStage($"5. Snapshot Engine warning: {ex.Message}", false);
                container.SnapshotEngine = new SnapshotEngine();
            }

            // Stage 6: Crash Recovery
            try
            {
                progress?.Report(new InitializationProgress { Stage = InitializationStage.CrashRecovery, Message = "Checking session recovery" });
                container.RecoveryEngine = new CrashRecoveryEngine(container.SnapshotEngine);
                LogStage("6. Crash Recovery Engine", true);
            }
            catch (Exception ex)
            {
                LogStage($"6. Crash Recovery warning: {ex.Message}", false);
                container.RecoveryEngine = new CrashRecoveryEngine(container.SnapshotEngine);
            }

            // Stage 7: Boost Engine
            try
            {
                progress?.Report(new InitializationProgress { Stage = InitializationStage.BoostEngine, Message = "Loading boost optimizers" });
                container.BoostEngine = new BoostEngine(container.SnapshotEngine);
                LogStage("7. Boost Engine", true);
            }
            catch (Exception ex)
            {
                LogStage($"7. Boost Engine error: {ex.Message}", false);
                container.BoostEngine = new BoostEngine(container.SnapshotEngine);
            }

            // Stage 8: Game Discovery & Detection Engine
            try
            {
                container.DiscoveryEngine = new GameDiscoveryEngine();
                container.GameDetectionEngine = new GameDetectionEngine(container.GameRepo);
                if (!isSafeMode)
                {
                    container.GameDetectionEngine.Start();
                }
                LogStage("8. Game Detection & Discovery", true);
            }
            catch (Exception ex)
            {
                LogStage($"8. Game Detection warning: {ex.Message}", false);
                container.DiscoveryEngine ??= new GameDiscoveryEngine();
                container.GameDetectionEngine ??= new GameDetectionEngine(container.GameRepo);
            }

            // Stage 9: Cleaner Engine
            try
            {
                container.CleanerEngine = new CleanerEngine();
                LogStage("9. Cleaner Engine", true);
            }
            catch (Exception ex)
            {
                LogStage($"9. Cleaner Engine warning: {ex.Message}", false);
                container.CleanerEngine = new CleanerEngine();
            }

            // Stage 10: Management Subsystems (Debloat, Services, Security, Startup)
            try
            {
                container.DebloatManager = new DebloatManager();
                container.ServiceManager = new ServiceManager();
                container.SecurityScanner = new SecurityScanner();
                container.StartupManager = new StartupManager();
                LogStage("10. Management Subsystems", true);
            }
            catch (Exception ex)
            {
                LogStage($"10. Management Subsystems warning: {ex.Message}", false);
                container.DebloatManager ??= new DebloatManager();
                container.ServiceManager ??= new ServiceManager();
                container.SecurityScanner ??= new SecurityScanner();
                container.StartupManager ??= new StartupManager();
            }

            progress?.Report(new InitializationProgress { Stage = InitializationStage.Completed, Message = "Subsystems ready" });
            LogStage("=== All Subsystems Initialized ===", true);
            return container;
        }

        private static void LogStage(string stage, bool success)
        {
            string msg = $"[INIT] {stage} (Success: {success})";
            Logger.Info(msg, "InitializationManager");
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Veloce\Logs");
                Directory.CreateDirectory(logDir);
                string startupLog = Path.Combine(logDir, "startup.log");
                File.AppendAllText(startupLog, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}\n");
            }
            catch { }
        }
    }
}
