using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Veloce.Core.Models;

namespace Veloce.App.Converters
{
    public class BoolToVisibilityConverter : IValueConverter
    {
        public bool CollapseWhenFalse { get; set; } = true;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b)
            {
                if (parameter?.ToString() == "Invert") b = !b;
                return b ? Visibility.Visible : (CollapseWhenFalse ? Visibility.Collapsed : Visibility.Hidden);
            }
            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StringToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value != null && parameter != null)
            {
                return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StateToColorConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var key = value switch
            {
                OptimizationState.Idle or OptimizationState.BoostActive or OptimizationState.Restored => "AccentGreenBrush",
                OptimizationState.Restoring => "AccentVioletBrush",
                OptimizationState.Error => "AccentRedBrush",
                OptimizationState.RecoveryRequired => "AccentOrangeBrush",
                _ => "AccentBlueBrush"
            };
            return Application.Current?.TryFindResource(key) ?? Binding.DoNothing;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>
    /// Converts an <see cref="OptimizationRiskLevel"/> to a localized Korean risk
    /// badge label (Safe -&gt; 안전, Advanced -&gt; 주의, Experimental -&gt; 고급).
    /// Text conversion only; <see cref="RiskToColorConverter"/> still owns the color.
    /// </summary>
    public class RiskToTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var loc = Veloce.Core.Localization.LocalizationManager.Instance;
            if (value is OptimizationRiskLevel risk)
            {
                return risk switch
                {
                    OptimizationRiskLevel.Safe => loc["Opt_Risk_Safe"],
                    OptimizationRiskLevel.Advanced => loc["Opt_Risk_Advanced"],
                    OptimizationRiskLevel.Experimental => loc["Opt_Risk_Experimental"],
                    _ => loc["Opt_Status_Default"]
                };
            }
            return loc["Opt_Status_Default"];
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class RiskToColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is OptimizationRiskLevel risk)
            {
                return risk switch
                {
                    OptimizationRiskLevel.Safe => new SolidColorBrush(Color.FromRgb(16, 185, 129)),
                    OptimizationRiskLevel.Advanced => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                    OptimizationRiskLevel.Experimental => new SolidColorBrush(Color.FromRgb(239, 68, 68)),
                    _ => new SolidColorBrush(Color.FromRgb(156, 163, 175))
                };
            }
            return new SolidColorBrush(Color.FromRgb(156, 163, 175));
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class BoolToToggleTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b)
            {
                return b ? "ON" : "OFF";
            }
            return "OFF";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }
    public class CountToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int count = value is int i ? i : 0;
            bool isEmpty = count == 0;
            if (parameter?.ToString() == "Empty")
            {
                return isEmpty ? Visibility.Visible : Visibility.Collapsed;
            }
            return isEmpty ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }


    public class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b) return !b;
            return false;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b) return !b;
            return false;
        }
    }

    public class InvertBoolConverter : InverseBoolConverter { }
    public class StatusBgConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string status = value?.ToString() ?? "";
            string key = "BadgeUnknownBgBrush";
            if (status.Contains("보호됨") || status.Contains("Protected")) key = "BadgeProtectedBgBrush";
            else if (status.Contains("유지") || status.Contains("Keep")) key = "BadgeKeepBgBrush";
            else if (status.Contains("선택 사항") || status.Contains("Optional")) key = "BadgeOptionalBgBrush";
            else if (status.Contains("제거 고려") || status.Contains("Consider Removal")) key = "BadgeRemovalBgBrush";
            
            return Application.Current?.TryFindResource(key) ?? new SolidColorBrush(Color.FromRgb(42, 46, 53));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class StatusTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string status = value?.ToString() ?? "";
            string key = "BadgeUnknownTextBrush";
            if (status.Contains("보호됨") || status.Contains("Protected")) key = "BadgeProtectedTextBrush";
            else if (status.Contains("유지") || status.Contains("Keep")) key = "BadgeKeepTextBrush";
            else if (status.Contains("선택 사항") || status.Contains("Optional")) key = "BadgeOptionalTextBrush";
            else if (status.Contains("제거 고려") || status.Contains("Consider Removal")) key = "BadgeRemovalTextBrush";
            
            return Application.Current?.TryFindResource(key) ?? new SolidColorBrush(Color.FromRgb(156, 163, 175));
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }
}
