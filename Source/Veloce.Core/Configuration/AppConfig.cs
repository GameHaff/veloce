using System;
using System.IO;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.Core.Configuration
{
    public class AppConfig
    {
        public bool AutoStartWithWindows { get; set; } = false;
        public bool StartMinimizedToTray { get; set; } = false;
        public bool EnableAutoBoost { get; set; } = true;
        public bool EnableAutoRestore { get; set; } = true;
        public bool EnableNotifications { get; set; } = true;
        public GameMonitoringMode MonitoringMode { get; set; } = GameMonitoringMode.Always;
        public TimeOnly MonitoringStart { get; set; } = new(18, 0);
        public TimeOnly MonitoringEnd { get; set; } = new(23, 0);
        public int HardwareMonitoringIntervalMs { get; set; } = 1000;
        public PerformanceProfileType DefaultPerformanceProfile { get; set; } = PerformanceProfileType.Gaming;
        public ProcessPriorityLevel DefaultProcessPriority { get; set; } = ProcessPriorityLevel.High;
        public string DefaultPowerPlanGuid { get; set; } = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"; // High Performance
        public bool EnableCoreParkingOptimization { get; set; } = false;
        public bool EnableHagsOptimization { get; set; } = false;
        public bool EnableTimerResolutionOptimization { get; set; } = false;
        public bool EnableGameModeOptimization { get; set; } = true;
        public bool EnableProcessPriorityOptimization { get; set; } = true;
        public bool KeepNormalPriorityOnBattery { get; set; } = false;
        public bool EnableWorkingSetOptimization { get; set; } = false;
        public bool EnableRegistryOptimization { get; set; } = true;
        public bool CleanTempOnBoost { get; set; } = false;
        public bool CleanShaderCacheOnBoost { get; set; } = false;
        public string Language { get; set; } = "ko-KR";
        public string Theme { get; set; } = "Dark";
    }

    public static class ConfigurationManager
    {
        private static readonly string ConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Veloce", "config.json");

        private static AppConfig? _current;
        public static AppConfig Current => _current ??= Load();

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var config = ReadFile(ConfigPath);
                    if (config != null)
                    {
                        _current = config;
                        return config;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to load configuration (corrupt): {ex.Message}. Backing up and resetting.", "Configuration");
                try
                {
                    if (File.Exists(ConfigPath))
                    {
                        string dir = Path.GetDirectoryName(ConfigPath)!;
                        string backupPath = Path.Combine(dir, $"config.json.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}");
                        File.Move(ConfigPath, backupPath, true);
                        Logger.Info($"Corrupted configuration backed up to: {backupPath}", "Configuration");
                    }
                }
                catch { }
            }

            var freshConfig = new AppConfig();
            Save(freshConfig);
            _current = freshConfig;
            return freshConfig;
        }

        public static void Save(AppConfig config)
        {
            try
            {
                WriteFile(ConfigPath, config);
                _current = config;
                Logger.Info("Configuration saved successfully", "Configuration");
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to save configuration: {ex.Message}", "Configuration");
            }
        }

        internal static AppConfig? ReadFile(string path) =>
            JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path));

        internal static void WriteFile(string path, AppConfig config)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, config, new JsonSerializerOptions { WriteIndented = true });
                    output.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
