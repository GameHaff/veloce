using System;
using System.IO;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Storage;

namespace Veloce.Core.Configuration
{
    public class AppConfig
    {
        public bool AutoStartWithWindows { get; set; } = false;
        public bool StartMinimizedToTray { get; set; } = false;
        public bool EnableAutoBoost { get; set; } = false;
        public bool EnableAutoRestore { get; set; } = true;
        public bool EnableNotifications { get; set; } = true;
        public GameMonitoringMode MonitoringMode { get; set; } = GameMonitoringMode.Always;
        public TimeOnly MonitoringStart { get; set; } = new(18, 0);
        public TimeOnly MonitoringEnd { get; set; } = new(23, 0);
        public int HardwareMonitoringIntervalMs { get; set; } = 1000;
        public PerformanceProfileType DefaultPerformanceProfile { get; set; } = PerformanceProfileType.Gaming;
        public ProcessPriorityLevel DefaultProcessPriority { get; set; } = ProcessPriorityLevel.Unchanged;
        public string DefaultPowerPlanGuid { get; set; } = GameProfile.KeepCurrentPowerPlan;
        public bool EnableCoreParkingOptimization { get; set; } = false;
        public bool EnableHagsOptimization { get; set; } = false;
        public bool EnableTimerResolutionOptimization { get; set; } = false;
        public bool EnableGameModeOptimization { get; set; } = false;
        public bool EnableProcessPriorityOptimization { get; set; } = true;
        public bool KeepNormalPriorityOnBattery { get; set; } = false;
        // Retained solely for backwards-compatible deserialization of older config.json files.
        public bool EnableWorkingSetOptimization { get; set; } = false;
        public bool EnableRegistryOptimization { get; set; } = false;
        public bool EnableProcessEcoQosOptimization { get; set; } = true;
        public bool EnableMouseAccelerationOptimization { get; set; } = false;
        public bool EnableGameDvrOptimization { get; set; } = false;
        public bool EnableWindowedGameOptimization { get; set; } = false;
        public bool EnableCopilotControl { get; set; } = false;
        public bool EnableRecallControl { get; set; } = false;
        public bool EnableWidgetsControl { get; set; } = false;
        public bool EnableBuiltInAppAiControl { get; set; } = false;
        public bool EnableWindowsUpdateDriverPolicy { get; set; } = false;
        public bool EnableWindowsUpdateNoAutoReboot { get; set; } = false;
        public bool EnableOsTelemetryControl { get; set; } = false;
        public bool EnableNvidiaTelemetryControl { get; set; } = false;
        public string PreferredDnsPreset { get; set; } = "Cloudflare";
        public bool EnableNetworkDnsOptimization { get; set; } = false;
        public bool CleanTempOnBoost { get; set; } = false;
        public bool CleanShaderCacheOnBoost { get; set; } = false;
        public string Language { get; set; } = "ko-KR";
        public string Theme { get; set; } = "Dark";
    }

    public static class ConfigurationManager
    {
        private static string CurrentConfigPath => VeloceDataPaths.ConfigPath;

        private static readonly object _sync = new();
        private static AppConfig? _current;
        private static string? _loadedPath;

        public static AppConfig Current
        {
            get
            {
                lock (_sync)
                {
                    string path = CurrentConfigPath;
                    if (_current == null || !string.Equals(_loadedPath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        return Load();
                    }
                    return _current;
                }
            }
        }

        internal static void ReloadFromCurrentPath()
        {
            lock (_sync)
            {
                _current = null;
                _loadedPath = null;
            }
        }

        public static AppConfig Load()
        {
            lock (_sync)
            {
                string configPath = CurrentConfigPath;
                try
                {
                    if (File.Exists(configPath))
                    {
                        var config = ReadFile(configPath);
                        if (config != null)
                        {
                            config.HardwareMonitoringIntervalMs = Math.Clamp(config.HardwareMonitoringIntervalMs, 500, 60000);
                            _current = config;
                            _loadedPath = configPath;
                            return config;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to load configuration (corrupt): {ex.Message}. Backing up and resetting.", "Configuration");
                    try
                    {
                        if (File.Exists(configPath))
                        {
                            string backupPath = AtomicFileStore.BackupCorruptFile(configPath);
                            Logger.Info($"Corrupted configuration backed up to: {backupPath}", "Configuration");
                        }
                    }
                    catch { }
                }

                var freshConfig = new AppConfig();
                Save(freshConfig);
                _current = freshConfig;
                _loadedPath = configPath;
                return freshConfig;
            }
        }

        public static void Save(AppConfig config)
        {
            lock (_sync)
            {
                string configPath = CurrentConfigPath;
                try
                {
                    config.HardwareMonitoringIntervalMs = Math.Clamp(config.HardwareMonitoringIntervalMs, 500, 60000);
                    WriteFile(configPath, config);
                    _current = config;
                    _loadedPath = configPath;
                    Logger.Info("Configuration saved successfully", "Configuration");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to save configuration: {ex.Message}", "Configuration");
                }
            }
        }

        internal static AppConfig? ReadFile(string path) =>
            JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path));

        internal static void WriteFile(string path, AppConfig config)
        {
            AtomicFileStore.WriteJsonAtomic(path, config);
        }
    }
}
