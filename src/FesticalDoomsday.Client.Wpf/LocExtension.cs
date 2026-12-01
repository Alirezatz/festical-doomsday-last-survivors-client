using System.Windows.Data;
using System.Windows.Markup;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Wpf;

[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]")
        {
            Source = Localizer.Instance,
            Mode = BindingMode.OneWay
        }.ProvideValue(serviceProvider);
}
