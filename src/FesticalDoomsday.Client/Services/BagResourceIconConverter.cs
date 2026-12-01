using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FesticalDoomsday.Client.Services;

public sealed class BagResourceIconConverter : IValueConverter
{
    private static readonly Dictionary<string, Bitmap?> Cache = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var resource = value as string;
        if (string.IsNullOrEmpty(resource))
            return null;
        if (Cache.TryGetValue(resource, out var cached))
            return cached;

        var file = resource switch
        {
            "food" => "Food.png",
            "wood" => "Wood.png",
            "steel" => "Steel.png",
            "oil" => "Oil.png",
            _ => null
        };
        if (file is null)
            return null;

        try
        {
            using var stream = AssetLoader.Open(
                new Uri($"avares://FesticalDoomsdayClient/Assets/{file}"));
            var bitmap = new Bitmap(stream);
            Cache[resource] = bitmap;
            return bitmap;
        }
        catch (Exception)
        {
            Cache[resource] = null;
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
