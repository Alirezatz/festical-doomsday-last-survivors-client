using Avalonia.Controls;
using Avalonia.Interactivity;
using FesticalDoomsday.Client.Services;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The Alliance Technology switch: one checkbox (Alliance Technology
/// Donate) and Apply at the bottom. Applying persists the choice through
/// the backend's alliance_tech_set command, which saves it and starts or
/// stops the fleet-wide hourly donation scheduler.
/// </summary>
public partial class AllianceTechnologyWindow : Window
{
    private readonly Dictionary<string, (string Name, JsonElement Message)> _accountStatuses =
        new(StringComparer.OrdinalIgnoreCase);

    public AllianceTechnologyWindow() : this(AppLog.AllianceTechEnabled)
    {
    }

    public AllianceTechnologyWindow(bool initialEnabled)
    {
        InitializeComponent();
        FlowDirection = Localizer.Instance.IsRightToLeft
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

        StatusText.Text = lines.ToString().TrimEnd();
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
        foreach (var tech in GetArray(status, "techs")
                     .OrderByDescending(tech => GetNumber(tech, "id") == markedId)
                     .ThenBy(tech => GetNumber(tech, "tab")))
        {
            var techName = GetString(tech, "name") ?? $"#{GetNumber(tech, "id")}";
            var isMarked = GetNumber(tech, "id") == markedId;
            var level = GetNullableNumber(tech, "level");
            var maxLevel = GetNumber(tech, "max_level");
            var progress = GetNullableNumber(tech, "progress");
            var required = GetNullableNumber(tech, "required");
            var canDonate = GetBool(tech, "can_donate");
            var progressText = progress is { } current && required is { } needed && needed > 0
                ? $"{Num(current)}/{Num(needed)} ({Num(GetNumber(tech, "remaining"))} {Text("AllianceTechProgressRemaining")})"
                : Text("AllianceTechProgressUnknown");
            var fill = GetNullableInt(tech, "affordable_chances_to_fill");
            var fillText = fill is { } amount
                ? Localizer.Instance.Format("AllianceTechCanFill", amount)
                : string.Empty;
            var stateText = canDonate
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
                stateText));
        }
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? Avalonia.Media.FlowDirection.RightToLeft
            : Avalonia.Media.FlowDirection.LeftToRight;
        RenderStatus();
    }

    private void Apply_Click(object? sender, RoutedEventArgs e)
    {
        ApplyRequested?.Invoke(AllianceTechCheck.IsChecked == true);
        Close();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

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

    private static bool GetBool(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private static IReadOnlyList<JsonElement> GetArray(JsonElement element, string key)
    {
        if (!element.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Array)
            return Array.Empty<JsonElement>();
        return value.EnumerateArray().ToArray();
    }

    private static string Num(ulong value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Text(string key) => Localizer.Instance[key];
}
