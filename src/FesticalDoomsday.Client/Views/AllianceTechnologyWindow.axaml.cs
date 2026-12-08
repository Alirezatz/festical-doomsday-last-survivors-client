using Avalonia.Controls;
using Avalonia.Interactivity;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The Alliance Technology switch: one checkbox (Alliance Technology
/// Donate) and Apply at the bottom. Applying persists the choice through
/// the backend's alliance_tech_set command, which saves it and starts or
/// stops the fleet-wide hourly donation scheduler.
/// </summary>
public partial class AllianceTechnologyWindow : Window
{
    public AllianceTechnologyWindow() : this(AppLog.AllianceTechEnabled)
    {
    }

    public AllianceTechnologyWindow(bool initialEnabled)
    {
        InitializeComponent();
        FlowDirection = Localizer.Instance.IsPersian
            ? Avalonia.Media.FlowDirection.RightToLeft
            : Avalonia.Media.FlowDirection.LeftToRight;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
        // The form has no window border; it is moved by pressing it anywhere.
        WindowDrag.Attach(this);
        AllianceTechCheck.IsChecked = initialEnabled;
    }

    /// <summary>Raised by Apply with the checkbox state.</summary>
    public event Action<bool>? ApplyRequested;

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsPersian
            ? Avalonia.Media.FlowDirection.RightToLeft
            : Avalonia.Media.FlowDirection.LeftToRight;
    }

    private void Apply_Click(object? sender, RoutedEventArgs e)
    {
        ApplyRequested?.Invoke(AllianceTechCheck.IsChecked == true);
        Close();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
