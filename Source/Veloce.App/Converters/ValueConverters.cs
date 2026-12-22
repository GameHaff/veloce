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

public class StateToColorConverter : IValueConverter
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

public class RiskToColorConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => new SolidColorBrush(value is OptimizationRiskLevel risk ? risk switch
    {
        OptimizationRiskLevel.Safe => Color.FromRgb(16, 185, 129),
        OptimizationRiskLevel.Advanced => Color.FromRgb(245, 158, 11),
        OptimizationRiskLevel.Experimental => Color.FromRgb(239, 68, 68),
        _ => Color.FromRgb(156, 163, 175)
    } : Color.FromRgb(156, 163, 175));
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
        string prefix = s.Contains("보호") || s.Contains("Protected", StringComparison.OrdinalIgnoreCase) ? "BadgeProtected" :
            s.Contains("유지") || s.Contains("Keep", StringComparison.OrdinalIgnoreCase) ? "BadgeKeep" :
            s.Contains("선택 사항") || s.Contains("Optional", StringComparison.OrdinalIgnoreCase) ? "BadgeOptional" :
            s.Contains("제거 고려") || s.Contains("Consider Removal", StringComparison.OrdinalIgnoreCase) ? "BadgeRemoval" : "BadgeUnknown";
        return Application.Current?.TryFindResource(prefix + suffix) ?? new SolidColorBrush(fallback);
    }
}

public class StatusBgConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => BadgeLookup.Resolve(value, "BgBrush", Color.FromRgb(42, 46, 53));
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public class StatusTextConverter : IValueConverter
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
    private static readonly string[] Prefixes = ["💡", "⚠️", "⚠", "🎯"];

    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        string s = value?.ToString()?.TrimStart() ?? string.Empty;
        foreach (var prefix in Prefixes)
        {
            if (s.StartsWith(prefix, StringComparison.Ordinal))
                return s[prefix.Length..].TrimStart();
        }
        return s;
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => Binding.DoNothing;
}
