using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public sealed record AccountSettingsResult(string CustomName, string HelpMode, bool AutoFarm,
    bool Bounty, bool Refinery, bool CustomServer);

public partial class AccountSettingsWindow : Window
{
    public AccountSettingsResult? Result { get; private set; }

    public AccountSettingsWindow() : this(new AccountSession(string.Empty))
    {
    }

    public AccountSettingsWindow(AccountSession account)
    {
        InitializeComponent();
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        WindowDrag.Attach(this);
        AccountNameText.Text = account.Name;
        CustomNameTextBox.Text = !string.IsNullOrWhiteSpace(account.CustomName)
            ? account.CustomName
            : account.AccountId;

        AutoFarmSwitch.IsChecked = account.AutoFarm.Enabled;
        BountySwitch.IsChecked = account.BountyAutoEnabled;
        RefinerySwitch.IsChecked = account.RefineryAutoEnabled;
        CustomServerSwitch.IsChecked = account.UseCustomServer;
        CustomServerLabelText.Text = string.IsNullOrWhiteSpace(account.CustomServerHost)
            ? Localizer.Instance["CustomServerLabelShort"]
            : $"{Localizer.Instance["CustomServerLabelShort"]} · {account.CustomServerHost}";

        HumanModeButton.IsChecked = account.AllianceHelpMode == "human";
        FastModeButton.IsChecked = account.AllianceHelpMode == "fast";
        InstantModeButton.IsChecked = account.AllianceHelpMode == "instant";
        DisabledModeButton.IsChecked = account.AllianceHelpMode == "disabled";

        Localizer.Instance.LanguageChanged += LanguageChanged;
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsRightToLeft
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
            BountySwitch.IsChecked == true,
            RefinerySwitch.IsChecked == true,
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
