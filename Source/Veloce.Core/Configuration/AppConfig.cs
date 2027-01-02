using System;
using System.IO;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Core.Configuration;

public class AppConfig
{
    public bool AutoStartWithWindows { get; set; }
    public bool StartMinimizedToTray { get; set; }
    public bool EnableAutoBoost { get; set; }
    public bool EnableAutoRestore { get; set; } = true;
    public bool EnableNotifications { get; set; } = true;
    public GameMonitoringMode MonitoringMode { get; set; } = GameMonitoringMode.Always;
    public TimeOnly MonitoringStart { get; set; } = new(18, 0);
    public TimeOnly MonitoringEnd { get; set; } = new(23, 0);
    public int HardwareMonitoringIntervalMs { get; set; } = 1000;
    public PerformanceProfileType DefaultPerformanceProfile { get; set; } = PerformanceProfileType.Gaming;
    public ProcessPriorityLevel DefaultProcessPriority { get; set; } = ProcessPriorityLevel.Unchanged;
    public string DefaultPowerPlanGuid { get; set; } = GameProfile.KeepCurrentPowerPlan;
    public bool EnableCoreParkingOptimization { get; set; }
    public bool EnableHagsOptimization { get; set; }
    public bool EnableTimerResolutionOptimization { get; set; }
    public bool EnableGameModeOptimization { get; set; }
    public bool EnableProcessPriorityOptimization { get; set; } = true;
    public bool KeepNormalPriorityOnBattery { get; set; }
    public bool EnableWorkingSetOptimization { get; set; }
    public bool EnableRegistryOptimization { get; set; }
    public bool EnableProcessEcoQosOptimization { get; set; } = true;
    public bool EnableMouseAccelerationOptimization { get; set; }
    public bool EnableGameDvrOptimization { get; set; }
    public bool EnableWindowedGameOptimization { get; set; }
    public bool EnableCopilotControl { get; set; }
    public bool EnableRecallControl { get; set; }
    public bool EnableWidgetsControl { get; set; }
    public bool EnableBuiltInAppAiControl { get; set; }
    public bool EnableWindowsUpdateDriverPolicy { get; set; }
    public bool EnableWindowsUpdateNoAutoReboot { get; set; }
    public bool EnableOsTelemetryControl { get; set; }
    public bool EnableNvidiaTelemetryControl { get; set; }
    public string PreferredDnsPreset { get; set; } = "Cloudflare";
    public bool EnableNetworkDnsOptimization { get; set; }
    public bool CleanTempOnBoost { get; set; }
    public bool CleanShaderCacheOnBoost { get; set; }
    public string Language { get; set; } = "ko-KR";
    public string Theme { get; set; } = "Dark";
    public string PresentMonPath { get; set; } = string.Empty;
    public bool EnableCaptureHotkey { get; set; } = true;
    public bool EnableAutoPerformanceCapture { get; set; }
    public int AutoCaptureDelaySeconds { get; set; } = 60;
    public int CaptureDurationSeconds { get; set; } = 30;
    public int LobbyIdleRestoreMinutes { get; set; } = 30;
    public string UiAnimationMode { get; set; } = "System";
}

public static class ConfigurationManager
{
    private static readonly object _sync = new();
    private static AppConfig? _current;
    private static string? _loadedPath;

    public static AppConfig Current { get { lock (_sync) { string path = VeloceDataPaths.ConfigPath; return _current == null || !string.Equals(_loadedPath, path, StringComparison.OrdinalIgnoreCase) ? Load() : _current; } } }
    internal static void ReloadFromCurrentPath() { lock (_sync) { _current = null; _loadedPath = null; } }

    public static AppConfig Load()
    {
        lock (_sync)
        {
            string path = VeloceDataPaths.ConfigPath;
            bool exists = false;
            try
            {
                if (File.Exists(path))
                {
                    exists = true;
                    if (PowerBrokerProtocol.HasReparsePointInPath(path))
                    {
                        Logger.Warning($"Refusing to load configuration through a reparse point: {path}", "Configuration");
                        var fallback = new AppConfig();
                        _current = fallback; _loadedPath = path;
                        return fallback;
                    }
                    if (ReadFile(path) is { } cfg)
                    { Normalize(cfg); _current = cfg; _loadedPath = path; return cfg; }
                }
            }
            catch (JsonException ex)
            {
                Logger.Error($"Failed to load configuration (corrupt JSON): {ex.Message}. Backing up and resetting.", "Configuration");
                try { if (File.Exists(path)) Logger.Info($"Corrupted configuration backed up to: {AtomicFileStore.BackupCorruptFile(path)}", "Configuration"); } catch { }
                exists = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Logger.Warning($"Transient I/O error loading configuration (preserving existing file): {ex.Message}", "Configuration");
                var fallback = new AppConfig();
                _current = fallback; _loadedPath = path;
                return fallback;
            }
            var fresh = new AppConfig();
            Normalize(fresh);
            if (!exists) Save(fresh);
            _current = fresh; _loadedPath = path;
            return fresh;
        }
    }

    public static void Save(AppConfig config)
    {
        lock (_sync)
        {
            string path = VeloceDataPaths.ConfigPath;
            try { Normalize(config); WriteFile(path, config); _current = config; _loadedPath = path; Logger.Info("Configuration saved successfully", "Configuration"); }
            catch (Exception ex) { Logger.Error($"Failed to save configuration: {ex.Message}", "Configuration"); }
        }
    }

    private static void Normalize(AppConfig config)
    {
        config.HardwareMonitoringIntervalMs = Math.Clamp(config.HardwareMonitoringIntervalMs, 500, 60000);
        if (string.IsNullOrWhiteSpace(config.Language)) config.Language = "ko-KR";
        if (string.IsNullOrWhiteSpace(config.Theme)) config.Theme = "Dark";
        if (string.IsNullOrWhiteSpace(config.PreferredDnsPreset)) config.PreferredDnsPreset = "Cloudflare";
        if (string.IsNullOrWhiteSpace(config.DefaultPowerPlanGuid)) config.DefaultPowerPlanGuid = GameProfile.KeepCurrentPowerPlan;
        config.AutoCaptureDelaySeconds = Math.Clamp(config.AutoCaptureDelaySeconds, 10, 300);
        config.CaptureDurationSeconds = Math.Clamp(config.CaptureDurationSeconds, 10, 600);
        config.LobbyIdleRestoreMinutes = config.LobbyIdleRestoreMinutes <= 0 ? 0 : Math.Clamp(config.LobbyIdleRestoreMinutes, 5, 240);
        config.PresentMonPath ??= string.Empty;
        config.UiAnimationMode = config.UiAnimationMode?.Trim().ToLowerInvariant() switch
        {
            "on" => "On",
            "off" => "Off",
            _ => "System"
        };
    }

    internal static AppConfig? ReadFile(string path) => JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path));
    internal static void WriteFile(string path, AppConfig config) => AtomicFileStore.WriteJsonAtomic(path, config);
}
