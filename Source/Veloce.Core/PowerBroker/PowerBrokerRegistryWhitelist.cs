using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace Veloce.Core.PowerBroker;

public sealed record WhitelistedRegistryRule(
    string OptimizerId, string SubKeyPath, string ValueName, RegistryValueKind ValueKind, int MinDword, int MaxDword);

public static class PowerBrokerRegistryWhitelist
{
    public static readonly IReadOnlyList<WhitelistedRegistryRule> Rules = new WhitelistedRegistryRule[]
    {
        new("Registry", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", RegistryValueKind.DWord, 0, 100),
        new("WindowsCopilot", @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", RegistryValueKind.DWord, 0, 1),
        new("WindowsRecall", @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", RegistryValueKind.DWord, 0, 1),
        new("WindowsWidgets", @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", RegistryValueKind.DWord, 0, 1),
        new("BuiltInAppAi", @"SOFTWARE\Policies\Microsoft\WindowsNotepad", "DisableAIFeatures", RegistryValueKind.DWord, 0, 1),
        new("BuiltInAppAi", @"SOFTWARE\Policies\Microsoft\Paint", "DisableCocreator", RegistryValueKind.DWord, 0, 1),
        new("BuiltInAppAi", @"SOFTWARE\Policies\Microsoft\Paint", "DisableImageCreator", RegistryValueKind.DWord, 0, 1),
        new("BuiltInAppAi", @"SOFTWARE\Policies\Microsoft\Paint", "DisableGenerativeFill", RegistryValueKind.DWord, 0, 1),
        new("WindowsUpdateDriverPolicy", @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", RegistryValueKind.DWord, 0, 1),
        new("WindowsUpdateNoAutoReboot", @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoRebootWithLoggedOnUsers", RegistryValueKind.DWord, 0, 1),
        new("OsTelemetryPolicy", @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", RegistryValueKind.DWord, 1, 3)
    };

    public static WhitelistedRegistryRule? FindRule(string? subKeyPath, string? valueName)
    {
        if (string.IsNullOrWhiteSpace(subKeyPath) || string.IsNullOrWhiteSpace(valueName)) return null;
        string path = subKeyPath.Trim().TrimStart('\\'), name = valueName.Trim();
        foreach (var rule in Rules)
            if (string.Equals(rule.SubKeyPath, path, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(rule.ValueName, name, StringComparison.OrdinalIgnoreCase))
                return rule;
        return null;
    }

    public static bool IsAllowed(string? subKeyPath, string? valueName, RegistryValueKind kind, string? serializedValue, bool deleteValue, out WhitelistedRegistryRule? rule)
    {
        rule = FindRule(subKeyPath, valueName);
        if (rule == null || kind != rule.ValueKind) return false;
        if (deleteValue) return string.IsNullOrEmpty(serializedValue);
        return int.TryParse(serializedValue, out int num) && num >= rule.MinDword && num <= rule.MaxDword;
    }

    public static bool IsAllowedForRestore(string? subKeyPath, string? valueName, RegistryValueKind kind, string? serializedValue, bool deleteValue, out WhitelistedRegistryRule? rule)
    {
        rule = FindRule(subKeyPath, valueName);
        if (rule == null || kind != rule.ValueKind) return false;
        return deleteValue ? string.IsNullOrEmpty(serializedValue) : int.TryParse(serializedValue, out _);
    }
}
