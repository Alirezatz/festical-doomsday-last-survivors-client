using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Wpf;

/// <summary>
/// WPF counterpart of the Avalonia GrowUP form: choose what to upgrade
/// automatically (city buildings, the Research Lab queue, hero EXP feeding)
/// and press Start. The backend places missing buildings itself, waits out
/// each construction with the server's own queue times (buffs and alliance
/// help included), researches one technology at a time, feeds heroes from
/// the bag, and reports every step back through <see cref="ApplyState"/>;
/// the session history arrives through <see cref="ApplyStats"/>.
/// </summary>
public sealed class GrowUpWindow : Window
{
    private readonly AccountSession _account;
    private readonly CheckBox _cityCheck = new() { IsChecked = true };
    private readonly CheckBox _useBagResourcesCheck = new();
    private readonly CheckBox _researchCheck = new() { IsChecked = true };
    private readonly CheckBox _heroesCheck = new() { IsChecked = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _buff = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBlock _historyTitle = new();
    private readonly TextBlock _history = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _start = new();
    private readonly TextBlock _heading = new();
    private readonly TextBlock _description = new();
    private Func<string>? _statusText;
    private string _statusLevel = "info";
    private bool _running;
    private uint _kingdomBuffId;
    private double _bonusPercent;
    private long _bonusFlatSeconds;
    private JsonElement? _historyStats;

    public GrowUpWindow(AccountSession account)
    {
        _account = account;
        Width = 520;
        MinWidth = 460;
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
        root.Children.Add(_description);

        foreach (var check in new[] { _cityCheck, _researchCheck, _heroesCheck })
        {
            check.Checked += (_, _) => UpdateStartButton();
            check.Unchecked += (_, _) => UpdateStartButton();
            root.Children.Add(check);
        }
        _useBagResourcesCheck.Margin = new Thickness(22, 0, 0, 0);
        root.Children.Insert(root.Children.IndexOf(_researchCheck), _useBagResourcesCheck);

        _status.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_status);
        _buff.Margin = new Thickness(0, 4, 0, 0);
        root.Children.Add(_buff);

        _historyTitle.FontWeight = FontWeights.Bold;
        _historyTitle.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_historyTitle);
        _history.FontSize = 11.5;
        _history.FontFamily = MonoFont();
        _history.Margin = new Thickness(0, 4, 0, 0);
        root.Children.Add(_history);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        _start.Padding = new Thickness(18, 7, 18, 7);
        _start.MinWidth = 130;
        _start.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _start.Click += Start_Click;
        buttons.Children.Add(_start);
        root.Children.Add(buttons);
        Content = root;

        Localizer.Instance.LanguageChanged += LanguageChanged;
        ApplyLanguage();
        RebuildHistory();
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
        if (!account.IsConnected)
            SetStatus(() => Localizer.Instance["GrowUpConnectHint"], "error");
    }

    private static FontFamily MonoFont() =>
        new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono");

    /// <summary>The account this form belongs to.</summary>
    public AccountSession Account => _account;

    /// <summary>Raised by Start with the chosen targets (city, research, heroes).</summary>
    public event Action<AccountSession, bool, bool, bool, bool>? StartRequested;

    /// <summary>Raised by the same button while GrowUP is running.</summary>
    public event Action<AccountSession>? StopRequested;

    /// <summary>
    /// The backend's latest GrowUP state for this account: running flag,
    /// status key, the human-readable message, the kingdom buff summary, and
    /// the name-aware subject fields (building/tech/hero with from→to levels).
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
        _cityCheck.IsEnabled = !enabled;
        _researchCheck.IsEnabled = !enabled;
        _heroesCheck.IsEnabled = !enabled;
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
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() => ApplyStats(message.Clone())));
            return;
        }

        _historyStats = message.Clone();
        RebuildHistory();
    }

    private void RebuildHistory()
    {
        if (_historyStats is not { } stats)
        {
            _history.Text = Text("StatsNoData");
            return;
        }

        var known = stats.TryGetProperty("known", out var knownValue) &&
                    knownValue.ValueKind == JsonValueKind.True;
        if (!known)
        {
            _history.Text = Text("StatsNotConnected");
            return;
        }

        var lines = new List<(string Time, string Line)>();
        foreach (var upgrade in GetArray(stats, "upgrades"))
        {
            var name = GetString(upgrade, "building_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "building_type")}";
            var from = GetUlong(upgrade, "from_level");
            var to = GetUlong(upgrade, "level");
            lines.Add((GetString(upgrade, "t") ?? string.Empty,
                $"{FormatTime(GetString(upgrade, "t"))}  {name}: {(from > 0 ? $"{from} → {to}" : $"→ {to}")}"));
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
            _history.Text = Text("StatsNoData");
            return;
        }

        var builder = new StringBuilder();
        foreach (var line in lines.OrderByDescending(entry => entry.Time).Take(12))
            builder.AppendLine(line.Line);
        _history.Text = builder.ToString().TrimEnd();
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
        var persian = Localizer.Instance.IsPersian;
        FlowDirection = persian ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        Title = Text("GrowUpTitle");
        _heading.Text = Title;
        _description.Text = Text("GrowUpDescription");
        _cityCheck.Content = Text("GrowUpCity");
        _useBagResourcesCheck.Content = Text("GrowUpUseBagResources");
        _researchCheck.Content = Text("GrowUpResearch");
        _heroesCheck.Content = Text("GrowUpHeroes");
        _historyTitle.Text = Text("GrowUpHistory");
        UpdateStartButton();
        UpdateBuffText();
        RebuildHistory();
        if (_statusText is not null)
            SetStatus(_statusText, _statusLevel);
    }

    private void UpdateBuffText()
    {
        _buff.Visibility = _kingdomBuffId > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_kingdomBuffId == 0)
            return;
        var flat = _bonusFlatSeconds > 0 ? $", -{_bonusFlatSeconds}s" : string.Empty;
        _buff.Text = Localizer.Instance.Format(
            "GrowUpKingdomBuff",
            _kingdomBuffId,
            _bonusPercent.ToString("0.#", CultureInfo.InvariantCulture),
            flat);
    }

    private bool AnyTargetChecked =>
        _cityCheck.IsChecked == true || _researchCheck.IsChecked == true || _heroesCheck.IsChecked == true;

    private void UpdateStartButton()
    {
        _start.Content = Text(_running ? "GrowUpStop" : "GrowUpStart");
        _start.IsEnabled = _running || AnyTargetChecked;
        _useBagResourcesCheck.IsEnabled = !_running && _cityCheck.IsChecked == true;
    }

    private void SetStatus(Func<string> text, string level)
    {
        _statusText = text;
        _statusLevel = level;
        _status.Text = text();
        _status.Foreground = level switch
        {
            "success" => (Brush)Application.Current.FindResource("AccentLightTextBrush"),
            "error" => (Brush)Application.Current.FindResource("DangerTextBrush"),
            _ => (Brush)Application.Current.FindResource("MutedStrongBrush")
        };
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            StopRequested?.Invoke(_account);
            return;
        }
        if (AnyTargetChecked)
        {
            StartRequested?.Invoke(_account,
                _cityCheck.IsChecked == true,
                _researchCheck.IsChecked == true,
                _heroesCheck.IsChecked == true,
                _useBagResourcesCheck.IsChecked == true);
        }
    }

    private static string Text(string key) => Localizer.Instance[key];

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
