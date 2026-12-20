using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The 📊 form of one account, built like the other account forms (rounded
/// card, header tile, section cards): everything the backend tracked since
/// the account connected — Power growth with its change history, the four
/// bag resources against their at-connect baseline, what returning gathering
/// marches brought home, Alliance Fort claims, and the building upgrades seen. Growth figures are
/// bold green (red when negative) so the change reads at a glance.
/// </summary>
public partial class AccountStatsWindow : Window
{
    private JsonElement? _stats;

    public AccountStatsWindow()
        : this(null)
    {
    }

    public AccountStatsWindow(AccountSession? account)
    {
        Account = account;
        InitializeComponent();
        if (account is not null)
            DataContext = account;
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
        // The form has no window border; it is moved by pressing it anywhere.
        WindowDrag.Attach(this);
        Rebuild();
    }

    /// <summary>The account this form belongs to.</summary>
    public AccountSession? Account { get; }

    /// <summary>Raised by the Refresh button; the owner re-asks the backend.</summary>
    public event Action<AccountSession>? RefreshRequested;

    /// <summary>Replies arrive as <c>account_stats</c> backend events.</summary>
    public void ApplyStats(JsonElement message)
    {
        _stats = message.Clone();
        Rebuild();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void RefreshButton_Click(object? sender, RoutedEventArgs e)
    {
        if (Account is not null)
            RefreshRequested?.Invoke(Account);
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        Rebuild();
    }

    private void Rebuild()
    {
        if (_stats is not { } stats)
        {
            ShowEmpty(Text("StatsNoData"));
            return;
        }

        var known = stats.TryGetProperty("known", out var knownValue) &&
                    knownValue.ValueKind == JsonValueKind.True;
        if (!known)
        {
            ShowEmpty(Text("StatsNotConnected"));
            return;
        }

        BodyPanel.IsVisible = true;
        EmptyText.IsVisible = false;

        ConnectedText.Text =
            $"{Text("StatsConnectedSince")}: {FormatTime(GetString(stats, "connected_since"))}" +
            $"   ·   {Text("StatsDuration")}: {FormatDuration(GetDouble(stats, "duration_seconds"))}";

        // ---- Power ---------------------------------------------------------
        var baselineMight = GetUlong(stats, "baseline_might");
        var currentMight = GetUlong(stats, "current_might");
        PowerNowText.Text = Num(currentMight);
        PowerBaseText.Text = $"{Num(baselineMight)} · {Text("StatsBaseline")}";
        SetGrowth(PowerGrowthText, currentMight, baselineMight);

        var powerChanges = new StringBuilder();
        foreach (var sample in GetArray(stats, "power_samples"))
        {
            var delta = GetLong(sample, "delta");
            if (delta == 0)
                continue;
            powerChanges.AppendLine(
                $"{FormatTime(GetString(sample, "t"))}  {Num(GetUlong(sample, "might"))}  ({Signed(delta)})");
        }

        PowerChangesText.Text = powerChanges.Length == 0
            ? Text("StatsNoData")
            : powerChanges.ToString().TrimEnd();

        // ---- Resources -----------------------------------------------------
        var gathered = new Dictionary<string, ulong>
        {
            ["food"] = GetUlong(stats, "gathered_food"),
            ["wood"] = GetUlong(stats, "gathered_wood"),
            ["steel"] = GetUlong(stats, "gathered_steel"),
            ["oil"] = GetUlong(stats, "gathered_oil")
        };
        var totalGathered = gathered.Values.Aggregate(0UL, (sum, value) =>
            sum > ulong.MaxValue - value ? ulong.MaxValue : sum + value);

        SetResource(stats, "food", FoodNowText, FoodGrowthText, FoodGatheredText, FoodFortText,
            gathered["food"], GetFortResourceAmount(stats, Protocol.FoodSubType), totalGathered);
        SetResource(stats, "wood", WoodNowText, WoodGrowthText, WoodGatheredText, WoodFortText,
            gathered["wood"], GetFortResourceAmount(stats, Protocol.WoodSubType), totalGathered);
        SetResource(stats, "steel", SteelNowText, SteelGrowthText, SteelGatheredText, SteelFortText,
            gathered["steel"], GetFortResourceAmount(stats, Protocol.SteelSubType), totalGathered);
        SetResource(stats, "oil", OilNowText, OilGrowthText, OilGatheredText, OilFortText,
            gathered["oil"], GetFortResourceAmount(stats, Protocol.OilSubType), totalGathered);

        // ---- Gathered marches ----------------------------------------------
        GatherSummaryText.Text =
            $"{Num(GetUlong(stats, "gather_marches"))} {Text("StatsMarchReturns")} · {Num(totalGathered)}";
        var gathers = GetArray(stats, "recent_gathers");
        if (gathers.Count == 0)
        {
            GathersText.Text = Text("StatsNoData");
        }
        else
        {
            var lines = new StringBuilder();
            for (var index = gathers.Count - 1; index >= 0; index--)
            {
                var gather = gathers[index];
                var slot = GetLong(gather, "slot");
                var slotText = slot >= 0 ? $" ({Text("StatsSlot")} {slot + 1})" : string.Empty;
                lines.AppendLine(
                    $"{FormatTime(GetString(gather, "t"))}  +{Num(GetUlong(gather, "amount"))} " +
                    $"{ResourceName(GetLong(gather, "sub_type"))}{slotText}");
            }

            GathersText.Text = lines.ToString().TrimEnd();
        }

        // ---- Alliance Fort claims ------------------------------------------
        var fortTotals = GetArray(stats, "alliance_fort_resources");
        var totalText = string.Join(", ", fortTotals
            .Where(resource => GetUlong(resource, "amount") > 0)
            .Select(FormatFortResource));
        var claimCount = GetUlong(stats, "alliance_fort_claim_count");
        AllianceFortClaimsSummaryText.Text =
            $"{Num(claimCount)} {Text("StatsClaimsThisSession")}" +
            (totalText.Length > 0 ? $" · {Text("StatsTotal")}: {totalText}" : string.Empty);

        var claims = GetArray(stats, "alliance_fort_claims");
        if (claims.Count == 0)
        {
            AllianceFortClaimsText.Text = Text("StatsNoData");
        }
        else
        {
            var lines = new StringBuilder();
            for (var index = claims.Count - 1; index >= 0; index--)
            {
                var claim = claims[index];
                var rewards = string.Join(", ", GetArray(claim, "resources")
                    .Select(FormatFortResource));
                lines.AppendLine($"{FormatTime(GetString(claim, "t"))}  {rewards}");
            }

            AllianceFortClaimsText.Text = lines.ToString().TrimEnd();
        }

        // ---- Latest Alliance Technology donation pass ----------------------
        AllianceTechDonationsText.Text = AllianceTechDonationLines(stats);

        // ---- Upgrades --------------------------------------------------------
        UpgradesText.Text = UpgradeLines(stats, "upgrades", upgrade =>
        {
            var name = GetString(upgrade, "building_name");
            if (string.IsNullOrEmpty(name))
                name = $"{Text("StatsBuilding")} #{GetUlong(upgrade, "building_type")}";
            var from = GetUlong(upgrade, "from_level");
            var to = GetUlong(upgrade, "level");
            return $"{name}: {(from > 0 ? $"{from} → {to}" : $"→ {to}")}";
        });

        ResearchUpgradesText.Text = UpgradeLines(stats, "research_upgrades", upgrade =>
        {
            var name = GetString(upgrade, "tech_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "tech_id")}";
            return $"{name}: {GetUlong(upgrade, "from_level")} → {GetUlong(upgrade, "level")}";
        });

        HeroUpgradesText.Text = UpgradeLines(stats, "hero_upgrades", upgrade =>
        {
            var name = GetString(upgrade, "hero_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "hero_id")}";
            return $"{name}: {GetUlong(upgrade, "from_level")} → {GetUlong(upgrade, "level")}";
        });
    }

    private string AllianceTechDonationLines(JsonElement stats)
    {
        var donations = GetArray(stats, "alliance_tech_donations");
        if (donations.Count == 0)
            return Text("StatsNoData");

        var lines = new StringBuilder();
        foreach (var donation in donations)
        {
            var name = GetString(donation, "tech_name");
            if (string.IsNullOrWhiteSpace(name))
                name = $"#{GetUlong(donation, "tech_id")}";
            var skill = GetBool(donation, "is_skill");
            var detail = Localizer.Instance.Format("StatsAllianceTechDonationLine",
                Num(GetUlong(donation, "count")),
                name,
                GetUlong(donation, "level"),
                skill ? $" · {Text("StatsSkill")}" : string.Empty);
            lines.AppendLine($"{FormatTime(GetString(donation, "t"))}  {detail}");
        }

        return lines.ToString().TrimEnd();
    }

    /// <summary>Newest-first "HH:mm:ss  subject: from → to" lines for one upgrade array.</summary>
    private string UpgradeLines(JsonElement stats, string arrayName, Func<JsonElement, string> subjectLine)
    {
        var upgrades = GetArray(stats, arrayName);
        if (upgrades.Count == 0)
            return Text("StatsNoData");

        var lines = new StringBuilder();
        for (var index = upgrades.Count - 1; index >= 0; index--)
        {
            var upgrade = upgrades[index];
            lines.AppendLine($"{FormatTime(GetString(upgrade, "t"))}  {subjectLine(upgrade)}");
        }

        return lines.ToString().TrimEnd();
    }

    private void ShowEmpty(string text)
    {
        BodyPanel.IsVisible = false;
        EmptyText.Text = text;
        EmptyText.IsVisible = true;
        ConnectedText.Text = string.Empty;
    }

    private void SetResource(
        JsonElement stats,
        string key,
        TextBlock nowText,
        TextBlock growthText,
        TextBlock gatheredText,
        TextBlock fortText,
        ulong gatheredAmount,
        ulong fortAmount,
        ulong totalGathered)
    {
        var baseline = GetUlong(stats, "baseline_" + key);
        var current = GetUlong(stats, "current_" + key);
        nowText.Text = Num(current);
        SetGrowth(growthText, current, baseline);
        fortText.Text = $"+{Num(fortAmount)} {Text("StatsFromAllianceFort")}";
        fortText.Foreground = fortAmount > 0 ? AccentBrush() : MutedBrush();

        if (gatheredAmount == 0)
        {
            gatheredText.Text = $"+0 {Text("StatsGathered")}";
            gatheredText.Foreground = MutedBrush();
            gatheredText.FontWeight = FontWeight.Normal;
            return;
        }

        var share = totalGathered == 0
            ? "—"
            : (gatheredAmount * 100.0 / totalGathered).ToString("0.0", CultureInfo.InvariantCulture) + "%";
        gatheredText.Text = $"+{Num(gatheredAmount)} {Text("StatsGathered")} ({share})";
        gatheredText.Foreground = AccentBrush();
        gatheredText.FontWeight = FontWeight.Bold;
    }

    /// <summary>Bold green growth when positive, bold red when negative, muted at zero.</summary>
    private void SetGrowth(TextBlock target, ulong current, ulong baseline)
    {
        var delta = unchecked((long)current) - unchecked((long)baseline);
        target.Text = $"{Signed(delta)} ({PercentChange(current, baseline)})";
        target.FontWeight = FontWeight.Bold;
        target.Foreground = delta > 0 ? AccentBrush() : delta < 0 ? DangerBrush() : MutedBrush();
    }

    private static IBrush AccentBrush() => FindBrush("AccentBrush");
    private static IBrush DangerBrush() => FindBrush("DangerTextBrush");
    private static IBrush MutedBrush() => FindBrush("MutedBrush");

    private static IBrush FindBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : Brushes.Gray;

    private static string ResourceName(long subType)
    {
        if (subType == Protocol.FoodSubType) return Localizer.Instance["FoodLabel"];
        if (subType == Protocol.WoodSubType) return Localizer.Instance["WoodLabel"];
        if (subType == Protocol.SteelSubType) return Localizer.Instance["SteelLabel"];
        if (subType == Protocol.OilSubType) return Localizer.Instance["OilLabel"];
        return $"#{subType}";
    }

    private static ulong GetFortResourceAmount(JsonElement stats, uint subType)
    {
        ulong total = 0;
        foreach (var resource in GetArray(stats, "alliance_fort_resources"))
        {
            if (GetUlong(resource, "res_type") != Protocol.BasicResourceType ||
                GetUlong(resource, "sub_type") != subType)
                continue;
            var amount = GetUlong(resource, "amount");
            total = total > ulong.MaxValue - amount ? ulong.MaxValue : total + amount;
        }
        return total;
    }

    private static string FormatFortResource(JsonElement resource) =>
        $"{Num(GetUlong(resource, "amount"))} " +
        ResourceName(GetUlong(resource, "res_type"), GetUlong(resource, "sub_type"));

    private static string ResourceName(ulong resType, ulong subType) =>
        resType == Protocol.BasicResourceType
            ? ResourceName(unchecked((long)subType))
            : $"#{resType}:{subType}";

    private static string Num(ulong value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Signed(long delta) =>
        delta.ToString("+#,##0;-#,##0;0", CultureInfo.InvariantCulture);

    private static string PercentChange(ulong current, ulong baseline)
    {
        if (baseline == 0)
            return "—";
        var percent = (unchecked((long)current) - unchecked((long)baseline)) * 100.0 / baseline;
        return percent.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "%";
    }

    private static string FormatDuration(double seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        if (span.TotalDays >= 1)
            return $"{(int)span.TotalDays}d {span.Hours:00}:{span.Minutes:00}:{span.Seconds:00}";
        return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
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

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static long GetLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;

    private static double GetDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : 0;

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

    private static string Text(string key) => Localizer.Instance[key];
}
