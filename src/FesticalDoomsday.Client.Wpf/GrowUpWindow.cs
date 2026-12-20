using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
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
    private readonly TextBlock _workers = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _queue = new() { TextWrapping = TextWrapping.Wrap };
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
    private JsonElement? _queueState;
    private DateTime _nextQueueRefreshAtUtc = DateTime.MaxValue;
    private readonly DispatcherTimer _queueTimer = new() { Interval = TimeSpan.FromSeconds(1) };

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

        _workers.Margin = new Thickness(0, 10, 0, 0);
        root.Children.Add(_workers);
        _queue.FontSize = 11.5;
        _queue.FontFamily = MonoFont();
        _queue.Margin = new Thickness(0, 2, 0, 0);
        root.Children.Add(_queue);

        _historyTitle.FontWeight = FontWeights.Bold;
        _historyTitle.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_historyTitle);
        _history.FontSize = 11.5;
        _history.FontFamily = MonoFont();
        _history.Margin = new Thickness(0, 4, 0, 0);
        root.Children.Add(new ScrollViewer
        {
            Content = _history,
            MaxHeight = 180,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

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
        _queueTimer.Tick += QueueTimer_Tick;
        _queueTimer.Start();
        Closed += (_, _) =>
        {
            Localizer.Instance.LanguageChanged -= LanguageChanged;
            _queueTimer.Stop();
        };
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

    /// <summary>Raised when the live city queue should be refreshed from the server.</summary>
    public event Action<AccountSession>? QueueRefreshRequested;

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
        seconds >= 86400 ? $"{seconds / 86400}d {(seconds % 86400) / 3600}h" :
        seconds >= 3600 ? $"{seconds / 3600}h {(seconds % 3600) / 60}m" :
        seconds >= 60 ? $"{seconds / 60}m {seconds % 60}s" : $"{seconds}s";

    /// <summary>Live construction queue (workers/slots) pushed by the backend.</summary>
    public void ApplyQueueState(JsonElement message)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(() => ApplyQueueState(message.Clone())));
            return;
        }

        _queueState = message.Clone();
        _nextQueueRefreshAtUtc = DateTime.UtcNow.AddSeconds(30);
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var work in GetArray(message, "works"))
        {
            var endTime = GetUlong(work, "end_time");
            if (endTime > now && endTime <= (ulong)DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                var completion = DateTimeOffset.FromUnixTimeSeconds((long)endTime).UtcDateTime;
                if (completion < _nextQueueRefreshAtUtc)
                    _nextQueueRefreshAtUtc = completion;
            }
        }

        RebuildQueue();
    }

    private void RebuildQueue()
    {
        if (_queueState is not { } state)
        {
            _workers.Text = Text("GrowUpQueueWaiting");
            _queue.Text = string.Empty;
            return;
        }

        if (!GetBoolean(state, "connected"))
        {
            _workers.Text = Text("GrowUpQueueDisconnected");
            _queue.Text = string.Empty;
            return;
        }

        if (!GetBoolean(state, "known"))
        {
            _workers.Text = Text("GrowUpQueueUnknown");
            _queue.Text = Text("GrowUpQueueUnknownDetail");
            return;
        }

        var workers = GetUlong(state, "worker_count");
        var works = GetArray(state, "works");
        var workerCountKnown = state.TryGetProperty("worker_count_known", out var workerCountKnownValue)
            ? workerCountKnownValue.ValueKind == JsonValueKind.True
            : state.TryGetProperty("worker_count", out var workerCountValue) &&
              workerCountValue.ValueKind == JsonValueKind.Number;
        var now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var activeWorks = works
            .Where(work =>
            {
                var endTime = GetUlong(work, "end_time");
                return endTime == 0 || endTime > now;
            })
            .ToArray();
        var active = (ulong)activeWorks.Length;
        if (workerCountKnown)
        {
            var idle = state.TryGetProperty("idle_count", out var idleValue) &&
                       idleValue.ValueKind == JsonValueKind.Number
                ? GetUlong(state, "idle_count")
                : workers > active ? workers - active : 0;
            _workers.Text = Localizer.Instance.Format(
                "GrowUpWorkerSummary",
                workers.ToString("N0", CultureInfo.InvariantCulture),
                active.ToString("N0", CultureInfo.InvariantCulture),
                idle.ToString("N0", CultureInfo.InvariantCulture));
        }
        else
        {
            _workers.Text = Localizer.Instance.Format(
                "GrowUpWorkerCountUnknown",
                active.ToString("N0", CultureInfo.InvariantCulture));
        }

        var slots = GetArray(state, "worker_slots");
        if (slots.Count > 0)
        {
            _queue.Text = string.Join(Environment.NewLine, slots.Select(slot =>
            {
                var worker = GetUlong(slot, "worker").ToString("N0", CultureInfo.InvariantCulture);
                var status = GetString(slot, "state");
                if (status is "working" or "awaiting_update")
                {
                    var buildingName = GetString(slot, "building_name") ??
                                       $"#{GetUlong(slot, "building_id")}";
                    var level = GetUlong(slot, "building_level");
                    if (level > 0)
                        buildingName += Localizer.Instance.Format("GrowUpQueueCurrentLevel", level);
                    var endTime = GetUlong(slot, "end_time");
                    var eta = endTime == 0
                        ? Text("GrowUpQueueEtaUnknown")
                        : endTime <= now
                            ? Text("GrowUpQueueAwaitingUpdate")
                            : FormatEta(endTime - now);
                    return Localizer.Instance.Format("GrowUpQueueSlotWorking", worker, buildingName, eta);
                }

                if (status == "idle")
                    return Localizer.Instance.Format("GrowUpQueueSlotIdle", worker);
                if (status == "temporary")
                {
                    var remaining = GetUlong(slot, "unlock_remaining_seconds");
                    return Localizer.Instance.Format(
                        "GrowUpQueueSlotTemporary",
                        worker,
                        FormatEta(remaining));
                }

                var statusKey = status switch
                {
                    "locked" => "GrowUpQueueSlotLocked",
                    "vip_unknown" => "GrowUpQueueSlotVipUnknown",
                    _ => "GrowUpQueueSlotUnknown"
                };
                return Localizer.Instance.Format(statusKey, worker);
            }));
            return;
        }

        if (works.Count == 0)
        {
            _queue.Text = Text("GrowUpQueueEmpty");
            return;
        }

        var lines = works.Select(work =>
        {
            var buildingName = GetString(work, "building_name") ??
                               $"#{GetUlong(work, "building_id")}";
            var level = GetUlong(work, "building_level");
            var levelText = level > 0
                ? Localizer.Instance.Format("GrowUpQueueCurrentLevel", level)
                : string.Empty;
            var endTime = GetUlong(work, "end_time");
            var eta = endTime == 0
                ? Text("GrowUpQueueEtaUnknown")
                : endTime <= now
                    ? Text("GrowUpQueueAwaitingUpdate")
                    : FormatEta(endTime - now);
            return Localizer.Instance.Format(
                "GrowUpQueueEntry",
                GetUlong(work, "worker").ToString("N0", CultureInfo.InvariantCulture),
                workers.ToString("N0", CultureInfo.InvariantCulture),
                buildingName + levelText,
                eta);
        });
        _queue.Text = string.Join(Environment.NewLine, lines);
    }

    private void QueueTimer_Tick(object? sender, EventArgs e)
    {
        RebuildQueue();
        if (_queueState is not { } state ||
            !GetBoolean(state, "connected") ||
            DateTime.UtcNow < _nextQueueRefreshAtUtc)
        {
            return;
        }

        _nextQueueRefreshAtUtc = DateTime.UtcNow.AddSeconds(30);
        QueueRefreshRequested?.Invoke(_account);
    }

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

        var sessionKnown = stats.TryGetProperty("known", out var knownValue) &&
                           knownValue.ValueKind == JsonValueKind.True;
        var cityHistory = GetArray(stats, "city_upgrade_history");
        var cityHistoryKnown = !stats.TryGetProperty("city_upgrade_history_known", out var historyKnownValue) ||
                               historyKnownValue.ValueKind == JsonValueKind.True;
        if (!sessionKnown && cityHistory.Count == 0 && !cityHistoryKnown)
        {
            _history.Text = Text("StatsNotConnected");
            return;
        }

        var lines = new List<(string Time, string Line)>();
        foreach (var upgrade in cityHistory)
        {
            var name = GetString(upgrade, "building_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "building_type")}";
            var from = GetUlong(upgrade, "from_level");
            var to = GetUlong(upgrade, "level");
            var cost = GetBoolean(upgrade, "cost_known")
                ? string.Join(" · ", GetArray(upgrade, "resources")
                    .Select(resource =>
                        $"{GetString(resource, "name") ?? $"#{GetUlong(resource, "id")}"} " +
                        $"{GetUlong(resource, "amount").ToString("N0", CultureInfo.InvariantCulture)}"))
                : Text("GrowUpHistoryCostUnknown");
            if (cost.Length == 0)
                cost = Text("GrowUpHistoryCostFree");
            var levels = from > 0 ? $"{from} → {to}" : $"→ {to}";
            var costLabel = !GetBoolean(upgrade, "cost_known")
                ? "GrowUpHistoryUnverifiedCost"
                : GetString(upgrade, "cost_source") == "server"
                    ? "GrowUpHistoryServerCost"
                    : "GrowUpHistoryCost";
            lines.Add((GetString(upgrade, "t") ?? string.Empty,
                $"{FormatTime(GetString(upgrade, "t"))}  {name}: {levels}{Environment.NewLine}    " +
                Localizer.Instance.Format(costLabel, cost)));
        }

        if (cityHistory.Count == 0 && sessionKnown)
        {
            foreach (var upgrade in GetArray(stats, "upgrades"))
            {
                var name = GetString(upgrade, "building_name");
                if (string.IsNullOrEmpty(name))
                    name = $"#{GetUlong(upgrade, "building_type")}";
                var from = GetUlong(upgrade, "from_level");
                var to = GetUlong(upgrade, "level");
                lines.Add((GetString(upgrade, "t") ?? string.Empty,
                    $"{FormatTime(GetString(upgrade, "t"))}  {name}: {from} → {to}{Environment.NewLine}    " +
                    Localizer.Instance.Format(
                        "GrowUpHistoryCost",
                        Text("GrowUpHistoryCostUnknown"))));
            }
        }

        if (!sessionKnown)
        {
            // City history is account-local and survives a dropped session;
            // session-only sections (research/heroes) stay hidden until known.
            FinishHistory(lines);
            return;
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

        FinishHistory(lines);
    }

    private void FinishHistory(List<(string Time, string Line)> lines)
    {
        if (lines.Count == 0)
        {
            _history.Text = Text("StatsNoData");
            return;
        }

        var builder = new StringBuilder();
        foreach (var line in lines.OrderByDescending(entry => entry.Time))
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
        var rightToLeft = Localizer.Instance.IsRightToLeft;
        FlowDirection = rightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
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
        RebuildQueue();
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

    private static bool GetBoolean(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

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
