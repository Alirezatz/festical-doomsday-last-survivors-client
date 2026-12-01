using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using Microsoft.Win32;

namespace FesticalDoomsday.Client.Wpf;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<AccountSession> _accounts = [];
    private readonly ObservableCollection<ConsoleEntry> _console = [];
    private readonly AccountStore _store = new(AccountStore.DefaultRegistryPath);
    private readonly AutoFarmPlanStore _planStore = new(
        AutoFarmPlanStore.PathFor(AccountStore.DefaultRegistryPath));
    private readonly DispatcherTimer _memoryTimer = new();
    private readonly Process _process = Process.GetCurrentProcess();
    private BackendBridge? _bridge;
    private AccountWindow? _accountWindow;
    private bool _isPersian;
    private bool _bulkConnect;
    private bool _disconnecting;
    private bool _guildAction;
    private bool _autoBounty;
    private bool _customServerEnabled;
    private string? _customServerHost;
    private string _helpMode = "human";
    private bool _consoleVisible = true;
    private LogVerbosity _verbosity;

    public MainWindow()
    {
        AppLog.Load(AccountStore.DefaultRegistryPath);
        _verbosity = AppLog.Level;
        InitializeComponent();
        AccountCards.ItemsSource = _accounts;
        ConsoleList.ItemsSource = _console;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        _memoryTimer.Interval = TimeSpan.FromSeconds(1);
        _memoryTimer.Tick += (_, _) => UpdateMemoryUsage();
        _memoryTimer.Start();
        Closed += (_, _) =>
        {
            Localizer.Instance.LanguageChanged -= LanguageChanged;
            _memoryTimer.Stop();
            _bridge?.Dispose();
            _bridge = null;
        };
        ApplyLanguage(false);
        _consoleVisible = _verbosity != LogVerbosity.Off;
        ApplyConsoleVisibility();
        LoadAccounts();
        UpdateLogLevelButton();
        AddLog(Text("Application ready. Credentials are stored in LocalAppData.",
            "برنامه آماده است. اطلاعات ورود در LocalAppData نگهداری می‌شود."));
        RefreshUi();
        UpdateMemoryUsage();
    }

    private static string Text(string english, string persian) =>
        Localizer.Instance.IsPersian ? persian : english;

    private void LanguageChanged(object? sender, EventArgs e)
    {
        foreach (var account in _accounts)
            account.RefreshLocalizedText();
        UpdateLogLevelButton();
        ApplyConsoleVisibility();
        RefreshUi();
    }

    private void ApplyLanguage(bool persian)
    {
        _isPersian = persian;
        Localizer.Instance.SetLanguage(persian);
        FlowDirection = persian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        EnglishButton.Opacity = persian ? 0.65 : 1;
        PersianButton.Opacity = persian ? 1 : 0.65;
    }

    private void English_Click(object sender, RoutedEventArgs e) => ApplyLanguage(false);
    private void Persian_Click(object sender, RoutedEventArgs e) => ApplyLanguage(true);

    private void LoadAccounts()
    {
        foreach (var path in _store.Load())
        {
            if (!File.Exists(path))
            {
                AddLog(Text($"Saved account file is missing: {path}", $"فایل اکانت ذخیره‌شده پیدا نشد: {path}"), "warn");
                continue;
            }

            try
            {
                AddAccountFile(path, persist: false);
            }
            catch (Exception ex)
            {
                AddLog(Text($"Could not load {Path.GetFileName(path)}: {ex.Message}",
                    $"بارگذاری {Path.GetFileName(path)} ناموفق بود: {ex.Message}"), "warn");
            }
        }
    }

    private void AddAccountFile(string path, bool persist = true, bool randomizeDeviceId = false)
    {
        path = Path.GetFullPath(path);
        AccountStore.Validate(path);
        if (_accounts.Any(a => string.Equals(a.CapturePath, path, StringComparison.OrdinalIgnoreCase)))
            return;
        if (randomizeDeviceId)
            AccountStore.AssignRandomDeviceId(path, AccountStore.CollectAssignedDeviceIds(_accounts));

        var account = new AccountSession(path);
        _planStore.LoadInto(AutoFarmPlanStore.KeyFor(path), account.AutoFarm);
        _accounts.Add(account);
        if (persist)
            _store.Save(_accounts);
        AddLog(Text($"Added account {account.DisplayName}. Credentials remain private.",
            $"اکانت {account.DisplayName} اضافه شد؛ اطلاعات ورود محرمانه باقی می‌ماند."), "success");
        RefreshUi();
    }

    private void RefreshUi()
    {
        EmptyAccountsHint.Visibility = _accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var connected = _accounts.Count(a => a.IsConnected);
        var connecting = _accounts.Count(a => a.IsConnecting);
        AccountsSummary.Text = _accounts.Count == 0
            ? string.Empty
            : Localizer.Instance.Format("AccountsSummary", _accounts.Count, connected, connecting,
                _accounts.Count - connected - connecting);
        ConnectionSummary.Text = _accounts.Count == 0
            ? Text("No accounts yet", "هنوز اکانتی نیست")
            : Text($"{_accounts.Count} accounts · {connected} online", $"{_accounts.Count} اکانت · {connected} متصل");
        ConnectionLabel.Text = _accounts.Count > 0 && connected == _accounts.Count
            ? Text("All connected", "همه متصل")
            : connected > 0 ? $"{connected}/{_accounts.Count} " + Text("connected", "متصل")
            : _accounts.Any(a => a.IsConnecting) || _bulkConnect || _disconnecting || _guildAction
                ? Text("Working…", "در حال انجام…")
                : Text("Disconnected", "قطع");
        ConnectionDot.Fill = connected > 0 ? (Brush)FindResource("AccentBrush")
            : _accounts.Any(a => a.IsConnecting) ? (Brush)FindResource("WarnBrush")
            : new SolidColorBrush(Color.FromRgb(62, 75, 69));
        ConnectButton.IsEnabled = _accounts.Any(a => !a.IsConnected) && !IsBusy;
        DisconnectAll.IsEnabled = connected > 0 && !IsBusy;
        JoinAlliance.IsEnabled = connected > 0 && !IsBusy && !string.IsNullOrWhiteSpace(AllianceNameTextBox.Text);
        LeaveAlliance.IsEnabled = connected > 0 && !IsBusy;
        AllianceNameTextBox.IsEnabled = !IsBusy;
        CustomServerButton.IsEnabled = !IsBusy &&
            (_customServerEnabled || !string.IsNullOrWhiteSpace(CustomServerHostTextBox.Text));
        CustomServerHostTextBox.IsEnabled = !_customServerEnabled && !IsBusy;
        CustomServerButton.Content = Localizer.Instance[_customServerEnabled ? "UsingCustomServer" : "UseCustomServer"];
        AutoBountyButton.Content = Localizer.Instance[_autoBounty ? "AutoBountyOn" : "AutoBounty"];
        StatusLine.Text = _accounts.Count == 0
            ? Text("Add account JSON files to get started.", "برای شروع، فایل JSON اکانت‌ها را اضافه کن.")
            : _customServerEnabled
                ? Text($"New connections use {_customServerHost}; every account keeps its own port.",
                    $"اتصال‌های جدید از {_customServerHost} استفاده می‌کنند و پورت هر اکانت حفظ می‌شود.")
                : connected == 0
                    ? Text("Ready. Connect the accounts when you want to start.", "آماده. برای شروع اکانت‌ها را وصل کن.")
                    : Text($"{connected} of {_accounts.Count} accounts are online.", $"{connected} اکانت از {_accounts.Count} اکانت متصل است.");
        StatusDot.Fill = connected > 0 ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("MutedBrush");
    }

    private bool IsBusy => _bulkConnect || _disconnecting || _guildAction || _accounts.Any(a => a.IsConnecting);

    private void UpdateMemoryUsage()
    {
        try
        {
            _process.Refresh();
            var megabytes = _process.WorkingSet64 / 1024d / 1024d;
            MemoryValue.Text = megabytes >= 1024 ? $"{megabytes / 1024:0.0} GB" : $"{megabytes:0} MB";
        }
        catch (InvalidOperationException)
        {
            MemoryValue.Text = "—";
        }
    }

    private BackendBridge EnsureBridge()
    {
        if (_bridge is { IsRunning: true })
            return _bridge;
        _bridge?.Dispose();
        _bridge = new BackendBridge(HandleBackendEvent);
        _bridge.Start();
        return _bridge;
    }

    private bool Send(AccountSession account, object command)
    {
        try
        {
            if (_bridge is not { IsRunning: true })
                throw new InvalidOperationException("The shared backend is not running.");
            _bridge.Send(command);
            return true;
        }
        catch (Exception ex)
        {
            AddLog($"{account.Name}: {Text("Backend command failed", "ارسال فرمان به بک‌اند ناموفق بود")}: {ex.Message}", "error");
            return false;
        }
    }

    private async Task<bool> ConnectAccountAsync(AccountSession account)
    {
        if (account.IsConnected || account.IsConnecting)
            return account.IsConnected;
        account.IsConnecting = true;
        account.ConnectionAttempt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RefreshUi();
        try
        {
            EnsureBridge().Send(new
            {
                action = "connect",
                account = account.CapturePath,
                capture_path = account.CapturePath,
                custom_server_host = _customServerEnabled ? _customServerHost : null
            });
            AddLog($"{account.Name}: {Text("connecting to the game server.", "در حال اتصال به سرور بازی.")}");
            var connected = await account.ConnectionAttempt.Task.WaitAsync(TimeSpan.FromSeconds(45));
            if (connected)
                Send(account, new { action = "bounty_auto", account = account.CapturePath, enabled = _autoBounty });
            return connected;
        }
        catch (TimeoutException)
        {
            Send(account, new { action = "disconnect", account = account.CapturePath });
            ResetAccount(account);
            AddLog($"{account.Name}: {Text("connection timed out.", "زمان اتصال به پایان رسید.")}", "error");
            return false;
        }
        catch (Exception ex)
        {
            ResetAccount(account);
            AddLog($"{account.Name}: {Text("could not connect", "اتصال شروع نشد")}: {ex.Message}", "error");
            return false;
        }
        finally
        {
            account.ConnectionAttempt = null;
            RefreshUi();
        }
    }

    private static void ResetAccount(AccountSession account)
    {
        account.IsConnecting = false;
        account.IsConnected = false;
        account.GuildKnown = false;
        account.InGuild = false;
        account.GuildName = string.Empty;
        account.ResetPlayerBase();
        account.ResetBag();
        account.ResetTradingPost();
        account.ResetFarmRoster();
        account.ResetBountyTickets();
        account.SetAutoSpin(false, "off");
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
            return;
        _bulkConnect = true;
        RefreshUi();
        try
        {
            foreach (var account in _accounts.Where(a => !a.IsConnected).ToArray())
                await ConnectAccountAsync(account);
        }
        finally
        {
            _bulkConnect = false;
            RefreshUi();
        }
    }

    private async void DisconnectAll_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
            return;
        if (MessageBox.Show(this, Text("Disconnect all connected accounts?", "اتصال همه اکانت‌های متصل قطع شود؟"),
                Text("Disconnect all", "قطع اتصال همه"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        _disconnecting = true;
        RefreshUi();
        try
        {
            foreach (var account in _accounts.Where(a => a.IsConnected).ToArray())
            {
                Send(account, new { action = "disconnect", account = account.CapturePath });
                ResetAccount(account);
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 5001)));
            }
        }
        finally
        {
            _disconnecting = false;
            RefreshUi();
        }
    }

    private async void AccountConnection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account } || IsBusy)
            return;
        if (account.IsConnected)
        {
            Send(account, new { action = "disconnect", account = account.CapturePath });
            ResetAccount(account);
            RefreshUi();
        }
        else
            await ConnectAccountAsync(account);
    }

    private void RemoveAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account } || IsBusy)
            return;
        if (MessageBox.Show(this, Text($"Remove {account.DisplayName} from this list?", $"اکانت {account.DisplayName} از فهرست حذف شود؟"),
                Localizer.Instance["RemoveAccount"], MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        if (account.IsConnected)
            Send(account, new { action = "remove", account = account.CapturePath });
        ResetAccount(account);
        _accounts.Remove(account);
        try
        {
            _store.Save(_accounts);
        }
        catch (Exception ex)
        {
            AddLog(Text($"Account was removed, but the list could not be saved: {ex.Message}",
                $"اکانت حذف شد، اما ذخیره فهرست ناموفق بود: {ex.Message}"), "error");
        }
        RefreshUi();
    }

    private void Information_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AccountSession account })
            new InventoryWindow(account) { Owner = this }.Show();
    }

    private void Bag_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;
        if (account.IsConnected)
            Send(account, new { action = "bag_items", account = account.CapturePath });
        new BagWindow(account, UseBagItem) { Owner = this }.Show();
    }

    private void UseBagItem(AccountSession account, BagStack stack, ulong count)
    {
        if (!account.IsConnected || count == 0)
        {
            AddLog(Text("Connect this account before using bag items.", "برای استفاده از آیتم‌های کیف، اکانت را وصل کن."), "warn");
            return;
        }
        Send(account, new { action = "item_use", account = account.CapturePath, item_id = stack.ItemId, count });
    }

    private void Transport_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;
        ShowAccountWindow(account, new TransportWindow(account,
            (targetId) => Send(account, new { action = "transport_capacity", account = account.CapturePath, target_id = targetId }),
            (targetId, resource, amount) => Send(account, new { action = "transport_send", account = account.CapturePath, target_id = targetId, sub_type = resource, amount })));
        if (account.IsConnected)
            Send(account, new { action = "transport_info", account = account.CapturePath });
    }

    private void AutoFarm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;
        var window = new AutoFarmWindow(account);
        window.PlanSaved += (_, args) => SaveFarmPlan(account, args);
        window.FarmActionRequested += command => Send(account, new
        {
            action = command.Action,
            account = account.CapturePath,
            sub_type = command.Slot
        });
        ShowAccountWindow(account, window);
        if (account.IsConnected)
        {
            Send(account, new { action = "heroes", account = account.CapturePath });
            Send(account, new { action = "army", account = account.CapturePath });
            Send(account, new { action = "farm_state", account = account.CapturePath });
        }
    }

    private void ShowAccountWindow(AccountSession account, Window window)
    {
        if (_accountWindow is { IsVisible: true } current)
        {
            if (ReferenceEquals(current.DataContext, account))
            {
                current.Activate();
                return;
            }
            current.Close();
        }
        window.DataContext = account;
        window.Owner = this;
        window.Closed += (_, _) => { if (ReferenceEquals(_accountWindow, window)) _accountWindow = null; };
        _accountWindow = (AccountWindow)window;
        window.Show();
    }

    private void SaveFarmPlan(AccountSession account, AutoFarmPlanSavedEventArgs? result = null)
    {
        try
        {
            AutoFarmPlanPayload? payload = null;
            if (account.IsConnected)
            {
                var settings = account.AutoFarm;
                var castle = settings.CastleLevel > 0
                    ? settings.CastleLevel
                    : account.CastleLevel is > 0 and <= 40 ? (uint)account.CastleLevel : 1u;
                settings.CastleLevel = castle;
                var slotLimit = FarmCatalog.MarchSlots(castle, settings.VipBonus);
                var configuredSlots = 0;
                foreach (var slot in settings.Slots.Take((int)slotLimit))
                {
                    var configured = slot.Hero1 > 0 || slot.Hero2 > 0 || slot.TroopId > 0 ||
                                     slot.TroopCount > 0 || slot.VehicleId > 0;
                    if (!slot.Enabled || !configured)
                        continue;
                    if (slot.Hero1 == 0 || slot.TroopId == 0 || slot.TroopCount == 0)
                        throw new InvalidOperationException("Each enabled Auto Farm slot needs a hero, troop type, and troop count.");
                    if (slot.TargetPercent is < 10 or > 100)
                        throw new InvalidOperationException("Auto Farm fill percentage must be from 10 to 100.");
                    if (account.IsConnected && account.FarmArmy.Count > 0)
                    {
                        var ownedTroops = account.FarmArmy.FirstOrDefault(troop => troop.Id == slot.TroopId);
                        if (ownedTroops is null || slot.TroopCount > ownedTroops.Count)
                            throw new InvalidOperationException($"Slot troop count exceeds the available stack for troop {slot.TroopId}.");
                    }
                    if (slot.VehicleId > 0 && !FarmCatalog.IsVehicle(slot.VehicleId))
                        throw new InvalidOperationException($"Vehicle ID {slot.VehicleId} is not a vehicle.");
                    if (account.IsConnected && account.FarmHeroes.Count > 0 &&
                        account.FarmHeroes.All(hero => hero.Id != slot.Hero1))
                        throw new InvalidOperationException($"Hero ID {slot.Hero1} is not in this account's roster.");
                    if (account.IsConnected && slot.VehicleId > 0 && account.FarmArmy.Count > 0 &&
                        account.FarmArmy.All(troop => troop.Id != slot.VehicleId))
                        throw new InvalidOperationException($"Vehicle ID {slot.VehicleId} is not in this account's army.");
                    if (FarmCatalog.IsLoaded)
                    {
                        var maxLevel = FarmCatalog.MaxNodeLevel(slot.Resource);
                        if (maxLevel > 0)
                            slot.NodeLevel = Math.Clamp(slot.NodeLevel == 0 ? castle : slot.NodeLevel, 1, maxLevel);
                        if (FarmCatalog.IsVehicle(slot.TroopId))
                            throw new InvalidOperationException($"Troop ID {slot.TroopId} is a vehicle; choose it in the vehicle field.");
                        var troopLoad = checked(slot.TroopCount * FarmCatalog.LoadOf(slot.TroopId));
                        var vehicleLoad = slot.VehicleId == 0 ? 0 : FarmCatalog.LoadOf(slot.VehicleId);
                        var capacity = FarmCatalog.MarchCapacity(castle);
                        var requestedLoad = checked(checked(troopLoad + vehicleLoad) * (ulong)slot.TargetPercent) / 100;
                        if (capacity > 0 && requestedLoad > capacity)
                            throw new InvalidOperationException($"Slot load exceeds the {capacity:N0} march capacity for Castle level {castle}.");
                    }
                    configuredSlots++;
                }
                if (settings.Enabled && configuredSlots == 0)
                    throw new InvalidOperationException("Enable at least one configured Auto Farm slot before starting the farm.");
                payload = new AutoFarmPlanPayload
                {
                    Enabled = settings.Enabled,
                    SlotLimit = slotLimit,
                    CastleLevel = castle,
                    HumanSimulate = settings.HumanSimulate,
                    DeveloperMode = settings.DeveloperMode,
                    Slots = settings.Slots.Take((int)slotLimit).Select((slot, index) => new AutoFarmSlotPayload
                    {
                        Index = index,
                        Enabled = slot.Enabled && slot.TroopId != 0 && slot.TroopCount > 0 && slot.Hero1 != 0,
                        Resource = slot.Resource,
                        NodeLevel = slot.NodeLevel > 0 ? slot.NodeLevel : castle,
                        Hero1 = slot.Hero1,
                        Hero2 = slot.Hero2,
                        VehicleId = slot.VehicleId,
                        TroopId = slot.TroopId,
                        TroopCount = slot.TroopCount,
                        TargetPercent = slot.TargetPercent
                    }).ToList()
                };
            }
            _planStore.Save(AutoFarmPlanStore.KeyFor(account.CapturePath), account.AutoFarm);
            if (payload is not null && !Send(account, new { action = "farm_plan", account = account.CapturePath, plan = payload }))
            {
                var warning = Text("The plan was saved, but could not be sent to the backend.",
                    "برنامه ذخیره شد، اما به بک‌اند ارسال نشد.");
                AddLog(warning, "warn");
                if (result is not null)
                {
                    result.ResultLevel = "warn";
                    result.ResultMessage = warning;
                }
                return;
            }
            AddLog(Text($"Saved the Auto Farm plan for {account.DisplayName}.", $"برنامهٔ فارم خودکار {account.DisplayName} ذخیره شد."), "success");
            if (result is not null)
            {
                result.ResultLevel = "success";
                result.ResultMessage = account.IsConnected
                    ? Localizer.Instance[account.AutoFarm.Enabled ? "AutoFarmSaved" : "AutoFarmSavedOff"]
                    : Localizer.Instance["AutoFarmOffline"];
            }
        }
        catch (Exception ex)
        {
            AddLog(Text($"Could not save the Auto Farm plan: {ex.Message}", $"ذخیرهٔ برنامهٔ فارم خودکار ناموفق بود: {ex.Message}"), "error");
            if (result is not null)
            {
                result.ResultLevel = "error";
                result.ResultMessage = Localizer.Instance.Format("AutoFarmSaveFailed", ex.Message);
            }
        }
    }

    private void Spin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;
        if (!account.IsConnected)
        {
            AddLog($"{account.Name}: {Text("connect before spinning the Bounty wheel.", "پیش از چرخاندن گردونه اکانت را وصل کن.")}", "warn");
            return;
        }
        var enabled = !account.AutoSpinOn;
        if (Send(account, new { action = "bounty_spin", account = account.CapturePath, enabled }))
            account.SetAutoSpin(enabled, enabled ? "spinning" : "off");
    }

    private void AutoBounty_Click(object sender, RoutedEventArgs e)
    {
        _autoBounty = !_autoBounty;
        foreach (var account in _accounts.Where(a => a.IsConnected))
            Send(account, new { action = "bounty_auto", account = account.CapturePath, enabled = _autoBounty });
        RefreshUi();
    }

    private void HelpMode_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string mode } || mode == _helpMode)
            return;
        _helpMode = mode;
        foreach (var account in _accounts.Where(a => a.IsConnected))
            Send(account, new { action = "alliance_help_mode", account = account.CapturePath, mode });
    }

    private void AllianceName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            RefreshUi();
    }

    private void CustomServerHost_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            RefreshUi();
    }

    private void CustomServer_Click(object sender, RoutedEventArgs e)
    {
        if (_customServerEnabled)
        {
            _customServerEnabled = false;
            _customServerHost = null;
        }
        else
        {
            var value = CustomServerHostTextBox.Text.Trim().Trim('[', ']');
            if (!IPAddress.TryParse(value, out _) &&
                (value.Contains(':') || Uri.CheckHostName(value) != UriHostNameType.Dns))
            {
                SetStatus(Text("Enter a valid hostname or IP address without a port.", "نام میزبان یا IP معتبر را بدون پورت وارد کن."), "warn");
                return;
            }
            _customServerHost = value;
            _customServerEnabled = true;
        }
        RefreshUi();
    }

    private async void JoinAlliance_Click(object sender, RoutedEventArgs e) =>
        await RunAllianceActionAsync("guild_join_by_name", AllianceNameTextBox.Text.Trim());

    private async void LeaveAlliance_Click(object sender, RoutedEventArgs e) =>
        await RunAllianceActionAsync("guild_leave", null);

    private async Task RunAllianceActionAsync(string action, string? guildName)
    {
        var accounts = _accounts.Where(a => a.IsConnected).ToArray();
        if (accounts.Length == 0 || IsBusy)
            return;
        if (action == "guild_join_by_name" && string.IsNullOrWhiteSpace(guildName))
        {
            AddLog(Text("Enter an Alliance TAG or name first.", "ابتدا TAG یا نام اتحاد را وارد کن."), "warn");
            return;
        }
        if (MessageBox.Show(this,
                action == "guild_leave" ? Text("Send leave requests to all connected accounts?", "درخواست خروج برای همهٔ اکانت‌های متصل ارسال شود؟")
                    : Text($"Send join requests for {guildName} to all connected accounts?", $"درخواست پیوستن به {guildName} برای همهٔ اکانت‌های متصل ارسال شود؟"),
                Text("Confirm alliance action", "تأیید عملیات اتحاد"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        _guildAction = true;
        RefreshUi();
        try
        {
            foreach (var account in accounts)
            {
                var completion = new TaskCompletionSource<GuildActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                account.GuildActionAttempt = completion;
                try
                {
                    object command = action == "guild_leave"
                        ? new { action, account = account.CapturePath }
                        : new { action, account = account.CapturePath, guild_name = guildName };
                    if (!Send(account, command))
                        continue;
                    var result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    AddLog($"{account.Name}: {result.Error ?? (result.Success ? Text("alliance action confirmed.", "عملیات اتحاد تأیید شد.") : Text("alliance action failed.", "عملیات اتحاد ناموفق بود."))}",
                        result.Success ? "success" : "error");
                }
                catch (TimeoutException)
                {
                    AddLog($"{account.Name}: {Text("alliance action result timed out; verify its in-game state before retrying.", "نتیجه عملیات اتحاد نامشخص است؛ پیش از تلاش دوباره وضعیت بازی را بررسی کن.")}", "error");
                }
                finally
                {
                    account.GuildActionAttempt = null;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 5001)));
            }
        }
        finally
        {
            _guildAction = false;
            RefreshUi();
        }
    }

    private async void BuildCapture_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Text("Select network capture", "انتخاب فایل ضبط شبکه"),
            Filter = "Wireshark capture (*.pcap;*.pcapng)|*.pcap;*.pcapng"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        var output = Path.ChangeExtension(dialog.FileName, ".json");
        if (File.Exists(output) && MessageBox.Show(this, Text($"Overwrite {output}?", $"فایل {output} جایگزین شود؟"),
                Text("Overwrite account JSON", "جایگزینی فایل JSON"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        BuildCaptureButton.IsEnabled = false;
        try
        {
            var path = await Task.Run(() => CaptureExtractor.ExtractToJson(dialog.FileName, output, line => Dispatcher.Invoke(() => AddLog(line))));
            AddAccountFile(path, randomizeDeviceId: true);
        }
        catch (Exception ex)
        {
            AddLog(Text($"Capture extraction error: {ex.Message}", $"خطای استخراج: {ex.Message}"), "error");
        }
        finally
        {
            BuildCaptureButton.IsEnabled = true;
        }
    }

    private void ImportAccount_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("Add account JSON files", "افزودن فایل‌های JSON اکانت"), Filter = "Account JSON (*.json)|*.json", Multiselect = true };
        if (dialog.ShowDialog(this) != true)
            return;
        foreach (var path in dialog.FileNames)
        {
            try { AddAccountFile(path, randomizeDeviceId: true); }
            catch (Exception ex) { AddLog(Text($"Could not add {Path.GetFileName(path)}: {ex.Message}", $"افزودن {Path.GetFileName(path)} ناموفق بود: {ex.Message}"), "error"); }
        }
    }

    private void Telegram_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://t.me/DoomsdayFTGroup") { UseShellExecute = true });

    private void YouTube_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://www.youtube.com/@DoomsdayFT") { UseShellExecute = true });

    private void ConsoleToggle_Click(object sender, RoutedEventArgs e)
    {
        _consoleVisible = !_consoleVisible;
        ApplyConsoleVisibility();
    }

    private void ApplyConsoleVisibility()
    {
        ConsolePanel.Visibility = _consoleVisible && _verbosity != LogVerbosity.Off ? Visibility.Visible : Visibility.Collapsed;
        ConsoleToggleButton.Content = Localizer.Instance[_consoleVisible ? "ConsoleHide" : "ConsoleShow"];
        ConsoleEmptyHint.Visibility = _console.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ConsoleToggleButton_Click(object sender, RoutedEventArgs e) => ConsoleToggle_Click(sender, e);

    private void LogLevel_Click(object sender, RoutedEventArgs e)
    {
        var wasOff = _verbosity == LogVerbosity.Off;
        _verbosity = _verbosity switch
        {
            LogVerbosity.Normal => LogVerbosity.Debug,
            LogVerbosity.Debug => LogVerbosity.Off,
            _ => LogVerbosity.Normal
        };
        AppLog.Level = _verbosity;
        AppLog.Save();
        if (_verbosity == LogVerbosity.Off)
            _consoleVisible = false;
        else if (wasOff)
            _consoleVisible = true;
        ApplyConsoleVisibility();
        UpdateLogLevelButton();
    }

    private void UpdateLogLevelButton() =>
        LogLevelButton.Content = Localizer.Instance[_verbosity switch
        {
            LogVerbosity.Off => "LogLevelOff",
            LogVerbosity.Debug => "LogLevelDebug",
            _ => "LogLevelNormal"
        }];

    private void ClearConsole_Click(object sender, RoutedEventArgs e)
    {
        _console.Clear();
        ConsoleEmptyHint.Visibility = Visibility.Visible;
    }

    private void SetStatus(string message, string level = "info")
    {
        StatusLine.Text = message;
        StatusDot.Fill = level switch
        {
            "error" => (Brush)FindResource("DangerTextBrush"),
            "warn" => (Brush)FindResource("WarnBrush"),
            "success" => (Brush)FindResource("AccentBrush"),
            _ => (Brush)FindResource("MutedBrush")
        };
    }

    private void AddLog(string message, string level = "info")
    {
        if (!AppLog.Allows(level))
            return;
        _console.Add(new ConsoleEntry(DateTime.Now, level, message));
        while (_console.Count > 500)
            _console.RemoveAt(0);
        ConsoleEmptyHint.Visibility = _console.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_console.Count > 0)
            ConsoleList.ScrollIntoView(_console[^1]);
    }

    private void HandleBackendEvent(JsonElement message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!message.TryGetProperty("type", out var typeValue))
                return;
            var type = typeValue.GetString() ?? string.Empty;
            if (type == "ready")
            {
                AddLog(Text("Shared backend service ready.", "بک‌اند مشترک آماده است."));
                return;
            }
            var id = message.TryGetProperty("account", out var accountValue) ? accountValue.GetString() : null;
            var account = _accounts.FirstOrDefault(a => string.Equals(a.CapturePath, id, StringComparison.OrdinalIgnoreCase));
            if (account is null)
            {
                if (type is "error" or "log")
                    AddLog(message.TryGetProperty("message", out var globalMessage) ? globalMessage.GetString() ?? string.Empty : type,
                        type == "error" ? "error" : "info");
                return;
            }
            var prefix = account.Name + ": ";
            switch (type)
            {
                case "connection":
                    account.IsConnected = message.TryGetProperty("connected", out var connected) && connected.ValueKind == JsonValueKind.True;
                    account.IsConnecting = false;
                    account.ConnectionAttempt?.TrySetResult(account.IsConnected);
                    if (!account.IsConnected)
                    {
                        ResetAccount(account);
                        if (_accountWindow is TransportWindow transportWindow &&
                            ReferenceEquals(transportWindow.Account, account))
                            transportWindow.ApplySnapshotMissing();
                        if (_accountWindow is AutoFarmWindow farmWindow &&
                            ReferenceEquals(farmWindow.Account, account))
                            farmWindow.RefreshState();
                    }
                    else
                    {
                        Send(account, new { action = "alliance_help_mode", account = account.CapturePath, mode = _helpMode });
                        Send(account, new { action = "alliance_auto_help", account = account.CapturePath, enabled = true });
                        Send(account, new { action = "bounty_auto", account = account.CapturePath, enabled = _autoBounty });
                        SendFarmPlanIfEnabled(account);
                    }
                    if (message.TryGetProperty("message", out var connectionMessage) &&
                        !string.IsNullOrWhiteSpace(connectionMessage.GetString()))
                        AddLog(prefix + connectionMessage.GetString(), account.IsConnected ? "info" : "warn");
                    break;
                case "player_base":
                    if (message.TryGetProperty("known", out var baseKnown) && baseKnown.ValueKind == JsonValueKind.True)
                        account.SetPlayerBase(ReadString(message, "name"), ReadNumber(message, "level"),
                            ReadNumber(message, "might"), ReadNumber(message, "food"), ReadNumber(message, "wood"),
                            ReadNumber(message, "steel"), ReadNumber(message, "oil"));
                    else
                        account.ResetPlayerBase();
                    if (_accountWindow is AutoFarmWindow baseWindow && ReferenceEquals(baseWindow.Account, account))
                        baseWindow.RefreshState();
                    break;
                case "guild_state":
                    account.GuildKnown = !message.TryGetProperty("known", out var guildKnown) || guildKnown.ValueKind != JsonValueKind.False;
                    account.InGuild = message.TryGetProperty("in_guild", out var inGuild) && inGuild.ValueKind == JsonValueKind.True;
                    account.GuildName = ReadString(message, "guild_name") ?? string.Empty;
                    break;
                case "guild_action_result":
                    account.GuildActionAttempt?.TrySetResult(new GuildActionResult(
                        message.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True,
                        ReadString(message, "error"),
                        message.TryGetProperty("guild_id", out var guildId) && guildId.TryGetUInt64(out var parsedGuild) ? parsedGuild : null,
                        ReadString(message, "guild_name")));
                    break;
                case "alliance_help_state":
                    account.AllianceHelpEnabled = message.TryGetProperty("enabled", out var helpEnabled) &&
                                                  helpEnabled.ValueKind == JsonValueKind.True;
                    account.AllianceHelpState = ReadString(message, "state") ?? "off";
                    account.AllianceHelpPendingCount = (int)ReadNumber(message, "pending_count");
                    account.AllianceHelpErrorCode = (int)ReadNumber(message, "error_code");
                    if (message.TryGetProperty("total_helps", out var totalHelps) &&
                        totalHelps.ValueKind == JsonValueKind.Number &&
                        totalHelps.TryGetUInt64(out var helpCount))
                        account.SetHelpCount(helpCount);
                    break;
                case "bag_items":
                    var items = new List<(uint Id, ulong Count)>();
                    if (message.TryGetProperty("items", out var itemList) && itemList.ValueKind == JsonValueKind.Array)
                        foreach (var item in itemList.EnumerateArray())
                        {
                            var itemId = ReadNumber(item, "id");
                            if (itemId is > 0 and <= uint.MaxValue)
                                items.Add(((uint)itemId, ReadNumber(item, "count")));
                        }
                    account.SetBagItems(items, message.TryGetProperty("known", out var bagKnown) && bagKnown.ValueKind == JsonValueKind.True);
                    break;
                case "bag_item":
                    var changedId = ReadNumber(message, "id");
                    if (changedId is > 0 and <= uint.MaxValue)
                        account.UpdateBagItem((uint)changedId, ReadNumber(message, "count"));
                    break;
                case "bounty_tickets":
                    if (message.TryGetProperty("tickets", out var tickets) && tickets.TryGetUInt64(out var total))
                        account.SetBountyTickets(total, message.TryGetProperty("last_reward", out var reward) && reward.TryGetUInt64(out var last) ? last : 0);
                    else
                        account.ResetBountyTickets();
                    break;
                case "bounty_state":
                    account.BountyMode = message.TryGetProperty("enabled", out var bountyEnabled) && bountyEnabled.ValueKind == JsonValueKind.True ? "on" : "off";
                    break;
                case "bounty_spin":
                    account.SetAutoSpin(message.TryGetProperty("enabled", out var spinEnabled) && spinEnabled.ValueKind == JsonValueKind.True,
                        ReadString(message, "state") ?? "off");
                    break;
                case "heroes":
                    var heroes = new List<(ulong Id, ulong Level, bool Awakened)>();
                    if (message.TryGetProperty("heroes", out var heroList) && heroList.ValueKind == JsonValueKind.Array)
                        foreach (var hero in heroList.EnumerateArray())
                            heroes.Add((ReadNumber(hero, "id"), ReadNumber(hero, "level"),
                                hero.TryGetProperty("awakened", out var awakened) && awakened.ValueKind == JsonValueKind.True));
                    account.SetFarmHeroes(heroes);
                    if (_accountWindow is AutoFarmWindow heroesWindow && ReferenceEquals(heroesWindow.Account, account))
                        heroesWindow.RefreshState();
                    break;
                case "army":
                    var troops = new List<(uint Id, ulong Count)>();
                    if (message.TryGetProperty("troops", out var troopList) && troopList.ValueKind == JsonValueKind.Array)
                        foreach (var troop in troopList.EnumerateArray())
                        {
                            var troopId = ReadNumber(troop, "id");
                            if (troopId is > 0 and <= uint.MaxValue)
                                troops.Add(((uint)troopId, ReadNumber(troop, "count")));
                        }
                    account.SetFarmArmy(troops);
                    if (_accountWindow is AutoFarmWindow armyWindow && ReferenceEquals(armyWindow.Account, account))
                        armyWindow.RefreshState();
                    break;
                case "transport_info":
                case "transport_capacity":
                case "transport_result":
                    if (_accountWindow is TransportWindow transport && ReferenceEquals(transport.Account, account))
                        transport.HandleBackendEvent(message);
                    if (type == "transport_info")
                    {
                        if (message.TryGetProperty("known", out var postKnown) && postKnown.ValueKind == JsonValueKind.True &&
                            message.TryGetProperty("level", out var postLevel) && postLevel.TryGetUInt32(out var level))
                            account.SetTradingPost(level);
                        else
                            account.ResetTradingPost();
                    }
                    break;
                case "farm_state":
                    account.FarmRunning = message.TryGetProperty("enabled", out var farmEnabled) && farmEnabled.ValueKind == JsonValueKind.True;
                    if (_accountWindow is AutoFarmWindow farm && ReferenceEquals(farm.Account, account))
                        farm.RefreshState();
                    break;
                case "farm_status":
                    var farmStatus = ReadString(message, "status") ?? string.Empty;
                    if (farmStatus == "started")
                        account.FarmRunning = true;
                    else if (farmStatus == "stopped")
                        account.FarmRunning = false;
                    if (_accountWindow is AutoFarmWindow statusWindow && ReferenceEquals(statusWindow.Account, account))
                        statusWindow.ShowFarmStatus(farmStatus, ReadString(message, "detail") ?? string.Empty);
                    if (farmStatus is "started" or "stopped" or "error" or "blocked")
                        AddLog(prefix + farmStatus +
                               (ReadString(message, "detail") is { Length: > 0 } detail ? $": {detail}" : string.Empty),
                            farmStatus is "error" or "blocked" ? "warn" : "info");
                    break;
                case "error":
                    if (account.IsConnecting)
                    {
                        account.IsConnecting = false;
                        account.ConnectionAttempt?.TrySetResult(false);
                    }
                    AddLog(prefix + ReadString(message, "message"), "error");
                    break;
                case "log":
                    AddLog(prefix + (ReadString(message, "message") ?? string.Empty), ReadString(message, "level") ?? "info");
                    break;
                case "notice":
                    AddLog(prefix + Text("Received an update from the game server.", "به‌روزرسانی از سرور بازی دریافت شد."));
                    break;
            }
            RefreshUi();
        }, DispatcherPriority.Normal);
    }

    private void SendFarmPlanIfEnabled(AccountSession account)
    {
        if (account.AutoFarm.Enabled)
            SaveFarmPlan(account);
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static ulong ReadNumber(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out var number) ? number : 0;
}
