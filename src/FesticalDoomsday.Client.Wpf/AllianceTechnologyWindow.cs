using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text;
using System.Text.Json;
using System.Globalization;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Wpf;

/// <summary>
/// WPF counterpart of the Avalonia Alliance Technology switch: one checkbox
/// (Alliance Technology Donate) and Apply at the bottom. Applying sends the
/// backend's alliance_tech_set command, which persists the choice and
/// starts/stops the fleet-wide hourly donation scheduler.
/// </summary>
public sealed class AllianceTechnologyWindow : Window
{
    private readonly CheckBox _techCheck = new();
    private readonly TextBlock _heading = new();
    private readonly TextBlock _description = new();
    private readonly TextBlock _statusTitle = new();
    private readonly TextBlock _statusText = new();
    private readonly Dictionary<string, (string Name, JsonElement Message)> _accountStatuses =
        new(StringComparer.OrdinalIgnoreCase);

    public AllianceTechnologyWindow() : this(AppLog.AllianceTechEnabled)
    {
    }

    public AllianceTechnologyWindow(bool initialEnabled)
    {
        Width = 760;
        MinWidth = 520;
        Height = 680;
        MinHeight = 440;
        MaxHeight = 900;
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

        _techCheck.IsChecked = initialEnabled;
        root.Children.Add(_techCheck);

        _statusTitle.FontWeight = FontWeights.Bold;
        _statusTitle.Margin = new Thickness(0, 12, 0, 8);
        root.Children.Add(_statusTitle);
        _statusText.TextWrapping = TextWrapping.Wrap;
        _statusText.FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono");
        var statusScroll = new ScrollViewer
        {
            Content = _statusText,
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        root.Children.Add(statusScroll);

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
            ApplyRequested?.Invoke(_techCheck.IsChecked == true);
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

    public void ApplyStatus(string accountId, string accountName, JsonElement message)
    {
        _accountStatuses[accountId] = (accountName, message.Clone());
        RenderStatus();
    }

    private void RenderStatus()
    {
        var lines = new StringBuilder();
        var groups = _accountStatuses
            .GroupBy(pair => GetNullableNumber(pair.Value.Message, "guild_id") is ulong guildId && guildId > 0
                ? $"guild:{guildId}"
                : $"account:{pair.Key}")
            .OrderBy(group => GetString(group.First().Value.Message, "guild_name") ??
                              group.First().Value.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var accounts = group.OrderBy(pair => pair.Value.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            var firstStatus = accounts[0].Value.Message;
            if (GetNullableNumber(firstStatus, "guild_id") is { } groupGuildId && groupGuildId > 0)
            {
                var guildName = GetString(firstStatus, "guild_name");
                if (string.IsNullOrWhiteSpace(guildName))
                    guildName = $"#{groupGuildId}";
                lines.AppendLine(Localizer.Instance.Format(
                    "AllianceTechStatusGroup", guildName, accounts.Length));
            }

            foreach (var account in accounts)
            {
                AppendAccountStatus(lines, account.Value.Name, account.Value.Message);
            }
            lines.AppendLine();
        }

        _statusText.Text = lines.ToString().TrimEnd();
    }

    private void AppendAccountStatus(StringBuilder lines, string name, JsonElement status)
    {
        if (!status.TryGetProperty("known", out var known) || known.ValueKind != JsonValueKind.True)
        {
            lines.AppendLine(Localizer.Instance.Format("AllianceTechStatusWaiting", name));
            return;
        }

        var markedName = GetString(status, "marked_name");
        if (string.IsNullOrWhiteSpace(markedName))
            markedName = Text("AllianceTechNoMarked");
        lines.AppendLine(Localizer.Instance.Format("AllianceTechStatusAccount",
            name, markedName, GetNumber(status, "chances_left")));

        var markedId = GetNumber(status, "marked_id");
        if (status.TryGetProperty("techs", out var techs) && techs.ValueKind == JsonValueKind.Array)
        {
            foreach (var tech in techs.EnumerateArray()
                         .OrderByDescending(tech => GetNumber(tech, "id") == markedId)
                         .ThenBy(tech => GetNumber(tech, "tab")))
            {
                var techName = GetString(tech, "name") ?? $"#{GetNumber(tech, "id")}";
                var isMarked = GetNumber(tech, "id") == markedId;
                var level = GetNullableNumber(tech, "level");
                var maxLevel = GetNumber(tech, "max_level");
                var progress = GetNullableNumber(tech, "progress");
                var required = GetNullableNumber(tech, "required");
                var canDonate = tech.TryGetProperty("can_donate", out var canDonateValue) &&
                                canDonateValue.ValueKind == JsonValueKind.True;
                var progressText = progress is { } current && required is { } needed && needed > 0
                    ? $"{Num(current)}/{Num(needed)} ({Num(GetNumber(tech, "remaining"))} {Text("AllianceTechProgressRemaining")})"
                    : Text("AllianceTechProgressUnknown");
                var fill = GetNullableInt(tech, "affordable_chances_to_fill");
                var fillText = fill is { } amount
                    ? Localizer.Instance.Format("AllianceTechCanFill", amount)
                    : string.Empty;
                var state = canDonate
                    ? Text("AllianceTechStatusReady")
                    : Localizer.Instance.Format("AllianceTechStatusBlocked",
                        Text("AllianceTechBlock_" + (GetString(tech, "blocked_reason") ?? "unknown")));
                lines.AppendLine(Localizer.Instance.Format("AllianceTechStatusRow",
                    isMarked ? "★ " : "  ",
                    techName,
                    level is { } knownLevel ? Num(knownLevel) : "?",
                    Num(maxLevel),
                    progressText,
                    fillText,
                    state));
            }
        }
    }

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
        Title = Text("AllianceTechnology");
        _heading.Text = Title;
        _description.Text = Text("AllianceTechnologyTip");
        _techCheck.Content = Text("AllianceTechDonate");
        _statusTitle.Text = Text("AllianceTechLiveStatus");
        _applyButton.Content = Text("Apply");
        RenderStatus();
    }

    private static string Text(string key) => Localizer.Instance[key];

    private static string? GetString(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static ulong GetNumber(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetUInt64(out var number) ? number : 0;

    private static ulong? GetNullableNumber(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetUInt64(out var number) ? number : null;

    private static int? GetNullableInt(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number) ? number : null;

    private static string Num(ulong value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
