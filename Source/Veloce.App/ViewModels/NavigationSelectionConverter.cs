using System;
using System.Globalization;
using System.Windows.Data;

namespace Veloce.App.ViewModels;

public sealed class NavigationSelectionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Equals(value, parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
