using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Core.Configuration
{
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
        public int SchemaVersion { get; set; } = 1;
        public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
        public string AppVersion { get; set; } = "2.0.0";
        public AppConfig Config { get; set; } = new();
        public List<string> EnabledPersistentOptimizers { get; set; } = new();
        public string PreferredDnsPreset { get; set; } = "Cloudflare";
        public List<GameProfileTemplate> GameTemplates { get; set; } = new();
    }

    public sealed record PresetDiffItem(string Field, string BeforeValue, string AfterValue);

    public sealed class PresetImportPreview
    {
        public VelocePresetPackage Package { get; init; } = new();
        public IReadOnlyList<PresetDiffItem> Changes { get; init; } = Array.Empty<PresetDiffItem>();
        public int MatchedGamesCount { get; init; }
        public bool HasChanges => Changes.Count > 0;
    }

    public static class PresetService
    {
        public const int SupportedSchemaVersion = 1;
        public const long MaxPresetFileBytes = 1 * 1024 * 1024;

        public static VelocePresetPackage CreatePackage(AppConfig config, IEnumerable<GameProfile> games)
        {
            var sanitizedConfig = CloneConfig(config);
            var enabledIds = CollectEnabledPersistentIds(sanitizedConfig);

            var templates = games
                .Where(g => !string.IsNullOrWhiteSpace(g.ProcessName) || !string.IsNullOrWhiteSpace(g.ExecutablePath))
                .Select(g =>
                {
                    string exeFileName = string.IsNullOrWhiteSpace(g.ExecutablePath)
                        ? string.Empty
                        : Path.GetFileName(g.ExecutablePath.Trim());
                    return new GameProfileTemplate
                    {
                        Name = g.Name,
                        ProcessName = g.ProcessName,
                        ExecutableFileName = exeFileName,
                        Launcher = g.Launcher,
                        AutoBoost = g.AutoBoost,
                        AutoRestore = g.AutoRestore,
                        Priority = g.Priority,
                        PowerPlanGuid = g.PowerPlanGuid,
                        ProfileType = g.ProfileType,
                        DisableMouseAcceleration = g.DisableMouseAcceleration
                    };
                })
                .ToList();

            return new VelocePresetPackage
            {
                SchemaVersion = SupportedSchemaVersion,
                ExportedAtUtc = DateTime.UtcNow,
                AppVersion = "2.0.0",
                Config = sanitizedConfig,
                EnabledPersistentOptimizers = enabledIds,
                PreferredDnsPreset = sanitizedConfig.PreferredDnsPreset,
                GameTemplates = templates
            };
        }

        public static void ExportPreset(string destinationPath, AppConfig config, IEnumerable<GameProfile> games)
        {
            ValidateLocalDestinationPath(destinationPath);
            var package = CreatePackage(config, games);
            AtomicFileStore.WriteJsonAtomic(Path.GetFullPath(destinationPath), package);
        }

        public static PresetImportPreview PreviewImport(
            string sourcePath,
            AppConfig currentConfig,
            IReadOnlyList<GameProfile> currentGames)
        {
            ValidateLocalSourcePath(sourcePath);

            var info = new FileInfo(sourcePath);
            if (!info.Exists)
                throw new FileNotFoundException("Preset file was not found.", sourcePath);
            if (info.Length == 0 || info.Length > MaxPresetFileBytes)
                throw new InvalidDataException($"Preset file size must be between 1 byte and {MaxPresetFileBytes:N0} bytes.");

            string json = File.ReadAllText(sourcePath);
            var package = JsonSerializer.Deserialize<VelocePresetPackage>(json)
                ?? throw new InvalidDataException("Preset JSON is empty or malformed.");

            if (package.SchemaVersion != SupportedSchemaVersion)
                throw new InvalidDataException($"Unsupported preset SchemaVersion {package.SchemaVersion}.");

            package.Config ??= new AppConfig();
            NormalizePackage(package);

            var diffs = new List<PresetDiffItem>();
            CompareBool(diffs, "EnableAutoBoost", currentConfig.EnableAutoBoost, package.Config.EnableAutoBoost);
            CompareBool(diffs, "EnableAutoRestore", currentConfig.EnableAutoRestore, package.Config.EnableAutoRestore);
            CompareBool(diffs, "EnableNotifications", currentConfig.EnableNotifications, package.Config.EnableNotifications);
            CompareBool(diffs, "EnableGameModeOptimization", currentConfig.EnableGameModeOptimization, package.Config.EnableGameModeOptimization);
            CompareBool(diffs, "EnableGameDvrOptimization", currentConfig.EnableGameDvrOptimization, package.Config.EnableGameDvrOptimization);
            CompareBool(diffs, "EnableWindowedGameOptimization", currentConfig.EnableWindowedGameOptimization, package.Config.EnableWindowedGameOptimization);
            CompareBool(diffs, "EnableCoreParkingOptimization", currentConfig.EnableCoreParkingOptimization, package.Config.EnableCoreParkingOptimization);
            CompareBool(diffs, "EnableHagsOptimization", currentConfig.EnableHagsOptimization, package.Config.EnableHagsOptimization);
            CompareBool(diffs, "EnableTimerResolutionOptimization", currentConfig.EnableTimerResolutionOptimization, package.Config.EnableTimerResolutionOptimization);
            CompareBool(diffs, "EnableRegistryOptimization", currentConfig.EnableRegistryOptimization, package.Config.EnableRegistryOptimization);
            CompareBool(diffs, "EnableProcessPriorityOptimization", currentConfig.EnableProcessPriorityOptimization, package.Config.EnableProcessPriorityOptimization);
            CompareBool(diffs, "KeepNormalPriorityOnBattery", currentConfig.KeepNormalPriorityOnBattery, package.Config.KeepNormalPriorityOnBattery);
            CompareBool(diffs, "EnableProcessEcoQosOptimization", currentConfig.EnableProcessEcoQosOptimization, package.Config.EnableProcessEcoQosOptimization);
            CompareBool(diffs, "EnableMouseAccelerationOptimization", currentConfig.EnableMouseAccelerationOptimization, package.Config.EnableMouseAccelerationOptimization);
            CompareBool(diffs, "EnableCopilotControl", currentConfig.EnableCopilotControl, package.Config.EnableCopilotControl);
            CompareBool(diffs, "EnableRecallControl", currentConfig.EnableRecallControl, package.Config.EnableRecallControl);
            CompareBool(diffs, "EnableWidgetsControl", currentConfig.EnableWidgetsControl, package.Config.EnableWidgetsControl);
            CompareBool(diffs, "EnableBuiltInAppAiControl", currentConfig.EnableBuiltInAppAiControl, package.Config.EnableBuiltInAppAiControl);
            CompareBool(diffs, "EnableWindowsUpdateDriverPolicy", currentConfig.EnableWindowsUpdateDriverPolicy, package.Config.EnableWindowsUpdateDriverPolicy);
            CompareBool(diffs, "EnableWindowsUpdateNoAutoReboot", currentConfig.EnableWindowsUpdateNoAutoReboot, package.Config.EnableWindowsUpdateNoAutoReboot);
            CompareBool(diffs, "EnableOsTelemetryControl", currentConfig.EnableOsTelemetryControl, package.Config.EnableOsTelemetryControl);
            CompareBool(diffs, "EnableNvidiaTelemetryControl", currentConfig.EnableNvidiaTelemetryControl, package.Config.EnableNvidiaTelemetryControl);
            CompareBool(diffs, "EnableNetworkDnsOptimization", currentConfig.EnableNetworkDnsOptimization, package.Config.EnableNetworkDnsOptimization);

            if (currentConfig.HardwareMonitoringIntervalMs != package.Config.HardwareMonitoringIntervalMs)
            {
                diffs.Add(new PresetDiffItem(
                    "HardwareMonitoringIntervalMs",
                    currentConfig.HardwareMonitoringIntervalMs.ToString(),
                    package.Config.HardwareMonitoringIntervalMs.ToString()));
            }
            if (!string.Equals(currentConfig.PreferredDnsPreset, package.Config.PreferredDnsPreset, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add(new PresetDiffItem("PreferredDnsPreset", currentConfig.PreferredDnsPreset, package.Config.PreferredDnsPreset));
            }
            if (package.Config.Theme is "Dark" or "Light" or "System" &&
                !string.Equals(currentConfig.Theme, package.Config.Theme, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add(new PresetDiffItem("Theme", currentConfig.Theme, package.Config.Theme));
            }

            int matchedGames = 0;
            foreach (var template in package.GameTemplates)
            {
                var localMatch = FindMatchingGame(currentGames, template);
                if (localMatch == null) continue;
                matchedGames++;

                string localPowerPlan = string.IsNullOrWhiteSpace(localMatch.PowerPlanGuid)
                    ? GameProfile.KeepCurrentPowerPlan
                    : localMatch.PowerPlanGuid.Trim();

                if (localMatch.AutoBoost != template.AutoBoost ||
                    localMatch.AutoRestore != template.AutoRestore ||
                    localMatch.Priority != template.Priority ||
                    !string.Equals(localPowerPlan, template.PowerPlanGuid, StringComparison.OrdinalIgnoreCase) ||
                    localMatch.DisableMouseAcceleration != template.DisableMouseAcceleration ||
                    localMatch.ProfileType != template.ProfileType)
                {
                    diffs.Add(new PresetDiffItem(
                        $"Game:{localMatch.Name}",
                        $"Boost={localMatch.AutoBoost}, Restore={localMatch.AutoRestore}, Priority={localMatch.Priority}, PowerPlan={localPowerPlan}, NoAccel={localMatch.DisableMouseAcceleration}, Profile={localMatch.ProfileType}",
                        $"Boost={template.AutoBoost}, Restore={template.AutoRestore}, Priority={template.Priority}, PowerPlan={template.PowerPlanGuid}, NoAccel={template.DisableMouseAcceleration}, Profile={template.ProfileType}"));
                }
            }

            return new PresetImportPreview
            {
                Package = package,
                Changes = diffs,
                MatchedGamesCount = matchedGames
            };
        }

        public static IReadOnlyList<GameProfile> ApplyImport(
            PresetImportPreview preview,
            AppConfig targetConfig,
            IReadOnlyList<GameProfile> currentGames,
            Action<GameProfile>? persistUpdatedGame = null)
        {
            var src = preview.Package.Config;
            targetConfig.EnableAutoBoost = src.EnableAutoBoost;
            targetConfig.EnableAutoRestore = src.EnableAutoRestore;
            targetConfig.EnableNotifications = src.EnableNotifications;
            targetConfig.EnableCoreParkingOptimization = src.EnableCoreParkingOptimization;
            targetConfig.EnableHagsOptimization = src.EnableHagsOptimization;
            targetConfig.EnableTimerResolutionOptimization = src.EnableTimerResolutionOptimization;
            targetConfig.EnableGameModeOptimization = src.EnableGameModeOptimization;
            targetConfig.EnableProcessPriorityOptimization = src.EnableProcessPriorityOptimization;
            targetConfig.KeepNormalPriorityOnBattery = src.KeepNormalPriorityOnBattery;
            targetConfig.EnableRegistryOptimization = src.EnableRegistryOptimization;
            targetConfig.EnableProcessEcoQosOptimization = src.EnableProcessEcoQosOptimization;
            targetConfig.EnableMouseAccelerationOptimization = src.EnableMouseAccelerationOptimization;
            targetConfig.EnableGameDvrOptimization = src.EnableGameDvrOptimization;
            targetConfig.EnableWindowedGameOptimization = src.EnableWindowedGameOptimization;
            targetConfig.EnableCopilotControl = src.EnableCopilotControl;
            targetConfig.EnableRecallControl = src.EnableRecallControl;
            targetConfig.EnableWidgetsControl = src.EnableWidgetsControl;
            targetConfig.EnableBuiltInAppAiControl = src.EnableBuiltInAppAiControl;
            targetConfig.EnableWindowsUpdateDriverPolicy = src.EnableWindowsUpdateDriverPolicy;
            targetConfig.EnableWindowsUpdateNoAutoReboot = src.EnableWindowsUpdateNoAutoReboot;
            targetConfig.EnableOsTelemetryControl = src.EnableOsTelemetryControl;
            targetConfig.EnableNvidiaTelemetryControl = src.EnableNvidiaTelemetryControl;
            targetConfig.EnableNetworkDnsOptimization = src.EnableNetworkDnsOptimization;
            targetConfig.PreferredDnsPreset = preview.Package.PreferredDnsPreset;
            targetConfig.HardwareMonitoringIntervalMs = Math.Clamp(src.HardwareMonitoringIntervalMs, 500, 60000);
            if (src.Theme is "Dark" or "Light" or "System")
                targetConfig.Theme = src.Theme;

            ConfigurationManager.Save(targetConfig);

            var updatedGames = new List<GameProfile>();
            foreach (var template in preview.Package.GameTemplates)
            {
                var localMatch = FindMatchingGame(currentGames, template);
                if (localMatch == null) continue;

                localMatch.AutoBoost = template.AutoBoost;
                localMatch.AutoRestore = template.AutoRestore;
                localMatch.Priority = template.Priority;
                localMatch.PowerPlanGuid = template.PowerPlanGuid;
                localMatch.ProfileType = template.ProfileType;
                localMatch.DisableMouseAcceleration = template.DisableMouseAcceleration;
                persistUpdatedGame?.Invoke(localMatch);
                updatedGames.Add(localMatch);
            }

            return updatedGames;
        }

        public static string FormatPreviewSummary(PresetImportPreview preview)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            if (!preview.HasChanges)
                return isKr ? "현재 설정과 동일한 프리셋입니다." : "The selected preset matches your current configuration.";

            var lines = preview.Changes.Take(12)
                .Select(c => $"• {c.Field}: {c.BeforeValue} → {c.AfterValue}")
                .ToList();
            if (preview.Changes.Count > 12)
                lines.Add(isKr ? $"외 {preview.Changes.Count - 12}개 항목..." : $"...and {preview.Changes.Count - 12} more.");

            return string.Join(Environment.NewLine, lines);
        }

        private static GameProfile? FindMatchingGame(IReadOnlyList<GameProfile> currentGames, GameProfileTemplate template)
        {
            string exeName = string.IsNullOrWhiteSpace(template.ExecutableFileName)
                ? string.Empty
                : Path.GetFileName(template.ExecutableFileName.Trim());

            if (!string.IsNullOrWhiteSpace(exeName))
            {
                var byExe = currentGames.FirstOrDefault(g =>
                    !string.IsNullOrWhiteSpace(g.ExecutablePath) &&
                    string.Equals(Path.GetFileName(g.ExecutablePath), exeName, StringComparison.OrdinalIgnoreCase));
                if (byExe != null) return byExe;
            }

            if (!string.IsNullOrWhiteSpace(template.ProcessName))
            {
                return currentGames.FirstOrDefault(g =>
                    string.Equals(g.ProcessName, template.ProcessName, StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }

        private static void NormalizePackage(VelocePresetPackage package)
        {
            var preset = NetworkDnsPresets.FindPreset(package.PreferredDnsPreset)
                         ?? NetworkDnsPresets.FindPreset(package.Config.PreferredDnsPreset)
                         ?? NetworkDnsPresets.Cloudflare;
            package.PreferredDnsPreset = preset.Id;
            package.Config.PreferredDnsPreset = preset.Id;
            package.Config.HardwareMonitoringIntervalMs = Math.Clamp(package.Config.HardwareMonitoringIntervalMs, 500, 60000);
            package.Config.EnableWorkingSetOptimization = false; // Deprecated non-goal

            foreach (var template in package.GameTemplates)
            {
                // Strip any external directory paths — retain only file name.
                template.ExecutableFileName = string.IsNullOrWhiteSpace(template.ExecutableFileName)
                    ? string.Empty
                    : Path.GetFileName(template.ExecutableFileName.Trim());
                template.PowerPlanGuid = string.IsNullOrWhiteSpace(template.PowerPlanGuid)
                    ? GameProfile.KeepCurrentPowerPlan
                    : template.PowerPlanGuid.Trim();
            }
        }

        private static AppConfig CloneConfig(AppConfig config)
        {
            string json = JsonSerializer.Serialize(config);
            return JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
        }

        private static List<string> CollectEnabledPersistentIds(AppConfig c)
        {
            var list = new List<string>();
            if (c.EnableGameModeOptimization) list.Add("GameMode");
            if (c.EnableRegistryOptimization) list.Add("Registry");
            if (c.EnableCoreParkingOptimization) list.Add("CoreParking");
            if (c.EnableGameDvrOptimization) list.Add("GameDvr");
            if (c.EnableWindowedGameOptimization) list.Add("WindowedGameFlip");
            if (c.EnableCopilotControl) list.Add("WindowsCopilot");
            if (c.EnableRecallControl) list.Add("WindowsRecall");
            if (c.EnableWidgetsControl) list.Add("WindowsWidgets");
            if (c.EnableBuiltInAppAiControl) list.Add("BuiltInAppAi");
            if (c.EnableWindowsUpdateDriverPolicy) list.Add("WindowsUpdateDriverPolicy");
            if (c.EnableWindowsUpdateNoAutoReboot) list.Add("WindowsUpdateNoAutoReboot");
            if (c.EnableOsTelemetryControl) list.Add("OsTelemetryPolicy");
            if (c.EnableNvidiaTelemetryControl) list.Add("NvidiaTelemetry");
            if (c.EnableNetworkDnsOptimization) list.Add("NetworkDns");
            return list;
        }

        private static void CompareBool(List<PresetDiffItem> diffs, string name, bool before, bool after)
        {
            if (before != after)
                diffs.Add(new PresetDiffItem(name, before.ToString(), after.ToString()));
        }

        private static void ValidateLocalSourcePath(string path)
        {
            if (!PowerBrokerProtocol.IsSafeLocalFilePath(path))
                throw new InvalidOperationException("Preset source path must be a qualified local file path.");
            if (PowerBrokerProtocol.HasReparsePointInPath(path))
                throw new InvalidOperationException("Refusing to traverse a symbolic link or junction point.");
        }

        private static void ValidateLocalDestinationPath(string path)
        {
            if (!PowerBrokerProtocol.IsSafeLocalFilePath(path))
                throw new InvalidOperationException("Preset destination path must be a qualified local file path.");
            string dir = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Invalid preset directory.");
            if (PowerBrokerProtocol.HasReparsePointInPath(dir) ||
                (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidOperationException("Refusing to write preset across a symbolic link or junction point.");
        }
    }
}
