using System.Windows;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Wpf;

/// <summary>
/// One row of the language picker: the language and the pack URI of its flag
/// (Assets/Flags, included as a WPF resource).
/// </summary>
public sealed class LanguageOption
{
    public LanguageOption(LanguageInfo info)
    {
        Info = info;
        FlagSource = new Uri($"pack://application:,,,/FesticalDoomsdayClient.Wpf;component/flags/{info.Flag}.png", UriKind.Absolute);
    }

    public LanguageInfo Info { get; }

    public string NativeName => Info.NativeName;

    public Uri FlagSource { get; }
}
