using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Core.Configuration;

public sealed class GameProfileTemplate
{
    public string Name { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string ExecutableFileName { get; set; } = string.Empty;
    public string Launcher { get; set; } = "Manual";
    public bool AutoBoost { get; set; }
    public bool AutoRestore { get; set; } = true;
    public ProcessPriorityLevel Priority { get; set; } = ProcessPriorityLevel.Unchanged;
    public string PowerPlanGuid { get; set; } = GameProfile.KeepCurrentPowerPlan;
    public PerformanceProfileType ProfileType { get; set; } = PerformanceProfileType.Gaming;
    public bool DisableMouseAcceleration { get; set; }
}

public sealed class VelocePresetPackage
{
    public int SchemaVersion { get; set; } = PresetService.SupportedSchemaVersion;
    public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
    public string AppVersion { get; set; } = "2.0.0-alpha.1";
    public AppConfig Config { get; set; } = new();
    public List<string> EnabledPersistentOptimizers { get; set; } = [];
    public string PreferredDnsPreset { get; set; } = string.Empty;
    public List<GameProfileTemplate> GameTemplates { get; set; } = [];
}

public sealed record PresetDiffItem(string Field, string BeforeValue, string AfterValue);

public sealed class PresetImportPreview
{
    public VelocePresetPackage Package { get; init; } = new();
    public IReadOnlyList<PresetDiffItem> Changes { get; init; } = Array.Empty<PresetDiffItem>();
    public int MatchedGamesCount { get; init; }
    public int OriginalSchemaVersion { get; init; } = PresetService.SupportedSchemaVersion;
    public bool WasMigrated => OriginalSchemaVersion < PresetService.SupportedSchemaVersion;
    public bool HasChanges => Changes.Count > 0;
}

public static class PresetService
{
    public const int MinimumSupportedSchemaVersion = 1;
    public const int SupportedSchemaVersion = 2;
    public const long MaxPresetFileBytes = 1 * 1024 * 1024;

    private static readonly (string Name, Func<AppConfig, bool> Get, Action<AppConfig, bool> Set, string? OptimizerId)[] BoolSettings =
    [
        ("EnableAutoBoost", c => c.EnableAutoBoost, (c, v) => c.EnableAutoBoost = v, null),
        ("EnableAutoRestore", c => c.EnableAutoRestore, (c, v) => c.EnableAutoRestore = v, null),
        ("EnableNotifications", c => c.EnableNotifications, (c, v) => c.EnableNotifications = v, null),
        ("EnableGameModeOptimization", c => c.EnableGameModeOptimization, (c, v) => c.EnableGameModeOptimization = v, "GameMode"),
        ("EnableGameDvrOptimization", c => c.EnableGameDvrOptimization, (c, v) => c.EnableGameDvrOptimization = v, "GameDvr"),
        ("EnableWindowedGameOptimization", c => c.EnableWindowedGameOptimization, (c, v) => c.EnableWindowedGameOptimization = v, "WindowedGameFlip"),
        ("EnableCoreParkingOptimization", c => c.EnableCoreParkingOptimization, (c, v) => c.EnableCoreParkingOptimization = v, "CoreParking"),
        ("EnableHagsOptimization", c => c.EnableHagsOptimization, (c, v) => c.EnableHagsOptimization = v, null),
        ("EnableTimerResolutionOptimization", c => c.EnableTimerResolutionOptimization, (c, v) => c.EnableTimerResolutionOptimization = v, null),
        ("EnableRegistryOptimization", c => c.EnableRegistryOptimization, (c, v) => c.EnableRegistryOptimization = v, "Registry"),
        ("EnableProcessPriorityOptimization", c => c.EnableProcessPriorityOptimization, (c, v) => c.EnableProcessPriorityOptimization = v, null),
        ("KeepNormalPriorityOnBattery", c => c.KeepNormalPriorityOnBattery, (c, v) => c.KeepNormalPriorityOnBattery = v, null),
        ("EnableProcessEcoQosOptimization", c => c.EnableProcessEcoQosOptimization, (c, v) => c.EnableProcessEcoQosOptimization = v, null),
        ("EnableMouseAccelerationOptimization", c => c.EnableMouseAccelerationOptimization, (c, v) => c.EnableMouseAccelerationOptimization = v, null),
        ("EnableCopilotControl", c => c.EnableCopilotControl, (c, v) => c.EnableCopilotControl = v, "WindowsCopilot"),
        ("EnableRecallControl", c => c.EnableRecallControl, (c, v) => c.EnableRecallControl = v, "WindowsRecall"),
        ("EnableWidgetsControl", c => c.EnableWidgetsControl, (c, v) => c.EnableWidgetsControl = v, "WindowsWidgets"),
        ("EnableBuiltInAppAiControl", c => c.EnableBuiltInAppAiControl, (c, v) => c.EnableBuiltInAppAiControl = v, "BuiltInAppAi"),
        ("EnableWindowsUpdateDriverPolicy", c => c.EnableWindowsUpdateDriverPolicy, (c, v) => c.EnableWindowsUpdateDriverPolicy = v, "WindowsUpdateDriverPolicy"),
        ("EnableWindowsUpdateNoAutoReboot", c => c.EnableWindowsUpdateNoAutoReboot, (c, v) => c.EnableWindowsUpdateNoAutoReboot = v, "WindowsUpdateNoAutoReboot"),
        ("EnableOsTelemetryControl", c => c.EnableOsTelemetryControl, (c, v) => c.EnableOsTelemetryControl = v, "OsTelemetryPolicy"),
        ("EnableNvidiaTelemetryControl", c => c.EnableNvidiaTelemetryControl, (c, v) => c.EnableNvidiaTelemetryControl = v, "NvidiaTelemetry"),
        ("EnableNetworkDnsOptimization", c => c.EnableNetworkDnsOptimization, (c, v) => c.EnableNetworkDnsOptimization = v, "NetworkDns")
    ];

    public static VelocePresetPackage CreatePackage(AppConfig config, IEnumerable<GameProfile> games)
    {
        var sanitized = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(config)) ?? new AppConfig();
        sanitized.PresentMonPath = string.Empty;
        return new VelocePresetPackage
        {
            SchemaVersion = SupportedSchemaVersion, ExportedAtUtc = DateTime.UtcNow, AppVersion = "2.0.0-alpha.1", Config = sanitized,
            EnabledPersistentOptimizers = BoolSettings.Where(s => s.OptimizerId != null && s.Get(sanitized)).Select(s => s.OptimizerId!).ToList(),
            PreferredDnsPreset = sanitized.PreferredDnsPreset,
            GameTemplates = games.Where(g => !string.IsNullOrWhiteSpace(g.ProcessName) || !string.IsNullOrWhiteSpace(g.ExecutablePath)).Select(g => new GameProfileTemplate
            {
                Name = g.Name, ProcessName = g.ProcessName, ExecutableFileName = string.IsNullOrWhiteSpace(g.ExecutablePath) ? string.Empty : Path.GetFileName(g.ExecutablePath.Trim()),
                Launcher = g.Launcher, AutoBoost = g.AutoBoost, AutoRestore = g.AutoRestore, Priority = g.Priority, PowerPlanGuid = g.PowerPlanGuid, ProfileType = g.ProfileType, DisableMouseAcceleration = g.DisableMouseAcceleration
            }).ToList()
        };
    }

    public static void ExportPreset(string destinationPath, AppConfig config, IEnumerable<GameProfile> games)
    {
        if (!PowerBrokerProtocol.IsSafeLocalFilePath(destinationPath) || PowerBrokerProtocol.HasReparsePointInPath(Path.GetDirectoryName(destinationPath) ?? string.Empty))
            throw new InvalidOperationException("Destination path must be a safe local file path.");
        AtomicFileStore.WriteJsonAtomic(Path.GetFullPath(destinationPath), CreatePackage(config, games));
    }

    internal static void MigratePackage(VelocePresetPackage package)
    {
        if (package.SchemaVersion < MinimumSupportedSchemaVersion || package.SchemaVersion > SupportedSchemaVersion)
            throw new InvalidDataException($"Unsupported preset SchemaVersion {package.SchemaVersion}. Supported range: {MinimumSupportedSchemaVersion}-{SupportedSchemaVersion}.");

        package.Config ??= new AppConfig();
        package.EnabledPersistentOptimizers ??= [];
        package.GameTemplates ??= [];

        while (package.SchemaVersion < SupportedSchemaVersion)
        {
            switch (package.SchemaVersion)
            {
                case 1:
                    // v1 -> v2: initialize performance capture automation fields absent in v1 presets.
                    package.Config.PresentMonPath = string.Empty;
                    if (package.Config.AutoCaptureDelaySeconds <= 0)
                        package.Config.AutoCaptureDelaySeconds = 60;
                    package.SchemaVersion = 2;
                    break;
                default:
                    throw new InvalidDataException($"No migration path from preset SchemaVersion {package.SchemaVersion}.");
            }
        }
    }

    public static PresetImportPreview PreviewImport(string sourcePath, AppConfig currentConfig, IReadOnlyList<GameProfile> currentGames)
    {
        if (!PowerBrokerProtocol.IsSafeLocalFilePath(sourcePath) || PowerBrokerProtocol.HasReparsePointInPath(sourcePath))
            throw new InvalidOperationException("Source path must be a safe local file path without reparse points.");
        var info = new FileInfo(sourcePath);
        if (!info.Exists) throw new FileNotFoundException("Preset file was not found.", sourcePath);
        if (info.Length == 0 || info.Length > MaxPresetFileBytes) throw new InvalidDataException($"Preset file size must be between 1 byte and {MaxPresetFileBytes:N0} bytes.");
        var package = JsonSerializer.Deserialize<VelocePresetPackage>(File.ReadAllText(sourcePath)) ?? throw new InvalidDataException("Preset JSON is empty or malformed.");
        int originalVersion = package.SchemaVersion;
        MigratePackage(package);
        NormalizePackage(package);

        var diffs = BoolSettings.Select(s => (s.Name, B: s.Get(currentConfig), A: s.Get(package.Config))).Where(x => x.B != x.A).Select(x => new PresetDiffItem(x.Name, x.B.ToString(), x.A.ToString())).ToList();
        if (currentConfig.HardwareMonitoringIntervalMs != package.Config.HardwareMonitoringIntervalMs) diffs.Add(new("HardwareMonitoringIntervalMs", currentConfig.HardwareMonitoringIntervalMs.ToString(), package.Config.HardwareMonitoringIntervalMs.ToString()));
        if (!string.Equals(currentConfig.PreferredDnsPreset, package.Config.PreferredDnsPreset, StringComparison.OrdinalIgnoreCase)) diffs.Add(new("PreferredDnsPreset", currentConfig.PreferredDnsPreset, package.Config.PreferredDnsPreset));
        if (package.Config.Theme is "Dark" or "Light" or "System" && !string.Equals(currentConfig.Theme, package.Config.Theme, StringComparison.OrdinalIgnoreCase)) diffs.Add(new("Theme", currentConfig.Theme, package.Config.Theme));

        int matchedGames = 0;
        var seenGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in package.GameTemplates)
        {
            if (FindMatchingGame(currentGames, template) is not { } local || !seenGameIds.Add(local.Id)) continue;
            matchedGames++;
            string localPlan = string.IsNullOrWhiteSpace(local.PowerPlanGuid) ? GameProfile.KeepCurrentPowerPlan : local.PowerPlanGuid.Trim();
            if (local.AutoBoost != template.AutoBoost || local.AutoRestore != template.AutoRestore || local.Priority != template.Priority ||
                !string.Equals(localPlan, template.PowerPlanGuid, StringComparison.OrdinalIgnoreCase) || local.DisableMouseAcceleration != template.DisableMouseAcceleration || local.ProfileType != template.ProfileType)
                diffs.Add(new($"Game:{local.Name}",
                    $"Boost={local.AutoBoost}, Restore={local.AutoRestore}, Priority={local.Priority}, PowerPlan={localPlan}, NoAccel={local.DisableMouseAcceleration}, Profile={local.ProfileType}",
                    $"Boost={template.AutoBoost}, Restore={template.AutoRestore}, Priority={template.Priority}, PowerPlan={template.PowerPlanGuid}, NoAccel={template.DisableMouseAcceleration}, Profile={template.ProfileType}"));
        }
        return new PresetImportPreview { Package = package, Changes = diffs, MatchedGamesCount = matchedGames, OriginalSchemaVersion = originalVersion };
    }

    public static IReadOnlyList<GameProfile> ApplyImport(PresetImportPreview preview, AppConfig targetConfig, IReadOnlyList<GameProfile> currentGames, Action<GameProfile>? persistUpdatedGame = null)
    {
        var src = preview.Package.Config;
        foreach (var (_, get, set, _) in BoolSettings) set(targetConfig, get(src));
        targetConfig.PreferredDnsPreset = preview.Package.PreferredDnsPreset;
        targetConfig.HardwareMonitoringIntervalMs = Math.Clamp(src.HardwareMonitoringIntervalMs, 500, 60000);
        if (src.Theme is "Dark" or "Light" or "System") targetConfig.Theme = src.Theme;
        ConfigurationManager.Save(targetConfig);
        var updated = new List<GameProfile>();
        var seenGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in preview.Package.GameTemplates)
        {
            if (FindMatchingGame(currentGames, template) is not { } local || !seenGameIds.Add(local.Id)) continue;
            (local.AutoBoost, local.AutoRestore, local.Priority, local.PowerPlanGuid, local.ProfileType, local.DisableMouseAcceleration) =
                (template.AutoBoost, template.AutoRestore, template.Priority, template.PowerPlanGuid, template.ProfileType, template.DisableMouseAcceleration);
            persistUpdatedGame?.Invoke(local);
            updated.Add(local);
        }
        return updated;
    }

    public static string FormatPreviewSummary(PresetImportPreview preview)
    {
        bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        if (!preview.HasChanges) return isKr ? "현재 설정과 동일한 프리셋입니다." : "The selected preset matches your current configuration.";
        var lines = preview.Changes.Take(12).Select(c => $"• {c.Field}: {c.BeforeValue} → {c.AfterValue}").ToList();
        if (preview.Changes.Count > 12) lines.Add(isKr ? $"외 {preview.Changes.Count - 12}개 항목..." : $"...and {preview.Changes.Count - 12} more.");
        return string.Join(Environment.NewLine, lines);
    }

    private static GameProfile? FindMatchingGame(IReadOnlyList<GameProfile> currentGames, GameProfileTemplate template)
    {
        string exeName = string.IsNullOrWhiteSpace(template.ExecutableFileName) ? string.Empty : Path.GetFileName(template.ExecutableFileName.Trim());
        if (!string.IsNullOrWhiteSpace(exeName) && currentGames.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g.ExecutablePath) && string.Equals(Path.GetFileName(g.ExecutablePath), exeName, StringComparison.OrdinalIgnoreCase)) is { } byExe)
            return byExe;
        return string.IsNullOrWhiteSpace(template.ProcessName) ? null : currentGames.FirstOrDefault(g => string.Equals(g.ProcessName, template.ProcessName, StringComparison.OrdinalIgnoreCase));
    }

    private static void NormalizePackage(VelocePresetPackage package)
    {
        var preset = NetworkDnsPresets.FindPreset(package.PreferredDnsPreset) ?? NetworkDnsPresets.FindPreset(package.Config.PreferredDnsPreset) ?? NetworkDnsPresets.Cloudflare;
        package.PreferredDnsPreset = package.Config.PreferredDnsPreset = preset.Id;
        package.Config.HardwareMonitoringIntervalMs = Math.Clamp(package.Config.HardwareMonitoringIntervalMs, 500, 60000);
        package.Config.EnableWorkingSetOptimization = false;
        package.GameTemplates = (package.GameTemplates ?? []).Where(t => t != null).ToList();
        foreach (var t in package.GameTemplates)
        {
            t.ExecutableFileName = string.IsNullOrWhiteSpace(t.ExecutableFileName) ? string.Empty : Path.GetFileName(t.ExecutableFileName.Trim());
            if (!Enum.IsDefined(t.Priority)) t.Priority = ProcessPriorityLevel.Unchanged;
            if (!Enum.IsDefined(t.ProfileType)) t.ProfileType = PerformanceProfileType.Gaming;
            string plan = string.IsNullOrWhiteSpace(t.PowerPlanGuid) ? GameProfile.KeepCurrentPowerPlan : t.PowerPlanGuid.Trim();
            t.PowerPlanGuid = string.Equals(plan, GameProfile.KeepCurrentPowerPlan, StringComparison.OrdinalIgnoreCase) || Guid.TryParse(plan, out _)
                ? plan : GameProfile.KeepCurrentPowerPlan;
        }
    }
}
