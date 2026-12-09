using System.Globalization;
using Avalonia.Data.Converters;

namespace FesticalDoomsday.Client.Services;

public sealed class SidebarFontWeightConverter : IValueConverter
{
    public static SidebarFontWeightConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SidebarDepthMarginConverter : IValueConverter
{
    public static SidebarDepthMarginConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int depth && depth > 0
            ? new Avalonia.Thickness(depth * 14, 0, 0, 0)
            : new Avalonia.Thickness(0);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

