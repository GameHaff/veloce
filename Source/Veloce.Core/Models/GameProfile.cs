using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using Veloce.Core.Localization;

namespace Veloce.Core.Models;

public class GameProfile
{
    public const string KeepCurrentPowerPlan = "unchanged";
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string Launcher { get; set; } = "Manual";
    public string DiscoverySource { get; set; } = "Manual";
    public string InstallationDirectory { get; set; } = string.Empty;
    public bool AutoBoost { get; set; }
    public bool AutoRestore { get; set; } = true;
    public bool IsEnabled { get; set; } = true;
    public ProcessPriorityLevel Priority { get; set; } = ProcessPriorityLevel.Unchanged;
    public string PowerPlanGuid { get; set; } = KeepCurrentPowerPlan;
    public PerformanceProfileType ProfileType { get; set; } = PerformanceProfileType.Gaming;
    public bool DisableMouseAcceleration { get; set; }
    public string? LaunchArguments { get; set; }
    public DateTime LastPlayed { get; set; }
    public DateTime LastDiscoveredAt { get; set; } = DateTime.Now;
    public bool IsCustom { get; set; }
    public List<string> KeepSessionAliveProcessNames { get; set; } = [];

    [JsonIgnore]
    public string PriorityDisplay => Priority == ProcessPriorityLevel.Unchanged ? LocalizationManager.Instance["Games_ProfileKeepCurrent"] :
        LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? Priority switch { ProcessPriorityLevel.High => "높음", ProcessPriorityLevel.AboveNormal => "보통 이상", ProcessPriorityLevel.Normal => "보통", _ => Priority.ToString() }
            : Priority.ToString();

    public GameProfile Copy()
    {
        var copy = (GameProfile)MemberwiseClone();
        copy.KeepSessionAliveProcessNames = KeepSessionAliveProcessNames is { Count: > 0 } ? [.. KeepSessionAliveProcessNames] : [];
        return copy;
    }

    [JsonIgnore]
    public bool IsExecutableFound => !string.IsNullOrEmpty(ExecutablePath) && File.Exists(ExecutablePath);

    [JsonIgnore]
    public string DiscoveryBadge => DiscoverySource.Equals("AutoDiscovered", StringComparison.OrdinalIgnoreCase)
        ? (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? $"자동 검색됨 · {Launcher.ToUpperInvariant()}" : $"AUTO DISCOVERED · {Launcher.ToUpperInvariant()}")
        : (LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? "직접 추가" : "MANUAL");
}

public sealed record GameProfileSettings(bool AutoBoost, bool AutoRestore, ProcessPriorityLevel Priority, string PowerPlanGuid, bool DisableMouseAcceleration = false)
{
    public static GameProfileSettings From(GameProfile p) => new(p.AutoBoost, p.AutoRestore, p.Priority, p.PowerPlanGuid, p.DisableMouseAcceleration);
    public void ApplyTo(GameProfile p) => (p.AutoBoost, p.AutoRestore, p.Priority, p.PowerPlanGuid, p.DisableMouseAcceleration) = (AutoBoost, AutoRestore, Priority, PowerPlanGuid, DisableMouseAcceleration);
}
