using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The GrowUP form of one account: choose what to upgrade automatically
/// (city buildings, the Research Lab queue, hero EXP feeding) and press
/// Start. The backend upgrades buildings in priority order (placing missing
/// ones itself), waits out each construction with the server's own queue
/// times, researches one technology at a time, feeds heroes from the bag,
/// and reports every step back through <see cref="ApplyState"/>; the session
/// upgrade history arrives through <see cref="ApplyStats"/>.
/// </summary>
public partial class GrowUpWindow : Window
{
    private Func<string>? _statusText;
    private string _statusLevel = "info";
    private bool _running;
    private uint _kingdomBuffId;
    private double _bonusPercent;
    private long _bonusFlatSeconds;
    private JsonElement? _historyStats;

    public GrowUpWindow() : this(null)
    {
    }

    public GrowUpWindow(AccountSession? account)
    {
        Account = account;
        InitializeComponent();
        if (account is not null)
            DataContext = account;
        FlowDirection = Localizer.Instance.IsPersian
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
        // The form has no window border; it is moved by pressing it anywhere.
        WindowDrag.Attach(this);

        UpdateStartButton();
        RebuildHistory();
        if (account is { IsConnected: false })
            SetStatus(() => Localizer.Instance["GrowUpConnectHint"], "error");
    }

    /// <summary>The account this form belongs to.</summary>
    public AccountSession? Account { get; }

    /// <summary>Raised by Start with the chosen targets (city, research, heroes).</summary>
    public event Action<AccountSession, bool, bool, bool, bool>? StartRequested;

    /// <summary>Raised by the same button while GrowUP is running.</summary>
    public event Action<AccountSession>? StopRequested;

    /// <summary>
    /// The backend's latest GrowUP state for this account: running flag,
    /// status key, the human-readable message, the kingdom buff summary, and
    /// the name-aware subject fields (building/tech/hero with from→to levels)
    /// used to compose a localized status line.
    /// </summary>
    public void ApplyState(
        bool enabled,
        string status,
        string message,
        uint kingdomBuffId,
        double bonusPercent,
        long bonusFlatSeconds,
        uint buildingType = 0,
        uint level = 0,
        uint fromLevel = 0,
        string buildingName = "",
        string techName = "",
        string heroName = "",
        ulong etaSeconds = 0)
    {
        _running = enabled;
        _kingdomBuffId = kingdomBuffId;
        _bonusPercent = bonusPercent;
        _bonusFlatSeconds = bonusFlatSeconds;
        CityCheck.IsEnabled = !enabled;
        ResearchCheck.IsEnabled = !enabled;
        HeroesCheck.IsEnabled = !enabled;
        UpdateStartButton();
        SetStatus(() => ComposeStatus(status, message, level, fromLevel, buildingName, techName, heroName, etaSeconds),
            status is "error" or "blocked" ? "error" : "info");
        UpdateBuffText();
    }

    private static string ComposeStatus(
        string status,
        string message,
        uint level,
        uint fromLevel,
        string buildingName,
        string techName,
        string heroName,
        ulong etaSeconds)
    {
        var eta = etaSeconds > 0 ? $" · {FormatEta(etaSeconds)}" : string.Empty;
        if (buildingName.Length > 0 &&
            status is "upgrading" or "waiting_build" or "creating")
        {
            return Localizer.Instance.Format("GrowUpBuildingWorking", buildingName, fromLevel, level) + eta;
        }

        if (techName.Length > 0 && status is "researching" or "waiting_research")
            return Localizer.Instance.Format("GrowUpTechWorking", techName, level) + eta;
        if (heroName.Length > 0 && status is "hero_upgrading" or "waiting_heroes")
            return Localizer.Instance.Format("GrowUpHeroWorking", heroName, level) + eta;
        return message;
    }

    private static string FormatEta(ulong seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}h {(seconds % 3600) / 60}m" :
        seconds >= 60 ? $"{seconds / 60}m {seconds % 60}s" : $"{seconds}s";

    /// <summary>Session statistics push the upgrade history lines of this form.</summary>
    public void ApplyStats(JsonElement message)
    {
        _historyStats = message.Clone();
        RebuildHistory();
    }

    private void RebuildHistory()
    {
        if (_historyStats is not { } stats)
        {
            HistoryText.Text = Localizer.Instance["StatsNoData"];
            return;
        }

        var known = stats.TryGetProperty("known", out var knownValue) &&
                    knownValue.ValueKind == JsonValueKind.True;
        if (!known)
        {
            HistoryText.Text = Localizer.Instance["StatsNotConnected"];
            return;
        }

        var lines = new List<(string Time, string Text)>();
        foreach (var upgrade in GetArray(stats, "upgrades"))
        {
            var name = GetString(upgrade, "building_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "building_type")}";
            var from = GetUlong(upgrade, "from_level");
            var to = GetUlong(upgrade, "level");
            var levels = from > 0 ? $"{from} → {to}" : $"→ {to}";
            lines.Add((GetString(upgrade, "t") ?? string.Empty,
                $"{FormatTime(GetString(upgrade, "t"))}  {name}: {levels}"));
        }

        foreach (var upgrade in GetArray(stats, "research_upgrades"))
        {
            var name = GetString(upgrade, "tech_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "tech_id")}";
            lines.Add((GetString(upgrade, "t") ?? string.Empty,
                $"{FormatTime(GetString(upgrade, "t"))}  {name}: {GetUlong(upgrade, "from_level")} → {GetUlong(upgrade, "level")}"));
        }

        foreach (var upgrade in GetArray(stats, "hero_upgrades"))
        {
            var name = GetString(upgrade, "hero_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "hero_id")}";
            lines.Add((GetString(upgrade, "t") ?? string.Empty,
                $"{FormatTime(GetString(upgrade, "t"))}  {name}: {GetUlong(upgrade, "from_level")} → {GetUlong(upgrade, "level")}"));
        }

        if (lines.Count == 0)
        {
            HistoryText.Text = Localizer.Instance["StatsNoData"];
            return;
        }

        var builder = new StringBuilder();
        foreach (var line in lines.OrderByDescending(entry => entry.Time).Take(12))
            builder.AppendLine(line.Text);
        HistoryText.Text = builder.ToString().TrimEnd();
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsPersian
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        UpdateStartButton();
        UpdateBuffText();
        RebuildHistory();
        if (_statusText is not null)
            SetStatus(_statusText, _statusLevel);
    }

    private void UpdateBuffText()
    {
        BuffText.IsVisible = _kingdomBuffId > 0;
        if (_kingdomBuffId == 0)
            return;
        var flat = _bonusFlatSeconds > 0 ? $", -{_bonusFlatSeconds}s" : string.Empty;
        BuffText.Text = Localizer.Instance.Format(
            "GrowUpKingdomBuff",
            _kingdomBuffId,
            _bonusPercent.ToString("0.#", CultureInfo.InvariantCulture),
            flat);
    }

    private bool AnyTargetChecked =>
        CityCheck.IsChecked == true || ResearchCheck.IsChecked == true || HeroesCheck.IsChecked == true;

    private void UpdateStartButton()
    {
        var text = Localizer.Instance[_running ? "GrowUpStop" : "GrowUpStart"];
        StartButton.Content = text;
        AutomationProperties.SetName(StartButton, text);
        StartButton.IsEnabled = _running || AnyTargetChecked;
        UseBagResourcesCheck.IsEnabled = !_running && CityCheck.IsChecked == true;
    }

    private void SetStatus(Func<string> text, string level)
    {
        _statusText = text;
        _statusLevel = level;
        StatusText.Text = text();
        StatusText.Foreground = level switch
        {
            "success" => Brush("AccentLightTextBrush"),
            "error" => Brush("DangerTextBrush"),
            _ => Brush("MutedStrongBrush")
        };
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    // ---- events ------------------------------------------------------------

    private void TargetCheck_Changed(object? sender, RoutedEventArgs e) => UpdateStartButton();

    private void StartButton_Click(object? sender, RoutedEventArgs e)
    {
        if (Account is not { } account)
            return;
        if (_running)
        {
            StopRequested?.Invoke(account);
            return;
        }
        if (AnyTargetChecked)
        {
            StartRequested?.Invoke(account,
                CityCheck.IsChecked == true,
                ResearchCheck.IsChecked == true,
                HeroesCheck.IsChecked == true,
                UseBagResourcesCheck.IsChecked == true);
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private static string FormatTime(string? iso)
    {
        if (string.IsNullOrEmpty(iso) ||
            !DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when))
        {
            return "—";
        }

        return when.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static ulong GetUlong(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetUInt64(out var number) ? number : 0;

    private static List<JsonElement> GetArray(JsonElement element, string name)
    {
        var result = new List<JsonElement>();
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                result.Add(item);
        }

        return result;
    }
}
