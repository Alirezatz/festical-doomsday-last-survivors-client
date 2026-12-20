using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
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
    private JsonElement? _queueState;
    private DateTime _nextQueueRefreshAtUtc = DateTime.MaxValue;
    private readonly DispatcherTimer _queueTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public GrowUpWindow() : this(null)
    {
    }

    public GrowUpWindow(AccountSession? account)
    {
        Account = account;
        InitializeComponent();
        if (account is not null)
            DataContext = account;
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        _queueTimer.Tick += QueueTimer_Tick;
        _queueTimer.Start();
        Closed += (_, _) =>
        {
            Localizer.Instance.LanguageChanged -= LanguageChanged;
            _queueTimer.Stop();
        };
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

    /// <summary>Raised when the live city queue should be refreshed from the server.</summary>
    public event Action<AccountSession>? QueueRefreshRequested;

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
        seconds >= 86400 ? $"{seconds / 86400}d {(seconds % 86400) / 3600}h" :
        seconds >= 3600 ? $"{seconds / 3600}h {(seconds % 3600) / 60}m" :
        seconds >= 60 ? $"{seconds / 60}m {seconds % 60}s" : $"{seconds}s";

    /// <summary>Session statistics push the upgrade history lines of this form.</summary>
    public void ApplyStats(JsonElement message)
    {
        _historyStats = message.Clone();
        RebuildHistory();
    }

    public void ApplyQueueState(JsonElement message)
    {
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

    private void RebuildHistory()
    {
        if (_historyStats is not { } stats)
        {
            HistoryText.Text = Localizer.Instance["StatsNoData"];
            return;
        }

        var sessionKnown = stats.TryGetProperty("known", out var knownValue) &&
                           knownValue.ValueKind == JsonValueKind.True;
        var cityHistory = GetArray(stats, "city_upgrade_history");
        var cityHistoryKnown = !stats.TryGetProperty("city_upgrade_history_known", out var historyKnownValue) ||
                               historyKnownValue.ValueKind == JsonValueKind.True;
        if (!sessionKnown && cityHistory.Count == 0 && !cityHistoryKnown)
        {
            HistoryText.Text = Localizer.Instance["StatsNotConnected"];
            return;
        }

        var lines = new List<(string Time, string Text)>();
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
                        $"{GetUlong(resource, "amount").ToString("N0", CultureInfo.CurrentCulture)}"))
                : Localizer.Instance["GrowUpHistoryCostUnknown"];
            if (cost.Length == 0)
                cost = Localizer.Instance["GrowUpHistoryCostFree"];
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
                        Localizer.Instance["GrowUpHistoryCostUnknown"])));
            }
        }

        if (sessionKnown)
        {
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
        }

        if (lines.Count == 0)
        {
            HistoryText.Text = Localizer.Instance["StatsNoData"];
            return;
        }

        var builder = new StringBuilder();
        foreach (var line in lines.OrderByDescending(entry => entry.Time))
            builder.AppendLine(line.Text);
        HistoryText.Text = builder.ToString().TrimEnd();
    }

    private void RebuildQueue()
    {
        if (_queueState is not { } state)
        {
            WorkersText.Text = Localizer.Instance["GrowUpQueueWaiting"];
            QueueText.Text = string.Empty;
            return;
        }

        if (!GetBoolean(state, "connected"))
        {
            WorkersText.Text = Localizer.Instance["GrowUpQueueDisconnected"];
            QueueText.Text = string.Empty;
            return;
        }

        if (!GetBoolean(state, "known"))
        {
            WorkersText.Text = Localizer.Instance["GrowUpQueueUnknown"];
            QueueText.Text = Localizer.Instance["GrowUpQueueUnknownDetail"];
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
            WorkersText.Text = Localizer.Instance.Format(
                "GrowUpWorkerSummary",
                workers.ToString("N0", CultureInfo.CurrentCulture),
                active.ToString("N0", CultureInfo.CurrentCulture),
                idle.ToString("N0", CultureInfo.CurrentCulture));
        }
        else
        {
            WorkersText.Text = Localizer.Instance.Format(
                "GrowUpWorkerCountUnknown",
                active.ToString("N0", CultureInfo.CurrentCulture));
        }

        var slots = GetArray(state, "worker_slots");
        if (slots.Count > 0)
        {
            QueueText.Text = string.Join(Environment.NewLine, slots.Select(slot =>
            {
                var worker = GetUlong(slot, "worker").ToString("N0", CultureInfo.CurrentCulture);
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
                        ? Localizer.Instance["GrowUpQueueEtaUnknown"]
                        : endTime <= now
                            ? Localizer.Instance["GrowUpQueueAwaitingUpdate"]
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
            QueueText.Text = Localizer.Instance["GrowUpQueueEmpty"];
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
                ? Localizer.Instance["GrowUpQueueEtaUnknown"]
                : endTime <= now
                    ? Localizer.Instance["GrowUpQueueAwaitingUpdate"]
                    : FormatEta(endTime - now);
            return Localizer.Instance.Format(
                "GrowUpQueueEntry",
                GetUlong(work, "worker").ToString("N0", CultureInfo.CurrentCulture),
                workers.ToString("N0", CultureInfo.CurrentCulture),
                buildingName + levelText,
                eta);
        });
        QueueText.Text = string.Join(Environment.NewLine, lines);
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
        if (Account is { } account)
            QueueRefreshRequested?.Invoke(account);
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        UpdateStartButton();
        UpdateBuffText();
        RebuildHistory();
        RebuildQueue();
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

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Close();
    }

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
