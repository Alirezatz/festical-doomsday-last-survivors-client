using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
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
    private readonly FesticalDoomsday.Client.Updates.OpcodeUpdateSettingsStore _opcodeSettings = new(
        Path.Combine(Path.GetDirectoryName(AccountStore.DefaultRegistryPath) ?? string.Empty, "settings.json"));
    private readonly DispatcherTimer _memoryTimer = new();

    // RefreshUi runs on many paths: never allocate a brush per call.
    private static readonly Brush IdleDotBrush = CreateIdleDotBrush();

    private static Brush CreateIdleDotBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(57, 71, 63));
        brush.Freeze();
        return brush;
    }
    private readonly Process _process = Process.GetCurrentProcess();
    private BackendBridge? _bridge;
    private TransportWindow? _transportWindow;
    private GrowUpWindow? _growUpWindow;
    private BagWindow? _bagWindow;
    private InventoryWindow? _inventoryWindow;
    private AutoCollectRewardsWindow? _autoCollectWindow;
    private readonly HashSet<string> _growUpResourcePromptIds = new(StringComparer.Ordinal);
    private RefineryWindow? _refineryWindow;
    private readonly Dictionary<string, AccountStatsWindow> _accountStatsWindows =
        new(StringComparer.OrdinalIgnoreCase);
    private AutoFarmWindow? _autoFarmWindow;
    private bool _buildingCapture;
    private bool _windowClosed;
    private string _statusMessage = string.Empty;
    private string _statusLevel = "info";
    private bool _isPersian;
    private bool _bulkConnect;
    private bool _disconnecting;
    private bool _guildAction;
    private bool _autoBounty;
    private bool _autoRefinery;
    private bool _autoFarmEnabled;

    /// <summary>All Refinery steps on — the mode the toolbar Auto Refinery toggle starts.</summary>
    private const string DefaultRefineryMode = "plant=1;harvest=1;levelup=1";
    private bool _giftCollectEnabled;
    private object? _giftButtonBackground;
    private object? _giftButtonForeground;
    private bool _allianceTechEnabled;
    private AllianceTechnologyWindow? _allianceTechWindow;
    private object? _techButtonBackground;
    private object? _techButtonForeground;
    private bool _customServerEnabled;
    private string? _customServerHost;
    private string _helpMode = "human";
    private bool _consoleVisible = true;
    private LogVerbosity _verbosity;
    private readonly Queue<ConsoleEntry> _pendingLogs = new();
    private readonly DispatcherTimer _logFlushTimer = new();
    private readonly StreamWriter? _logFile = OpenConsoleLogFile();
    private readonly object _logFileLock = new();
    private const int ConsoleLineLimit = 500;
    private const int DebugConsoleLineLimit = 2000;
    private const int ConsoleLinesPerFlush = 120;
    private const int MaxPendingLogs = 4000;

    public MainWindow()
    {
        AppLog.Load(AccountStore.DefaultRegistryPath);
        _verbosity = AppLog.Level;
        _giftCollectEnabled = AppLog.GiftCollectEnabled;
        _allianceTechEnabled = AppLog.AllianceTechEnabled;
        InitializeComponent();
        _giftButtonBackground = AutoCollectRewardsButton.Background;
        _giftButtonForeground = AutoCollectRewardsButton.Foreground;
        UpdateGiftCollectButton();
        _techButtonBackground = AllianceTechnologyButton.Background;
        _techButtonForeground = AllianceTechnologyButton.Foreground;
        UpdateAllianceTechButton();
        AccountCards.ItemsSource = _accounts;
        ConsoleList.ItemsSource = _console;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        _memoryTimer.Interval = TimeSpan.FromSeconds(1);
        _memoryTimer.Tick += (_, _) => UpdateMemoryUsage();
        _memoryTimer.Start();
        _logFlushTimer.Interval = TimeSpan.FromMilliseconds(120);
        _logFlushTimer.Tick += (_, _) => FlushConsoleQueue();
        Closed += (_, _) =>
        {
            _windowClosed = true;
            foreach (var account in _accounts.ToList())
                account.ConnectionAttempt?.TrySetResult(false);
            Localizer.Instance.LanguageChanged -= LanguageChanged;
            _memoryTimer.Stop();
            _logFlushTimer.Stop();
            _logFile?.Dispose();
            _bridge?.Dispose();
            _bridge = null;
            _process.Dispose();
        };
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        ApplyLanguage(AppLog.PersistedPersian ?? false);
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

    // An async-void handler must never crash on a dialog failure (owner
    // closing mid-prompt): safe default is "cancelled", exactly like
    // dismissing the dialog.
    private bool ConfirmGuarded(string title, string message, string confirm, string cancel)
    {
        try
        {
            return ConfirmDialog.Show(this, title, message, confirm, cancel);
        }
        catch (Exception ex)
        {
            AddLog(Text($"Could not show the confirmation dialog: {ex.Message}",
                $"نمایش گفت‌وگوی تأیید ناموفق بود: {ex.Message}"), "error");
            return false;
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control)
            return;
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
            return;
        switch (e.Key)
        {
            case System.Windows.Input.Key.O:
                ImportAccount_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case System.Windows.Input.Key.B:
                BuildCapture_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case System.Windows.Input.Key.L:
                ClearConsole_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        // LanguageChanged may be raised on a thread that does not own this
        // window (e.g. another UI framework sharing the process); marshal.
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
        AppLog.SaveLanguage(persian);
        _statusMessage = string.Empty;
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
        if (_planStore.LoadInto(AutoFarmPlanStore.KeyFor(path), account.AutoFarm))
        {
            // Legacy plans were stored enabled; under the new model a
            // stored list is a ready template — running is decided by the
            // toolbar Start AutoFarm toggle, never by the file alone.
            account.AutoFarm.Enabled = false;
            account.FarmPlanSaved = account.FarmHasCompleteSlot;
            account.RefreshFarmChip();
        }
        _accounts.Add(account);
        if (persist)
        {
            try
            {
                _store.Save(_accounts);
            }
            catch
            {
                // The caller reports "could not add": the card must not stay
                // in the list (unsaved, lost on restart) next to that error.
                _accounts.Remove(account);
                throw;
            }
        }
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
            : IdleDotBrush;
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
        AutoBountyButton.IsEnabled = _accounts.Count > 0 && !IsBusy;
        AutoRefineryButton.Content = Localizer.Instance[_autoRefinery ? "AutoRefineryOn" : "AutoRefinery"];
        AutoRefineryButton.IsEnabled = _accounts.Count > 0 && !IsBusy;
        StartAutoFarmButton.Content = Localizer.Instance[_autoFarmEnabled ? "StartAutoFarmOn" : "StartAutoFarm"];
        StartAutoFarmButton.IsEnabled = _accounts.Count > 0 && !IsBusy;
        AccountCards.IsEnabled = !(_bulkConnect || _disconnecting || _guildAction);
        StatusLine.Text = _statusMessage.Length > 0 ? _statusMessage : _accounts.Count == 0
            ? Text("Add account JSON files to get started.", "برای شروع، فایل JSON اکانت‌ها را اضافه کن.")
            : _customServerEnabled
                ? Text($"New connections use {_customServerHost}; every account keeps its own port.",
                    $"اتصال‌های جدید از {_customServerHost} استفاده می‌کنند و پورت هر اکانت حفظ می‌شود.")
                : connected == 0
                    ? Text("Ready. Connect the accounts when you want to start.", "آماده. برای شروع اکانت‌ها را وصل کن.")
                    : Text($"{connected} of {_accounts.Count} accounts are online.", $"{connected} اکانت از {_accounts.Count} اکانت متصل است.");
        StatusDot.Fill = _statusMessage.Length > 0
            ? (Brush)FindResource(_statusLevel switch
            {
                "error" => "DangerTextBrush",
                "warn" => "WarnBrush",
                "success" => "AccentBrush",
                _ => "MutedBrush"
            })
            : connected > 0 ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("MutedBrush");
    }

    private bool IsBusy => _bulkConnect || _disconnecting || _guildAction || _accounts.Any(a => a.IsConnecting);

    private void UpdateMemoryUsage()
    {
        try
        {
            _process.Refresh();
            var megabytes = _process.WorkingSet64 / 1024d / 1024d;
            MemoryValue.Text = megabytes >= 1024
                ? FormattableString.Invariant($"{megabytes / 1024:0.0} GB")
                : FormattableString.Invariant($"{megabytes:0} MB");
            MemoryValue.ToolTip = Text(
                $"Client {MemoryValue.Text} (shared backend included)",
                $"کلاینت {MemoryValue.Text} (بک‌اند مشترک شامل می‌شود)");
        }
        catch (Exception)
        {
            MemoryValue.Text = "—";
        }
    }

    private BackendBridge EnsureBridge()
    {
        if (_bridge is { IsRunning: true })
            return _bridge;
        var stale = _bridge;
        _bridge = null;
        stale?.Dispose();
        BackendBridge? created = null;
        created = BackendBridge.CreateForLines(line =>
        {
            if (ReferenceEquals(_bridge, created))
                HandleBackendEvent(line);
        });
        _bridge = created;
        created.Start();
        return created;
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
        var attempt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        account.ConnectionAttempt = attempt;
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

            // Only a safety net for a backend that stopped answering: the
            // backend bounds every attempt itself (ConnectBudgetSeconds, 45 s)
            // and reports the reason, before this gives up and cancels it.
            var connected = await attempt.Task.WaitAsync(TimeSpan.FromSeconds(60));
            // bounty_auto is sent once, by the connection-event handler.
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
            if (ReferenceEquals(account.ConnectionAttempt, attempt))
                account.ConnectionAttempt = null;
            RefreshUi();
        }
    }

    private static void ResetAccount(AccountSession account)
    {
        account.IsConnecting = false;
        account.IsConnected = false;
        account.AllianceHelpEnabled = false;
        account.AllianceHelpState = "off";
        account.AllianceHelpPendingCount = 0;
        account.AllianceHelpErrorCode = 0;
        account.GuildKnown = false;
        account.InGuild = false;
        account.GuildName = string.Empty;
        account.ResetPlayerBase();
        account.ResetBag();
        account.ResetTradingPost();
        account.ResetFarmRoster();
        account.ResetBountyTickets();
        account.BountyMode = "off";
        account.ClearFarmSlotStatuses();
        account.SetAutoSpin(false, "off");
        account.ConnectionAttempt?.TrySetResult(false);
    }

    private void NotifyAccountWindowsDisconnected(AccountSession account)
    {
        if (_transportWindow is { } transport && ReferenceEquals(transport.Account, account))
            transport.ApplySnapshotMissing();
        if (_autoFarmWindow is { } farm && ReferenceEquals(farm.Account, account))
            farm.RefreshState();
    }

    private void CloseAccountWindows(AccountSession account)
    {
        // Every per-account window goes: Transport, Auto Farm, GrowUP,
        // Refinery, Bag, Inventory and the statistics window. Leaving any
        // of them open would keep a removed account's dead session on
        // screen (and subscribed) forever.
        if (_transportWindow is { } transport && ReferenceEquals(transport.Account, account))
            transport.Close();
        if (_autoFarmWindow is { } farm && ReferenceEquals(farm.Account, account))
            farm.Close();
        if (_growUpWindow is { } growUp && ReferenceEquals(growUp.Account, account))
            growUp.Close();
        if (_refineryWindow is { } refinery && ReferenceEquals(refinery.Account, account))
            refinery.Close();
        if (_bagWindow is { } bag && ReferenceEquals(bag.Account, account))
            bag.Close();
        if (_inventoryWindow is { } inventory && ReferenceEquals(inventory.Account, account))
            inventory.Close();
        if (_accountStatsWindows.TryGetValue(account.CapturePath, out var stats))
            stats.Close();
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
            return;
        _bulkConnect = true;
        RefreshUi();
        try
        {
            // A few accounts at a time, each after a random pause
            // (ConnectPacing). One after another, a large account list took
            // many minutes to come online.
            await ConnectPacing.RunAsync(_accounts.Where(a => !a.IsConnected).ToArray(),
                account => ConnectAccountAsync(account),
                cancelled: () => _windowClosed);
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
        if (!ConfirmDialog.Show(this,
                Text("Disconnect all", "قطع اتصال همه"),
                Text("Disconnect all connected accounts?", "اتصال همه اکانت‌های متصل قطع شود؟"),
                Localizer.Instance["DialogDisconnect"], Localizer.Instance["DialogCancel"]))
            return;
        _disconnecting = true;
        RefreshUi();
        try
        {
            foreach (var account in _accounts.Where(a => a.IsConnected).ToArray())
            {
                // Pace BEFORE each send (and never after the last one): the
                // delay exists so the server does not see a burst.
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 5001)));
                if (!account.IsConnected)
                    continue;
                Send(account, new { action = "disconnect", account = account.CapturePath });
                NotifyAccountWindowsDisconnected(account);
                ResetAccount(account);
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
            NotifyAccountWindowsDisconnected(account);
            ResetAccount(account);
            RefreshUi();
        }
        else
            await ConnectAccountAsync(account);
    }

    private void AllianceTechDonateOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account } || !account.IsConnected)
            return;
        if (_allianceTechEnabled)
        {
            AddLog($"{account.Name}: {Localizer.Instance["AllianceTechOneBlockedByAuto"]}", "warn");
            return;
        }

        if (Send(account, new
            {
                action = "alliance_tech_donate",
                account = account.CapturePath,
                count = 1
            }))
        {
            AddLog(Localizer.Instance.Format("AllianceTechOneRequested", account.Name));
        }
    }

    private void RemoveAccount_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;
        if (account.IsConnecting)
        {
            AddLog(Text($"{account.Name}: disconnect this account first, then remove it.",
                $"{account.Name}: ابتدا اتصال این اکانت را قطع کن، سپس حذفش کن."), "warn");
            return;
        }

        if (IsBusy)
            return;
        if (!ConfirmDialog.Show(this,
                Localizer.Instance["RemoveAccount"],
                Text($"Remove {account.DisplayName} from this list?", $"اکانت {account.DisplayName} از فهرست حذف شود؟"),
                Localizer.Instance["DialogRemove"], Localizer.Instance["DialogCancel"]))
            return;
        if (account.IsConnected)
            Send(account, new { action = "remove", account = account.CapturePath });
        CloseAccountWindows(account);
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
        if (IsBusy)
            return;
        if (sender is Button { Tag: AccountSession account })
            ShowAccountWindow(account, new InventoryWindow(account));
    }

    private void Bag_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || sender is not Button { Tag: AccountSession account })
            return;
        if (account.IsConnected)
            Send(account, new { action = "bag_items", account = account.CapturePath });
        ShowAccountWindow(account, new BagWindow(account, UseBagItem));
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
        if (IsBusy || sender is not Button { Tag: AccountSession account })
            return;
        ShowAccountWindow(account, new TransportWindow(account,
            (targetId) => Send(account, new { action = "transport_capacity", account = account.CapturePath, target_id = targetId }),
            (targetId, resource, amount) => Send(account, new { action = "transport_send", account = account.CapturePath, target_id = targetId, sub_type = resource, amount })));
        if (account.IsConnected)
            Send(account, new { action = "transport_info", account = account.CapturePath });
    }

    /// <summary>
    /// Opens the GrowUP form of one account: pick the targets (city) and
    /// press Start; the backend then upgrades the city's buildings in
    /// priority order, waiting out each construction with the server's
    /// own queue times (buffs and alliance help included).
    /// </summary>
    private void GrowUp_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || sender is not Button { Tag: AccountSession account })
            return;

        var window = new GrowUpWindow(account);
        window.StartRequested += (startedAccount, city, research, heroes, useBagResources) =>
        {
            if (!startedAccount.IsConnected)
            {
                AddLog(Text($"{startedAccount.Name}: connect this account before starting GrowUP.",
                    $"{startedAccount.Name}: برای شروع GrowUP ابتدا این اکانت را وصل کن."), "warn");
                window.ApplyState(false, "disconnected",
                    Localizer.Instance["GrowUpConnectHint"], 0, 0, 0);
                return;
            }

            Send(startedAccount, new
            {
                action = "growup_start",
                account = startedAccount.CapturePath,
                mode = city ? "city" : null,
                research,
                heroes,
                use_bag_resources = useBagResources
            });
        };
        window.StopRequested += stoppedAccount => Send(stoppedAccount, new
        {
            action = "growup_stop",
            account = stoppedAccount.CapturePath
        });
        window.QueueRefreshRequested += OnGrowUpQueueRefreshRequested;
        ShowAccountWindow(account, window);
        if (account.GrowUpEnabled)
        {
            window.ApplyState(true, "started",
                Localizer.Instance["GrowUpRunning"], 0, 0, 0);
        }

        RequestAccountStats(account);
        OnGrowUpQueueRefreshRequested(account);
    }

    private void OnGrowUpQueueRefreshRequested(AccountSession account) =>
        Send(account, new { action = "city_queue_refresh", account = account.CapturePath });

    private void ShowGrowUpResourceConsent(AccountSession account, JsonElement message)
    {
        var requestId = ReadString(message, "request_id");
        if (string.IsNullOrEmpty(requestId) || !_growUpResourcePromptIds.Add(requestId))
            return;

        try
        {
            var buildingName = ReadString(message, "building_name") ?? string.Empty;
            var level = ReadUlong(message, "level");
            var lines = new List<string>
            {
                Localizer.Instance.Format("GrowUpBagPromptLead", buildingName, level)
            };
            if (message.TryGetProperty("resources", out var resources) &&
                resources.ValueKind == JsonValueKind.Array)
            {
                foreach (var resource in resources.EnumerateArray())
                {
                    lines.Add(Localizer.Instance.Format(
                        "GrowUpBagPromptLine",
                        ReadString(resource, "name") ?? string.Empty,
                        ReadUlong(resource, "shortage").ToString("N0", CultureInfo.CurrentCulture),
                        ReadUlong(resource, "city_amount").ToString("N0", CultureInfo.CurrentCulture),
                        ReadUlong(resource, "required").ToString("N0", CultureInfo.CurrentCulture),
                        ReadUlong(resource, "bag_amount").ToString("N0", CultureInfo.CurrentCulture)));
                }
            }

            lines.Add(Localizer.Instance["GrowUpBagPromptQuestion"]);
            var approved = ConfirmDialog.Show(
                this,
                Localizer.Instance["GrowUpBagPromptTitle"],
                string.Join(Environment.NewLine, lines),
                Localizer.Instance["GrowUpBagPromptConfirm"],
                Localizer.Instance["DialogCancel"]);
            Send(account, new
            {
                action = "growup_resource_decision",
                account = account.CapturePath,
                request_id = requestId,
                approved
            });
        }
        finally
        {
            _growUpResourcePromptIds.Remove(requestId);
        }
    }

    private static ulong ReadUlong(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetUInt64(out var number) ? number : 0;

    // Same formation summary as the Avalonia window's "sent" console line.
    private static string FarmFormation(JsonElement message)
    {
        var parts = new List<string>();
        var hero1 = ReadUlong(message, "hero1_id");
        var hero2 = ReadUlong(message, "hero2_id");
        var vehicleId = ReadUlong(message, "vehicle_id");
        var troopId = ReadUlong(message, "troop_id");
        var troopCount = ReadUlong(message, "troop_count");

        if (hero1 != 0)
            parts.Add(FarmNameBook.Hero(hero1) ?? $"Hero {hero1}");
        if (hero2 != 0)
            parts.Add(FarmNameBook.Hero(hero2) ?? $"Hero {hero2}");
        if (vehicleId != 0 && vehicleId != troopId)
        {
            var vehicleName = vehicleId <= uint.MaxValue
                ? FarmNameBook.Troop((uint)vehicleId)
                : null;
            var vehicleLabel = vehicleName ?? "Unit " + vehicleId;
            parts.Add($"{vehicleLabel} x 1");
        }

        if (troopId != 0)
        {
            var troopName = troopId <= uint.MaxValue
                ? FarmNameBook.Troop((uint)troopId)
                : null;
            var troopLabel = troopName ?? "Unit " + troopId;
            parts.Add($"{troopLabel} x {troopCount.ToString("N0", CultureInfo.InvariantCulture)}");
        }

        return parts.Count == 0 ? "—" : string.Join(" + ", parts);
    }

    // Same console lines as the Avalonia window's alliance-help logging.
    private void LogAllianceHelpState(JsonElement message, string prefix)
    {
        switch (ReadString(message, "state"))
        {
            case "help_sent":
                AddLog(prefix + Text("Alliance Auto Help request sent.",
                    "درخواست کمک خودکار اتحاد ارسال شد."));
                break;
            case "help_confirmed":
                AddLog(prefix + Text("Server confirmed Alliance Auto Help.",
                    "سرور کمک خودکار اتحاد را تأیید کرد."), "success");
                break;
            case "help_rejected":
                AddLog(prefix + Text(
                    $"The game server rejected the help request (error {ReadNumber(message, "error_code")}).",
                    $"سرور بازی درخواست کمک را نپذیرفت (خطای {ReadNumber(message, "error_code")})."), "warn");
                break;
            case "error":
                AddLog(prefix + Text("Alliance Auto Help stopped after an error.",
                    "کمک خودکار اتحاد پس از خطا متوقف شد."), "error");
                break;
        }
    }

    private static void MarkSlotsGathering(AccountSession account)
    {
        var slots = account.AutoFarm.Slots;
        for (var index = 0; index < slots.Count && index < AutoFarmSettings.MaxSlots; index++)
        {
            var slot = slots[index];
            if (slot.Enabled && slot.TroopId != 0 && slot.TroopCount > 0 && slot.Hero1 != 0)
            {
                account.SetFarmSlotStatus(index, Localizer.Instance["AutoFarmStateGathering"], "success",
                    () => Localizer.Instance["AutoFarmStateGathering"]);
            }
        }
    }

    /// <summary>
    /// Starts the Refinery automation (all steps) on one account when the
    /// toolbar Auto Refinery toggle is on, the account is connected, the
    /// server has reported a Refinery building in its city (the green card
    /// chip), and the automation is not already running. Accounts without
    /// the building are never touched. Returns true when a start was sent.
    /// </summary>
    private bool StartRefineryAutomation(AccountSession account)
    {
        if (!_autoRefinery || !account.IsConnected || !account.HasRefinery || account.RefineryEnabled)
            return false;

        return Send(account, new
        {
            action = "refinery_start",
            account = account.CapturePath,
            mode = DefaultRefineryMode
        });
    }

    /// <summary>
    /// Opens the 📊 statistics form of one account: Power growth, resource
    /// growth against the at-connect baseline, what returning marches
    /// gathered and the building upgrades of this session.
    /// </summary>
    private void AccountStats_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || sender is not Button { Tag: AccountSession account })
            return;

        if (_accountStatsWindows.TryGetValue(account.CapturePath, out var existing))
        {
            existing.Activate();
            RequestAccountStats(account);
            return;
        }

        var window = new AccountStatsWindow(account) { Owner = this };
        AttachEscapeToClose(window);
        window.RefreshRequested += RequestAccountStats;
        window.Closed += (_, _) =>
        {
            window.RefreshRequested -= RequestAccountStats;
            _accountStatsWindows.Remove(account.CapturePath);
        };
        _accountStatsWindows[account.CapturePath] = window;
        window.Show();
        RequestAccountStats(account);
    }

    private void RequestAccountStats(AccountSession account)
    {
        Send(account, new { action = "account_stats", account = account.CapturePath });
    }

    private void AutoFarmChip_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => AutoFarm_Click(sender, e);

    private void AutoFarm_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || sender is not FrameworkElement { Tag: AccountSession account })
            return;
        var window = new AutoFarmWindow(account);
        window.PlanSaved += (_, args) => SaveFarmPlan(account, args, requireReady: true);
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

    // Escape closes child windows (parity with the Avalonia forms).
    private static void AttachEscapeToClose(Window window) =>
        window.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
                window.Close();
        };

    private void ShowAccountWindow(AccountSession account, Window window)
    {
        AttachEscapeToClose(window);
        // Transport and Auto Farm are tracked separately (like Avalonia):
        // opening one must never suppress or leak the other.
        var current = window switch
        {
            TransportWindow => (Window?)_transportWindow,
            GrowUpWindow => (Window?)_growUpWindow,
            RefineryWindow => (Window?)_refineryWindow,
            AutoFarmWindow => (Window?)_autoFarmWindow,
            BagWindow => (Window?)_bagWindow,
            InventoryWindow => (Window?)_inventoryWindow,
            _ => null
        };
        if (current is { IsVisible: true })
        {
            if (current.GetType() == window.GetType() && ReferenceEquals(current.DataContext, account))
            {
                current.Activate();
                // Discard the just-constructed duplicate instead of leaking it
                // (its ctor subscribed to static events).
                window.Close();
                return;
            }

            current.Close();
        }

        window.DataContext = account;
        window.Owner = this;
        window.Closed += (_, _) =>
        {
            if (window is TransportWindow transport && ReferenceEquals(_transportWindow, transport))
                _transportWindow = null;
            if (window is GrowUpWindow growUp && ReferenceEquals(_growUpWindow, growUp))
                _growUpWindow = null;
            if (window is RefineryWindow refinery && ReferenceEquals(_refineryWindow, refinery))
                _refineryWindow = null;
            if (window is AutoFarmWindow farm && ReferenceEquals(_autoFarmWindow, farm))
                _autoFarmWindow = null;
            if (window is BagWindow bag && ReferenceEquals(_bagWindow, bag))
                _bagWindow = null;
            if (window is InventoryWindow inventory && ReferenceEquals(_inventoryWindow, inventory))
                _inventoryWindow = null;
        };
        switch (window)
        {
            case TransportWindow transportWindow:
                _transportWindow = transportWindow;
                break;
            case GrowUpWindow growUpWindow:
                _growUpWindow = growUpWindow;
                break;
            case RefineryWindow refineryWindow:
                _refineryWindow = refineryWindow;
                break;
            case AutoFarmWindow farmWindow:
                _autoFarmWindow = farmWindow;
                break;
            case BagWindow bagWindow:
                _bagWindow = bagWindow;
                break;
            case InventoryWindow inventoryWindow:
                _inventoryWindow = inventoryWindow;
                break;
        }

        window.Show();
    }

    private void SaveFarmPlan(AccountSession account, AutoFarmPlanSavedEventArgs? result = null, bool requireReady = false)
    {
        try
        {
            AutoFarmPlanPayload? payload = null;
            // Validate in both states (parity with Avalonia): offline the
            // roster-dependent checks skip themselves, but structural rules
            // (hero/troop present, shared heroes, capacity, vehicle kind)
            // must still reject a broken plan now — not surface as a silent
            // farm failure at the next connect.
            {
                var settings = account.AutoFarm;
                // The server-reported castle level decides the slot count;
                // the textbox is display-only (like Avalonia).
                var castle = account.CastleLevel is > 0 and <= 40 ? (uint)account.CastleLevel : 1u;
                settings.CastleLevel = castle;
                var slotLimit = FarmCatalog.MarchSlots(castle, settings.VipBonus);
                var configuredSlots = 0;
                var heroOwners = new Dictionary<ulong, int>();
                var troopUsage = new Dictionary<uint, ulong>();
                var slotIndex = -1;
                foreach (var slot in settings.Slots.Take((int)slotLimit))
                {
                    slotIndex++;
                    var configured = slot.Hero1 > 0 || slot.Hero2 > 0 || slot.TroopId > 0 ||
                                     slot.TroopCount > 0 || slot.VehicleId > 0;
                    if (!slot.Enabled || !configured)
                        continue;
                    if (slot.Hero1 == 0 || slot.TroopId == 0 || slot.TroopCount == 0)
                        throw new InvalidOperationException("Each enabled Auto Farm slot needs a hero, troop type, and troop count.");
                    if (slot.TargetPercent is < 10 or > 100)
                        throw new InvalidOperationException("Auto Farm fill percentage must be from 10 to 100.");
                    ulong ownedCount = 0;
                    var rosterKnown = account.IsConnected && account.FarmArmy.Count > 0;
                    if (rosterKnown)
                    {
                        var ownedTroops = account.FarmArmy.FirstOrDefault(troop => troop.Id == slot.TroopId);
                        if (ownedTroops is null || slot.TroopCount > ownedTroops.Count)
                            throw new InvalidOperationException($"Slot troop count exceeds the available stack for troop {slot.TroopId}.");
                        ownedCount = ownedTroops.Count;
                    }

                    // Cumulative checks across slots: a hero leads one march
                    // only, and slots cannot together overcommit one stack.
                    foreach (var hero in new[] { slot.Hero1, slot.Hero2 })
                    {
                        if (hero == 0)
                            continue;
                        if (heroOwners.TryGetValue(hero, out var otherSlot))
                        {
                            throw new InvalidOperationException(Localizer.Instance.Format("AutoFarmHeroShared",
                                FarmNameBook.Hero(hero) ?? $"#{hero}", otherSlot + 1, slotIndex + 1));
                        }

                        heroOwners[hero] = slotIndex;
                    }

                    var usedTroops = troopUsage.GetValueOrDefault(slot.TroopId) +
                                     slot.TroopCount;
                    troopUsage[slot.TroopId] = usedTroops;
                    if (rosterKnown && usedTroops > ownedCount)
                    {
                        throw new InvalidOperationException(Localizer.Instance.Format("AutoFarmTroopsTaken",
                            slotIndex + 1,
                            usedTroops.ToString("N0", CultureInfo.InvariantCulture),
                            ownedCount.ToString("N0", CultureInfo.InvariantCulture)));
                    }
                    if (slot.VehicleId > 0 && !FarmCatalog.IsVehicle(slot.VehicleId) &&
                        !FarmCatalog.IsSpecialVehicle(slot.VehicleId))
                        throw new InvalidOperationException($"Vehicle ID {slot.VehicleId} is not a vehicle.");
                    if (account.SpecialVehiclesKnown && slot.VehicleId > 0 &&
                        FarmCatalog.IsSpecialVehicle(slot.VehicleId) &&
                        account.FarmSpecialVehicles.All(vehicle => vehicle.Id != slot.VehicleId))
                        throw new InvalidOperationException(Localizer.Instance["AutoFarmSpecialVehicleNotOwned"]);
                    if (account.IsConnected && account.FarmHeroes.Count > 0 &&
                        account.FarmHeroes.All(hero => hero.Id != slot.Hero1))
                        throw new InvalidOperationException($"Hero ID {slot.Hero1} is not in this account's roster.");
                    if (account.IsConnected && slot.Hero2 > 0 && account.FarmHeroes.Count > 0 &&
                        account.FarmHeroes.All(hero => hero.Id != slot.Hero2))
                        throw new InvalidOperationException($"Hero ID {slot.Hero2} is not in this account's roster.");
                    if (account.IsConnected && slot.VehicleId > 0 && !FarmCatalog.IsSpecialVehicle(slot.VehicleId) &&
                        account.FarmArmy.Count > 0 &&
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
                if (requireReady && configuredSlots == 0)
                    throw new InvalidOperationException("Enable at least one configured Auto Farm slot before starting the farm.");
                payload = new AutoFarmPlanPayload
                {
                    // The stored list is a template; only the toolbar Start
                    // AutoFarm toggle decides whether this send runs it.
                    Enabled = _autoFarmEnabled && configuredSlots > 0,
                    SlotLimit = slotLimit,
                    CastleLevel = castle,
                    HumanSimulate = settings.HumanSimulate,
                    DeveloperMode = settings.DeveloperMode,
                    AutoDisconnectNextFarm = settings.AutoDisconnectNextFarm,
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
            // Persist the template disabled; FarmPlanSaved is what marks the
            // card chip ready, and the toggle above decides live sends.
            account.AutoFarm.Enabled = false;
            _planStore.Save(AutoFarmPlanStore.KeyFor(account.CapturePath), account.AutoFarm);
            account.FarmPlanSaved = account.FarmHasCompleteSlot;
            account.RefreshFarmChip();
            if (payload is not null && account.IsConnected && !Send(account, new { action = "farm_plan", account = account.CapturePath, plan = payload }))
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
                result.ResultMessage = !account.IsConnected
                    ? Localizer.Instance["AutoFarmOffline"]
                    : _autoFarmEnabled && payload?.Enabled == true
                        ? Localizer.Instance["AutoFarmSaved"]
                        : Localizer.Instance["AutoFarmSavedTemplate"];
            }
        }
        catch (Exception ex)
        {
            var detail = ex.Message.Contains("needs a hero", StringComparison.Ordinal)
                ? Text("Each enabled Auto Farm slot needs a hero, troop type, and troop count.",
                    "هر اسلات فعال فارم به قهرمان، نوع نیرو و تعداد نیرو نیاز دارد.")
                : ex.Message.Contains("fill percentage", StringComparison.Ordinal)
                    ? Text("Auto Farm fill percentage must be from 10 to 100.", "درصد پر شدن فارم باید بین ۱۰ تا ۱۰۰ باشد.")
                    : ex.Message.Contains("exceeds the available stack", StringComparison.Ordinal)
                        ? Text("A slot's troop count exceeds the available stack.", "تعداد نیروی یک اسلات از موجودی بیشتر است.")
                        : ex.Message.Contains("is not a vehicle", StringComparison.Ordinal)
                            ? Text("The chosen vehicle is not a vehicle.", "وسیلهٔ انتخاب‌شده وسیلهٔ نقلیه نیست.")
                            : ex.Message.Contains("is not in this account's roster", StringComparison.Ordinal)
                                ? Text("A chosen hero is not in this account's roster.", "یکی از قهرمان‌های انتخاب‌شده در فهرست اکانت نیست.")
                                : ex.Message.Contains("is not in this account's army", StringComparison.Ordinal)
                                    ? Text("The chosen vehicle is not in this account's army.", "وسیلهٔ انتخاب‌شده در ارتش اکانت نیست.")
                                    : ex.Message.Contains("is a vehicle; choose it in the vehicle field", StringComparison.Ordinal)
                                        ? Text("That troop is a vehicle; choose it in the vehicle field.", "آن نیرو وسیلهٔ نقلیه است؛ آن را در فیلد وسیله انتخاب کن.")
                                        : ex.Message.Contains("march capacity", StringComparison.Ordinal)
                                            ? Text("A slot's load exceeds the march capacity.", "بار یک اسلات از ظرفیت مچ بیشتر است.")
                                            : ex.Message.Contains("Enable at least one configured", StringComparison.Ordinal)
                                                ? Text("Enable at least one configured Auto Farm slot before starting the farm.",
                                                    "پیش از شروع فارم، دست‌کم یک اسلات پیکربندی‌شده را فعال کن.")
                                                : ex.Message;
            AddLog(Text($"Could not save the Auto Farm plan: {detail}", $"ذخیرهٔ برنامهٔ فارم خودکار ناموفق بود: {detail}"), "error");
            if (result is not null)
            {
                result.ResultLevel = "error";
                result.ResultMessage = Localizer.Instance.Format("AutoFarmSaveFailed", detail);
            }
        }
    }

    private void Spin_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || sender is not Button { Tag: AccountSession account })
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

    /// <summary>
    /// Opens the Auto Collect Rewards switch: one checkbox (Alliance Gift
    /// Collect) and Apply. Applying sends the global gift_collect_set
    /// command; the backend persists it and collects rewards on every
    /// connected account every 30 minutes, one account at a time.
    /// </summary>
    private void AutoCollectRewards_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
            return;
        if (_autoCollectWindow is { IsVisible: true })
        {
            _autoCollectWindow.Activate();
            return;
        }

        var window = new AutoCollectRewardsWindow(_giftCollectEnabled) { Owner = this };
        _autoCollectWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_autoCollectWindow, window))
                _autoCollectWindow = null;
        };
        window.ApplyRequested += enabled =>
        {
            _giftCollectEnabled = enabled;
            try
            {
                EnsureBridge().Send(new { action = "gift_collect_set", enabled });
            }
            catch (Exception exception)
            {
                AddLog($"{Text("Backend command failed", "ارسال فرمان به بک‌اند ناموفق بود")}: {exception.Message}", "error");
            }
        };
        window.Show();
    }

    private void UpdateGiftCollectButton()
    {
        AutoCollectRewardsButton.Background = _giftCollectEnabled
            ? (System.Windows.Media.Brush)FindResource("AccentLightBrush")
            : _giftButtonBackground as System.Windows.Media.Brush;
        AutoCollectRewardsButton.Foreground = _giftCollectEnabled
            ? (System.Windows.Media.Brush)FindResource("AccentLightTextBrush")
            : _giftButtonForeground as System.Windows.Media.Brush;
    }

    /// <summary>
    /// Opens the Alliance Technology switch: one checkbox (Alliance
    /// Technology Donate) and Apply. Applying sends the global
    /// alliance_tech_set command; the backend persists it and donates all
    /// available donation chances to the marked technology on every
    /// connected account every hour, one account at a time.
    /// </summary>
    private void AllianceTechnology_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
            return;
        if (_allianceTechWindow is { } open)
        {
            open.Activate();
            return;
        }
        var window = new AllianceTechnologyWindow(_allianceTechEnabled) { Owner = this };
        _allianceTechWindow = window;
        window.ApplyRequested += enabled =>
        {
            _allianceTechEnabled = enabled;
            try
            {
                EnsureBridge().Send(new { action = "alliance_tech_set", enabled });
            }
            catch (Exception exception)
            {
                AddLog($"{Text("Backend command failed", "ارسال فرمان به بک‌اند ناموفق بود")}: {exception.Message}", "error");
            }
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_allianceTechWindow, window))
                _allianceTechWindow = null;
        };
        window.Show();
        foreach (var account in _accounts.Where(account => account.IsConnected))
        {
            try
            {
                EnsureBridge().Send(new
                {
                    action = "alliance_tech_status",
                    account = account.CapturePath
                });
            }
            catch (Exception exception)
            {
                AddLog($"{account.Name}: {Text("Backend command failed", "ارسال فرمان به بک‌اند ناموفق بود")}: {exception.Message}", "error");
            }
        }
    }

    private void UpdateAllianceTechButton()
    {
        AllianceTechnologyButton.Background = _allianceTechEnabled
            ? (System.Windows.Media.Brush)FindResource("AccentLightBrush")
            : _techButtonBackground as System.Windows.Media.Brush;
        AllianceTechnologyButton.Foreground = _allianceTechEnabled
            ? (System.Windows.Media.Brush)FindResource("AccentLightTextBrush")
            : _techButtonForeground as System.Windows.Media.Brush;
    }

    private void AutoBounty_Click(object sender, RoutedEventArgs e)
    {
        if (_accounts.Count == 0)
            return;
        _autoBounty = !_autoBounty;
        var sent = 0;
        foreach (var account in _accounts.Where(a => a.IsConnected))
        {
            if (Send(account, new { action = "bounty_auto", account = account.CapturePath, enabled = _autoBounty }))
                sent++;
        }

        AddLog(_autoBounty
            ? Text("Auto Bounty on: every connected account keeps starting matches.", "Bounty خودکار روشن: هر اکانت متصل مچ شروع می‌کند.")
            : Text("Auto Bounty off.", "Bounty خودکار خاموش شد."),
            _autoBounty ? "info" : "success");
        if (_autoBounty && sent == 0)
            AddLog(Text("No account is connected yet; Bounty will start on connect.", "هنوز اکانتی متصل نیست؛ پس از اتصال Bounty شروع می‌شود."), "warn");
        RefreshUi();
    }

    private void AutoRefinery_Click(object sender, RoutedEventArgs e)
    {
        if (_accounts.Count == 0)
            return;
        _autoRefinery = !_autoRefinery;

        if (_autoRefinery)
        {
            // One switch for the fleet: every connected account whose card
            // shows the green Refinery chip (the building stands in its
            // city) starts; red-chip accounts are left completely alone.
            // Accounts that connect or report their building later are
            // picked up by StartRefineryAutomation from the
            // refinery_building event while the toggle stays on.
            var sent = 0;
            foreach (var account in _accounts.Where(a => a.IsConnected && a.HasRefinery))
            {
                if (StartRefineryAutomation(account))
                    sent++;
            }

            AddLog(sent == 0
                ? Text("Auto Refinery on; no connected account has a Refinery building yet — eligible accounts start automatically when they connect.",
                    "Refinery خودکار روشن؛ هنوز هیچ اکانت متصلی ساختمان Refinery ندارد — اکانت‌های واجد شرایط پس از اتصال خودکار شروع می‌شوند.")
                : Text($"Auto Refinery on: started on {sent} connected account(s) with a Refinery building.",
                    $"Refinery خودکار روشن: روی {sent} اکانت متصل دارای ساختمان Refinery شروع شد."),
                sent == 0 ? "warn" : "info");
        }
        else
        {
            foreach (var account in _accounts.Where(a => a.IsConnected && a.RefineryEnabled))
            {
                Send(account, new { action = "refinery_stop", account = account.CapturePath });
            }

            AddLog(Text("Auto Refinery off; running Refinery automations were stopped.",
                "Refinery خودکار خاموش شد؛ اتوماسیون‌های Refinery در حال اجرا متوقف شدند."), "info");
        }

        RefreshUi();
    }

    private void HelpMode_Checked(object sender, RoutedEventArgs e)
    {
        if (IsBusy || sender is not RadioButton { Tag: string mode } || mode == _helpMode)
            return;
        var wasDisabled = _helpMode == "disabled";
        _helpMode = mode;
        var sent = 0;
        var failed = 0;
        foreach (var account in _accounts.Where(a => a.IsConnected))
        {
            if (!Send(account, new { action = "alliance_help_mode", account = account.CapturePath, mode }))
            {
                failed++;
                continue;
            }

            sent++;
            if (wasDisabled && mode != "disabled" &&
                !Send(account, new { action = "alliance_auto_help", account = account.CapturePath, enabled = true }))
                failed++;
        }

        AddLog(mode == "disabled"
            ? Text("Alliance Auto Help disabled.", "کمک خودکار اتحاد غیرفعال شد.")
            : wasDisabled
                ? Text($"Alliance Auto Help resumed at {mode} speed.", $"کمک خودکار اتحاد با سرعت {mode} دوباره فعال شد.")
                : Text($"Alliance Auto Help speed set to {mode}.", $"سرعت کمک خودکار اتحاد: {mode}."));
        if (sent == 0)
            AddLog(Text("No account is connected; this selection applies on connect.", "اکانتی متصل نیست؛ این تنظیم هنگام اتصال اعمال می‌شود."), "warn");
        if (failed > 0)
            AddLog(Text($"{failed} account(s) failed to switch help mode.", $"تغییر حالت کمک برای {failed} اکانت ناموفق بود."), "warn");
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
            var value = CustomServerHostTextBox.Text.Trim();
            if (value.StartsWith('[') && value.EndsWith(']'))
                value = value[1..^1].Trim();
            if (IPAddress.TryParse(value, out var literalIp))
            {
                value = literalIp.ToString();
            }
            else if (value.Contains(':') || Uri.CheckHostName(value) != UriHostNameType.Dns)
            {
                SetStatus(Text("Enter a valid hostname or IP address without a port.", "نام میزبان یا IP معتبر را بدون پورت وارد کن."), "warn");
                AddLog(Text($"Invalid custom server host: {value}.", $"میزبان سفارشی نامعتبر: {value}"), "warn");
                CustomServerHostTextBox.Focus();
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
        if (!ConfirmGuarded(
                Text("Confirm alliance action", "تأیید عملیات اتحاد"),
                action == "guild_leave" ? Text("Send leave requests to all connected accounts?", "درخواست خروج برای همهٔ اکانت‌های متصل ارسال شود؟")
                    : Text($"Send join requests for {guildName} to all connected accounts?", $"درخواست پیوستن به {guildName} برای همهٔ اکانت‌های متصل ارسال شود؟"),
                Localizer.Instance[action == "guild_leave" ? "DialogLeave" : "DialogJoin"],
                Localizer.Instance["DialogCancel"]))
            return;
        _guildAction = true;
        RefreshUi();
        try
        {
            foreach (var account in accounts)
            {
                // Pace BEFORE each send (including the first), never after the last.
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1000, 5001)));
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
        if (_buildingCapture)
            return;
        var dialog = new OpenFileDialog
        {
            Title = Text("Select network capture", "انتخاب فایل ضبط شبکه"),
            Filter = "Wireshark capture (*.pcap;*.pcapng)|*.pcap;*.pcapng"
        };
        bool capturePicked;
        try
        {
            capturePicked = dialog.ShowDialog(this) == true;
        }
        catch (Exception ex)
        {
            AddLog(Text($"Could not open the file picker: {ex.Message}", $"باز کردن انتخاب‌گر فایل ناموفق بود: {ex.Message}"), "error");
            return;
        }

        if (!capturePicked)
            return;
        var output = Path.ChangeExtension(dialog.FileName, ".json");
        if (_accounts.Any(account =>
                string.Equals(account.CapturePath, output, StringComparison.OrdinalIgnoreCase) &&
                (account.IsConnected || account.IsConnecting)))
        {
            AddLog(Text("Disconnect this account before replacing its JSON file.",
                "پیش از جایگزینی JSON، اتصال این اکانت را قطع کن."), "warn");
            return;
        }

        if (File.Exists(output) && !ConfirmGuarded(
                Text("Overwrite account JSON", "جایگزینی فایل JSON"),
                Text($"Overwrite {output}?", $"فایل {output} جایگزین شود؟"),
                Localizer.Instance["DialogOverwrite"], Localizer.Instance["DialogCancel"]))
            return;
        _buildingCapture = true;
        BuildCaptureButton.IsEnabled = false;
        if (EmptyBuildCaptureButton is not null)
            EmptyBuildCaptureButton.IsEnabled = false;
        try
        {
            AddLog(Text("Decoding network capture; token values will not be printed.",
                "در حال decode ضبط شبکه؛ مقدار توکن چاپ نخواهد شد."));
            var path = await Task.Run(() => CaptureExtractor.ExtractToJson(dialog.FileName, output, line => Dispatcher.BeginInvoke(() => AddLog(line))));
            AddAccountFile(path, randomizeDeviceId: true);
            AddLog(Text($"Created account JSON: {path}", $"فایل JSON اکانت ساخته شد: {path}"), "success");
        }
        catch (Exception ex)
        {
            AddLog(Text($"Capture extraction error: {ex.Message}", $"خطای استخراج: {ex.Message}"), "error");
        }
        finally
        {
            _buildingCapture = false;
            BuildCaptureButton.IsEnabled = true;
            if (EmptyBuildCaptureButton is not null)
                EmptyBuildCaptureButton.IsEnabled = true;
        }
    }

    private void ImportAccount_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("Add account JSON files", "افزودن فایل‌های JSON اکانت"), Filter = "Account JSON (*.json)|*.json", Multiselect = true };
        bool picked;
        try
        {
            picked = dialog.ShowDialog(this) == true;
        }
        catch (Exception ex)
        {
            AddLog(Text($"Could not open the file picker: {ex.Message}", $"باز کردن انتخاب‌گر فایل ناموفق بود: {ex.Message}"), "error");
            return;
        }

        if (!picked)
            return;
        foreach (var path in dialog.FileNames)
        {
            try { AddAccountFile(path, randomizeDeviceId: true); }
            catch (Exception ex) { AddLog(Text($"Could not add {Path.GetFileName(path)}: {ex.Message}", $"افزودن {Path.GetFileName(path)} ناموفق بود: {ex.Message}"), "error"); }
        }
    }

    private void UpdateOpcodes_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new UpdateOpcodesWindow(_opcodeSettings) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            AddLog(Text($"Could not open the opcode updater: {ex.Message}",
                $"باز کردن به‌روزرسانی Opcode ناموفق بود: {ex.Message}"), "error");
        }
    }

    private void Telegram_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://t.me/DoomsdayFTGroup", Text("Telegram group", "گروه تلگرام"));

    private void YouTube_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://www.youtube.com/@DoomsdayFT", Text("YouTube channel", "کانال یوتیوب"));

    private void OpenUrl(string url, string name)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AddLog(Text($"Could not open the {name}: {ex.Message}", $"باز کردن {name} ناموفق بود: {ex.Message}"), "error");
        }
    }

    private void ConsoleToggle_Click(object sender, RoutedEventArgs e)
    {
        _consoleVisible = !_consoleVisible;
        ApplyConsoleVisibility();
    }

    private void ApplyConsoleVisibility()
    {
        var visible = _consoleVisible && _verbosity != LogVerbosity.Off;
        ConsolePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ConsoleSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        RootGrid.RowDefinitions[3].Height = visible ? new GridLength(8) : new GridLength(0);
        RootGrid.RowDefinitions[4].Height = visible ? new GridLength(190) : new GridLength(0);
        RootGrid.RowDefinitions[4].MinHeight = visible ? 100 : 0;
        ConsoleToggleButton.Content = Localizer.Instance[_consoleVisible ? "ConsoleHide" : "ConsoleShow"];
        ConsoleEmptyHint.Visibility = _console.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ConsoleToggleButton_Click(object sender, RoutedEventArgs e) => ConsoleToggle_Click(sender, e);

    private void LogLevel_Click(object sender, RoutedEventArgs e)
    {
        _verbosity = _verbosity switch
        {
            LogVerbosity.Normal => LogVerbosity.Debug,
            LogVerbosity.Debug => LogVerbosity.Off,
            _ => LogVerbosity.Normal
        };
        AppLog.Level = _verbosity;
        AppLog.Save();
        // Any non-Off level shows the console (even if it was manually hidden).
        _consoleVisible = _verbosity != LogVerbosity.Off;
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
        _pendingLogs.Clear();
        _console.Clear();
        ConsoleSummary.Text = string.Empty;
        ConsoleEmptyHint.Visibility = Visibility.Visible;
    }

    private void SetStatus(string message, string level = "info")
    {
        _statusMessage = message;
        _statusLevel = level;
        StatusLine.Text = message;
        StatusDot.Fill = level switch
        {
            "error" => (Brush)FindResource("DangerTextBrush"),
            "warn" => (Brush)FindResource("WarnBrush"),
            "success" => (Brush)FindResource("AccentBrush"),
            _ => (Brush)FindResource("MutedBrush")
        };
    }

    // Same console pipeline as the Avalonia window: filtering and the
    // optional on-disk mirror happen here; the visual list is only touched
    // by FlushConsoleQueue in batches, so a Debug flood costs one layout
    // pass per tick instead of one per line.
    private static StreamWriter? OpenConsoleLogFile()
    {
        var path = Environment.GetEnvironmentVariable("FTCLIENT_LOG_FILE");
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            return new StreamWriter(
                new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read),
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            { AutoFlush = true };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void AddLog(string message, string level = "info")
    {
        if (_windowClosed || string.IsNullOrWhiteSpace(message) || !AppLog.Allows(level))
            return;

        var trimmed = message.Trim();
        if (_logFile is not null)
        {
            try
            {
                lock (_logFileLock)
                    _logFile.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{level}] {trimmed}");
            }
            catch (Exception)
            {
                // Logging to disk must never take the window down.
            }
        }

        _pendingLogs.Enqueue(new ConsoleEntry(DateTime.Now, level, trimmed));
        while (_pendingLogs.Count > MaxPendingLogs)
            _pendingLogs.Dequeue();
        if (!_logFlushTimer.IsEnabled)
            _logFlushTimer.Start();
    }

    private void FlushConsoleQueue()
    {
        if (AppLog.IsOff)
        {
            _pendingLogs.Clear();
            _logFlushTimer.Stop();
            return;
        }

        if (_pendingLogs.Count == 0)
        {
            _logFlushTimer.Stop();
            return;
        }

        for (var added = 0; added < ConsoleLinesPerFlush && _pendingLogs.Count > 0; added++)
            _console.Add(_pendingLogs.Dequeue());

        var limit = AppLog.IsDebug ? DebugConsoleLineLimit : ConsoleLineLimit;
        while (_console.Count > limit)
            _console.RemoveAt(0);

        UpdateConsoleSummary();
        if (_console.Count > 0)
            ConsoleList.ScrollIntoView(_console[^1]);
    }

    private void UpdateConsoleSummary()
    {
        ConsoleEmptyHint.Visibility = _console.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ConsoleSummary.Text = _console.Count switch
        {
            0 => string.Empty,
            1 => Text("1 line", "۱ خط"),
            _ => Text($"{_console.Count} lines", $"{_console.Count} خط")
        };
    }

    /// <summary>
    /// Backend events arrive as raw JSON lines from the backend threads; each
    /// one is parsed here, on the interface thread where it is used.
    /// </summary>
    private void HandleBackendEvent(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
          try
          {
            // The parsed line lives exactly as long as this handler runs.
            using var document = JsonDocument.Parse(line);
            var message = document.RootElement;
            if (_windowClosed || !message.TryGetProperty("type", out var typeValue))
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
                if (type == "gift_collect_state")
                {
                    _giftCollectEnabled =
                        message.TryGetProperty("enabled", out var giftCollectEnabled) &&
                        giftCollectEnabled.ValueKind == JsonValueKind.True;
                    UpdateGiftCollectButton();
                    var giftCollectState = ReadString(message, "state") ?? string.Empty;
                    if (giftCollectState == "off")
                        AddLog(Localizer.Instance["AutoCollectRewardsOff"]);
                    else if (giftCollectState == "waiting")
                        AddLog(Localizer.Instance["AutoCollectRewardsOn"], "success");
                    else if (giftCollectState == "completed")
                    {
                        AddLog(Localizer.Instance.Format("GiftCollectPassDone",
                            ReadNumber(message, "collected_accounts"),
                            ReadNumber(message, "skipped_accounts"),
                            ReadNumber(message, "failed_accounts")));
                    }
                    return;
                }
                if (type == "alliance_tech_state")
                {
                    _allianceTechEnabled =
                        message.TryGetProperty("enabled", out var allianceTechEnabled) &&
                        allianceTechEnabled.ValueKind == JsonValueKind.True;
                    UpdateAllianceTechButton();
                    var allianceTechState = ReadString(message, "state") ?? string.Empty;
                    if (allianceTechState == "off")
                        AddLog(Localizer.Instance["AllianceTechnologyOff"]);
                    else if (allianceTechState == "waiting")
                        AddLog(Localizer.Instance["AllianceTechnologyOn"], "success");
                    else if (allianceTechState == "completed")
                    {
                        AddLog(Localizer.Instance.Format("AllianceTechPassDone",
                            ReadNumber(message, "donated_accounts"),
                            ReadNumber(message, "total_donated"),
                            ReadNumber(message, "skipped_accounts"),
                            ReadNumber(message, "failed_accounts")));
                    }
                    return;
                }
                if (type is "error" or "log")
                    AddLog(message.TryGetProperty("message", out var globalMessage) ? globalMessage.GetString() ?? string.Empty : type,
                        type == "error" ? "error" : ReadString(message, "level") ?? "info");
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
                        if (_transportWindow is TransportWindow transportWindow &&
                            ReferenceEquals(transportWindow.Account, account))
                            transportWindow.ApplySnapshotMissing();
                        if (_autoFarmWindow is AutoFarmWindow farmWindow &&
                            ReferenceEquals(farmWindow.Account, account))
                            farmWindow.RefreshState();
                    }
                    else
                    {
                        if (message.TryGetProperty("guild_known", out var connGuildKnown) &&
                            connGuildKnown.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            account.GuildKnown = connGuildKnown.ValueKind == JsonValueKind.True;
                            account.InGuild = message.TryGetProperty("in_guild", out var connInGuild) &&
                                              connInGuild.ValueKind == JsonValueKind.True;
                            account.GuildName = ReadString(message, "guild_name") ?? string.Empty;
                        }

                        Send(account, new { action = "alliance_help_mode", account = account.CapturePath, mode = _helpMode });
                        if (_helpMode != "disabled")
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
                    if (_autoFarmWindow is AutoFarmWindow baseWindow && ReferenceEquals(baseWindow.Account, account))
                        baseWindow.RefreshState();
                    break;
                case "account_stats":
                    if (_accountStatsWindows.TryGetValue(account.CapturePath, out var statsWindow))
                        statsWindow.ApplyStats(message);
                    if (_growUpWindow is { } statsGrowUpWindow &&
                        ReferenceEquals(statsGrowUpWindow.Account, account))
                        statsGrowUpWindow.ApplyStats(message);
                    break;
                case "city_queue_state":
                    if (_growUpWindow is { } queueGrowUpWindow &&
                        ReferenceEquals(queueGrowUpWindow.Account, account))
                    {
                        queueGrowUpWindow.ApplyQueueState(message);
                    }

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
                    LogAllianceHelpState(message, prefix);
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
                    return; // bag changes no card summary: skip RefreshUi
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
                {
                    var bountyState = ReadString(message, "state") ?? "off";
                    var bountyEnabled = message.TryGetProperty("enabled", out var bountyEnabledValue) &&
                                        bountyEnabledValue.ValueKind == JsonValueKind.True;
                    account.BountyMode = bountyState == "unavailable" ? "unavailable" : bountyEnabled ? "on" : "off";
                    if (bountyState == "unavailable")
                    {
                        AddLog(prefix + Text(
                            "Bounty OFF for this account (error 14000); it is not retried, the other accounts continue.",
                            "Bounty برای این اکانت خاموش شد (خطای 14000)؛ دوباره تلاش نمی‌شود و بقیهٔ اکانت‌ها ادامه می‌دهند."),
                            "error");
                    }

                    break;
                }
                case "bounty_spin":
                {
                    var spinState = ReadString(message, "state") ?? "off";
                    var spinEnabled = message.TryGetProperty("enabled", out var spinEnabledValue) &&
                                      spinEnabledValue.ValueKind == JsonValueKind.True;
                    account.SetAutoSpin(spinEnabled, spinState);
                    if (spinState == "insufficient")
                    {
                        AddLog(prefix + Text(
                            "Bounty wheel stopped: not enough Bounty Tickets for one spin (100).",
                            "گردونه متوقف شد: Bounty Ticket کافی برای یک دور (۱۰۰) نیست."), "error");
                    }
                    else if (spinState == "error")
                    {
                        AddLog(prefix + Text(
                            $"Bounty wheel stopped after the game server error {ReadNumber(message, "error_code")}.",
                            $"گردونه پس از خطای {ReadNumber(message, "error_code")} سرور بازی متوقف شد."), "error");
                    }

                    break;
                }
                case "item_use_result":
                {
                    var usedId = ReadNumber(message, "id");
                    if (usedId == 0)
                        usedId = ReadNumber(message, "item_id");
                    var itemName = usedId is > 0 and <= uint.MaxValue
                        ? ItemCatalog.Find((uint)usedId)?.Name ?? $"#{usedId}"
                        : string.Empty;
                    var useSuccess = message.TryGetProperty("success", out var useOk) &&
                                     useOk.ValueKind == JsonValueKind.True;
                    if (useSuccess)
                    {
                        AddLog(prefix + Text(
                            $"Bag use accepted: {itemName}.",
                            $"استفاده از کیف تأیید شد: {itemName}."), "success");
                    }
                    else
                    {
                        AddLog(prefix + Text(
                            $"Bag use refused for {itemName} (error {ReadNumber(message, "error_code")}): {ReadString(message, "message")}.",
                            $"استفاده از کیف برای {itemName} رد شد (خطای {ReadNumber(message, "error_code")}): {ReadString(message, "message")}."), "error");
                    }

                    break;
                }
                case "heroes":
                    var heroes = new List<(ulong Id, ulong Level, bool Awakened)>();
                    if (message.TryGetProperty("heroes", out var heroList) && heroList.ValueKind == JsonValueKind.Array)
                        foreach (var hero in heroList.EnumerateArray())
                            heroes.Add((ReadNumber(hero, "id"), ReadNumber(hero, "level"),
                                hero.TryGetProperty("awakened", out var awakened) && awakened.ValueKind == JsonValueKind.True));
                    account.SetFarmHeroes(heroes);
                    if (_autoFarmWindow is AutoFarmWindow heroesWindow && ReferenceEquals(heroesWindow.Account, account))
                        heroesWindow.RefreshState();
                    return; // roster events change no card summary: skip RefreshUi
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
                    if (_autoFarmWindow is AutoFarmWindow armyWindow && ReferenceEquals(armyWindow.Account, account))
                        armyWindow.RefreshState();
                    return; // roster events change no card summary: skip RefreshUi
                case "special_vehicles":
                    var specialVehicles = new List<uint>();
                    if (message.TryGetProperty("vehicles", out var vehicleList) && vehicleList.ValueKind == JsonValueKind.Array)
                        foreach (var vehicle in vehicleList.EnumerateArray())
                        {
                            var vehicleId = vehicle.ValueKind == JsonValueKind.Number ? vehicle.GetUInt64() : ReadNumber(vehicle, "id");
                            if (vehicleId is > 0 and <= uint.MaxValue)
                                specialVehicles.Add((uint)vehicleId);
                        }
                    account.SetFarmSpecialVehicles(specialVehicles);
                    if (_autoFarmWindow is AutoFarmWindow specialWindow && ReferenceEquals(specialWindow.Account, account))
                        specialWindow.RefreshState();
                    return; // roster events change no card summary: skip RefreshUi
                case "transport_info":
                case "transport_capacity":
                case "transport_result":
                    if (_transportWindow is TransportWindow transport && ReferenceEquals(transport.Account, account))
                        transport.HandleBackendEvent(message);
                    if (type == "transport_info")
                    {
                        if (message.TryGetProperty("known", out var postKnown) && postKnown.ValueKind == JsonValueKind.True &&
                            message.TryGetProperty("level", out var postLevel) && postLevel.TryGetUInt32(out var level))
                            account.SetTradingPost(level);
                        else
                            account.ResetTradingPost();
                    }
                    return; // window-bound event: skip RefreshUi
                case "city_growth_state":
                    account.CityGrowthEnabled =
                        message.TryGetProperty("enabled", out var cityGrowthEnabled) &&
                        cityGrowthEnabled.ValueKind == JsonValueKind.True;
                    var cityGrowthStatus = ReadString(message, "status") ?? string.Empty;
                    var cityGrowthText = cityGrowthStatus switch
                    {
                        "started" => Localizer.Instance["CityGrowthRunning"],
                        "waiting" => Localizer.Instance["CityGrowthWaiting"],
                        "unknown" => Localizer.Instance["CityGrowthUnknown"],
                        "stale" => Localizer.Instance["CityGrowthStale"],
                        "disconnected" => Localizer.Instance["CityGrowthConnectHint"],
                        "busy" => Localizer.Instance["CityGrowthBusy"],
                        "stopped" => Localizer.Instance["CityGrowthStopped"],
                        _ => ReadString(message, "message") ?? string.Empty
                    };
                    if (cityGrowthText.Length > 0)
                    {
                        AddLog(prefix + cityGrowthText,
                            cityGrowthStatus is "stopped" or "unknown" or "stale" or "busy" or "disconnected" or "error"
                                ? "warn"
                                : "info");
                    }
                    break;
                case "gift_collect_result":
                {
                    var gifts = (int)ReadNumber(message, "gifts_claimed");
                    var activities = (int)ReadNumber(message, "activities_claimed");
                    var mall = (int)ReadNumber(message, "mall_claimed");
                    var fortClaims = (int)ReadNumber(message, "alliance_fort_claims");
                    var errors = (int)ReadNumber(message, "errors");
                    if (gifts + activities + mall + fortClaims > 0 || errors > 0)
                    {
                        AddLog(prefix + Localizer.Instance.Format("GiftCollectResult",
                            account.Name, gifts, activities, mall, fortClaims), errors > 0 ? "warn" : "info");
                    }
                    break;
                }
                case "alliance_tech_result":
                {
                    var donated = (int)ReadNumber(message, "donated");
                    var errors = (int)ReadNumber(message, "errors");
                    var techId = ReadNumber(message, "tech_id");
                    var note = ReadString(message, "note");
                    var donationTargetCount = 0;
                    if (message.TryGetProperty("donations", out var donations) &&
                        donations.ValueKind == JsonValueKind.Array)
                    {
                        donationTargetCount = donations.GetArrayLength();
                        foreach (var donation in donations.EnumerateArray())
                        {
                            var name = ReadString(donation, "tech_name") ??
                                       $"#{ReadNumber(donation, "tech_id")}";
                            AddLog(prefix + Localizer.Instance.Format("AllianceTechDonationLine",
                                name,
                                ReadNumber(donation, "count"),
                                ReadNumber(donation, "level"),
                                donation.TryGetProperty("is_skill", out var isSkill) &&
                                isSkill.ValueKind == JsonValueKind.True
                                    ? $" · {Localizer.Instance["StatsSkill"]}"
                                    : string.Empty), "success");
                        }
                    }
                    if (donated > 0 || errors > 0)
                    {
                        AddLog(prefix + (donationTargetCount > 0
                                ? Localizer.Instance.Format("AllianceTechPassResult",
                                    account.Name, donated, donationTargetCount)
                                : Localizer.Instance.Format("AllianceTechResult",
                                    account.Name, donated, techId)),
                            errors > 0 ? "warn" : "info");
                    }
                    else if (!string.IsNullOrWhiteSpace(note))
                    {
                        AddLog(prefix + Localizer.Instance.Format(
                            "AllianceTechNoDonationResult", account.Name, note), "warn");
                    }
                    break;
                }
                case "alliance_tech_status":
                    _allianceTechWindow?.ApplyStatus(account.CapturePath, account.Name, message);
                    break;
                case "growup_resource_consent":
                    ShowGrowUpResourceConsent(account, message);
                    break;
                case "growup_state":
                {
                    var growUpEnabled =
                        message.TryGetProperty("enabled", out var growUpEnabledValue) &&
                        growUpEnabledValue.ValueKind == JsonValueKind.True;
                    account.GrowUpEnabled = growUpEnabled;
                    var growUpStatus = ReadString(message, "status") ?? string.Empty;
                    var growUpBackendMessage = ReadString(message, "message") ?? string.Empty;
                    var growUpBuildingName = ReadString(message, "building_name") ?? string.Empty;
                    var growUpTechName = ReadString(message, "tech_name") ?? string.Empty;
                    var growUpHeroName = ReadString(message, "hero_name") ?? string.Empty;
                    var hasSubjectName = growUpBuildingName.Length > 0 ||
                                         growUpTechName.Length > 0 ||
                                         growUpHeroName.Length > 0;
                    var growUpText = growUpStatus switch
                    {
                        // With a named subject the backend message is the
                        // precise line (names, levels, costs, times): keep it.
                        _ when hasSubjectName => growUpBackendMessage,
                        "started" => Localizer.Instance["GrowUpRunning"],
                        "waiting" => Localizer.Instance["GrowUpWaiting"],
                        "waiting_build" => Localizer.Instance["GrowUpWaitingBuild"],
                        "waiting_resources" => Localizer.Instance["GrowUpWaitingResources"],
                        "upgrading" => Localizer.Instance["GrowUpUpgrading"],
                        "creating" => Localizer.Instance["GrowUpCreating"],
                        "waiting_research" => Localizer.Instance["GrowUpWaitingResearch"],
                        "researching" => Localizer.Instance["GrowUpResearching"],
                        "done" => Localizer.Instance["GrowUpResearchDone"],
                        "waiting_heroes" => Localizer.Instance["GrowUpWaitingHeroes"],
                        "hero_upgrading" => Localizer.Instance["GrowUpHeroUpgrading"],
                        "unknown" => Localizer.Instance["GrowUpUnknown"],
                        "no_target" => Localizer.Instance["GrowUpNoTarget"],
                        "disconnected" => Localizer.Instance["GrowUpConnectHint"],
                        "stopped" => Localizer.Instance["GrowUpStopped"],
                        _ => growUpBackendMessage
                    };
                    if (growUpText.Length > 0)
                    {
                        AddLog(prefix + growUpText,
                            growUpStatus is "stopped" or "unknown" or "no_target" or "disconnected" or "error" or "blocked"
                                ? "warn"
                                : "info");
                    }

                    if (_growUpWindow is { } growUpWindow &&
                        ReferenceEquals(growUpWindow.Account, account))
                    {
                        var bonusPercent =
                            message.TryGetProperty("buff_upgrade_percent", out var percentValue) &&
                            percentValue.TryGetDouble(out var percent)
                                ? percent
                                : 0;
                        growUpWindow.ApplyState(
                            growUpEnabled,
                            growUpStatus,
                            growUpBackendMessage,
                            (uint)ReadNumber(message, "kingdom_buff_id"),
                            bonusPercent,
                            (long)ReadNumber(message, "buff_flat_seconds"),
                            (uint)ReadNumber(message, "building_type"),
                            (uint)ReadNumber(message, "level"),
                            (uint)ReadNumber(message, "from_level"),
                            growUpBuildingName,
                            growUpTechName,
                            growUpHeroName,
                            (ulong)ReadNumber(message, "eta_seconds"));
                    }
                    break;
                }
                case "refinery_building":
                {
                    var refineryKnown =
                        message.TryGetProperty("known", out var refineryKnownValue) &&
                        refineryKnownValue.ValueKind == JsonValueKind.True;
                    var refineryPresent =
                        message.TryGetProperty("present", out var refineryPresentValue) &&
                        refineryPresentValue.ValueKind == JsonValueKind.True;
                    account.SetRefineryBuilding(refineryKnown, refineryPresent);
                    // Auto Refinery is on: as soon as the city reply proves
                    // this account has the building, start it (covers
                    // accounts that connected after the toggle was flipped).
                    StartRefineryAutomation(account);
                    break;
                }
                case "refinery_state":
                {
                    var refineryEnabled =
                        message.TryGetProperty("enabled", out var refineryEnabledValue) &&
                        refineryEnabledValue.ValueKind == JsonValueKind.True;
                    account.RefineryEnabled = refineryEnabled;
                    var refineryStatus = ReadString(message, "status") ?? string.Empty;
                    var refineryBackendMessage = ReadString(message, "message") ?? string.Empty;
                    var refineryText = refineryStatus switch
                    {
                        "started" => Localizer.Instance["RefineryRunning"],
                        "waiting" => Localizer.Instance["RefineryWaiting"],
                        "harvesting" => Localizer.Instance["RefineryHarvesting"],
                        "collecting" => Localizer.Instance["RefineryCollecting"],
                        "planting" => Localizer.Instance["RefineryPlanting"],
                        "leveling" => Localizer.Instance["RefineryLeveling"],
                        "waiting_resources" => Localizer.Instance["RefineryWaitingResources"],
                        "no_refinery" => Localizer.Instance["RefineryNoRefinery"],
                        "disconnected" => Localizer.Instance["RefineryConnectHint"],
                        "stopped" => Localizer.Instance["RefineryStopped"],
                        _ => refineryBackendMessage
                    };
                    if (refineryText.Length > 0)
                    {
                        AddLog(prefix + refineryText,
                            refineryStatus is "no_refinery" or "disconnected" or "error"
                                ? "warn"
                                : "info");
                    }

                    if (_refineryWindow is { } refineryWindow &&
                        ReferenceEquals(refineryWindow.Account, account))
                    {
                        refineryWindow.ApplyState(
                            refineryEnabled,
                            refineryStatus,
                            refineryBackendMessage,
                            (uint)ReadNumber(message, "level"),
                            ReadNumber(message, "exp"),
                            (int)ReadNumber(message, "lands_total"),
                            (int)ReadNumber(message, "lands_empty"),
                            (int)ReadNumber(message, "lands_growing"),
                            (int)ReadNumber(message, "lands_ready"),
                            (long)ReadNumber(message, "next_ready_time"));
                    }
                    break;
                }
                case "farm_state":
                {
                    var farmStates = new List<FarmSlotState>();
                    if (message.TryGetProperty("slots", out var farmSlots) &&
                        farmSlots.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var slot in farmSlots.EnumerateArray())
                        {
                            DateTimeOffset? since = ReadString(slot, "since") is { Length: > 0 } parsed &&
                                                    DateTimeOffset.TryParse(parsed, CultureInfo.InvariantCulture,
                                                        DateTimeStyles.RoundtripKind, out var moment)
                                ? moment
                                : null;
                            farmStates.Add(new FarmSlotState
                            {
                                State = ReadString(slot, "state") ?? "off",
                                Resource = (uint)ReadNumber(slot, "resource"),
                                Level = (uint)ReadNumber(slot, "level"),
                                Hero1 = ReadNumber(slot, "hero1"),
                                Hero2 = ReadNumber(slot, "hero2"),
                                VehicleId = (uint)ReadNumber(slot, "vehicle_id"),
                                TroopId = (uint)ReadNumber(slot, "troop_id"),
                                TroopCount = ReadNumber(slot, "troop_count"),
                                TargetPercent = (int)ReadNumber(slot, "target_percent"),
                                Since = since,
                                Detail = ReadString(slot, "detail")
                            });
                        }
                    }

                    var farmEnabled = message.TryGetProperty("enabled", out var farmEnabledValue) &&
                                      farmEnabledValue.ValueKind == JsonValueKind.True;
                    account.ApplyFarmState(farmEnabled, farmStates);
                    account.FarmRunning = farmEnabled;
                    if (_autoFarmWindow is AutoFarmWindow farm && ReferenceEquals(farm.Account, account))
                        farm.RefreshState();
                    return;
                }
                case "farm_status":
                {
                    // Same mapping as the Avalonia window: every status gets
                    // a localized console line (dispatches with coordinates
                    // and formation included), per-slot card statuses, and
                    // the calm-mode panel behavior.
                    var farmStatus = ReadString(message, "status") ?? string.Empty;
                    var slotNumber = message.TryGetProperty("slot_index", out var farmSlot) &&
                                     farmSlot.ValueKind == JsonValueKind.Number &&
                                     farmSlot.TryGetInt32(out var farmSlotIndex)
                        ? farmSlotIndex + 1
                        : 0;
                    var resourceName = message.TryGetProperty("resource", out var farmResource) &&
                                       farmResource.ValueKind == JsonValueKind.Number &&
                                       farmResource.TryGetUInt32(out var resourceType)
                        ? resourceType switch
                        {
                            FarmCatalog.FoodType => Localizer.Instance["FoodLabel"],
                            FarmCatalog.WoodType => Localizer.Instance["WoodLabel"],
                            FarmCatalog.SteelType => Localizer.Instance["SteelLabel"],
                            FarmCatalog.OilType => Localizer.Instance["OilLabel"],
                            _ => string.Empty
                        }
                        : string.Empty;
                    var level = message.TryGetProperty("level", out var farmLevel) &&
                                farmLevel.ValueKind == JsonValueKind.Number &&
                                farmLevel.TryGetUInt32(out var nodeLevel)
                        ? nodeLevel
                        : 0;
                    var statusDetail = ReadString(message, "detail") ?? string.Empty;
                    var errorKind = ReadString(message, "error_kind");
                    var farmMessage = farmStatus switch
                    {
                        "started" => Localizer.Instance["AutoFarmRunning"],
                        "waiting_map" => Localizer.Instance["AutoFarmWaitingMap"],
                        "stopped" => Localizer.Instance["AutoFarmStopped"],
                        "active" => Localizer.Instance.Format("AutoFarmAlreadyActive", slotNumber),
                        "sent" when message.TryGetProperty("x", out var farmX) &&
                                    farmX.TryGetInt64(out var serverX) &&
                                    message.TryGetProperty("y", out var farmY) &&
                                    farmY.TryGetInt64(out var serverY) =>
                            Localizer.Instance.Format("AutoFarmDispatchSent", slotNumber, resourceName, level,
                                ((double)serverX / 6000).ToString("0.##", CultureInfo.InvariantCulture),
                                ((double)serverY / 6000).ToString("0.##", CultureInfo.InvariantCulture),
                                FarmFormation(message)),
                        "no_free_node" => Localizer.Instance.Format("AutoFarmNoNode", slotNumber, resourceName),
                        "waiting_formation" => Localizer.Instance.Format("AutoFarmWaitingFormation", slotNumber),
                        "waiting_march_home" => Localizer.Instance.Format("AutoFarmWaitingMarchHome", slotNumber),
                        "returned" => Localizer.Instance.Format("AutoFarmReturned", slotNumber),
                        "pending_confirm" => Localizer.Instance.Format("AutoFarmDispatchPending", slotNumber),
                        "returning" => Localizer.Instance.Format("AutoFarmSlotReturning", slotNumber),
                        "home" when slotNumber > 0 => Localizer.Instance.Format("AutoFarmMarchHome", slotNumber),
                        "human_wait" when slotNumber > 0 =>
                            Localizer.Instance.Format("AutoFarmHumanWait", slotNumber, statusDetail),
                        "lost" => Localizer.Instance.Format("AutoFarmDispatchError", slotNumber, statusDetail),
                        "blocked" when errorKind == "hero_busy" && slotNumber > 0 =>
                            Localizer.Instance.Format("AutoFarmHeroBusy", slotNumber),
                        "blocked" => slotNumber > 0
                            ? Localizer.Instance.Format("AutoFarmDispatchError", slotNumber, statusDetail)
                            : statusDetail,
                        "error" => slotNumber > 0
                            ? Localizer.Instance.Format("AutoFarmDispatchError", slotNumber, statusDetail)
                            : statusDetail,
                        _ => string.Empty
                    };
                    var calmMode = account.AutoFarm.Enabled && !account.AutoFarm.DeveloperMode;
                    if (farmStatus == "started")
                        account.FarmRunning = true;
                    if (farmStatus == "stopped")
                        account.FarmRunning = false;
                    if (farmStatus is "stopped" or "started")
                        account.ClearFarmSlotStatuses();
                    if (farmStatus is "started" && calmMode)
                        MarkSlotsGathering(account);
                    else if (!calmMode && slotNumber > 0 && farmMessage.Length > 0)
                    {
                        account.SetFarmSlotStatus(slotNumber - 1, farmMessage,
                            farmStatus switch
                            {
                                "sent" or "active" or "home" => "success",
                                "error" or "blocked" or "lost" => "warn",
                                _ => "info"
                            });
                    }

                    if (farmMessage.Length > 0)
                    {
                        var statusLevel = farmStatus switch
                        {
                            "sent" => "success",
                            "active" => "success",
                            "home" => "success",
                            "error" => "warn",
                            "blocked" => "warn",
                            "lost" => "warn",
                            _ => "info"
                        };
                        AddLog(prefix + farmMessage, statusLevel);
                        if ((!calmMode || farmStatus is "started" or "stopped") &&
                            _autoFarmWindow is AutoFarmWindow farmWindow &&
                            ReferenceEquals(farmWindow.Account, account))
                        {
                            farmWindow.ShowFarmStatus(farmMessage, statusLevel);
                        }
                    }

                    break;
                }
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
                    return; // a log line changes nothing on the cards
                case "notice":
                    AddLog(prefix + Text("Received an update from the game server.", "به‌روزرسانی از سرور بازی دریافت شد."));
                    return;
            }
            RefreshUi();
          }
          catch (Exception exception)
          {
            try
            {
                AddLog(Text($"Ignored a malformed backend event: {exception.Message}",
                    $"یک رویداد نامعتبر از بک‌اند نادیده گرفته شد: {exception.Message}"), "error");
            }
            catch (Exception)
            {
            }
          }
        }, DispatcherPriority.Normal);
    }

    private void SendFarmPlanIfEnabled(AccountSession account)
    {
        // Connect-time pickup for the toolbar toggle: a ready account farms
        // with its saved list as soon as it connects.
        if (_autoFarmEnabled && account.FarmReady && account.IsConnected)
            SaveFarmPlan(account);
    }

    private void StartAutoFarm_Click(object sender, RoutedEventArgs e)
    {
        if (_accounts.Count == 0)
            return;
        _autoFarmEnabled = !_autoFarmEnabled;

        if (_autoFarmEnabled)
        {
            var sent = 0;
            foreach (var account in _accounts.Where(a => a.IsConnected && a.FarmReady && !a.FarmRunning))
            {
                SaveFarmPlan(account);
                sent++;
            }

            AddLog(sent == 0
                ? Text("Start AutoFarm on; no connected account has a saved army list yet — ready accounts start automatically when they connect.",
                    "شروع فارم خودکار روشن؛ هنوز هیچ اکانت متصلی لیست ارتش ذخیره‌شده ندارد — اکانت‌های آماده پس از اتصال خودکار شروع می‌شوند.")
                : Text($"Auto Farm started on {sent} connected account(s) with a saved army list.",
                    $"فارم خودکار روی {sent} اکانت متصل با لیست ارتش ذخیره‌شده شروع شد."),
                sent == 0 ? "warn" : "info");
        }
        else
        {
            foreach (var account in _accounts.Where(a => a.IsConnected && a.FarmRunning))
                SaveFarmPlan(account);

            AddLog(Text("Auto Farm off; running farms were stopped.",
                "فارم خودکار خاموش شد؛ فارم‌های در حال اجرا متوقف شدند."), "info");
        }

        RefreshUi();
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static ulong ReadNumber(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out var number) ? number : 0;
}

/// <summary>Bool → FlowDirection for per-line console direction (IsRtl).</summary>
public sealed class BoolToFlowDirectionConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is FlowDirection.RightToLeft;
}
