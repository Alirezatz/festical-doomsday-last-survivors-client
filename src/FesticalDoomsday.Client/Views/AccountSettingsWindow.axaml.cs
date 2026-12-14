using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public sealed record AccountSettingsResult(string CustomName, string HelpMode, bool AutoFarm, bool AutoCollectRewards,
    bool AllianceTechnology, bool Bounty, bool CustomServer);

public partial class AccountSettingsWindow : Window
{
    public AccountSettingsResult? Result { get; private set; }

    public AccountSettingsWindow() : this(new AccountSession(string.Empty), "human", false, false)
    {
    }

    public AccountSettingsWindow(AccountSession account, string helpMode,
        bool autoCollectRewards, bool allianceTechnology)
    {
        InitializeComponent();
        FlowDirection = Localizer.Instance.IsPersian
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        WindowDrag.Attach(this);
        AccountNameText.Text = account.Name;
        CustomNameTextBox.Text = !string.IsNullOrWhiteSpace(account.CustomName)
            ? account.CustomName
            : account.AccountId;

        AutoFarmSwitch.IsChecked = account.AutoFarm.Enabled;
        AutoCollectSwitch.IsChecked = autoCollectRewards;
        AllianceTechnologySwitch.IsChecked = allianceTechnology;
        BountySwitch.IsChecked = account.BountyOn;
        BountySwitch.IsEnabled = account.IsConnected;
        CustomServerSwitch.IsChecked = account.UseCustomServer;
        CustomServerLabelText.Text = string.IsNullOrWhiteSpace(account.CustomServerHost)
            ? Localizer.Instance["CustomServerLabelShort"]
            : $"{Localizer.Instance["CustomServerLabelShort"]} · {account.CustomServerHost}";

        HumanModeButton.IsChecked = helpMode == "human";
        FastModeButton.IsChecked = helpMode == "fast";
        InstantModeButton.IsChecked = helpMode == "instant";
        DisabledModeButton.IsChecked = helpMode == "disabled";

        Localizer.Instance.LanguageChanged += LanguageChanged;
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsPersian
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
    }

    private void Apply_Click(object? sender, RoutedEventArgs e)
    {
        var helpMode = HumanModeButton.IsChecked == true ? "human"
            : FastModeButton.IsChecked == true ? "fast"
            : InstantModeButton.IsChecked == true ? "instant"
            : "disabled";

        Result = new AccountSettingsResult(
            CustomNameTextBox.Text?.Trim() ?? string.Empty,
            helpMode,
            AutoFarmSwitch.IsChecked == true,
            AutoCollectSwitch.IsChecked == true,
            AllianceTechnologySwitch.IsChecked == true,
            BountySwitch.IsChecked == true,
            CustomServerSwitch.IsChecked == true);
        Close(Result);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(null);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Close(null);
    }
}
