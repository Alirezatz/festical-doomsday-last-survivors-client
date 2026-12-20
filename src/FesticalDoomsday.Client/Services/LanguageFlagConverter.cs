using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// Loads the flag image of a language for the language picker: the flag code
/// of <see cref="LanguageInfo"/> to <c>Assets/Flags/{code}.png</c>. A language
/// without an image shows no flag instead of failing.
/// </summary>
public sealed class LanguageFlagConverter : IValueConverter
{
    public static LanguageFlagConverter Instance { get; } = new();

    private static readonly Dictionary<string, Bitmap?> Cache = new();

    public static Bitmap? Flag(string? flagCode)
    {
        if (string.IsNullOrWhiteSpace(flagCode))
            return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(flagCode, out var cached))
                return cached;
            Bitmap? bitmap;
            try
            {
                var assembly = typeof(LanguageFlagConverter).Assembly.GetName().Name;
                var uri = new Uri($"avares://{assembly}/Assets/Flags/{flagCode}.png");
                using var stream = AssetLoader.Open(uri);
                bitmap = new Bitmap(stream);
            }
            catch (Exception)
            {
                bitmap = null;
            }
            Cache[flagCode] = bitmap;
            return bitmap;
        }
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Flag(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException("Flag images are one-way.");
}
