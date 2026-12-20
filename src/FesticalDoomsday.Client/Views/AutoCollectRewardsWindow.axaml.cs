using Avalonia.Controls;
using Avalonia.Interactivity;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The Auto Collect Rewards switch: one checkbox (Alliance Gift Collect)
/// and Apply at the bottom. Applying persists the choice through the
/// backend's gift_collect_set command, which saves it and starts/stops the
/// fleet-wide 30-minute collection scheduler.
/// </summary>
public partial class AutoCollectRewardsWindow : Window
{
    public AutoCollectRewardsWindow() : this(AppLog.GiftCollectEnabled)
    {
    }

    public AutoCollectRewardsWindow(bool initialEnabled)
    {
        InitializeComponent();
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? Avalonia.Media.FlowDirection.RightToLeft
            : Avalonia.Media.FlowDirection.LeftToRight;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
        // The form has no window border; it is moved by pressing it anywhere.
        WindowDrag.Attach(this);
        GiftCollectCheck.IsChecked = initialEnabled;
    }

    /// <summary>Raised by Apply with the checkbox state.</summary>
    public event Action<bool>? ApplyRequested;

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? Avalonia.Media.FlowDirection.RightToLeft
            : Avalonia.Media.FlowDirection.LeftToRight;
    }

    private void Apply_Click(object? sender, RoutedEventArgs e)
    {
        ApplyRequested?.Invoke(GiftCollectCheck.IsChecked == true);
        Close();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
