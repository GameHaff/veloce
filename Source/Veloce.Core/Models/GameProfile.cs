using System;
using System.IO;
using Veloce.Core.Localization;

namespace Veloce.Core.Models
{
    public class GameProfile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public string Launcher { get; set; } = "Manual"; // Steam, Epic, Riot, Nexon, Blizzard, EA, Generic, Manual
        public string DiscoverySource { get; set; } = "Manual"; // AutoDiscovered, Manual
        public string InstallationDirectory { get; set; } = string.Empty;
        public bool AutoBoost { get; set; } = true;
        public bool AutoRestore { get; set; } = true;
        public bool IsEnabled { get; set; } = true;
        public ProcessPriorityLevel Priority { get; set; } = ProcessPriorityLevel.High;
        public string PriorityDisplay => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (Priority switch
            {
                ProcessPriorityLevel.High => "높음",
                ProcessPriorityLevel.AboveNormal => "보통 이상",
                ProcessPriorityLevel.Normal => "보통",
                _ => Priority.ToString()
            })
            : Priority.ToString();
        public string PowerPlanGuid { get; set; } = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"; // High Performance
        public PerformanceProfileType ProfileType { get; set; } = PerformanceProfileType.Gaming;

        [System.Text.Json.Serialization.JsonIgnore]
        public string ProfileDisplay => LocalizationManager.Instance[GetProfileLocKey(ProfileType)];

        /// <summary>Localization key of a profile's display name.</summary>
        public static string GetProfileLocKey(PerformanceProfileType profile) => profile switch
        {
            PerformanceProfileType.Safe => "Profile_Safe",
            PerformanceProfileType.Balanced => "Profile_Balanced",
            PerformanceProfileType.Aggressive => "Profile_Aggressive",
            PerformanceProfileType.Experimental => "Profile_Experimental",
            _ => "Profile_Gaming"
        };
        public string? LaunchArguments { get; set; }
        public DateTime LastPlayed { get; set; }
        public DateTime LastDiscoveredAt { get; set; } = DateTime.Now;
        public bool IsCustom { get; set; } = false;

        public bool IsExecutableFound =>
            !string.IsNullOrEmpty(ExecutablePath) && File.Exists(ExecutablePath);

        public string DiscoveryBadge =>
            DiscoverySource.Equals("AutoDiscovered", StringComparison.OrdinalIgnoreCase)
                ? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
                    ? $"자동 검색됨 · {Launcher.ToUpperInvariant()}"
                    : $"AUTO DISCOVERED · {Launcher.ToUpperInvariant()}")
                : (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? "직접 추가" : "MANUAL");
    }
}
