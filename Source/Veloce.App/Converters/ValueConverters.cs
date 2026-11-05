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

    /// <summary>
    /// Binds a navigation RadioButton's IsChecked to MainViewModel.CurrentView. Checking the button by
    /// any means (mouse, keyboard, UI Automation "Select") switches the view, and switching the view
    /// from code checks the matching button.
    /// </summary>
    public class ViewKeyToCheckedConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => string.Equals(value as string, parameter as string, StringComparison.Ordinal);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true && parameter is string key ? key : Binding.DoNothing;
    }

    /// <summary>
    /// Binds a RadioButton's IsChecked to an enum property: checked when the value equals the
    /// ConverterParameter name; checking it sets the property to that value.
    /// </summary>
    public class EnumToCheckedConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value != null && string.Equals(value.ToString(), parameter as string, StringComparison.Ordinal);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is true && parameter is string name)
            {
                var enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
                if (enumType.IsEnum && Enum.TryParse(enumType, name, out var parsed)) return parsed!;
            }
            return Binding.DoNothing;
        }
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
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is OptimizationState state)
            {
                return state switch
                {
                    OptimizationState.BoostActive => new SolidColorBrush(Color.FromRgb(16, 185, 129)), // Emerald
                    OptimizationState.Boosting => new SolidColorBrush(Color.FromRgb(0, 210, 255)), // Cyan
                    OptimizationState.Snapshotting => new SolidColorBrush(Color.FromRgb(0, 180, 216)),
                    OptimizationState.Detecting => new SolidColorBrush(Color.FromRgb(245, 158, 11)), // Amber
                    OptimizationState.Restoring => new SolidColorBrush(Color.FromRgb(147, 51, 234)), // Purple
                    OptimizationState.Error => new SolidColorBrush(Color.FromRgb(239, 68, 68)), // Red
                    OptimizationState.RecoveryRequired => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                    _ => new SolidColorBrush(Color.FromRgb(0, 210, 255)) // Cyan
                };
            }
            return new SolidColorBrush(Color.FromRgb(156, 163, 175));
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
