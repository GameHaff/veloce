using System;
using System.IO;
using Veloce.Core.Localization;

namespace Veloce.Core.Models
{
    public class GameProfile
    {
        public const string KeepCurrentPowerPlan = "unchanged";

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public string Launcher { get; set; } = "Manual"; // Steam, Epic, Riot, Nexon, Blizzard, EA, Generic, Manual
        public string DiscoverySource { get; set; } = "Manual"; // AutoDiscovered, Manual
        public string InstallationDirectory { get; set; } = string.Empty;
        public bool AutoBoost { get; set; } = false;
        public bool AutoRestore { get; set; } = true;
        public bool IsEnabled { get; set; } = true;
        public ProcessPriorityLevel Priority { get; set; } = ProcessPriorityLevel.Unchanged;
        public string PriorityDisplay => Priority == ProcessPriorityLevel.Unchanged
            ? LocalizationManager.Instance["Games_ProfileKeepCurrent"]
            : LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (Priority switch
            {
                ProcessPriorityLevel.High => "높음",
                ProcessPriorityLevel.AboveNormal => "보통 이상",
                ProcessPriorityLevel.Normal => "보통",
                _ => Priority.ToString()
            })
            : Priority.ToString();
        public string PowerPlanGuid { get; set; } = GameProfile.KeepCurrentPowerPlan;
        public PerformanceProfileType ProfileType { get; set; } = PerformanceProfileType.Gaming;
        public bool DisableMouseAcceleration { get; set; } = false;
        public string? LaunchArguments { get; set; }
        public DateTime LastPlayed { get; set; }
        public DateTime LastDiscoveredAt { get; set; } = DateTime.Now;
        public bool IsCustom { get; set; } = false;

        public GameProfile Copy() => (GameProfile)MemberwiseClone();

        public bool IsExecutableFound =>
            !string.IsNullOrEmpty(ExecutablePath) && File.Exists(ExecutablePath);

        public string DiscoveryBadge =>
            DiscoverySource.Equals("AutoDiscovered", StringComparison.OrdinalIgnoreCase)
                ? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
                    ? $"자동 검색됨 · {Launcher.ToUpperInvariant()}"
                    : $"AUTO DISCOVERED · {Launcher.ToUpperInvariant()}")
                : (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? "직접 추가" : "MANUAL");
    }

    public sealed record GameProfileSettings(
        bool AutoBoost,
        bool AutoRestore,
        ProcessPriorityLevel Priority,
        string PowerPlanGuid,
        bool DisableMouseAcceleration = false)
    {
        public static GameProfileSettings From(GameProfile profile) =>
            new(profile.AutoBoost, profile.AutoRestore, profile.Priority, profile.PowerPlanGuid, profile.DisableMouseAcceleration);

        public void ApplyTo(GameProfile profile)
        {
            profile.AutoBoost = AutoBoost;
            profile.AutoRestore = AutoRestore;
            profile.Priority = Priority;
            profile.PowerPlanGuid = PowerPlanGuid;
            profile.DisableMouseAcceleration = DisableMouseAcceleration;
        }
    }
}
