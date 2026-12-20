using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace FesticalDoomsday.Client.Services;

/// <summary>Binds an Avalonia control to one localized text key.</summary>
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        // The bound property is the language code: every language switch
        // raises its change notification, whatever the language.
        new Binding(nameof(Localizer.Language))
        {
            Source = Localizer.Instance,
            Mode = BindingMode.OneWay,
            Converter = new LocalizedTextConverter(Key)
        };

    private sealed class LocalizedTextConverter(string key) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            key is null ? string.Empty : Localizer.Instance[key];

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException("Localized text bindings are one-way.");
    }
}
