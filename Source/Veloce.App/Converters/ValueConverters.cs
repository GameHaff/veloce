using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Veloce.Core.Models;

namespace Veloce.App.Converters;

public class BoolToVisibilityConverter : IValueConverter
{
    public bool CollapseWhenFalse { get; set; } = true;
    public object Convert(object value, Type t, object p, CultureInfo c) => value is bool b
        ? ((p?.ToString() == "Invert" ? !b : b) ? Visibility.Visible : (CollapseWhenFalse ? Visibility.Collapsed : Visibility.Hidden))
        : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public class StringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        (p == null ? !string.IsNullOrWhiteSpace(value?.ToString()) : value != null && string.Equals(value.ToString(), p.ToString(), StringComparison.OrdinalIgnoreCase))
            ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

internal interface IThemeAwareConverter { }

internal static class BrushHelper
{
    internal static SolidColorBrush CreateFrozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    internal static SolidColorBrush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

public class StateToColorConverter : IValueConverter, IThemeAwareConverter
{
    public object? Convert(object value, Type t, object p, CultureInfo c) => Application.Current?.TryFindResource(value switch
    {
        OptimizationState.Idle or OptimizationState.BoostActive or OptimizationState.Restored => "AccentGreenBrush",
        OptimizationState.Restoring => "AccentVioletBrush",
        OptimizationState.Error => "AccentRedBrush",
        OptimizationState.RecoveryRequired => "AccentOrangeBrush",
        _ => "AccentBlueBrush"
    }) ?? Binding.DoNothing;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public class RiskToColorConverter : IValueConverter, IThemeAwareConverter
{
    private static readonly SolidColorBrush SafeFallback = BrushHelper.CreateFrozen(21, 128, 61);
    private static readonly SolidColorBrush AdvancedFallback = BrushHelper.CreateFrozen(180, 83, 9);
    private static readonly SolidColorBrush ExperimentalFallback = BrushHelper.CreateFrozen(185, 28, 28);
    private static readonly SolidColorBrush UnknownFallback = BrushHelper.CreateFrozen(71, 85, 105);

    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        (string resourceKey, SolidColorBrush fallback) = value is OptimizationRiskLevel risk ? risk switch
        {
            OptimizationRiskLevel.Safe => ("RiskSafeBgBrush", SafeFallback),
            OptimizationRiskLevel.Advanced => ("RiskAdvancedBgBrush", AdvancedFallback),
            OptimizationRiskLevel.Experimental => ("RiskExperimentalBgBrush", ExperimentalFallback),
            _ => ("RiskUnknownBgBrush", UnknownFallback)
        } : ("RiskUnknownBgBrush", UnknownFallback);

        return Application.Current?.TryFindResource(resourceKey) ?? fallback;
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public class BoolToToggleTextConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? "ON" : "OFF";
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        ((value is int i ? i : 0) == 0) == (p?.ToString() == "Empty") ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is bool b && !b;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => value is bool b && !b;
}

public class InvertBoolConverter : InverseBoolConverter { }

public class StringEqualsConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) =>
        string.Equals(value?.ToString(), p?.ToString(), StringComparison.OrdinalIgnoreCase);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

internal static class BadgeLookup
{
    internal static object Resolve(object? value, string suffix, Color fallback)
    {
        string s = value?.ToString() ?? "";
        string prefix = s.Contains("보호") || s.Contains("제거 불가") || s.Contains("필수 구성요소") || s.Contains("Protected", StringComparison.OrdinalIgnoreCase) ? "BadgeProtected" :
            s.Contains("유지") || s.Contains("Keep", StringComparison.OrdinalIgnoreCase) ? "BadgeKeep" :
            s.Contains("선택 사항") || s.Contains("Optional", StringComparison.OrdinalIgnoreCase) ? "BadgeOptional" :
            s.Contains("제거 고려") || s.Contains("Consider Removal", StringComparison.OrdinalIgnoreCase) ? "BadgeRemoval" : "BadgeUnknown";
        return Application.Current?.TryFindResource(prefix + suffix) ?? BrushHelper.CreateFrozen(fallback);
    }
}

public class StatusBgConverter : IValueConverter, IThemeAwareConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => BadgeLookup.Resolve(value, "BgBrush", Color.FromRgb(42, 46, 53));
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public class StatusTextConverter : IValueConverter, IThemeAwareConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => BadgeLookup.Resolve(value, "TextBrush", Color.FromRgb(156, 163, 175));
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public class MetricSeverityConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        if (value is double d && !double.IsNaN(d) && !double.IsInfinity(d))
        {
            if (d >= 90.0) return "Critical";
            if (d >= 75.0) return "Warning";
        }
        return "Normal";
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public class LogLevelConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        string s = value?.ToString() ?? string.Empty;
        if (s.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase) || s.Contains("[FATAL]", StringComparison.OrdinalIgnoreCase)) return "Error";
        if (s.Contains("[WARN]", StringComparison.OrdinalIgnoreCase) || s.Contains("[WARNING]", StringComparison.OrdinalIgnoreCase)) return "Warn";
        return "Info";
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}

public class StripLeadingEmojiConverter : IValueConverter
{
    private static bool IsEmojiOrSymbolRune(System.Text.Rune rune)
    {
        int v = rune.Value;
        return v is (>= 0x1F300 and <= 0x1FAFF) or (>= 0x2600 and <= 0x27BF) or 0xFE0F;
    }

    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        string s = value?.ToString()?.TrimStart() ?? string.Empty;
        if (s.Length == 0) return string.Empty;
        int offset = 0;
        bool stripped = false;
        while (offset < s.Length)
        {
            if (System.Text.Rune.DecodeFromUtf16(s.AsSpan(offset), out var rune, out int consumed) == System.Buffers.OperationStatus.Done
                && IsEmojiOrSymbolRune(rune))
            {
                offset += consumed;
                stripped = true;
                continue;
            }
            break;
        }
        return stripped ? s[offset..].TrimStart() : s;
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}
