using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Wpf;

public abstract class AccountWindow : Window
{
    protected AccountWindow(AccountSession account)
    {
        Account = account;
        DataContext = account;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("WindowBackgroundBrush");
        Foreground = (Brush)Application.Current.FindResource("InkBrush");
        FontFamily = new FontFamily("Inter");
        FontSize = 12;
    }

    public AccountSession Account { get; }

    protected static TextBlock Label(string text, double size = 11) => new()
    {
        Text = text,
        Foreground = (Brush)Application.Current.FindResource("MutedBrush"),
        FontSize = size,
        Margin = new Thickness(0, 0, 0, 5)
    };

    protected static Border Panel(UIElement child, Thickness? padding = null) => new()
    {
        Child = child,
        Padding = padding ?? new Thickness(16),
        Margin = new Thickness(0, 0, 0, 12),
        CornerRadius = new CornerRadius(12),
        Background = (Brush)Application.Current.FindResource("CardBrush"),
        BorderBrush = (Brush)Application.Current.FindResource("LineBrush"),
        BorderThickness = new Thickness(1)
    };

    protected static Button Button(string text, RoutedEventHandler click, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)Application.Current.FindResource(primary ? "PrimaryButton" : typeof(Button))
        };
        button.Click += click;
        return button;
    }
}

public sealed class InventoryWindow : AccountWindow
{
    public InventoryWindow(AccountSession account) : base(account)
    {
        Title = Localizer.Instance["BagTitle"];
        Width = 480;
        Height = 470;
        MinWidth = 420;
        MinHeight = 400;

        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(Label(Localizer.Instance["BagSubtitle"]));
        var name = BoundText(account, nameof(AccountSession.PlayerNameText));
        name.FontSize = 25;
        name.FontWeight = FontWeights.Bold;
        name.Foreground = (Brush)Application.Current.FindResource("InkBrush");
        name.Margin = new Thickness(0, 2, 0, 14);
        root.Children.Add(name);
        var identity = new Grid();
        identity.ColumnDefinitions.Add(new ColumnDefinition());
        identity.ColumnDefinitions.Add(new ColumnDefinition());
        identity.Children.Add(Stat(Localizer.Instance["MightLabel"], account, nameof(AccountSession.MightFullText)));
        var level = Stat(Localizer.Instance["LevelLabel"], account, nameof(AccountSession.LevelText));
        Grid.SetColumn(level, 1);
        identity.Children.Add(level);
        root.Children.Add(Panel(identity));
        root.Children.Add(Label(Localizer.Instance["BagResources"]));
        var resources = new UniformGrid { Columns = 2 };
        resources.Children.Add(Stat(Localizer.Instance["FoodLabel"], account, nameof(AccountSession.FoodFullText)));
        resources.Children.Add(Stat(Localizer.Instance["WoodLabel"], account, nameof(AccountSession.WoodFullText)));
        resources.Children.Add(Stat(Localizer.Instance["SteelLabel"], account, nameof(AccountSession.SteelFullText)));
        resources.Children.Add(Stat(Localizer.Instance["OilLabel"], account, nameof(AccountSession.OilFullText)));
        root.Children.Add(resources);
        root.Children.Add(new TextBlock
        {
            Text = Localizer.Instance["BagSourceHint"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 14, 2, 0)
        });
        Content = root;
    }

    private static Border Stat(string label, AccountSession account, string property)
    {
        var stack = new StackPanel();
        stack.Children.Add(Label(label, 10));
        var value = BoundText(account, property);
        value.FontSize = 18;
        value.FontWeight = FontWeights.Bold;
        value.Foreground = (Brush)Application.Current.FindResource("AccentLightTextBrush");
        stack.Children.Add(value);
        var panel = Panel(stack, new Thickness(13));
        panel.Margin = new Thickness(0, 0, 8, 8);
        return panel;
    }

    private static TextBlock BoundText(AccountSession account, string property)
    {
        var text = new TextBlock { DataContext = account };
        BindingOperations.SetBinding(text, TextBlock.TextProperty, new Binding(property));
        return text;
    }
}

public sealed class BagWindow : AccountWindow
{
    private readonly Action<AccountSession, BagStack, ulong> _use;
    private readonly StackPanel _items = new();
    private readonly TextBlock _summary = new();
    private readonly UniformGrid _totals = new() { Columns = 4, Margin = new Thickness(0, 12, 0, 12) };

    public BagWindow(AccountSession account, Action<AccountSession, BagStack, ulong> use) : base(account)
    {
        _use = use;
        Title = Localizer.Instance["BagWindowTitle"];
        Width = 610;
        Height = 650;
        MinWidth = 480;
        MinHeight = 420;

        var root = new DockPanel { Margin = new Thickness(20) };
        var footer = new Button
        {
            Content = Localizer.Instance["CloseWindow"],
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        footer.Click += (_, _) => Close();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var content = new StackPanel();
        content.Children.Add(Label(Localizer.Instance["BagWindowStacks"]));
        content.Children.Add(_summary);
        content.Children.Add(_totals);
        content.Children.Add(_items);
        root.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        account.BagStacks.CollectionChanged += (_, _) => Refresh();
        account.PropertyChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Refresh()
    {
        _summary.Text = Account.BagStacksSummaryText;
        _totals.Children.Clear();
        _totals.Children.Add(Stat(Localizer.Instance["FoodLabel"], Account.BagFoodText));
        _totals.Children.Add(Stat(Localizer.Instance["WoodLabel"], Account.BagWoodText));
        _totals.Children.Add(Stat(Localizer.Instance["SteelLabel"], Account.BagSteelText));
        _totals.Children.Add(Stat(Localizer.Instance["OilLabel"], Account.BagOilText));
        _items.Children.Clear();
        foreach (var stack in Account.BagStacks)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = stack.Name, Foreground = (Brush)Application.Current.FindResource("InkBrush"), FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = $"{stack.ResourceLabel} · {stack.CountText} · {stack.TotalText}", Margin = new Thickness(0, 3, 0, 0) });
            row.Children.Add(text);
            var useOne = new Button { Content = Localizer.Instance["BagUse"], Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
            useOne.Click += (_, _) => _use(Account, stack, 1);
            Grid.SetColumn(useOne, 1);
            row.Children.Add(useOne);
            var useAll = new Button { Content = Localizer.Instance["BagUseAll"], Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
            useAll.IsEnabled = stack.Count > 1;
            useAll.Click += (_, _) => _use(Account, stack, stack.Count);
            Grid.SetColumn(useAll, 2);
            row.Children.Add(useAll);
            _items.Children.Add(Panel(row, new Thickness(11)));
        }
    }

    private static Border Stat(string name, string value)
    {
        var stack = new StackPanel();
        stack.Children.Add(Label(name, 9));
        stack.Children.Add(new TextBlock { Text = value, Foreground = (Brush)Application.Current.FindResource("AccentLightTextBrush"), FontWeight = FontWeights.Bold });
        return Panel(stack, new Thickness(9));
    }
}

public sealed class TransportWindow : AccountWindow
{
    private readonly Func<ulong, bool> _requestCapacity;
    private readonly Func<ulong, uint, ulong, bool> _send;
    private readonly TextBox _target = new() { MinWidth = 170 };
    private readonly TextBox _amountBox = new() { Text = "0", Width = 120 };
    private readonly ComboBox _resource = new() { MinWidth = 130 };
    private readonly Button _sendButton;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _post = new();
    private readonly ListBox _targets = new() { MaxHeight = 150 };
    private readonly Slider _slider = new() { Minimum = 0, Maximum = 0, IsSnapToTickEnabled = true, TickFrequency = 1 };
    private readonly TextBlock _available = new();
    private readonly TextBlock _maxText = new();
    private readonly TextBlock _taxText = new();
    private readonly TextBlock _receiveText = new();
    private readonly TextBlock _targetStatus = new() { TextWrapping = TextWrapping.Wrap };
    private TransportSnapshot? _snapshot;
    private TransportCapacity? _capacity;
    private ulong _amount;
    private ulong _requestedTargetId;
    private ulong _capacityTargetId;
    private ulong _sentToday;
    private bool _syncing;
    private bool _sending;

    public TransportWindow(AccountSession account, Func<ulong, bool> requestCapacity,
        Func<ulong, uint, ulong, bool> send) : base(account)
    {
        _requestCapacity = requestCapacity;
        _send = send;
        Title = Localizer.Instance.Format("TransportSubtitle", account.PlayerNameText);
        Width = 540;
        Height = 520;
        MinWidth = 460;
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(Label(Localizer.Instance["TransportTitle"], 16));
        root.Children.Add(_post);
        root.Children.Add(Label(Localizer.Instance["TransportReceiverId"]));
        root.Children.Add(_target);
        var check = new Button { Content = Localizer.Instance["TransportCheck"], Margin = new Thickness(0, 8, 0, 12), HorizontalAlignment = HorizontalAlignment.Left };
        check.Click += (_, _) =>
        {
            CheckTarget();
        };
        root.Children.Add(check);
        _targetStatus.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(_targetStatus);
        root.Children.Add(_targets);
        root.Children.Add(Label(Localizer.Instance["TransportResource"]));
        _resource.ItemsSource = new[]
        {
            new ResourceOption(Localizer.Instance["FoodLabel"], Protocol.FoodSubType),
            new ResourceOption(Localizer.Instance["WoodLabel"], Protocol.WoodSubType),
            new ResourceOption(Localizer.Instance["SteelLabel"], Protocol.SteelSubType),
            new ResourceOption(Localizer.Instance["OilLabel"], Protocol.OilSubType)
        };
        _resource.DisplayMemberPath = nameof(ResourceOption.Name);
        _resource.SelectedValuePath = nameof(ResourceOption.Value);
        _resource.SelectedIndex = 0;
        _resource.SelectionChanged += (_, _) => RecomputeAmount();
        root.Children.Add(_resource);
        root.Children.Add(Label(Localizer.Instance["TransportAmount"]));
        _slider.ValueChanged += (_, e) =>
        {
            if (!_syncing)
                SetAmount((ulong)Math.Max(0, e.NewValue));
        };
        root.Children.Add(_slider);
        root.Children.Add(_amountBox);
        _amountBox.LostFocus += (_, _) =>
        {
            if (ulong.TryParse(_amountBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                SetAmount(value);
            else
                RecomputeAmount();
        };
        var amountDetails = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        amountDetails.ColumnDefinitions.Add(new ColumnDefinition());
        amountDetails.ColumnDefinitions.Add(new ColumnDefinition());
        amountDetails.Children.Add(_available);
        Grid.SetColumn(_maxText, 1);
        amountDetails.Children.Add(_maxText);
        root.Children.Add(amountDetails);
        root.Children.Add(_taxText);
        root.Children.Add(_receiveText);
        _sendButton = Button(Localizer.Instance["TransportSend"], (_, _) => SendTransport(), true);
        _sendButton.Margin = new Thickness(0, 12, 0, 0);
        _sendButton.HorizontalAlignment = HorizontalAlignment.Left;
        root.Children.Add(_sendButton);
        root.Children.Add(_status);
        Content = new ScrollViewer { Content = root, Margin = new Thickness(22), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        UpdatePost();
        _targets.DisplayMemberPath = nameof(TransportTarget.Line);
        _targets.SelectionChanged += (_, _) =>
        {
            if (_targets.SelectedItem is TransportTarget selected)
            {
                _target.Text = selected.PlayerId.ToString(CultureInfo.InvariantCulture);
                CheckTarget();
            }
        };
        account.PropertyChanged += (_, _) => UpdatePost();
        UpdateSendState();
    }

    private void UpdatePost()
    {
        _post.Text = Account.TransportMissing
            ? Localizer.Instance["TransportNoBuildingBanner"]
            : Account.TradingPostKnown
                ? Localizer.Instance.Format("TransportLevelShort", Account.TradingPostLevel)
                : Localizer.Instance["TransportNeedConnect"];
        _post.Foreground = Account.TransportMissing
            ? (Brush)Application.Current.FindResource("DangerTextBrush")
            : (Brush)Application.Current.FindResource("MutedStrongBrush");
    }

    private bool TryTarget(out ulong target)
    {
        var value = _target.Text.Trim();
        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out target) && target > 0;
    }

    private void SendTransport()
    {
        if (!Account.IsConnected)
        {
            SetStatus(Localizer.Instance["TransportNeedConnect"], "error");
            return;
        }
        if (!TryTarget(out var target) || _amount == 0)
        {
            SetStatus(Localizer.Instance["TransportNeedTarget"], "error");
            return;
        }
        if (Account.TransportMissing)
        {
            SetStatus(Localizer.Instance["TransportErrorNoBuilding"], "error");
            return;
        }
        if (_resource.SelectedValue is not uint resource)
            return;
        _sending = true;
        UpdateSendState();
        SetStatus(Localizer.Instance["TransportSending"], "info");
        if (!_send(target, resource, Math.Min(_amount, MaxAmount())))
        {
            _sending = false;
            SetStatus(Localizer.Instance["TransportErrorTrading"], "error");
            UpdateSendState();
            return;
        }
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_sending)
                return;
            _sending = false;
            SetStatus(Localizer.Instance["TransportErrorTrading"], "error");
            UpdateSendState();
        };
        timer.Start();
    }

    public void HandleBackendEvent(System.Text.Json.JsonElement message)
    {
        var type = message.TryGetProperty("type", out var typeValue) ? typeValue.GetString() : null;
        if (type == "transport_info")
        {
            var targets = new List<TransportTarget>();
            if (message.TryGetProperty("targets", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var target in list.EnumerateArray())
                {
                    var playerId = Read(target, "player_id");
                    if (playerId > 0)
                        targets.Add(new TransportTarget
                        {
                            PlayerId = playerId,
                            EntityId = Read(target, "entity_id"),
                            Name = String(target, "name") ?? string.Empty,
                            Guild = String(target, "guild") ?? string.Empty
                        });
                }
            _snapshot = new TransportSnapshot
            {
                Known = Bool(message, "known"),
                Connected = Bool(message, "connected"),
                Level = (uint)Read(message, "level"),
                PlayerName = String(message, "player_name") ?? string.Empty,
                Food = Read(message, "food"),
                Wood = Read(message, "wood"),
                Steel = Read(message, "steel"),
                Oil = Read(message, "oil"),
                PerSend = Read(message, "per_send"),
                DailySupply = Read(message, "daily_supply"),
                DailyReceive = Read(message, "daily_receive"),
                TaxPermille = (int)Read(message, "tax_permille"),
                SpeedPermille = (int)Read(message, "speed_permille"),
                Targets = targets
            };
            _targets.ItemsSource = targets;
            if (_snapshot.Known)
                Account.SetTradingPost(_snapshot.Level);
            else
                Account.ResetTradingPost();
            SetStatus(_snapshot.Known
                ? $"{Localizer.Instance["TransportPerSend"]}: {Number(_snapshot.PerSend)} · {Localizer.Instance["TransportDailySupply"]}: {Number(_snapshot.DailySupply)} · {Localizer.Instance["TransportTaxRate"]}: {Percent(_snapshot.TaxPermille)}"
                : Localizer.Instance["TransportNeedConnect"], _snapshot.Level == 0 ? "error" : "info");
            RecomputeAmount();
        }
        else if (type == "transport_capacity")
        {
            var entries = message.TryGetProperty("entries", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array
                ? list.EnumerateArray().ToArray() : [];
            var selfId = Read(message, "self_id");
            var targetId = Read(message, "target_id");
            _capacity = new TransportCapacity
            {
                ErrorCode = (int)Read(message, "error_code"),
                Self = entries.Select(ParseLimit).FirstOrDefault(entry => entry.PlayerId == selfId),
                Target = entries.Select(ParseLimit).FirstOrDefault(entry => entry.PlayerId == targetId)
            };
            _capacityTargetId = _requestedTargetId;
            UpdateTargetStatus(targetId);
            RecomputeAmount();
        }
        else if (type == "transport_result")
        {
            var success = message.TryGetProperty("success", out var result) && result.ValueKind == System.Text.Json.JsonValueKind.True;
            _sending = false;
            var amount = Read(message, "amount");
            var targetName = String(message, "target_name");
            if (success)
            {
                var subtype = (uint)Read(message, "sub_type");
                if (_snapshot is { } snapshot)
                    _snapshot = new TransportSnapshot
                    {
                        Known = snapshot.Known,
                        Connected = snapshot.Connected,
                        Level = snapshot.Level,
                        PlayerName = snapshot.PlayerName,
                        Food = subtype == Protocol.FoodSubType ? Subtract(snapshot.Food, amount) : snapshot.Food,
                        Wood = subtype == Protocol.WoodSubType ? Subtract(snapshot.Wood, amount) : snapshot.Wood,
                        Steel = subtype == Protocol.SteelSubType ? Subtract(snapshot.Steel, amount) : snapshot.Steel,
                        Oil = subtype == Protocol.OilSubType ? Subtract(snapshot.Oil, amount) : snapshot.Oil,
                        PerSend = snapshot.PerSend,
                        DailySupply = snapshot.DailySupply,
                        DailyReceive = snapshot.DailyReceive,
                        TaxPermille = snapshot.TaxPermille,
                        SpeedPermille = snapshot.SpeedPermille,
                        Targets = snapshot.Targets
                    };
                _capacity = _capacity is { Self: { } self, Target: { } receiver }
                    ? new TransportCapacity
                    {
                        ErrorCode = _capacity.ErrorCode,
                        Self = self with { SentToday = self.SentToday + amount },
                        Target = receiver with { ReceivedToday = receiver.ReceivedToday + amount }
                    }
                    : _capacity;
                _sentToday += amount;
                SetStatus(Localizer.Instance.Format("TransportDone", Number(amount), targetName ?? Read(message, "target_id").ToString(CultureInfo.InvariantCulture)), "success");
                RecomputeAmount();
            }
            else
            {
                SetStatus(String(message, "message") ?? Localizer.Instance["TransportErrorTrading"], "error");
            }
            UpdateSendState();
        }
    }

    private ulong ResourceAmount(uint subtype) => subtype switch
    {
        Protocol.WoodSubType => _snapshot?.Wood ?? 0,
        Protocol.SteelSubType => _snapshot?.Steel ?? 0,
        Protocol.OilSubType => _snapshot?.Oil ?? 0,
        _ => _snapshot?.Food ?? 0
    };

    private ulong MaxAmount()
    {
        var max = ResourceAmount(SelectedResource);
        if (_snapshot is { PerSend: > 0 } snapshot)
            max = Math.Min(max, snapshot.PerSend);
        if (_snapshot is { DailySupply: > 0 } supply)
        {
            var sent = _capacity?.Self?.SentToday ?? _sentToday;
            max = Math.Min(max, sent >= supply.DailySupply ? 0 : supply.DailySupply - sent);
        }
        if (_capacity?.Target is { } receiver && receiver.DailyReceive > 0)
            max = Math.Min(max, receiver.ReceivedToday >= receiver.DailyReceive ? 0 : receiver.DailyReceive - receiver.ReceivedToday);
        return max;
    }

    private uint SelectedResource => _resource.SelectedValue is uint value ? value : Protocol.FoodSubType;

    private void RecomputeAmount()
    {
        var max = MaxAmount();
        _syncing = true;
        _slider.Maximum = Math.Max(1, max);
        if (_amount > max)
            _amount = max;
        _slider.Value = _amount;
        _amountBox.Text = Number(_amount);
        _available.Text = Localizer.Instance.Format("TransportAvailable", Number(ResourceAmount(SelectedResource)));
        _maxText.Text = $"{Localizer.Instance["TransportOneTrip"]}: {Number(max)}";
        var taxPermille = _snapshot?.TaxPermille ?? 0;
        var tax = _amount * (ulong)Math.Max(taxPermille, 0) / 1000;
        _taxText.Text = Localizer.Instance.Format("TransportTaxLine", Percent(taxPermille), Number(tax));
        _receiveText.Text = Localizer.Instance.Format("TransportReceiveLine", Number(Subtract(_amount, tax)));
        _syncing = false;
        UpdateSendState();
    }

    private void SetAmount(ulong value)
    {
        _amount = Math.Min(value, MaxAmount());
        RecomputeAmount();
    }

    private void CheckTarget()
    {
        if (!Account.IsConnected)
        {
            SetStatus(Localizer.Instance["TransportNeedConnect"], "error");
            return;
        }
        if (!TryTarget(out var targetId))
        {
            SetStatus(Localizer.Instance["TransportNeedTarget"], "error");
            return;
        }
        _capacity = null;
        _capacityTargetId = 0;
        _requestedTargetId = targetId;
        _targetStatus.Text = Localizer.Instance["TransportSending"];
        if (!_requestCapacity(targetId))
        {
            SetStatus(Localizer.Instance["TransportErrorTrading"], "error");
            return;
        }
        UpdateSendState();
    }

    private void UpdateTargetStatus(ulong targetId)
    {
        if (_capacity is null || _capacityTargetId != targetId)
        {
            _targetStatus.Text = string.Empty;
            return;
        }
        if (_capacity.Target is not { } target)
        {
            _targetStatus.Text = Localizer.Instance["TransportTargetNotFound"];
            return;
        }
        if (target.Level == 0)
        {
            _targetStatus.Text = Localizer.Instance["TransportTargetNoBuilding"];
            return;
        }
        var receiver = _snapshot?.Targets.FirstOrDefault(row => row.PlayerId == target.PlayerId)?.Display
            ?? target.PlayerId.ToString(CultureInfo.InvariantCulture);
        var remaining = target.ReceivedToday >= target.DailyReceive ? 0 : target.DailyReceive - target.ReceivedToday;
        _targetStatus.Text = $"{Localizer.Instance.Format("TransportTargetLine", receiver, target.Level)} · {Localizer.Instance.Format("TransportTargetRemaining", Number(remaining))}";
    }

    private void UpdateSendState()
    {
        var hasBuilding = _snapshot is null || !_snapshot.Known || _snapshot.Level > 0;
        var targetKnown = _capacity is not null && _capacityTargetId == _requestedTargetId && _capacity.Target is { Level: > 0 };
        var targetMatchesCapacity = TryTarget(out var inputTarget) && inputTarget == _capacityTargetId &&
                                    inputTarget == _requestedTargetId;
        _sendButton.IsEnabled = !_sending && Account.IsConnected && hasBuilding && targetKnown &&
                                targetMatchesCapacity && _amount > 0;
    }

    private static TransportLimit ParseLimit(System.Text.Json.JsonElement entry) => new()
    {
        PlayerId = Read(entry, "player_id"),
        Level = (uint)Read(entry, "level"),
        SentToday = Read(entry, "sent_today"),
        ReceivedToday = Read(entry, "received_today"),
        PerSend = Read(entry, "per_send"),
        DailySupply = Read(entry, "daily_supply"),
        DailyReceive = Read(entry, "daily_receive"),
        TaxPermille = (int)Read(entry, "tax_permille")
    };

    private static ulong Read(System.Text.Json.JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number &&
        value.TryGetUInt64(out var number) ? number : 0;

    private static string? String(System.Text.Json.JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;

    private static bool Bool(System.Text.Json.JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.True;

    private static ulong Subtract(ulong value, ulong amount) => value > amount ? value - amount : 0;

    private static string Number(ulong value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Percent(int permille) => (permille / 10.0).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    private void SetStatus(string text, string level)
    {
        _status.Text = text;
        _status.Foreground = (Brush)Application.Current.FindResource(level switch
        {
            "success" => "AccentLightTextBrush",
            "error" => "DangerTextBrush",
            _ => "MutedStrongBrush"
        });
    }

    public void ApplySnapshotMissing()
    {
        _snapshot = null;
        _capacity = null;
        _amount = 0;
        _targetStatus.Text = string.Empty;
        _targets.ItemsSource = null;
        SetStatus(Localizer.Instance["TransportNeedConnect"], "error");
        RecomputeAmount();
        UpdatePost();
    }

    private sealed record ResourceOption(string Name, uint Value);
}

public sealed class AutoFarmWindow : AccountWindow
{
    private readonly List<SlotEditor> _editors = [];
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBox _castleLevel;
    private readonly CheckBox _vipBonus;

    public AutoFarmWindow(AccountSession account) : base(account)
    {
        Title = Localizer.Instance.Format("AutoFarmSubtitle", account.PlayerNameText);
        Width = 1100;
        Height = 720;
        MinWidth = 930;
        MinHeight = 560;
        var root = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel();
        var title = new TextBlock
        {
            Text = Localizer.Instance.Format("AutoFarmSubtitle", account.PlayerNameText),
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)Application.Current.FindResource("InkBrush")
        };
        header.Children.Add(title);
        var toggles = new WrapPanel { Margin = new Thickness(0, 10, 0, 12) };
        var enabled = new CheckBox { Content = Localizer.Instance[account.AutoFarm.Enabled ? "AutoFarmToggleOn" : "AutoFarmToggleOff"], IsChecked = account.AutoFarm.Enabled, Margin = new Thickness(0, 0, 16, 0) };
        enabled.Checked += (_, _) => account.AutoFarm.Enabled = true;
        enabled.Unchecked += (_, _) => account.AutoFarm.Enabled = false;
        toggles.Children.Add(enabled);
        var human = new CheckBox { Content = Localizer.Instance["AutoFarmHumanSimulate"], IsChecked = account.AutoFarm.HumanSimulate, Margin = new Thickness(0, 0, 16, 0) };
        human.Checked += (_, _) => account.AutoFarm.HumanSimulate = true;
        human.Unchecked += (_, _) => account.AutoFarm.HumanSimulate = false;
        toggles.Children.Add(human);
        var developer = new CheckBox { Content = Localizer.Instance["AutoFarmDeveloperMode"], IsChecked = account.AutoFarm.DeveloperMode };
        developer.Checked += (_, _) => account.AutoFarm.DeveloperMode = true;
        developer.Unchecked += (_, _) => account.AutoFarm.DeveloperMode = false;
        toggles.Children.Add(developer);
        header.Children.Add(toggles);
        var limits = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        limits.Children.Add(Label(Localizer.Instance["AutoFarmCastleLevel"]));
        _castleLevel = new TextBox
        {
            Text = account.AutoFarm.CastleLevel > 0
                ? account.AutoFarm.CastleLevel.ToString(CultureInfo.InvariantCulture)
                : account.CastleLevel.ToString(CultureInfo.InvariantCulture),
            Width = 70,
            Margin = new Thickness(8, 0, 14, 0)
        };
        limits.Children.Add(_castleLevel);
        _vipBonus = new CheckBox { Content = Localizer.Instance["AutoFarmVip"], IsChecked = account.AutoFarm.VipBonus, VerticalAlignment = VerticalAlignment.Center };
        limits.Children.Add(_vipBonus);
        _castleLevel.TextChanged += (_, _) => RefreshState();
        _vipBonus.Checked += (_, _) => RefreshState();
        _vipBonus.Unchecked += (_, _) => RefreshState();
        header.Children.Add(limits);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(_status);
        var save = new Button { Content = Localizer.Instance["AutoFarmSave"], Style = (Style)Application.Current.FindResource("PrimaryButton"), Margin = new Thickness(12, 0, 0, 0) };
        save.Click += (_, _) => SavePlan();
        footer.Children.Add(save);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var rows = new StackPanel();
        for (var index = 0; index < AutoFarmSettings.MaxSlots; index++)
        {
            var editor = new SlotEditor(account.AutoFarm.Slots[index], index, account,
                command => FarmActionRequested?.Invoke(command));
            _editors.Add(editor);
            rows.Children.Add(editor.Root);
        }
        scroll.Content = rows;
        root.Children.Add(scroll);
        Content = root;
        RefreshState();
    }

    public event EventHandler<AutoFarmPlanSavedEventArgs>? PlanSaved;
    public event Action<FarmWindowCommand>? FarmActionRequested;

    public void RefreshState()
    {
        if (Account.AutoFarm.CastleLevel == 0 && Account.CastleLevel is > 0 and <= 40 &&
            uint.TryParse(_castleLevel.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var currentCastle) &&
            currentCastle == 0)
            _castleLevel.Text = Account.CastleLevel.ToString(CultureInfo.InvariantCulture);
        foreach (var editor in _editors)
        {
            editor.RefreshRoster();
            var castle = Account.AutoFarm.CastleLevel > 0 ? Account.AutoFarm.CastleLevel :
                Account.CastleLevel is > 0 and <= 40 ? (uint)Account.CastleLevel : 1u;
            var slots = FarmCatalog.MarchSlots(castle, _vipBonus.IsChecked == true);
            editor.Root.IsEnabled = editor.Index < slots;
        }
        _status.Text = Account.IsConnected
            ? Account.FarmRunning ? Localizer.Instance["AutoFarmRunning"] : Localizer.Instance["AutoFarmStopped"]
            : Localizer.Instance["AutoFarmOffline"];
    }

    public void ShowFarmStatus(string state, string detail)
    {
        var localizedState = state switch
        {
            "started" => Localizer.Instance["AutoFarmRunning"],
            "stopped" => Localizer.Instance["AutoFarmStopped"],
            _ => state
        };
        _status.Text = detail.Length > 0 ? $"{localizedState}: {detail}" : localizedState;
        _status.Foreground = (Brush)Application.Current.FindResource(
            state is "error" or "blocked" ? "WarnBrush" : "AccentLightTextBrush");
    }

    private void SavePlan()
    {
        try
        {
            if (!uint.TryParse(_castleLevel.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var castleLevel) ||
                castleLevel is < 1 or > 40)
                throw new FormatException("Enter a castle level from 1 to 40.");
            Account.AutoFarm.CastleLevel = castleLevel;
            Account.AutoFarm.VipBonus = _vipBonus.IsChecked == true;
            foreach (var editor in _editors)
                editor.ReadIntoPlan();
            var result = new AutoFarmPlanSavedEventArgs();
            PlanSaved?.Invoke(this, result);
            RefreshState();
            _status.Text = result.ResultMessage ?? Localizer.Instance["AutoFarmSaved"];
            _status.Foreground = (Brush)Application.Current.FindResource(result.ResultLevel switch
            {
                "error" => "DangerTextBrush",
                "warn" => "WarnBrush",
                _ => "AccentLightTextBrush"
            });
        }
        catch (FormatException exception)
        {
            MessageBox.Show(this, exception.Message, Localizer.Instance["AutoFarmTitle"], MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private sealed class SlotEditor
    {
        private readonly AutoFarmSlotPlan _plan;
        public int Index { get; }
        private readonly CheckBox _enabled;
        private readonly ComboBox _resource;
        private readonly TextBox _level;
        private readonly ComboBox _hero1;
        private readonly ComboBox _hero2;
        private readonly ComboBox _troop;
        private readonly TextBox _count;
        private readonly ComboBox _vehicle;
        private readonly TextBox _percent;

        private readonly AccountSession _account;

        public SlotEditor(AutoFarmSlotPlan plan, int index, AccountSession account,
            Action<FarmWindowCommand> actionRequested)
        {
            _plan = plan;
            Index = index;
            _account = account;
            Root = Panel(new StackPanel(), new Thickness(12));
            var grid = new Grid();
            foreach (var width in new[] { 70d, 110d, 65d, 95d, 95d, 90d, 100d, 90d, 75d, 90d, 90d })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            _enabled = new CheckBox { IsChecked = plan.Enabled, VerticalAlignment = VerticalAlignment.Center, Content = $"#{index + 1}" };
            Add(grid, _enabled, 0);
            _resource = new ComboBox { ItemsSource = new[] { new ResourceOption("Food", 1u), new ResourceOption("Wood", 2u), new ResourceOption("Steel", 3u), new ResourceOption("Oil", 4u) }, DisplayMemberPath = nameof(ResourceOption.Name), SelectedValuePath = nameof(ResourceOption.Value), SelectedValue = plan.Resource };
            AddField(grid, _resource, 1, "Resource");
            _level = NumberBox(plan.NodeLevel);
            AddField(grid, _level, 2, "Level");
            _hero1 = SelectionBox();
            AddField(grid, _hero1, 3, "Hero 1 ID");
            _hero2 = SelectionBox();
            AddField(grid, _hero2, 4, "Hero 2 ID");
            _troop = SelectionBox();
            AddField(grid, _troop, 5, "Troop ID");
            _count = NumberBox(plan.TroopCount);
            AddField(grid, _count, 6, "Troop count");
            _vehicle = SelectionBox();
            AddField(grid, _vehicle, 7, "Vehicle ID");
            _percent = NumberBox(plan.TargetPercent);
            AddField(grid, _percent, 8, "Fill %");
            var recall = new Button { Content = Localizer.Instance["AutoFarmRecall"], Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(2) };
            recall.Click += (_, _) => actionRequested(new FarmWindowCommand("farm_recall", index));
            Add(grid, recall, 9);
            var resume = new Button { Content = Localizer.Instance["AutoFarmResume"], Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(2) };
            resume.Click += (_, _) => actionRequested(new FarmWindowCommand("farm_resume", index));
            Add(grid, resume, 10);
            var stack = (StackPanel)Root.Child;
            stack.Children.Add(Label($"SLOT {index + 1}", 10));
            stack.Children.Add(grid);
        }

        public Border Root { get; }

        public void RefreshRoster()
        {
            RefreshChoices(_hero1, _account.FarmHeroes.Select(hero =>
                new SelectionOption(hero.Line, hero.Id)), _plan.Hero1);
            RefreshChoices(_hero2, _account.FarmHeroes.Select(hero =>
                new SelectionOption(hero.Line, hero.Id)), _plan.Hero2);
            RefreshChoices(_troop, _account.FarmArmy.Where(troop => !troop.IsVehicle).Select(troop =>
                new SelectionOption(troop.Line, troop.Id)), _plan.TroopId);
            RefreshChoices(_vehicle, _account.FarmArmy.Where(troop => troop.IsVehicle).Select(troop =>
                new SelectionOption(troop.Line, troop.Id)), _plan.VehicleId);
        }

        public void ReadIntoPlan()
        {
            if (_resource.SelectedValue is not uint resource)
                throw new FormatException("Choose a resource for every configured slot.");
            _plan.Enabled = _enabled.IsChecked == true;
            _plan.Resource = resource;
            _plan.NodeLevel = Parse<uint>(_level, "node level");
            _plan.Hero1 = SelectedNumber<ulong>(_hero1);
            _plan.Hero2 = SelectedNumber<ulong>(_hero2);
            _plan.TroopId = SelectedNumber<uint>(_troop);
            _plan.TroopCount = Parse<ulong>(_count, "troop count");
            _plan.VehicleId = SelectedNumber<uint>(_vehicle);
            _plan.TargetPercent = (int)Parse<uint>(_percent, "fill percentage");
        }

        private static ComboBox SelectionBox() => new()
        {
            DisplayMemberPath = nameof(SelectionOption.Name),
            SelectedValuePath = nameof(SelectionOption.Value),
            Padding = new Thickness(5, 4, 5, 4),
            Margin = new Thickness(2)
        };

        private static void RefreshChoices(ComboBox combo, IEnumerable<SelectionOption> options, ulong selected)
        {
            var choices = new List<SelectionOption> { new(Localizer.Instance["AutoFarmNone"], 0) };
            choices.AddRange(options);
            if (selected > 0 && choices.All(choice => choice.Value != selected))
                choices.Add(new SelectionOption($"ID {selected} (not in current roster)", selected));
            combo.ItemsSource = choices;
            combo.SelectedValue = selected;
            if (combo.SelectedIndex < 0)
                combo.SelectedIndex = 0;
        }

        private static T SelectedNumber<T>(ComboBox combo) where T : struct
        {
            if (combo.SelectedValue is null)
                return default;
            return (T)Convert.ChangeType(combo.SelectedValue, typeof(T), CultureInfo.InvariantCulture);
        }

        private static T Parse<T>(TextBox box, string field) where T : struct, IParsable<T>
        {
            var text = box.Text.Trim();
            if (text.Length == 0)
                return default;
            if (!T.TryParse(text, CultureInfo.InvariantCulture, out var value))
                throw new FormatException($"Enter a valid {field}.");
            return value;
        }

        private static void Add(Grid grid, UIElement child, int column)
        {
            Grid.SetColumn(child, column);
            grid.Children.Add(child);
        }

        private static void AddField(Grid grid, Control control, int column, string caption)
        {
            var stack = new StackPanel();
            stack.Children.Add(Label(caption, 9));
            stack.Children.Add(control);
            Add(grid, stack, column);
        }

        private static TextBox NumberBox<T>(T value) => new()
        {
            Text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0",
            Padding = new Thickness(6, 5, 6, 5),
            Margin = new Thickness(2)
        };

        private sealed record SelectionOption(string Name, ulong Value);
    }

    private sealed record ResourceOption(string Name, uint Value);
}

public sealed record FarmWindowCommand(string Action, int Slot);
