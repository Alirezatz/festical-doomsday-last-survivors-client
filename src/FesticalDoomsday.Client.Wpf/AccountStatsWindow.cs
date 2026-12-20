using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Wpf;

/// <summary>
/// WPF counterpart of the Avalonia 📊 form, built like the other account
/// forms (header tile, section cards): everything the backend tracked since
/// the account connected — Power growth with its change history, the four
/// bag resources against their at-connect baseline, what returning gathering
/// marches brought home, Alliance Fort claims, and the building upgrades seen. Growth figures are
/// bold green (red when negative) so the change reads at a glance.
/// </summary>
public sealed class AccountStatsWindow : Window
{
    private sealed class ResourceTile
    {
        public required TextBlock Now { get; init; }
        public required TextBlock Growth { get; init; }
        public required TextBlock Gathered { get; init; }
        public required TextBlock Fort { get; init; }
    }

    private readonly TextBlock _heading = new();
    private readonly TextBlock _subtitle = new();
    private readonly TextBlock _powerLabel = new();
    private readonly TextBlock _resourcesTitle = new();
    private readonly TextBlock _gathersTitle = new();
    private readonly TextBlock _fortClaimsTitle = new();
    private readonly TextBlock _allianceTechDonationsTitle = new();
    private TextBlock _powerChangesTitle = new();
    private TextBlock _upgradesTitle = new();
    private TextBlock _researchUpgradesTitle = new();
    private TextBlock _heroUpgradesTitle = new();
    private readonly Dictionary<string, string> _tileLabelKeys = new();
    private readonly Dictionary<string, TextBlock> _tileLabels = new();
    private readonly TextBlock _emptyText = new();
    private readonly StackPanel _bodyPanel = new();
    private readonly TextBlock _powerNow = new();
    private readonly TextBlock _powerBase = new();
    private readonly TextBlock _powerGrowth = new();
    private readonly Dictionary<string, ResourceTile> _tiles = new();
    private readonly TextBlock _gatherSummary = new();
    private readonly TextBlock _gathers = new();
    private readonly TextBlock _fortClaimsSummary = new();
    private readonly TextBlock _fortClaims = new();
    private readonly TextBlock _allianceTechDonations = new();
    private readonly TextBlock _powerChanges = new();
    private readonly TextBlock _upgrades = new();
    private readonly TextBlock _researchUpgrades = new();
    private readonly TextBlock _heroUpgrades = new();
    private readonly TextBlock _connected = new();
    private readonly Button _refreshButton = new();
    private JsonElement? _stats;

    public AccountStatsWindow(AccountSession account)
    {
        Account = account;
        Width = 700;
        MinWidth = 540;
        MaxHeight = 840;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("WindowBackgroundBrush");
        Foreground = (Brush)Application.Current.FindResource("InkBrush");

        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- header (tile + title + account), like the other forms ----
        var header = new Grid { VerticalAlignment = VerticalAlignment.Center };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tile = new Border
        {
            Width = 50,
            Height = 50,
            CornerRadius = new CornerRadius(15),
            Background = (Brush)Application.Current.FindResource("AccentLightBrush"),
            BorderBrush = (Brush)Application.Current.FindResource("LineStrongBrush"),
            BorderThickness = new Thickness(1)
        };
        tile.Child = new TextBlock
        {
            Text = "📊",
            FontSize = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(tile);
        var titles = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _heading.FontSize = 20;
        _heading.FontWeight = FontWeights.Bold;
        titles.Children.Add(_heading);
        _subtitle.FontSize = 12;
        _subtitle.Margin = new Thickness(0, 2, 0, 0);
        _subtitle.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        titles.Children.Add(_subtitle);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // ---- body ----
        _bodyPanel.Children.Add(BuildPowerCard());
        _bodyPanel.Children.Add(BuildResourcesSection());
        _bodyPanel.Children.Add(BuildGathersCard());
        _bodyPanel.Children.Add(BuildFortClaimsCard());
        _bodyPanel.Children.Add(BuildAllianceTechDonationsCard());
        _bodyPanel.Children.Add(BuildHistoryRow());
        _bodyPanel.Children.Add(BuildResearchHeroRow());
        _emptyText.TextWrapping = TextWrapping.Wrap;
        _emptyText.FontSize = 13;
        _emptyText.Foreground = (Brush)Application.Current.FindResource("MutedBrush");

        var bodyHost = new StackPanel();
        bodyHost.Children.Add(_emptyText);
        bodyHost.Children.Add(_bodyPanel);
        var scroll = new ScrollViewer
        {
            Content = bodyHost,
            MaxHeight = 580,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        // ---- footer ----
        var footer = Card();
        var footerGrid = new Grid();
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _connected.FontSize = 12;
        _connected.TextWrapping = TextWrapping.Wrap;
        _connected.VerticalAlignment = VerticalAlignment.Center;
        _connected.Foreground = (Brush)Application.Current.FindResource("MutedStrongBrush");
        footerGrid.Children.Add(_connected);
        _refreshButton.Padding = new Thickness(18, 7, 18, 7);
        _refreshButton.MinWidth = 140;
        _refreshButton.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _refreshButton.Click += (_, _) => RefreshRequested?.Invoke(Account);
        Grid.SetColumn(_refreshButton, 2);
        footerGrid.Children.Add(_refreshButton);
        footer.Child = footerGrid;
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);
        Content = root;

        Localizer.Instance.LanguageChanged += LanguageChanged;
        ApplyLanguage();
        Rebuild();
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
    }

    public AccountSession Account { get; }

    /// <summary>Raised by the Refresh button; the owner re-asks the backend.</summary>
    public event Action<AccountSession>? RefreshRequested;

    /// <summary>Replies arrive as <c>account_stats</c> backend events.</summary>
    public void ApplyStats(JsonElement message)
    {
        _stats = message.Clone();
        Rebuild();
    }

    private Border BuildPowerCard()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel();
        _powerLabel.FontSize = 11;
        _powerLabel.FontWeight = FontWeights.Bold;
        _powerLabel.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        left.Children.Add(_powerLabel);
        _powerNow.FontSize = 26;
        _powerNow.FontWeight = FontWeights.Bold;
        _powerNow.FontFamily = MonoFont();
        _powerNow.Margin = new Thickness(0, 2, 0, 0);
        left.Children.Add(_powerNow);
        _powerBase.FontSize = 11.5;
        _powerBase.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        left.Children.Add(_powerBase);
        grid.Children.Add(left);

        _powerGrowth.FontSize = 17;
        _powerGrowth.FontWeight = FontWeights.Bold;
        _powerGrowth.FontFamily = MonoFont();
        _powerGrowth.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_powerGrowth, 1);
        grid.Children.Add(_powerGrowth);

        var card = Card();
        card.Child = grid;
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private Border BuildFortClaimsCard()
    {
        var stack = new StackPanel();
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _fortClaimsTitle.FontWeight = FontWeights.Bold;
        _fortClaimsTitle.FontSize = 13;
        headerGrid.Children.Add(_fortClaimsTitle);
        _fortClaimsSummary.FontSize = 11.5;
        _fortClaimsSummary.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        Grid.SetColumn(_fortClaimsSummary, 1);
        headerGrid.Children.Add(_fortClaimsSummary);
        stack.Children.Add(headerGrid);

        _fortClaims.FontSize = 12;
        _fortClaims.FontFamily = MonoFont();
        _fortClaims.TextWrapping = TextWrapping.Wrap;
        _fortClaims.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(_fortClaims);

        var card = Card();
        card.Child = stack;
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private Border BuildAllianceTechDonationsCard()
    {
        var stack = new StackPanel();
        _allianceTechDonationsTitle.FontWeight = FontWeights.Bold;
        _allianceTechDonationsTitle.FontSize = 13;
        stack.Children.Add(_allianceTechDonationsTitle);

        _allianceTechDonations.FontSize = 12;
        _allianceTechDonations.FontFamily = MonoFont();
        _allianceTechDonations.TextWrapping = TextWrapping.Wrap;
        _allianceTechDonations.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(_allianceTechDonations);

        var card = Card();
        card.Child = stack;
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private StackPanel BuildResourcesSection()
    {
        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        _resourcesTitle.FontWeight = FontWeights.Bold;
        _resourcesTitle.FontSize = 13;
        _resourcesTitle.Margin = new Thickness(0, 0, 0, 8);
        section.Children.Add(_resourcesTitle);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var layout = new[]
        {
            ("food", "FoodLabel", 0, 0),
            ("wood", "WoodLabel", 2, 0),
            ("steel", "SteelLabel", 0, 2),
            ("oil", "OilLabel", 2, 2)
        };
        foreach (var (key, labelKey, column, row) in layout)
        {
            var tile = BuildResourceTile(key, labelKey, out var parts);
            _tiles[key] = parts;
            Grid.SetColumn(tile, column);
            Grid.SetRow(tile, row);
            grid.Children.Add(tile);
        }

        section.Children.Add(grid);
        return section;
    }

    private Border BuildResourceTile(string resourceKey, string labelKey, out ResourceTile parts)
    {
        var stack = new StackPanel();
        var label = new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold };
        label.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        _tileLabels[resourceKey] = label;
        _tileLabelKeys[resourceKey] = labelKey;
        stack.Children.Add(label);

        var now = new TextBlock { FontSize = 15, FontWeight = FontWeights.Bold, FontFamily = MonoFont(), Margin = new Thickness(0, 2, 0, 0) };
        stack.Children.Add(now);
        var growth = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Bold, FontFamily = MonoFont(), Margin = new Thickness(0, 3, 0, 0) };
        stack.Children.Add(growth);
        var gathered = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
        gathered.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        stack.Children.Add(gathered);
        var fort = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
        fort.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        stack.Children.Add(fort);

        parts = new ResourceTile { Now = now, Growth = growth, Gathered = gathered, Fort = fort };
        return new Border
        {
            Background = (Brush)Application.Current.FindResource("CardBrush"),
            BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Child = stack
        };
    }

    private Border BuildGathersCard()
    {
        var stack = new StackPanel();
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _gathersTitle.FontWeight = FontWeights.Bold;
        _gathersTitle.FontSize = 13;
        headerGrid.Children.Add(_gathersTitle);
        _gatherSummary.FontSize = 11.5;
        _gatherSummary.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        Grid.SetColumn(_gatherSummary, 1);
        headerGrid.Children.Add(_gatherSummary);
        stack.Children.Add(headerGrid);

        _gathers.FontSize = 12;
        _gathers.FontFamily = MonoFont();
        _gathers.TextWrapping = TextWrapping.Wrap;
        _gathers.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(_gathers);

        var card = Card();
        card.Child = stack;
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private Grid BuildHistoryRow()
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(HistoryCard("StatsPowerChanges", _powerChanges));
        var upgrades = HistoryCard("StatsUpgrades", _upgrades);
        Grid.SetColumn(upgrades, 2);
        grid.Children.Add(upgrades);
        return grid;
    }

    private Grid BuildResearchHeroRow()
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(HistoryCard("StatsResearchUpgrades", _researchUpgrades));
        var heroes = HistoryCard("StatsHeroUpgrades", _heroUpgrades);
        Grid.SetColumn(heroes, 2);
        grid.Children.Add(heroes);
        return grid;
    }

    private Border HistoryCard(string titleKey, TextBlock body)
    {
        var stack = new StackPanel();
        var title = new TextBlock { FontWeight = FontWeights.Bold, FontSize = 12.5 };
        switch (titleKey)
        {
            case "StatsPowerChanges":
                _powerChangesTitle = title;
                break;
            case "StatsResearchUpgrades":
                _researchUpgradesTitle = title;
                break;
            case "StatsHeroUpgrades":
                _heroUpgradesTitle = title;
                break;
            default:
                _upgradesTitle = title;
                break;
        }
        stack.Children.Add(title);
        body.FontSize = 11.5;
        body.FontFamily = MonoFont();
        body.TextWrapping = TextWrapping.Wrap;
        body.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(body);

        var card = Card();
        card.Child = stack;
        card.Padding = new Thickness(14, 12, 14, 12);
        return card;
    }

    private Border Card() => new()
    {
        Background = (Brush)Application.Current.FindResource("CardGradientBrush"),
        BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(16, 14, 16, 14)
    };

    private static FontFamily MonoFont() => new("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono");

    private void LanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(ApplyLanguageChange));
            return;
        }
        ApplyLanguageChange();
    }

    private void ApplyLanguageChange()
    {
        ApplyLanguage();
        Rebuild();
    }

    private void ApplyLanguage()
    {
        var rightToLeft = Localizer.Instance.IsRightToLeft;
        FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Title = Text("AccountStats");
        _heading.Text = Title;
        _subtitle.Text = Account.PlayerKnown && !string.IsNullOrWhiteSpace(Account.PlayerNameText)
            ? Account.PlayerNameText
            : Account.Name;
        _refreshButton.Content = Text("StatsRefresh");
        _powerLabel.Text = Text("StatsPower");
        _resourcesTitle.Text = Text("StatsResources");
        _gathersTitle.Text = Text("StatsGathered");
        _fortClaimsTitle.Text = Text("StatsAllianceFortClaims");
        _allianceTechDonationsTitle.Text = Text("StatsAllianceTechDonations");
        _powerChangesTitle.Text = Text("StatsPowerChanges");
        _upgradesTitle.Text = Text("StatsUpgrades");
        _researchUpgradesTitle.Text = Text("StatsResearchUpgrades");
        _heroUpgradesTitle.Text = Text("StatsHeroUpgrades");
        foreach (var (resourceKey, label) in _tileLabels)
            label.Text = Text(_tileLabelKeys[resourceKey]);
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

        _bodyPanel.Visibility = Visibility.Visible;
        _emptyText.Visibility = Visibility.Collapsed;

        _connected.Text =
            $"{Text("StatsConnectedSince")}: {FormatTime(GetString(stats, "connected_since"))}" +
            $"   ·   {Text("StatsDuration")}: {FormatDuration(GetDouble(stats, "duration_seconds"))}";

        // ---- Power ---------------------------------------------------------
        var baselineMight = GetUlong(stats, "baseline_might");
        var currentMight = GetUlong(stats, "current_might");
        _powerNow.Text = Num(currentMight);
        _powerBase.Text = $"{Num(baselineMight)} · {Text("StatsBaseline")}";
        SetGrowth(_powerGrowth, currentMight, baselineMight);

        var powerChanges = new StringBuilder();
        foreach (var sample in GetArray(stats, "power_samples"))
        {
            var delta = GetLong(sample, "delta");
            if (delta == 0)
                continue;
            powerChanges.AppendLine(
                $"{FormatTime(GetString(sample, "t"))}  {Num(GetUlong(sample, "might"))}  ({Signed(delta)})");
        }

        _powerChanges.Text = powerChanges.Length == 0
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

        foreach (var key in new[] { "food", "wood", "steel", "oil" })
            SetResource(stats, key, _tiles[key], gathered[key],
                GetFortResourceAmount(stats, key), totalGathered);

        // ---- Gathered marches ----------------------------------------------
        _gatherSummary.Text =
            $"{Num(GetUlong(stats, "gather_marches"))} {Text("StatsMarchReturns")} · {Num(totalGathered)}";
        var gathers = GetArray(stats, "recent_gathers");
        if (gathers.Count == 0)
        {
            _gathers.Text = Text("StatsNoData");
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

            _gathers.Text = lines.ToString().TrimEnd();
        }

        // ---- Alliance Fort claims ------------------------------------------
        var fortTotals = GetArray(stats, "alliance_fort_resources");
        var totalText = string.Join(", ", fortTotals
            .Where(resource => GetUlong(resource, "amount") > 0)
            .Select(FormatFortResource));
        _fortClaimsSummary.Text =
            $"{Num(GetUlong(stats, "alliance_fort_claim_count"))} {Text("StatsClaimsThisSession")}" +
            (totalText.Length > 0 ? $" · {Text("StatsTotal")}: {totalText}" : string.Empty);

        var claims = GetArray(stats, "alliance_fort_claims");
        if (claims.Count == 0)
        {
            _fortClaims.Text = Text("StatsNoData");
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

            _fortClaims.Text = lines.ToString().TrimEnd();
        }

        var allianceTechDonations = GetArray(stats, "alliance_tech_donations");
        if (allianceTechDonations.Count == 0)
        {
            _allianceTechDonations.Text = Text("StatsNoData");
        }
        else
        {
            var lines = new StringBuilder();
            foreach (var donation in allianceTechDonations)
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

            _allianceTechDonations.Text = lines.ToString().TrimEnd();
        }

        // ---- Upgrades --------------------------------------------------------
        _upgrades.Text = UpgradeLines(stats, "upgrades", upgrade =>
        {
            var name = GetString(upgrade, "building_name");
            if (string.IsNullOrEmpty(name))
                name = $"{Text("StatsBuilding")} #{GetUlong(upgrade, "building_type")}";
            var from = GetUlong(upgrade, "from_level");
            var to = GetUlong(upgrade, "level");
            return $"{name}: {(from > 0 ? $"{from} → {to}" : $"→ {to}")}";
        });

        _researchUpgrades.Text = UpgradeLines(stats, "research_upgrades", upgrade =>
        {
            var name = GetString(upgrade, "tech_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "tech_id")}";
            return $"{name}: {GetUlong(upgrade, "from_level")} → {GetUlong(upgrade, "level")}";
        });

        _heroUpgrades.Text = UpgradeLines(stats, "hero_upgrades", upgrade =>
        {
            var name = GetString(upgrade, "hero_name");
            if (string.IsNullOrEmpty(name))
                name = $"#{GetUlong(upgrade, "hero_id")}";
            return $"{name}: {GetUlong(upgrade, "from_level")} → {GetUlong(upgrade, "level")}";
        });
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
        _bodyPanel.Visibility = Visibility.Collapsed;
        _emptyText.Text = text;
        _emptyText.Visibility = Visibility.Visible;
        _connected.Text = string.Empty;
    }

    private void SetResource(
        JsonElement stats,
        string key,
        ResourceTile tile,
        ulong gatheredAmount,
        ulong fortAmount,
        ulong totalGathered)
    {
        var baseline = GetUlong(stats, "baseline_" + key);
        var current = GetUlong(stats, "current_" + key);
        tile.Now.Text = Num(current);
        SetGrowth(tile.Growth, current, baseline);

        if (gatheredAmount == 0)
        {
            tile.Gathered.Text = $"+0 {Text("StatsGathered")}";
            tile.Gathered.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
            tile.Gathered.FontWeight = FontWeights.Normal;
        }
        else
        {
            var share = totalGathered == 0
                ? "—"
                : (gatheredAmount * 100.0 / totalGathered).ToString("0.0", CultureInfo.InvariantCulture) + "%";
            tile.Gathered.Text = $"+{Num(gatheredAmount)} {Text("StatsGathered")} ({share})";
            tile.Gathered.Foreground = (Brush)Application.Current.FindResource("AccentBrush");
            tile.Gathered.FontWeight = FontWeights.Bold;
        }

        tile.Fort.Text = $"+{Num(fortAmount)} {Text("StatsFromAllianceFort")}";
        tile.Fort.Foreground = fortAmount > 0
            ? (Brush)Application.Current.FindResource("AccentBrush")
            : (Brush)Application.Current.FindResource("MutedBrush");
    }

    /// <summary>Bold green growth when positive, bold red when negative, muted at zero.</summary>
    private void SetGrowth(TextBlock target, ulong current, ulong baseline)
    {
        var delta = unchecked((long)current) - unchecked((long)baseline);
        target.Text = $"{Signed(delta)} ({PercentChange(current, baseline)})";
        target.FontWeight = FontWeights.Bold;
        target.Foreground = (Brush)Application.Current.FindResource(
            delta > 0 ? "AccentBrush" : delta < 0 ? "DangerTextBrush" : "MutedBrush");
    }

    private static string ResourceName(long subType)
    {
        if (subType == Protocol.FoodSubType) return Localizer.Instance["FoodLabel"];
        if (subType == Protocol.WoodSubType) return Localizer.Instance["WoodLabel"];
        if (subType == Protocol.SteelSubType) return Localizer.Instance["SteelLabel"];
        if (subType == Protocol.OilSubType) return Localizer.Instance["OilLabel"];
        return $"#{subType}";
    }

    private static ulong GetFortResourceAmount(JsonElement stats, string key)
    {
        var subType = key switch
        {
            "food" => Protocol.FoodSubType,
            "wood" => Protocol.WoodSubType,
            "steel" => Protocol.SteelSubType,
            "oil" => Protocol.OilSubType,
            _ => 0u
        };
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
