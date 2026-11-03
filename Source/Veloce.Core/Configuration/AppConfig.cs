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
        public bool CloseToTray { get; set; } = true;
        public bool EnableAutoBoost { get; set; } = true;
        public bool EnableAutoRestore { get; set; } = true;
        public bool EnableNotifications { get; set; } = true;
        public int HardwareMonitoringIntervalMs { get; set; } = 1000;
        public PerformanceProfileType DefaultPerformanceProfile { get; set; } = PerformanceProfileType.Gaming;
        public bool EnableCoreParkingOptimization { get; set; } = true;
        public bool EnableHagsOptimization { get; set; } = false;
        public bool EnableTimerResolutionOptimization { get; set; } = true;
        public bool EnableGameModeOptimization { get; set; } = true;
        public bool EnableProcessPriorityOptimization { get; set; } = true;
        public bool EnableRegistryOptimization { get; set; } = true;
        public string Language { get; set; } = "ko-KR";
        public string Theme { get; set; } = "Dark";
    }

    public static class ConfigurationManager
    {
        private static readonly string ConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Veloce", "config.json");

        private static readonly object FileLock = new();
        private static AppConfig? _current;

        public static AppConfig Current
        {
            get
            {
                lock (FileLock)
                {
                    return _current ??= LoadInternal();
                }
            }
        }

        public static AppConfig Load()
        {
            lock (FileLock)
            {
                _current = LoadInternal();
                return _current;
            }
        }

        public static void Save(AppConfig config)
        {
            lock (FileLock)
            {
                SaveInternal(config);
            }
        }

        private static AppConfig LoadInternal()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    var config = JsonSerializer.Deserialize<AppConfig>(json);
                    if (config != null)
                    {
                        Normalize(config);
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
            SaveInternal(freshConfig);
            return freshConfig;
        }

        private static void SaveInternal(AppConfig config)
        {
            try
            {
                Normalize(config);
                string dir = Path.GetDirectoryName(ConfigPath)!;
                Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
                string tempPath = ConfigPath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, ConfigPath, true);
                _current = config;
                Logger.Info("Configuration saved successfully", "Configuration");
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to save configuration: {ex.Message}", "Configuration");
            }
        }

        private static void Normalize(AppConfig config)
        {
            if (config.Language != "ko-KR" && config.Language != "en-US")
            {
                config.Language = (config.Language ?? string.Empty).StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en-US" : "ko-KR";
            }

            if (config.Theme != "Dark" && config.Theme != "Light" && config.Theme != "System")
            {
                config.Theme = "Dark";
            }

            config.HardwareMonitoringIntervalMs = Math.Clamp(config.HardwareMonitoringIntervalMs, 500, 10000);
        }
    }
}
