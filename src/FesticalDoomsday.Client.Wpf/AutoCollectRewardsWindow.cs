using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Wpf;

/// <summary>
/// WPF counterpart of the Avalonia Auto Collect Rewards switch: one checkbox
/// (Alliance Gift Collect) and Apply at the bottom. Applying sends the
/// backend's gift_collect_set command, which persists the choice and
/// starts/stops the fleet-wide 30-minute collection scheduler.
/// </summary>
public sealed class AutoCollectRewardsWindow : Window
{
    private readonly CheckBox _giftCheck = new();
    private readonly TextBlock _heading = new();
    private readonly TextBlock _description = new();

    public AutoCollectRewardsWindow() : this(AppLog.GiftCollectEnabled)
    {
    }

    public AutoCollectRewardsWindow(bool initialEnabled)
    {
        Width = 520;
        MinWidth = 440;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("WindowBackgroundBrush");
        Foreground = (Brush)Application.Current.FindResource("InkBrush");

        var root = new StackPanel { Margin = new Thickness(22) };
        _heading.FontSize = 19;
        _heading.FontWeight = FontWeights.Bold;
        _heading.Margin = new Thickness(0, 0, 0, 6);
        root.Children.Add(_heading);
        _description.Margin = new Thickness(0, 0, 0, 14);
        _description.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(_description);

        _giftCheck.IsChecked = initialEnabled;
        root.Children.Add(_giftCheck);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var apply = new Button
        {
            Padding = new Thickness(18, 7, 18, 7),
            MinWidth = 130,
            Style = (Style)Application.Current.FindResource("PrimaryButton")
        };
        apply.Click += (_, _) =>
        {
            ApplyRequested?.Invoke(_giftCheck.IsChecked == true);
            Close();
        };
        buttons.Children.Add(apply);
        root.Children.Add(buttons);
        Content = root;
        _applyButton = apply;

        Localizer.Instance.LanguageChanged += LanguageChanged;
        ApplyLanguage();
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
    }

    private readonly Button _applyButton;

    /// <summary>Raised by Apply with the checkbox state.</summary>
    public event Action<bool>? ApplyRequested;

    private void LanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(ApplyLanguage));
            return;
        }
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        var rightToLeft = Localizer.Instance.IsRightToLeft;
        FlowDirection = rightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        Title = Text("AutoCollectRewards");
        _heading.Text = Title;
        _description.Text = Text("AutoCollectRewardsTip");
        _giftCheck.Content = Text("AllianceGiftCollect");
        _applyButton.Content = Text("Apply");
    }

    private static string Text(string key) => Localizer.Instance[key];
}
