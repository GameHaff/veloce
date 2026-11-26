using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;

namespace Veloce.App.Converters;

public sealed class GameArtworkConverter : IValueConverter
{
    private readonly Dictionary<string, ImageSource> icons = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string path || !File.Exists(path)) return null;
        if (icons.TryGetValue(path, out var source)) return source;

        try
        {
            var largeIcons = new IntPtr[1];
            if (ExtractIconEx(path, 0, largeIcons, null, 1) != 1 || largeIcons[0] == IntPtr.Zero)
                return null;
            try
            {
                source = Imaging.CreateBitmapSourceFromHIcon(largeIcons[0], Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                if (icons.Count >= 96) icons.Clear();
                icons[path] = source;
                return source;
            }
            finally { DestroyIcon(largeIcons[0]); }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or ExternalException)
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[] largeIcons, IntPtr[]? smallIcons, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}

public sealed class ActiveGameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && values[0] is string id && values[1] is string active && id == active;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public static class DashboardDates
{
    public static DateTime NeverPlayed => DateTime.MinValue;
}

public sealed class RecentGameLabelConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && values[0] is DateTime played && played != DateTime.MinValue && values[1] is string format
            ? string.Format(culture, format, played)
            : string.Empty;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
