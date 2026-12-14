using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The one window of the client: it shows one card per account, the shared
/// console and the controls for connecting accounts and running alliance
/// actions.
/// </summary>
public partial class MainWindow : Window
{
    private readonly AvaloniaList<ConsoleEntry> _console = [];
    private readonly AccountWorkspaceModel _workspace = new();
    private readonly AccountWorkspaceService _workspaceService = new();
    private ObservableCollection<AccountSession> _accounts => _workspace.Accounts;
    private ObservableCollection<AccountSession> _visibleAccounts => _workspace.VisibleAccounts;
    private ObservableCollection<SidebarFilterRow> _accountGroups => _workspace.SidebarRows;
    private HashSet<string> _expandedGroups => _workspace.ExpandedGroups;
    private readonly Queue<ConsoleEntry> _pendingLogs = new();
    private readonly AccountStore _store;
    private readonly AutoFarmPlanStore _planStore;
    private readonly OpcodeUpdateSettingsStore _opcodeUpdateSettings;
    private readonly DispatcherTimer _memoryTimer = new();
    private readonly DispatcherTimer _logFlushTimer = new();
    private readonly DispatcherTimer _uiRefreshTimer = new();
    private readonly Process _selfProcess = Process.GetCurrentProcess();

    // Optional on-disk mirror of the console (env FTCLIENT_LOG_FILE): the
    // in-window console is capped and drops the oldest lines, which makes a
    // long Debug session impossible to reconstruct after the fact. With the
    // variable unset this costs nothing.
    private readonly StreamWriter? _logFile = OpenConsoleLogFile();
    private readonly object _logFileLock = new();

    private BackendBridge? _bridge;
    private TransportWindow? _transportWindow;
    private GrowUpWindow? _growUpWindow;
    private readonly HashSet<string> _growUpResourcePromptIds = new(StringComparer.Ordinal);
    private RefineryWindow? _refineryWindow;
    private AutoFarmWindow? _autoFarmWindow;
    private BagWindow? _bagWindow;
    private InventoryWindow? _inventoryWindow;
    private AutoCollectRewardsWindow? _autoCollectRewardsWindow;
    private AllianceTechnologyWindow? _allianceTechWindow;
    private readonly Dictionary<string, AccountStatsWindow> _accountStatsWindows =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _windowClosed;
    private bool _buildCaptureRunning;
    private bool _isPersian;
    private bool _bulkConnectRunning;
    private bool _guildActionRunning;
    private bool _disconnectAllRunning;
    private bool _autoFarmEnabled;

    /// <summary>All Refinery steps on — the mode the toolbar Auto Refinery toggle starts.</summary>
    private const string DefaultRefineryMode = "plant=1;harvest=1;levelup=1";
    private bool _giftCollectEnabled;
    private bool _allianceTechEnabled;
    private bool _consoleVisible = true;
    private DotState _dotState = (DotState)(-1);
    private string _statusMessage = string.Empty;
    private string _statusLevel = "info";
    private string _allianceFilter
    {
        get => _workspace.AllianceFilter;
        set => _workspace.AllianceFilter = value;
    }
    private string _groupFilter
    {
        get => _workspace.GroupFilter;
        set => _workspace.GroupFilter = value;
    }
    private string _selectedSidebarKey
    {
        get => _workspace.SelectedSidebarKey;
        set => _workspace.SelectedSidebarKey = value;
    }

    private enum DotState
    {
        Offline,
        Online,
        Busy
    }

    public MainWindow() : this(AccountStore.DefaultRegistryPath, null)
    {
    }

    /// <summary>
    /// Creates the window on top of a specific account registry and in one
    /// language. The snapshot tool uses this to render the window without
    /// touching the real account list.
    /// </summary>
    internal MainWindow(string registryPath, bool? persian = null)
    {
        _store = new AccountStore(registryPath);
        _planStore = new AutoFarmPlanStore(AutoFarmPlanStore.PathFor(registryPath));
        _opcodeUpdateSettings = new OpcodeUpdateSettingsStore(
            Path.Combine(Path.GetDirectoryName(registryPath) ?? string.Empty, "settings.json"));
        // The remembered level (and language) has to be known before the
        // first line is logged / the window is built.
        AppLog.Load(registryPath);
        _giftCollectEnabled = AppLog.GiftCollectEnabled;
        _allianceTechEnabled = AppLog.AllianceTechEnabled;
        var effectivePersian = persian ?? AppLog.PersistedPersian ?? false;
        _isPersian = effectivePersian;
        // The language has to be set before the window is built: every text of
        // the window reads the localizer while it is created.
        Localizer.Instance.SetLanguage(effectivePersian);
        InitializeComponent();
        DataContext = this;
        Icon = LoadWindowIcon();
        AccountCards.ItemsSource = _visibleAccounts;
        AccountTree.ItemsSource = _accountGroups;
        ConsoleList.ItemsSource = _console;
        _logFlushTimer.Interval = TimeSpan.FromMilliseconds(120);
        _logFlushTimer.Tick += (_, _) => FlushConsoleQueue();
        _uiRefreshTimer.Interval = TimeSpan.FromMilliseconds(100);
        _uiRefreshTimer.Tick += (_, _) =>
        {
            _uiRefreshTimer.Stop();
            UpdateAccountCards();
            UpdateControls();
            UpdateConnectionStatus();
            UpdateStatusLine();
        };
        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        ApplyLanguage(effectivePersian);
        UpdateLogLevelButton();
        // Logging off means no console at all: the panel goes away instead of
        // sitting there empty.
        _consoleVisible = !AppLog.IsOff;
        ApplyConsoleVisibility();
        AddLog(Localize("Application ready. Credentials are stored in LocalAppData.",
            "برنامه آماده است. اطلاعات ورود در LocalAppData نگهداری می‌شود."));
        LoadAccounts();
        RefreshUi();
        _memoryTimer.Interval = TimeSpan.FromSeconds(1);
        _memoryTimer.Tick += (_, _) => UpdateMemoryUsage();
        UpdateMemoryUsage();
        _memoryTimer.Start();
        Closed += (_, _) =>
        {
            _windowClosed = true;
            try
            {
                _logFile?.Dispose();
            }
            catch (Exception)
            {
                // The log mirror must never block shutdown.
            }
            foreach (var account in _accounts.ToList())
                account.ConnectionAttempt?.TrySetResult(false);
            _memoryTimer.Stop();
            _logFlushTimer.Stop();
            Localizer.Instance.LanguageChanged -= OnLanguageChanged;
            _bridge?.Dispose();
            _bridge = null;
            _selfProcess.Dispose();
        };
    }

    private static WindowIcon? LoadWindowIcon()
    {
        try
        {
            using var stream = AssetLoader.Open(
                new Uri("avares://FesticalDoomsdayClient/Assets/ICON.ico"));
            return new WindowIcon(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- shared backend service -------------------------------------------

    private BackendBridge EnsureBridge()
    {
        if (_bridge is { IsRunning: true })
            return _bridge;
        var stale = _bridge;
        _bridge = null;
        stale?.Dispose();
        BackendBridge? created = null;
        created = new BackendBridge(message =>
        {
            // Drop events from a disposed/replaced bridge generation.
            if (ReferenceEquals(_bridge, created))
                HandleBackendEvent(message);
        });
        _bridge = created;
        created.Start();
        return created;
    }

    private void ResetBridgeIfDead()
    {
        if (_bridge is { IsRunning: false })
        {
            var stale = _bridge;
            _bridge = null;
            stale.Dispose();
        }
    }

    private bool TrySendToBackend(AccountSession? account, object command)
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
            var prefix = account is null ? string.Empty : $"{account.Name}: ";
            AddLog(prefix + Localize($"Backend command failed: {ex.Message}",
                $"ارسال فرمان به بک‌اند ناموفق بود: {ex.Message}"), "error");
            return false;
        }
    }

    private void AccountConnection_Click(object? sender, RoutedEventArgs e)
    {
        if (_guildActionRunning || _bulkConnectRunning || _disconnectAllRunning)
            return;
        if (sender is not Button { Tag: AccountSession account })
            return;
        if (account.IsConnected)
        {
            DisconnectAccount(account);
            return;
        }

        var customServerHost = account.UseCustomServer && !string.IsNullOrWhiteSpace(account.CustomServerHost)
            ? account.CustomServerHost
            : null;
        _ = ConnectAccountAsync(account, customServerHost);
    }

    private void AllianceTechDonateOne_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account } || !account.IsConnected)
            return;
        if (_allianceTechEnabled)
        {
            AddLog($"{account.Name}: {Localizer.Instance["AllianceTechOneBlockedByAuto"]}", "warn");
            return;
        }

        if (TrySendToBackend(account, new
            {
                action = "alliance_tech_donate",
                account = account.CapturePath,
                count = 1
            }))
        {
            AddLog(Localizer.Instance.Format("AllianceTechOneRequested", account.Name));
        }
    }

    private async void RemoveAccount_Click(object? sender, RoutedEventArgs e)
    {
        if (_guildActionRunning || _bulkConnectRunning || _disconnectAllRunning)
            return;
        if (sender is not Button { Tag: AccountSession account })
            return;
        if (account.IsConnecting)
        {
            AddLog(Localize(
                $"{account.Name}: disconnect this account first, then remove it.",
                $"{account.Name}: ابتدا اتصال این اکانت را قطع کنید، سپس آن را حذف کنید."), "warn");
            return;
        }

        var confirmed = await Dialogs.ConfirmAsync(this,
            Localize("Remove account", "حذف اکانت"),
            Localize($"Remove {account.DisplayName} from this account list? Its connection will be closed.",
                $"اکانت {account.DisplayName} از فهرست حذف شود؟ اتصال آن نیز قطع خواهد شد."),
            Localizer.Instance["DialogRemove"], Localizer.Instance["DialogCancel"]);
        if (!confirmed)
            return;

        if (_bridge is { IsRunning: true })
            TrySendToBackend(account, new { action = "remove", account = account.CapturePath });
        CloseWindowsForAccount(account);
        account.PropertyChanged -= AccountSelectionChanged;
        ResetAccountState(account);
        _accounts.Remove(account);
        try
        {
            PersistAccounts();
        }
        catch (Exception ex)
        {
            AddLog(Localize($"Account was removed, but the account list could not be saved: {ex.Message}",
                $"اکانت حذف شد، اما ذخیرهٔ فهرست اکانت‌ها ناموفق بود: {ex.Message}"), "error");
        }

        RefreshUi();
        AddLog(Localize($"Removed account {account.CaptureFileName}.",
            $"اکانت {account.CaptureFileName} حذف شد."), "success");
    }

    /// <summary>Opens the information of one account: its Might and its resources.</summary>
    private void Information_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;

        if (_inventoryWindow is { } openInventory &&
            ReferenceEquals(openInventory.Account, account))
        {
            openInventory.Activate();
            return;
        }

        _inventoryWindow?.Close();
        var window = new InventoryWindow(account);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_inventoryWindow, window))
                _inventoryWindow = null;
        };
        _inventoryWindow = window;
        window.Show(this);
    }

    private async void UpdateOpcodes_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new UpdateOpcodesWindow(_opcodeUpdateSettings);
            await dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            AddLog(Localize($"Could not open the opcode updater: {ex.Message}",
                $"باز کردن به‌روزرسانی Opcode ناموفق بود: {ex.Message}"), "error");
        }
    }

    /// <summary>
    /// Opens the real bag of one account: the resource stacks the game server
    /// reported for it, with Use buttons. The list is asked for again so the
    /// form never shows a stale bag.
    /// </summary>
    private void Bag_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;

        if (account.IsConnected)
            TrySendToBackend(account, new { action = "bag_items", account = account.CapturePath });

        if (_bagWindow is { } openBag && ReferenceEquals(openBag.Account, account))
        {
            openBag.Activate();
            return;
        }

        _bagWindow?.Close();
        var window = new BagWindow(account, UseBagItem);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_bagWindow, window))
                _bagWindow = null;
        };
        _bagWindow = window;
        window.Show(this);
    }

    /// <summary>
    /// Opens the Transport Resource form of one account: the Trading Post level
    /// and its limits, the receiver, the resource and the amount. An account
    /// without a Trading Post opens the same form, which then says in red that
    /// the building has to be built first.
    /// </summary>
    private void Transport_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;

        if (_transportWindow is { } open)
        {
            if (ReferenceEquals(open.Account, account))
            {
                open.Activate();
                return;
            }

            open.Close();
        }

        var window = new TransportWindow(account, RequestTransportCapacity, SendTransport)
        {
            Title = Localizer.Instance.Format("TransportSubtitle", account.PlayerNameText)
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_transportWindow, window))
                _transportWindow = null;
        };
        _transportWindow = window;

        if (account.IsConnected)
            TrySendToBackend(account, new { action = "transport_info", account = account.CapturePath });
        else
            window.ApplySnapshotMissing();

        window.Show(this);
    }

    /// <summary>
    /// Opens the GrowUP form of one account: pick the targets (city) and
    /// press Start; the backend then upgrades the city's buildings in
    /// priority order, waiting out each construction with the server's
    /// own queue times (buffs and alliance help included).
    /// </summary>
    private void GrowUp_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;

        if (_growUpWindow is { } open)
        {
            if (ReferenceEquals(open.Account, account))
            {
                open.Activate();
                return;
            }

            open.Close();
        }

        var window = new GrowUpWindow(account);
        window.StartRequested += OnGrowUpStartRequested;
        window.StopRequested += OnGrowUpStopRequested;
        window.QueueRefreshRequested += OnGrowUpQueueRefreshRequested;
        window.Closed += (_, _) =>
        {
            window.StartRequested -= OnGrowUpStartRequested;
            window.StopRequested -= OnGrowUpStopRequested;
            window.QueueRefreshRequested -= OnGrowUpQueueRefreshRequested;
            if (ReferenceEquals(_growUpWindow, window))
                _growUpWindow = null;
        };
        _growUpWindow = window;

        if (account.GrowUpEnabled)
        {
            window.ApplyState(true, "started",
                Localizer.Instance["GrowUpRunning"], 0, 0, 0);
        }

        window.Show(this);
        RequestAccountStats(account);
        OnGrowUpQueueRefreshRequested(account);
    }

    private void OnGrowUpQueueRefreshRequested(AccountSession account)
    {
        TrySendToBackend(account, new
        {
            action = "city_queue_refresh",
            account = account.CapturePath
        });
    }

    private void OnGrowUpStartRequested(
        AccountSession account,
        bool city,
        bool research,
        bool heroes,
        bool useBagResources)
    {
        if (!account.IsConnected)
        {
            AddLog(Localize(
                $"{account.Name}: connect this account before starting GrowUP.",
                $"{account.Name}: برای شروع GrowUP ابتدا این اکانت را متصل کنید."), "warn");
            if (_growUpWindow is { } window && ReferenceEquals(window.Account, account))
            {
                window.ApplyState(false, "disconnected",
                    Localizer.Instance["GrowUpConnectHint"], 0, 0, 0);
            }
            return;
        }

        TrySendToBackend(account, new
        {
            action = "growup_start",
            account = account.CapturePath,
            mode = city ? "city" : null,
            research,
            heroes,
            use_bag_resources = useBagResources
        });
    }

    private async void ShowGrowUpResourceConsent(AccountSession account, JsonElement message)
    {
        var requestId = GetString(message, "request_id");
        if (string.IsNullOrEmpty(requestId) || !_growUpResourcePromptIds.Add(requestId))
            return;

        try
        {
            var buildingName = GetString(message, "building_name") ?? string.Empty;
            var level = GetNumber(message, "level");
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
                        GetString(resource, "name") ?? string.Empty,
                        GetNumber(resource, "shortage").ToString("N0", CultureInfo.CurrentCulture),
                        GetNumber(resource, "city_amount").ToString("N0", CultureInfo.CurrentCulture),
                        GetNumber(resource, "required").ToString("N0", CultureInfo.CurrentCulture),
                        GetNumber(resource, "bag_amount").ToString("N0", CultureInfo.CurrentCulture)));
                }
            }

            lines.Add(Localizer.Instance["GrowUpBagPromptQuestion"]);
            var approved = await Dialogs.ConfirmAsync(
                this,
                Localizer.Instance["GrowUpBagPromptTitle"],
                string.Join(Environment.NewLine, lines),
                Localizer.Instance["GrowUpBagPromptConfirm"],
                Localizer.Instance["DialogCancel"]);
            TrySendToBackend(account, new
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

    private void OnGrowUpStopRequested(AccountSession account)
    {
        TrySendToBackend(account, new
        {
            action = "growup_stop",
            account = account.CapturePath
        });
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
        if (!account.RefineryAutoEnabled || !account.IsConnected || !account.HasRefinery || account.RefineryEnabled)
            return false;

        return TrySendToBackend(account, new
        {
            action = "refinery_start",
            account = account.CapturePath,
            mode = DefaultRefineryMode
        });
    }

    private void OnRefineryStartRequested(AccountSession account, string mode)
    {
        if (!account.IsConnected)
        {
            AddLog(Localize(
                $"{account.Name}: connect this account before starting the Refinery automation.",
                $"{account.Name}: قبل از شروع اتوماسیون Refinery ابتدا این اکانت را متصل کنید."), "warn");
            if (_refineryWindow is { } window && ReferenceEquals(window.Account, account))
            {
                window.ApplyState(false, "disconnected",
                    Localizer.Instance["RefineryConnectHint"], 0, 0, 0, 0, 0, 0, 0);
            }
            return;
        }

        TrySendToBackend(account, new
        {
            action = "refinery_start",
            account = account.CapturePath,
            mode
        });
    }

    private void OnRefineryStopRequested(AccountSession account)
    {
        TrySendToBackend(account, new
        {
            action = "refinery_stop",
            account = account.CapturePath
        });
    }

    /// <summary>
    /// Opens the 📊 statistics form of one account: Power growth, resource
    /// growth against the at-connect baseline, what returning marches
    /// gathered and the building upgrades of this session. The backend
    /// tracks it all and answers <c>account_stats</c> on request.
    /// </summary>
    private async void AccountSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;

        var window = new AccountSettingsWindow(account);
        var result = await window.ShowDialog<AccountSettingsResult>(this);
        if (result is null)
            return;

        if (account.AllianceHelpMode != result.HelpMode)
        {
            account.AllianceHelpMode = result.HelpMode;
            if (account.IsConnected)
            {
                TrySendToBackend(account, new
                {
                    action = "alliance_help_mode",
                    account = account.CapturePath,
                    mode = result.HelpMode
                });
            }
        }

        if (account.CustomName != result.CustomName)
            account.CustomName = result.CustomName;

        if (account.AutoFarm.Enabled != result.AutoFarm)
        {
            account.AutoFarm.Enabled = result.AutoFarm;
            _planStore.Save(AutoFarmPlanStore.KeyFor(account.CapturePath), account.AutoFarm);
            if (account.IsConnected)
                SendAutoFarmPlan(account);
        }

        if (account.BountyAutoEnabled != result.Bounty)
            account.BountyAutoEnabled = result.Bounty;

        if (account.IsConnected)
        {
            TrySendToBackend(account, new
            {
                action = "bounty_auto",
                account = account.CapturePath,
                enabled = result.Bounty
            });
        }

        if (account.RefineryAutoEnabled != result.Refinery)
            account.RefineryAutoEnabled = result.Refinery;

        if (account.IsConnected)
        {
            TrySendToBackend(account, account.RefineryAutoEnabled
                ? new
                {
                    action = "refinery_start",
                    account = account.CapturePath,
                    mode = DefaultRefineryMode
                }
                : new
                {
                    action = "refinery_stop",
                    account = account.CapturePath
                });
        }

        if (result.CustomServer)
        {
            if (TryNormalizeServerHost(account.CustomServerHost, out var host))
            {
                account.CustomServerHost = host;
                account.UseCustomServer = true;
            }
            else
            {
                account.UseCustomServer = false;
                SetStatus(Localize("Set a valid Custom Server host and port before enabling it.",
                    "قبل از فعال کردن Custom Server، میزبان و پورت معتبر تنظیم کن."), "warn");
            }
        }
        else
        {
            account.UseCustomServer = false;
        }

        account.PersistCustomServer();
        UpdateControls();
    }

    private void AccountStats_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;

        if (_accountStatsWindows.TryGetValue(account.CapturePath, out var existing))
        {
            existing.Activate();
            RequestAccountStats(account);
            return;
        }

        var window = new AccountStatsWindow(account);
        window.RefreshRequested += RequestAccountStats;
        window.Closed += (_, _) =>
        {
            window.RefreshRequested -= RequestAccountStats;
            _accountStatsWindows.Remove(account.CapturePath);
        };
        _accountStatsWindows[account.CapturePath] = window;
        window.Show(this);
        RequestAccountStats(account);
    }

    private void RequestAccountStats(AccountSession account)
    {
        TrySendToBackend(account, new
        {
            action = "account_stats",
            account = account.CapturePath
        });
    }

    /// <summary>The card's farm chip is the way into the army-list panel.</summary>
    private void AutoFarmChip_Pressed(object? sender, PointerPressedEventArgs e) => AutoFarm_Click(sender, e);

    /// <summary>
    /// Opens the Auto Farm form of one account: the plan of the receiver, the
    /// resources and the rhythm. Each account keeps its own plan, so the form
    /// always opens on what that account saved last.
    /// </summary>
    private void AutoFarm_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: AccountSession account })
            return;

        if (_autoFarmWindow is { } open)
        {
            if (ReferenceEquals(open.Account, account))
            {
                open.Activate();
                return;
            }

            open.Close();
        }

        var window = new AutoFarmWindow(account)
        {
            Title = Localizer.Instance.Format("AutoFarmSubtitle", account.PlayerNameText)
        };
        window.PlanSaved += (_, args) => HandleAutoFarmPlanSaved(account, args);
        window.FarmStateRequested += () => TrySendToBackend(account, new
        {
            action = "farm_state",
            account = account.CapturePath
        });
        window.FarmRecallRequested += slotIndex => TrySendToBackend(account, new
        {
            action = "farm_recall",
            account = account.CapturePath,
            sub_type = slotIndex
        });
        window.FarmResumeRequested += slotIndex => TrySendToBackend(account, new
        {
            action = "farm_resume",
            account = account.CapturePath,
            sub_type = slotIndex
        });
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_autoFarmWindow, window))
                _autoFarmWindow = null;
        };
        _autoFarmWindow = window;
        window.Show(this);
    }

    /// <summary>
    /// Sends the account's saved Auto Farm plan to the backend. Used by the Save
    /// button and by the connection event. When the account is offline the
    /// caller keeps the saved plan and it is applied on the next connect.
    /// </summary>
    /// <summary>
    /// Persist the plan next to the account registry, then apply it to the
    /// backend (or say honestly why it was not applied). The Save button's
    /// message is written from the storage outcome, never from hope.
    /// </summary>
    private void HandleAutoFarmPlanSaved(AccountSession account, AutoFarmPlanSavedEventArgs args)
    {
        try
        {
            // The saved list is a template and is stored disabled: whether
            // it runs is decided solely by the toolbar Start AutoFarm
            // toggle, re-applied below for this session only.
            account.AutoFarm.Enabled = false;
            _planStore.Save(AutoFarmPlanStore.KeyFor(account.CapturePath), account.AutoFarm);
            account.FarmPlanSaved = account.FarmHasCompleteSlot;
            account.RefreshFarmChip();
            if (_autoFarmEnabled && account.FarmReady && account.IsConnected)
                account.AutoFarm.Enabled = true;
        }
        catch (Exception exception)
        {
            var prefix = $"{account.Name}: ";
            AddLog(prefix + $"Could not save the Auto Farm plan: {exception.Message}", "error");
            args.ResultLevel = "error";
            args.ResultMessage = Localizer.Instance.Format("AutoFarmSaveFailed", exception.Message);
            return;
        }

        AddLog(Localize(
                $"Saved the Auto Farm plan for {account.DisplayName} (Auto Farm {(account.AutoFarm.Enabled ? "ON" : "OFF")}).",
                $"برنامهٔ فارم خودکار برای {account.DisplayName} ذخیره شد (فارم خودکار {(account.AutoFarm.Enabled ? "روشن" : "خاموش")})."),
            "info");

        if (!account.AutoFarm.Enabled)
            account.ClearFarmSlotStatuses();

        switch (FarmPlanSendPolicy.Decide(account.IsConnected, account.AutoFarm.Enabled))
        {
            case FarmPlanSend.Stopped:
                // A disabled plan must still reach the backend while the session
                // is connected: Enabled=false is what turns the farm worker off.
                // Saving alone would leave the worker marching with the last
                // enabled plan. Offline the worker is already stopped by the
                // disconnect, and the plan applies on the next connect.
                if (account.IsConnected)
                    SendAutoFarmPlan(account);
                args.ResultLevel = "success";
                args.ResultMessage = Localizer.Instance["AutoFarmSavedTemplate"];
                break;
            case FarmPlanSend.OfflineWillStart:
                args.ResultLevel = "success";
                args.ResultMessage = Localizer.Instance["AutoFarmOffline"];
                break;
            default:
                SendAutoFarmPlan(account);
                args.ResultLevel = "success";
                args.ResultMessage =
                    Localizer.Instance[account.AutoFarm.Enabled ? "AutoFarmSaved" : "AutoFarmSavedOff"];
                break;
        }
    }

    private void SendAutoFarmPlan(AccountSession account)
    {
        var decision = FarmPlanSendPolicy.Decide(account.IsConnected, account.AutoFarm.Enabled);
        if (decision is FarmPlanSend.OfflineWillStart)
            return;
        // A STOPPED plan must still reach the backend: the disabled plan is
        // what turns the farm worker off. Skipping the send here would leave
        // the worker marching with the last enabled plan.

        var settings = account.AutoFarm;
        // The castle level the SESSION reported decides the march count — the
        // panel shows the same number, so the sent slots match what is visible.
        var castleLevel = account.CastleLevel is > 0 and <= 40 ? (uint)account.CastleLevel : 1u;
        var slotLimit = FarmCatalog.MarchSlots(castleLevel, settings.VipBonus);
        var plan = new AutoFarmPlanPayload
        {
            Enabled = settings.Enabled,
            SlotLimit = slotLimit,
            CastleLevel = castleLevel,
            // The corner switches must ride along: without them the backend
            // paces nothing (the human simulator never arms) and the panel
            // calm mode disagrees with what the user ticked.
            HumanSimulate = settings.HumanSimulate,
            DeveloperMode = settings.DeveloperMode,
            AutoDisconnectNextFarm = settings.AutoDisconnectNextFarm,
            Slots = settings.Slots.Take((int)slotLimit).Select((slot, index) =>
            {
                var requestedLevel = slot.NodeLevel > 0 ? slot.NodeLevel : castleLevel;
                var maximumLevel = FarmCatalog.MaxNodeLevel(slot.Resource);
                var nodeLevel = maximumLevel > 0
                    ? Math.Clamp(requestedLevel, 1, maximumLevel)
                    : requestedLevel;
                return new AutoFarmSlotPayload
                {
                    Index = index,
                    // A slot marches only when its switch is on and its
                    // composition is complete: untouched slots stay empty and
                    // the farm ignores them, and a toggled-off slot is walked
                    // past (the flag defaults to true, so no stale false can
                    // hide a filled slot).
                    Enabled = slot.Enabled && slot.TroopId != 0 && slot.TroopCount > 0 && slot.Hero1 != 0,
                    Resource = slot.Resource,
                    NodeLevel = nodeLevel,
                    Hero1 = slot.Hero1,
                    Hero2 = slot.Hero2,
                    VehicleId = slot.VehicleId,
                    TroopId = slot.TroopId,
                    TroopCount = slot.TroopCount,
                    // The card's slider already carries the real amount; the
                    // march always leaves with what the user picked.
                    TargetPercent = 100
                };
            }).ToList()
        };

        TrySendToBackend(account, new
        {
            action = "farm_plan",
            account = account.CapturePath,
            plan
        });
        if (settings.Enabled)
            AddLog($"{account.Name}: the saved Auto Farm plan was sent to the backend.", "info");
    }

    /// <summary>
    /// The calm panel: with the farm running and Developer Mode off, every
    /// participating slot just says "Gathering" and nothing else is written.
    /// </summary>
    private void MarkSlotsGathering(AccountSession account)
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

    /// <summary>The form asks for the limits of the receiver it shows.</summary>
    private void RequestTransportCapacity(AccountSession account, ulong targetId)
    {
        if (!account.IsConnected)
            return;
        TrySendToBackend(account, new
        {
            action = "transport_capacity",
            account = account.CapturePath,
            target_id = targetId
        });
    }

    /// <summary>The form sends one transport; the backend builds the game request.</summary>
    private void SendTransport(AccountSession account, ulong targetId, uint subType, ulong amount)
    {
        if (!account.IsConnected || targetId == 0 || amount == 0)
            return;
        TrySendToBackend(account, new
        {
            action = "transport_send",
            account = account.CapturePath,
            target_id = targetId,
            sub_type = subType,
            amount
        });
    }

    /// <summary>One Use click of the bag form; the backend sends the game request.</summary>
    private void UseBagItem(AccountSession account, BagStack stack, bool all)
    {
        if (!account.IsConnected)
            return;

        var count = all ? Math.Max(1UL, stack.Count) : 1UL;
        count = Math.Min(count, uint.MaxValue);
        if (!TrySendToBackend(account, new
            {
                action = "item_use",
                account = account.CapturePath,
                item_id = stack.ItemId,
                count
            }))
        {
            return;
        }

        AddLog(Localize(
            $"{account.Name}: using {count:N0} × {stack.Name} from the bag.",
            $"{account.Name}: استفاده از {count:N0} عدد {stack.Name} از کیف."));
    }

    /// <summary>
    /// Starts or stops the Bounty wheel of one account. The backend keeps the
    /// ticket balance, spends 100 per spin (at most 5 spins a turn) and stops by
    /// itself when the balance can no longer pay one spin.
    /// </summary>
    private void Spin_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountSession account })
            return;

        if (!account.IsConnected)
        {
            var warning = Localize(
                $"{account.Name}: connect this account before spinning the Bounty wheel.",
                $"{account.Name}: پیش از چرخاندن گردونه، اکانت را وصل کن.");
            SetStatus(warning, "warn");
            AddLog(warning, "warn");
            return;
        }

        var enable = !account.AutoSpinOn;
        if (!TrySendToBackend(account, new
            {
                action = "bounty_spin",
                account = account.CapturePath,
                enabled = enable
            }))
        {
            return;
        }

        account.SetAutoSpin(enable, enable ? "spinning" : "off");
        AddLog(Localize(
            $"{account.Name}: Bounty wheel {(enable ? "on" : "off")}.",
            $"{account.Name}: گردونه {(enable ? "روشن" : "خاموش")} شد."), enable ? "info" : "success");
    }

    private static void ResetAccountState(AccountSession account)
    {
        account.IsConnected = false;
        account.IsConnecting = false;
        account.AllianceHelpEnabled = false;
        account.AllianceHelpState = "off";
        account.AllianceHelpPendingCount = 0;
        account.AllianceHelpErrorCode = 0;
        account.ResetBountyTickets();
        account.ResetPlayerBase();
        account.ResetBag();
        account.ResetTradingPost();
        account.ResetFarmRoster();
        account.ClearFarmSlotStatuses();
        account.BountyMode = "off";
        account.SetAutoSpin(false, "off");
        account.ConnectionAttempt?.TrySetResult(false);
    }

    /// <summary>Close every child window bound to this account, so a removed/disconnected account's windows cannot keep sending commands for it.</summary>
    private void CloseWindowsForAccount(AccountSession account)
    {
        if (_transportWindow is { } transport && ReferenceEquals(transport.Account, account))
            transport.Close();
        if (_autoFarmWindow is { } farm && ReferenceEquals(farm.Account, account))
            farm.Close();
        if (_bagWindow is { } bag && ReferenceEquals(bag.Account, account))
            bag.Close();
        if (_inventoryWindow is { } inventory && ReferenceEquals(inventory.Account, account))
            inventory.Close();
        if (_growUpWindow is { } growUp && ReferenceEquals(growUp.Account, account))
            growUp.Close();
        if (_refineryWindow is { } refinery && ReferenceEquals(refinery.Account, account))
        {
            refinery.Close();
            _refineryWindow = null;
        }
        if (_accountStatsWindows.TryGetValue(account.CapturePath, out var stats))
            stats.Close();
    }

    private void DisconnectAccount(AccountSession account)
    {
        if (_bridge is { IsRunning: true })
            TrySendToBackend(account, new { action = "disconnect", account = account.CapturePath });
        CloseWindowsForAccount(account);
        ResetAccountState(account);
        RefreshUi();
    }

    private void AccountCustomServerToggle_Changed(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: AccountSession account })
            return;

        account.PersistCustomServer();
        Dispatcher.UIThread.Post(() =>
        {
            UpdateControls();
            UpdateStatusLine();
        }, DispatcherPriority.Background);
    }

    private void AccountBountyToggle_Changed(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: AccountSession account, IsChecked: var enabled })
            return;
        if (!account.IsConnected)
        {
            account.BountyMode = "off";
            Dispatcher.UIThread.Post(UpdateControls, DispatcherPriority.Background);
            return;
        }

        account.BountyAutoEnabled = enabled == true;
        TrySendToBackend(account, new
        {
            action = "bounty_auto",
            account = account.CapturePath,
            enabled
        });
    }

    private async Task<bool> ConnectAccountAsync(AccountSession account, string? customServerHost = null)
    {
        if (account.IsConnected)
            return true;
        if (account.IsConnecting)
            return false;

        account.IsConnecting = true;
        account.ResetBountyTickets();
        var attempt = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        account.ConnectionAttempt = attempt;
        RefreshUi();
        try
        {
            var bridge = EnsureBridge();
            bridge.Send(new
            {
                action = "connect",
                account = account.CapturePath,
                capture_path = account.CapturePath,
                custom_server_host = customServerHost
            });
            AddLog(Localize($"{account.Name}: connecting to the game server.",
                $"{account.Name}: در حال اتصال به سرور بازی."));

            var connected = await attempt.Task.WaitAsync(TimeSpan.FromSeconds(45));
            if (connected)
            {
                // Sync the current toggle state even when it is off: the
                // backend account object survives a disconnect.
                TrySendToBackend(account, new
                {
                    action = "alliance_help_mode",
                    account = account.CapturePath,
                    mode = account.AllianceHelpMode
                });
                TrySendToBackend(account, new
                {
                    action = "bounty_auto",
                    account = account.CapturePath,
                    enabled = account.BountyAutoEnabled
                });
            }

            return connected;
        }
        catch (TimeoutException)
        {
            account.IsConnected = false;
            account.IsConnecting = false;
            CancelBackendConnection(account);
            AddLog(Localize($"{account.Name}: connection timed out; moving on.",
                $"{account.Name}: اتصال بیش از حد طول کشید؛ ادامه می‌دهم."), "error");
            return false;
        }
        catch (Exception ex)
        {
            account.IsConnected = false;
            account.IsConnecting = false;
            ResetBridgeIfDead();
            AddLog(Localize($"{account.Name}: could not connect: {ex.Message}",
                $"{account.Name}: اتصال شروع نشد: {ex.Message}"), "error");
            return false;
        }
        finally
        {
            // Only clear if this attempt is still the current one: a reset may
            // have completed/discarded it and a newer attempt may own the slot.
            if (ReferenceEquals(account.ConnectionAttempt, attempt))
                account.ConnectionAttempt = null;
            RefreshUi();
            EnableAllianceHelpForConnectedAccounts();
        }
    }

    private void CancelBackendConnection(AccountSession account)
    {
        if (_bridge is { IsRunning: true })
            TrySendToBackend(account, new { action = "disconnect", account = account.CapturePath });
        ResetBridgeIfDead();
    }

    /// <summary>The account sessions the window currently shows.</summary>
    internal IReadOnlyList<AccountSession> Accounts => _accounts;

    /// <summary>The language the window currently shows.</summary>
    internal string Language => _isPersian ? "fa" : "en";

    /// <summary>The title the window currently shows.</summary>
    internal string HeaderTitleText => HeaderTitle.Text ?? string.Empty;

    private void AccountSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AccountSession.IsSelected))
            return;
        Dispatcher.UIThread.Post(() =>
        {
            UpdateControls();
            UpdateConnectionStatus();
            UpdateStatusLine();
        }, DispatcherPriority.Background);
    }

    private IReadOnlyList<AccountSession> GetSelectedOrAllAccounts()
    {
        var selected = _accounts.Where(account => account.IsSelected).ToArray();
        return selected.Length > 0 ? selected : _accounts.ToArray();
    }

    private IReadOnlyList<AccountSession> GetSelectedAccounts() =>
        _accounts.Where(account => account.IsSelected).ToArray();

    private void UpdateAccountCards()
    {
        RefreshAllianceFilters();
        UpdateVisibleAccounts();

        EmptyAccountsHint.IsVisible = _accounts.Count == 0;
    }

    private void UpdateVisibleAccounts()
    {
        _workspaceService.ReconcileVisibleAccounts(_workspace);
    }

    private void RefreshAllianceFilters()
    {
        if (AccountTree is not null)
            AccountTree.SelectionChanged -= AccountTree_SelectionChanged;

        if (AccountTree is not null)
            AccountTree.ItemsSource = null;

        _workspaceService.ReconcileSidebarRows(_workspace);

        if (AccountTree is not null)
        {
            AccountTree.ItemsSource = _accountGroups;

            var selectedRow = _accountGroups.FirstOrDefault(row =>
                row.IsAlliance
                    ? string.Equals(row.Key, _selectedSidebarKey, StringComparison.OrdinalIgnoreCase)
                      && string.Equals(row.GroupKey, _groupFilter, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(row.Key, _selectedSidebarKey, StringComparison.OrdinalIgnoreCase));
            if (selectedRow is not null)
                AccountTree.SelectedItem = selectedRow;
        }

        if (AccountTree is not null)
            AccountTree.SelectionChanged += AccountTree_SelectionChanged;
    }

    private void AccountTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (AccountTree.SelectedItem is not SidebarFilterRow row)
            return;

        _workspaceService.ApplySidebarSelection(_workspace, row);
        RefreshAllianceFilters();
        UpdateVisibleAccounts();

        UpdateControls();
        UpdateConnectionStatus();
        UpdateStatusLine();
    }

    /// <summary>Repaints every part of the window that depends on account state.</summary>
    internal void RefreshUi()
    {
        if (!_uiRefreshTimer.IsEnabled)
            _uiRefreshTimer.Start();
    }

    // ---- language ---------------------------------------------------------

    private void English_Click(object? sender, RoutedEventArgs e) => ApplyLanguage(false);

    private void Persian_Click(object? sender, RoutedEventArgs e) => ApplyLanguage(true);

    internal void ApplyLanguage(bool persian)
    {
        _isPersian = persian;
        Localizer.Instance.SetLanguage(persian);
        AppLog.SaveLanguage(persian);
        FlowDirection = persian ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        EnglishButton.Classes.Set("active", !persian);
        PersianButton.Classes.Set("active", persian);
        var arrow = persian ? "←" : "→";
        TelegramArrow.Text = arrow;
        YouTubeArrow.Text = arrow;
        _statusMessage = string.Empty;
        RefreshUi();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var account in _accounts)
            account.RefreshLocalizedText();
        UpdateLogLevelButton();
        ApplyConsoleVisibility();
        RefreshUi();
    }

    // ---- files ------------------------------------------------------------

    private async void BuildCapture_Click(object? sender, RoutedEventArgs e)
    {
        if (_buildCaptureRunning)
            return;
        _buildCaptureRunning = true;
        try
        {
            await BuildCaptureCoreAsync();
        }
        catch (Exception ex)
        {
            AddLog(Localize($"Capture extraction error: {ex.Message}", $"خطای استخراج: {ex.Message}"), "error");
        }
        finally
        {
            _buildCaptureRunning = false;
        }
    }

    private async Task BuildCaptureCoreAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localize("Select network capture", "انتخاب فایل ضبط شبکه"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Wireshark capture")
                {
                    Patterns = ["*.pcapng", "*.pcap"]
                }
            ]
        });
        if (files.Count == 0)
            return;
        var capturePath = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(capturePath))
            return;

        var outputPath = Path.ChangeExtension(capturePath, ".json");
        if (_accounts.Any(account =>
                string.Equals(account.CapturePath, outputPath, StringComparison.OrdinalIgnoreCase) &&
                (account.IsConnected || account.IsConnecting)))
        {
            AddLog(Localize("Disconnect this account before replacing its JSON file.",
                "پیش از جایگزینی JSON، اتصال این اکانت را قطع کن."), "warn");
            return;
        }

        if (File.Exists(outputPath))
        {
            var confirmed = await Dialogs.ConfirmAsync(this,
                Localize("Overwrite account JSON", "جایگزینی فایل JSON"),
                Localize($"The output file already exists and will be overwritten:\n{outputPath}\n\nContinue?",
                    $"فایل خروجی از قبل وجود دارد و جایگزین می‌شود:\n{outputPath}\n\nادامه می‌دهی؟"),
                Localizer.Instance["DialogOverwrite"], Localizer.Instance["DialogCancel"]);
            if (!confirmed)
                return;
        }

        try
        {
            AddLog(Localize("Decoding network capture; token values will not be printed.",
                "در حال decode ضبط شبکه؛ مقدار توکن چاپ نخواهد شد."));

            var builtPath = await Task.Run(() => CaptureExtractor.ExtractToJson(
                capturePath, outputPath, line => Dispatcher.UIThread.Post(() => AddLog(line))));
            AddAccountFile(builtPath, randomizeDeviceId: true);
            AddLog(Localize($"Created account JSON: {builtPath}", $"فایل JSON اکانت ساخته شد: {builtPath}"), "success");
        }
        catch (Exception ex)
        {
            AddLog(Localize($"Capture extraction error: {ex.Message}", $"خطای استخراج: {ex.Message}"), "error");
        }
        finally
        {
        }
    }

    private void DirectLogin_Click(object? sender, RoutedEventArgs e) => OpenDirectLogin(null);

    private async void OpenDirectLogin(AccountSession? account)
    {
        var context = DirectLogin.CreateContext(account?.CapturePath ?? string.Empty);
        var window = new GpcDirectLoginWindow(context,
            (message, level) => AddLog(message, level));
        await window.ShowDialog(this);
        if (window.Result is null)
            return;

        if (account is null)
        {
            try
            {
                AddAccountFile(window.Result.CapturePath, persist: true, randomizeDeviceId: false);
                account = _accounts.FirstOrDefault(candidate =>
                    string.Equals(candidate.CapturePath, window.Result.CapturePath, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                AddLog(Localize($"Direct login succeeded, but the account could not be added: {ex.Message}",
                    $"ورود مستقیم موفق بود، اما اکانت اضافه نشد: {ex.Message}"), "error");
                return;
            }
        }

        SetStatus(Localize($"Direct login completed for {account?.Name ?? Path.GetFileNameWithoutExtension(window.Result.CapturePath)}.",
            $"ورود مستقیم برای {account?.Name ?? Path.GetFileNameWithoutExtension(window.Result.CapturePath)} تکمیل شد."), "success");
    }

    private async void ImportAccount_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await ImportAccountCoreAsync();
        }
        catch (Exception ex)
        {
            AddLog(Localize($"Could not open the file picker: {ex.Message}",
                $"باز کردن انتخاب‌کننده فایل ناموفق بود: {ex.Message}"), "error");
        }
    }

    private async Task ImportAccountCoreAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localize("Add account JSON files", "افزودن فایل‌های JSON اکانت"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Account JSON")
                {
                    Patterns = ["*.json"]
                }
            ]
        });

        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (string.IsNullOrEmpty(path))
                continue;
            try
            {
                AddAccountFile(path, randomizeDeviceId: true);
            }
            catch (Exception ex)
            {
                AddLog(Localize($"Could not add {Path.GetFileName(path)}: {ex.Message}",
                    $"افزودن {Path.GetFileName(path)} ناموفق بود: {ex.Message}"), "error");
            }
        }
    }

    internal void AddAccountFile(string path, bool persist = true, bool randomizeDeviceId = false)
    {
        path = Path.GetFullPath(path);
        AccountStore.Validate(path);

        var existing = _accounts.FirstOrDefault(account =>
            string.Equals(account.CapturePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return;

        if (randomizeDeviceId)
        {
            var assignedIds = AccountStore.CollectAssignedDeviceIds(_accounts);
            AccountStore.AssignRandomDeviceId(path, assignedIds);
            AddLog(Localize($"Assigned a unique random GameServer Device ID to {Path.GetFileName(path)}.",
                $"یک GameServer Device ID تصادفی و یکتا به {Path.GetFileName(path)} اختصاص داده شد."));
        }

        var account = new AccountSession(path)
        {
            IsSelected = true
        };
        if (_planStore.LoadInto(AutoFarmPlanStore.KeyFor(path), account.AutoFarm))
        {
            account.AutoFarm.Enabled = false;
            account.FarmPlanSaved = account.FarmHasCompleteSlot;
            account.RefreshFarmChip();
            AddLog(Localize(
                    $"Restored the saved Auto Farm army list for {account.DisplayName}.",
                    $"لیست ارتش ذخیرهٔ فارم خودکار برای {account.DisplayName} بازیابی شد."),
                "info");
        }

        account.PropertyChanged += AccountSelectionChanged;
        _accounts.Add(account);
        if (persist)
        {
            try
            {
                PersistAccounts();
            }
            catch
            {
                // The caller reports "could not add": the card must not stay
                // in the list (unsaved, lost on restart) next to that error.
                _accounts.Remove(account);
                throw;
            }
        }

        RefreshUi();
        AddLog(Localize($"Added account {account.DisplayName}. Credentials remain private.",
            $"اکانت {account.DisplayName} اضافه شد؛ اطلاعات ورود محرمانه باقی می‌ماند."), "success");
    }

    private void LoadAccounts()
    {
        foreach (var path in _store.Load())
        {
            if (!File.Exists(path))
            {
                AddLog(Localize($"Saved account file is missing: {path}",
                    $"فایل اکانت ذخیره‌شده پیدا نشد: {path}"), "warn");
                continue;
            }

            try
            {
                AddAccountFile(path, persist: false);
            }
            catch (Exception ex)
            {
                AddLog(Localize($"Could not load {Path.GetFileName(path)}: {ex.Message}",
                    $"بارگذاری {Path.GetFileName(path)} ناموفق بود: {ex.Message}"), "warn");
            }
        }
    }

    private void PersistAccounts() => _store.Save(_accounts);

    // ---- status ------------------------------------------------------------

    private void UpdateConnectionStatus()
    {
        var total = _accounts.Count;
        var connected = _accounts.Count(account => account.IsConnected);
        var busy = _bulkConnectRunning || _disconnectAllRunning || _guildActionRunning
                   || _accounts.Any(account => account.IsConnecting);

        DotState state;
        string label;
        if (total > 0 && connected == total)
        {
            state = DotState.Online;
            label = _isPersian ? "همه متصل" : "All connected";
        }
        else if (connected > 0)
        {
            state = DotState.Online;
            label = _isPersian ? $"{connected}/{total} متصل" : $"{connected}/{total} connected";
        }
        else if (busy)
        {
            state = DotState.Busy;
            label = _isPersian ? "در حال انجام..." : "Working...";
        }
        else
        {
            state = DotState.Offline;
            label = _isPersian ? "قطع" : "Disconnected";
        }

        // Only rebuild the dot brush/glow when the state actually changes; the
        // console burst during login can call this hundreds of times.
        if (state != _dotState)
        {
            _dotState = state;
            var color = state switch
            {
                DotState.Online => Color.FromRgb(0x2B, 0xE3, 0x8B),
                DotState.Busy => Color.FromRgb(0xE8, 0xB8, 0x4B),
                _ => Color.FromRgb(0x3E, 0x4B, 0x45)
            };
            ConnectionDot.Background = new SolidColorBrush(color);
            ConnectionDot.BoxShadow = state == DotState.Offline
                ? default
                : new BoxShadows(BoxShadow.Parse($"0 0 14 0 {color}"));
        }

        ConnectionLabel.Text = label;
    }

    /// <summary>
    /// Working set of the client process. The shared backend runs inside this
    /// process, so the header shows what the whole program actually costs.
    /// </summary>
    private void UpdateMemoryUsage()
    {
        var clientBytes = TryWorkingSet(_selfProcess);
        MemoryValue.Text = FormatMemory(clientBytes);
        ToolTip.SetTip(MemoryValue, Localize(
            $"Client {FormatMemory(clientBytes)} (shared backend included)",
            $"کلاینت {FormatMemory(clientBytes)} (بک‌اند مشترک شامل می‌شود)"));
    }

    private static long TryWorkingSet(Process process)
    {
        try
        {
            process.Refresh();
            return process.WorkingSet64;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static string FormatMemory(long bytes)
    {
        if (bytes <= 0)
            return "—";
        var megabytes = bytes / 1024.0 / 1024.0;
        return megabytes >= 1024
            ? FormattableString.Invariant($"{megabytes / 1024.0:0.0} GB")
            : FormattableString.Invariant($"{megabytes:0} MB");
    }

    private void UpdateControls()
    {
        var busy = _bulkConnectRunning || _guildActionRunning || _disconnectAllRunning
                   || _accounts.Any(account => account.IsConnecting);
        var actionAccounts = GetSelectedOrAllAccounts();
        var connectedAccounts = actionAccounts.Where(account => account.IsConnected).ToArray();
        var connectingCount = actionAccounts.Count(account => account.IsConnecting);

        ConnectButton.Content = Localizer.Instance[
            _bulkConnectRunning ? "ConnectAllBusy" : "ConnectAll"];
        ConnectButton.IsEnabled = actionAccounts.Count > 0
                                  && !busy
                                  && actionAccounts.Any(account => !account.IsConnected);

        DisconnectAll.Content = Localizer.Instance[
            _disconnectAllRunning ? "DisconnectAllBusy" : "DisconnectAll"];
        DisconnectAll.IsEnabled = connectedAccounts.Length > 0 && !busy;

        LeaveAlliance.IsEnabled = connectedAccounts.Length > 0 && !busy;
        JoinAlliance.IsEnabled = connectedAccounts.Length > 0
                                        && !busy
                                        && !string.IsNullOrWhiteSpace(AllianceNameTextBox.Text);
        var selectedAccounts = GetSelectedAccounts();
        SelectionMenuItem.IsEnabled = selectedAccounts.Count > 0;
        var hasConnectedSelectedAccount = selectedAccounts
            .Any(account => account.IsConnected);
        JoinSelectedMenuItem.IsEnabled = hasConnectedSelectedAccount && !busy;
        LeaveSelectedMenuItem.IsEnabled = hasConnectedSelectedAccount && !busy;
        AllianceNameTextBox.IsEnabled = !busy;

        var hasConnectingAccounts = _bulkConnectRunning || _disconnectAllRunning
                                    || _accounts.Any(account => account.IsConnecting);
        var targets = GetSelectedOrAllAccounts();
        CustomServerHostTextBox.IsEnabled = !hasConnectingAccounts;
        var hasValidCustomServer = TryNormalizeServerHost(CustomServerHostTextBox.Text ?? string.Empty, out _);
        CustomServerButton.IsEnabled = !hasConnectingAccounts
                                       && targets.Count > 0
                                       && hasValidCustomServer;
        DisableCustomServerButton.IsEnabled = !hasConnectingAccounts && targets.Count > 0;
        CustomServerButton.Content = Localizer.Instance["UseCustomServer"];
        DisableCustomServerButton.Content = Localizer.Instance["DisableCustomServer"];

        var total = _accounts.Count;
        var selectedCount = _accounts.Count(account => account.IsSelected);
        var scopedCount = actionAccounts.Count;

        ConnectionSummary.Text = scopedCount == 0
            ? Localize("No accounts in scope", "اکانتی در محدوده نیست")
            : selectedCount > 0
                ? Localize($"{selectedCount} selected · {connectedAccounts.Length} online",
                    $"{selectedCount} انتخاب‌شده · {connectedAccounts.Length} متصل")
                : Localize($"{scopedCount} in scope · {connectedAccounts.Length} online",
                    $"{scopedCount} در محدوده · {connectedAccounts.Length} متصل");

        if (total == 0)
        {
            AccountsSummary.Text = string.Empty;
        }
        else
        {
            var summary = Localizer.Instance.Format("AccountsSummary", total, connectedAccounts.Length,
                connectingCount, total - connectedAccounts.Length - connectingCount);
            AccountsSummary.Text = selectedCount > 0
                ? summary + Localize($" · {selectedCount} selected", $" · {selectedCount} انتخاب‌شده")
                : summary + Localize(" · 0 selected", " · 0 انتخاب‌شده");
        }
    }

    private void UpdateStatusLine()
    {
        if (!string.IsNullOrEmpty(_statusMessage))
        {
            StatusLine.Text = _statusMessage;
            StatusDot.Background = _statusLevel switch
            {
                "error" => FindBrush("DangerTextBrush"),
                "warn" => FindBrush("WarnBrush"),
                "success" => FindBrush("AccentBrush"),
                _ => FindBrush("MutedBrush")
            };
            return;
        }

        StatusDot.Background = FindBrush("MutedBrush");
        if (_accounts.Count == 0)
        {
            StatusLine.Text = Localize("Add account JSON files to get started.",
                "برای شروع، فایل JSON اکانت‌ها را اضافه کن.");
            return;
        }

        var connected = _accounts.Count(account => account.IsConnected);
        StatusLine.Text = connected == 0
            ? Localize("Ready. Connect the accounts when you want to start.",
                "آماده. برای شروع اکانت‌ها را وصل کن.")
            : Localize($"{connected} of {_accounts.Count} accounts are online.",
                $"{connected} اکانت از {_accounts.Count} اکانت متصل است.");
    }

    /// <summary>Shows a message in the status line of the control panel.</summary>
    private void SetStatus(string message, string level = "info")
    {
        _statusMessage = message;
        _statusLevel = level;
        UpdateStatusLine();
    }

    private static IBrush FindBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : Brushes.Transparent;

    private static bool TryNormalizeServerHost(string value, out string host)
    {
        host = string.Empty;
        try
        {
            host = BackendService.NormalizeCustomServerHost(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void CustomServerHost_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var text = CustomServerHostTextBox.Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            CustomServerHostTextBox.BorderBrush = FindBrush("LineStrongBrush");
            ToolTip.SetTip(CustomServerHostTextBox, Localizer.Instance["CustomServerTip"]);
        }
        else if (TryNormalizeServerHost(text, out _))
        {
            CustomServerHostTextBox.BorderBrush = FindBrush("AccentBrush");
            ToolTip.SetTip(CustomServerHostTextBox, Localizer.Instance["CustomServerTip"]);
        }
        else
        {
            CustomServerHostTextBox.BorderBrush = FindBrush("DangerLineBrush");
            ToolTip.SetTip(CustomServerHostTextBox,
                Localize("Invalid: use a hostname, IP, or IP:port.",
                    "Non valido: usa un hostname, IP o IP:porta."));
        }

        UpdateControls();
    }

    /// <summary>
    /// Opens the Auto Collect Rewards switch: one checkbox (Alliance Gift
    /// Collect) and Apply. Applying sends the global gift_collect_set
    /// command; the backend persists it and collects rewards on every
    /// connected account every 30 minutes, one account at a time.
    /// </summary>
    private void AutoCollectRewards_Click(object? sender, RoutedEventArgs e)
    {
        if (_autoCollectRewardsWindow is { } open)
        {
            open.Activate();
            return;
        }

        var window = new AutoCollectRewardsWindow(_giftCollectEnabled);
        window.ApplyRequested += OnAutoCollectRewardsApply;
        window.Closed += (_, _) =>
        {
            window.ApplyRequested -= OnAutoCollectRewardsApply;
            if (ReferenceEquals(_autoCollectRewardsWindow, window))
                _autoCollectRewardsWindow = null;
        };
        _autoCollectRewardsWindow = window;
        window.Show(this);
    }

    private void OnAutoCollectRewardsApply(bool enabled)
    {
        _giftCollectEnabled = enabled;
        TrySendToBackend(null, new
        {
            action = "gift_collect_set",
            enabled
        });
    }

    /// <summary>
    /// Opens the Alliance Technology switch: one checkbox (Alliance
    /// Technology Donate) and Apply. Applying sends the global
    /// alliance_tech_set command; the backend persists it and donates all
    /// available donation chances to the marked technology on every
    /// connected account every hour, one account at a time.
    /// </summary>
    private void AllianceTechnology_Click(object? sender, RoutedEventArgs e)
    {
        if (_allianceTechWindow is { } open)
        {
            open.Activate();
            return;
        }

        var window = new AllianceTechnologyWindow(_allianceTechEnabled);
        window.ApplyRequested += OnAllianceTechnologyApply;
        window.Closed += (_, _) =>
        {
            window.ApplyRequested -= OnAllianceTechnologyApply;
            if (ReferenceEquals(_allianceTechWindow, window))
                _allianceTechWindow = null;
        };
        _allianceTechWindow = window;
        window.Show(this);
        foreach (var account in _accounts.Where(account => account.IsConnected))
        {
            TrySendToBackend(account, new
            {
                action = "alliance_tech_status",
                account = account.CapturePath
            });
        }
    }

    private void OnAllianceTechnologyApply(bool enabled)
    {
        _allianceTechEnabled = enabled;
        try
        {
            EnsureBridge();
        }
        catch (Exception ex)
        {
            AddLog(Localize($"Could not start the shared backend: {ex.Message}",
                $"اجرای بک‌اند مشترک ناموفق بود: {ex.Message}"), "error");
            return;
        }

        TrySendToBackend(null, new
        {
            action = "alliance_tech_set",
            enabled
        });
    }

    private void AutoBounty_Click(object? sender, RoutedEventArgs e)
    {
        var targets = GetSelectedOrAllAccounts();
        var enabled = targets.Any(account => !account.BountyAutoEnabled);
        foreach (var account in targets)
        {
            account.BountyAutoEnabled = enabled;
            if (account.IsConnected)
            {
                TrySendToBackend(account, new
                {
                    action = "bounty_auto",
                    account = account.CapturePath,
                    enabled
                });
            }
        }

        if (enabled)
        {
            var message = targets.Count == 0
                ? Localize(
                    "Bounty auto start is on; it will begin when accounts connect. Each match uses 1 troop and 1 hero.",
                    "شروع خودکار بازی Bounty روشن است؛ با اتصال اکانت‌ها آغاز می‌شود. هر بازی با ۱ نیرو و ۱ قهرمان انجام می‌شود.")
                : Localize(
                    $"Bounty auto start enabled for {targets.Count} selected account(s); each match uses 1 troop and 1 hero.",
                    $"شروع خودکار Bounty برای {targets.Count} اکانت انتخاب‌شده فعال شد؛ هر بازی با ۱ نیرو و ۱ قهرمان انجام می‌شود.");
            SetStatus(message, targets.Count == 0 ? "warn" : "success");
            AddLog(message, targets.Count == 0 ? "warn" : "success");
        }
        else
        {
            var message = Localize("Bounty auto start is off. Matches already in progress are left untouched.",
                "شروع خودکار Bounty خاموش شد؛ بازی‌هایی که در جریان هستند دست‌نخورده می‌مانند.");
            SetStatus(message);
            AddLog(message);
        }

        UpdateControls();
    }

    private void AutoRefinery_Click(object? sender, RoutedEventArgs e)
    {
        var targets = GetSelectedOrAllAccounts();
        var enabled = targets.Any(account => !account.RefineryAutoEnabled);
        foreach (var account in targets)
            account.RefineryAutoEnabled = enabled;

        if (enabled)
        {
            // One switch for the fleet: every connected account whose card
            // shows the green Refinery chip (the building stands in its
            // city) starts; red-chip accounts are left completely alone.
            // Accounts that connect or report their building later are
            // picked up by StartRefineryAutomation from the
            // refinery_building event while the toggle stays on.
            var eligibleTargets = GetSelectedOrAllAccounts().Where(account => account.IsConnected && account.HasRefinery).ToArray();
            var sent = eligibleTargets.Count(StartRefineryAutomation);

            var message = sent == 0
                ? Localize(
                    "Auto Refinery is on; no connected account has a Refinery building yet — eligible accounts start automatically when they connect.",
                    "Refinery خودکار روشن است؛ هنوز هیچ اکانت متصلی ساختمان Refinery ندارد — اکانت‌های واجد شرایط پس از اتصال خودکار شروع می‌شوند.")
                : Localize(
                    $"Auto Refinery enabled for {sent} connected account(s) with a Refinery building.",
                    $"Refinery خودکار برای {sent} اکانت متصل دارای ساختمان Refinery فعال شد.");
            SetStatus(message, sent == 0 ? "warn" : "success");
            AddLog(message, sent == 0 ? "warn" : "success");
        }
        else
        {
            var runningTargets = GetSelectedOrAllAccounts().Where(account => account.IsConnected && account.RefineryEnabled).ToArray();
            foreach (var account in runningTargets)
            {
                TrySendToBackend(account, new
                {
                    action = "refinery_stop",
                    account = account.CapturePath
                });
            }

            var message = Localize("Auto Refinery is off; running Refinery automations were stopped.",
                "Refinery خودکار خاموش شد؛ اتوماسیون‌های در حال اجرا متوقف شدند.");
            SetStatus(message);
            AddLog(message);
        }

        UpdateControls();
    }

    /// <summary>Starts this account's saved army list when the toolbar toggle is on and the card chip is green.</summary>
    private bool StartAutoFarmFor(AccountSession account)
    {
        if (!_autoFarmEnabled || !account.IsConnected || !account.FarmReady || account.FarmRunning)
            return false;

        account.AutoFarm.Enabled = true;
        SendAutoFarmPlan(account);
        return true;
    }

    private void StartAutoFarm_Click(object? sender, RoutedEventArgs e)
    {
        _autoFarmEnabled = !_autoFarmEnabled;

        if (_autoFarmEnabled)
        {
            var ready = _accounts.Where(account => account.IsConnected && account.FarmReady).ToArray();
            var sent = ready.Count(StartAutoFarmFor);

            var message = sent == 0
                ? Localize(
                    "Start AutoFarm is on; no connected account has a saved army list yet — ready accounts start automatically when they connect.",
                    "شروع فارم خودکار روشن است؛ هنوز هیچ اکانت متصلی لیست ارتش ذخیره‌شده ندارد — اکانت‌های آماده پس از اتصال خودکار شروع می‌شوند.")
                : Localize(
                    $"Auto Farm started on {sent} connected account(s) with a saved army list.",
                    $"فارم خودکار روی {sent} اکانت متصل با لیست ارتش ذخیره‌شده شروع شد.");
            SetStatus(message, sent == 0 ? "warn" : "success");
            AddLog(message, sent == 0 ? "warn" : "success");
        }
        else
        {
            var targets = _accounts.Where(account => account.IsConnected && account.FarmRunning).ToArray();
            foreach (var account in targets)
            {
                account.AutoFarm.Enabled = false;
                SendAutoFarmPlan(account);
            }

            var message = Localize("Auto Farm is off; running farms were stopped.",
                "فارم خودکار خاموش شد؛ فارم‌های در حال اجرا متوقف شدند.");
            SetStatus(message);
            AddLog(message);
        }

        UpdateControls();
    }

    private void CustomServer_Click(object? sender, RoutedEventArgs e)
    {
        if (!TryNormalizeServerHost(CustomServerHostTextBox.Text ?? string.Empty, out var host))
        {
            SetStatus(Localize("Enter a valid hostname or IP with a port (for example 192.168.1.10:443).",
                "یک میزبان یا IP معتبر همراه با پورت وارد کن (مثلاً 192.168.1.10:443)."), "warn");
            CustomServerHostTextBox.Focus();
            return;
        }

        var targets = GetSelectedOrAllAccounts();
        foreach (var account in targets)
        {
            account.CustomServerHost = host;
            account.UseCustomServer = true;
            account.PersistCustomServer();
        }

        SetStatus(Localize($"Custom server enabled for {targets.Count} selected account(s): {host}",
            $"سرور سفارشی برای {targets.Count} اکانت انتخاب‌شده فعال شد: {host}"), "success");
        UpdateControls();
    }

    private void DisableCustomServer_Click(object? sender, RoutedEventArgs e)
    {
        var targets = GetSelectedAccounts();
        foreach (var account in targets)
        {
            account.UseCustomServer = false;
            account.PersistCustomServer();
        }

        SetStatus(Localize($"Custom server disabled for {targets.Count} selected account(s).",
            $"سرور سفارشی برای {targets.Count} اکانت انتخاب‌شده غیرفعال شد."));
        UpdateControls();
    }

    private void SelectAllAccountsMenu_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var account in _accounts)
            account.IsSelected = true;
        UpdateControls();
        UpdateConnectionStatus();
    }

    private void DeselectAllAccountsMenu_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var account in _accounts)
            account.IsSelected = false;
        UpdateControls();
        UpdateConnectionStatus();
    }

    private void InvertAccountSelectionMenu_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var account in _accounts)
            account.IsSelected = !account.IsSelected;
        UpdateControls();
        UpdateConnectionStatus();
    }

    private void DirectLogin_Click(object? sender, RoutedEventArgs e) => OpenDirectLogin(null);

    private async void OpenDirectLogin(AccountSession? account)
    {
        var context = DirectLogin.CreateContext(account?.CapturePath ?? string.Empty);
        var window = new GpcDirectLoginWindow(context,
            (message, level) => AddLog(message, level));
        await window.ShowDialog(this);
        if (window.Result is null)
            return;

        if (account is null)
        {
            try
            {
                AddAccountFile(window.Result.CapturePath, persist: true, randomizeDeviceId: false);
                account = _accounts.FirstOrDefault(candidate =>
                    string.Equals(candidate.CapturePath, window.Result.CapturePath, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                AddLog(Localize($"Direct login succeeded, but the account could not be added: {ex.Message}",
                    $"ورود مستقیم موفق بود، اما اکانت اضافه نشد: {ex.Message}"), "error");
                return;
            }
        }

        if (account is not null)
        {
            account.MarkLoginValid();
            account.PersistLoginStatus();
        }

        RefreshUi();
        AddLog(Localize($"Direct login completed for {account?.Name ?? Path.GetFileNameWithoutExtension(window.Result.CapturePath)}.",
            $"ورود مستقیم برای {account?.Name ?? Path.GetFileNameWithoutExtension(window.Result.CapturePath)} تکمیل شد."), "success");
    }

    private void SetSelectedHelpMode(string mode)
    {
        var targets = GetSelectedAccounts();
        foreach (var account in targets)
        {
            account.AllianceHelpMode = mode;
            if (account.IsConnected)
            {
                TrySendToBackend(account, new
                {
                    action = "alliance_help_mode",
                    account = account.CapturePath,
                    mode
                });
            }
        }

        SetStatus(Localize($"Help speed set to {HelpModeLabel(mode).English} for {targets.Count} selected account(s).",
            $"سرعت کمک برای {targets.Count} اکانت انتخاب‌شده روی {HelpModeLabel(mode).Persian} تنظیم شد."), "success");
    }

    private void HelpHumanSelected_Click(object? sender, RoutedEventArgs e) => SetSelectedHelpMode("human");
    private void HelpFastSelected_Click(object? sender, RoutedEventArgs e) => SetSelectedHelpMode("fast");
    private void HelpInstantSelected_Click(object? sender, RoutedEventArgs e) => SetSelectedHelpMode("instant");
    private void HelpDisabledSelected_Click(object? sender, RoutedEventArgs e) => SetSelectedHelpMode("disabled");

    private void SetSelectedAutoFarm(bool enabled)
    {
        var targets = GetSelectedAccounts();
        foreach (var account in targets)
        {
            account.AutoFarm.Enabled = enabled;
            _planStore.Save(AutoFarmPlanStore.KeyFor(account.CapturePath), account.AutoFarm);
            if (account.IsConnected)
                SendAutoFarmPlan(account);
        }

        SetStatus(Localize($"Auto Farm {(enabled ? "enabled" : "disabled")} for {targets.Count} selected account(s).",
            $"فارم خودکار برای {targets.Count} اکانت انتخاب‌شده {(enabled ? "فعال" : "غیرفعال")} شد."), enabled ? "success" : "info");
    }

    private void SetSelectedAutoRefinery(bool enabled)
    {
        var targets = GetSelectedAccounts();
        foreach (var account in targets)
        {
            account.RefineryAutoEnabled = enabled;
            if (!account.IsConnected)
                continue;

            TrySendToBackend(account, enabled
                ? new
                {
                    action = "refinery_start",
                    account = account.CapturePath,
                    mode = DefaultRefineryMode
                }
                : new
                {
                    action = "refinery_stop",
                    account = account.CapturePath
                });
        }

        SetStatus(Localize($"Auto Refinery {(enabled ? "enabled" : "disabled")} for {targets.Count} selected account(s).",
            $"Refinery خودکار برای {targets.Count} اکانت انتخاب‌شده {(enabled ? "فعال" : "غیرفعال")} شد."),
            enabled ? "success" : "info");
        UpdateControls();
    }

    private void EnableAutoRefineryMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAutoRefinery(true);
    private void DisableAutoRefineryMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAutoRefinery(false);

    private void EnableAutoFarmMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAutoFarm(true);
    private void DisableAutoFarmMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAutoFarm(false);

    private void SetSelectedAutoCollect(bool enabled)
    {
        OnAutoCollectRewardsApply(enabled);
        var count = GetSelectedAccounts().Count;
        SetStatus(Localize($"Auto Collect Rewards {(enabled ? "enabled" : "disabled")} for {count} selected account(s).",
            $"جمع‌آوری خودکار جوایز برای {count} اکانت انتخاب‌شده {(enabled ? "فعال" : "غیرفعال")} شد."), enabled ? "success" : "info");
    }

    private void EnableAutoCollectMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAutoCollect(true);
    private void DisableAutoCollectMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAutoCollect(false);

    private void SetSelectedAllianceTechnology(bool enabled)
    {
        OnAllianceTechnologyApply(enabled);
        var count = GetSelectedAccounts().Count;
        SetStatus(Localize($"Alliance Technology {(enabled ? "enabled" : "disabled")} for {count} selected account(s).",
            $"تکنولوژی اتحاد برای {count} اکانت انتخاب‌شده {(enabled ? "فعال" : "غیرفعال")} شد."), enabled ? "success" : "info");
    }

    private void EnableAllianceTechMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAllianceTechnology(true);
    private void DisableAllianceTechMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAllianceTechnology(false);

    private async void NewAccountMenu_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new NewAccountDialog();
        var result = await dialog.ShowDialog<string>(this);
        switch (result)
        {
            case "build_capture":
                BuildCapture_Click(null, new RoutedEventArgs());
                break;
            case "import":
                ImportAccount_Click(null, new RoutedEventArgs());
                break;
            case "direct_login":
                OpenDirectLogin(null);
                break;
        }
    }

    private async void AssignSelectedMenu_Click(object? sender, RoutedEventArgs e)
    {
        var targets = GetSelectedAccounts();
        if (targets.Count == 0)
        {
            SetStatus(Localize("Select one or more accounts first.", "ابتدا یک یا چند اکانت را انتخاب کن."), "warn");
            return;
        }

        var dialog = InputDialog.Create("Assign Account Group", "Group name", "Group name");
        var groupName = await dialog.ShowDialog<string>(this);
        if (string.IsNullOrWhiteSpace(groupName))
            return;

        foreach (var account in targets)
        {
            account.AccountGroup = groupName.Trim();
            account.PersistAccountGroup();
        }

        RefreshUi();
        SetStatus(Localize($"Assigned {targets.Count} account(s) to group \"{groupName.Trim()}\".",
            $"{targets.Count} اکانت به گروه «{groupName.Trim()}» اختصاص یافت."), "success");
    }

    private void RemoveSelectedGroupMenu_Click(object? sender, RoutedEventArgs e)
    {
        var targets = GetSelectedAccounts();
        if (targets.Count == 0)
        {
            SetStatus(Localize("Select one or more accounts first.", "ابتدا یک یا چند اکانت را انتخاب کن."), "warn");
            return;
        }

        foreach (var account in targets)
        {
            account.AccountGroup = string.Empty;
            account.PersistAccountGroup();
        }

        RefreshUi();
        SetStatus(Localize($"Removed {targets.Count} account(s) from their groups.",
            $"{targets.Count} اکانت از گروه خود حذف شدند."), "success");
    }

    private async void JoinSelectedMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (_guildActionRunning || _bulkConnectRunning || _disconnectAllRunning ||
            _accounts.Any(account => account.IsConnecting))
            return;

        var targets = GetSelectedAccounts().Where(account => account.IsConnected).ToArray();
        if (targets.Length == 0)
        {
            SetStatus(Localize("Select one or more connected accounts first.", "ابتدا یک یا چند اکانت متصل را انتخاب کن."), "warn");
            return;
        }

        var dialog = InputDialog.Create("Join Alliance", "Alliance TAG or name", "_CC or [_CC]Name");
        var guildName = await dialog.ShowDialog<string>(this);
        if (string.IsNullOrWhiteSpace(guildName))
            return;

        await RunGuildActionAsync(targets, "join_by_name", guildName.Trim());
    }

    private void LeaveSelectedMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not null)
            LeaveAlliance_Click(sender, e);
    }

    private async void EnableCustomServerMenu_Click(object? sender, RoutedEventArgs e)
    {
        var targets = GetSelectedAccounts();
        if (targets.Count == 0)
        {
            SetStatus(Localize("Select one or more accounts first.", "ابتدا یک یا چند اکانت را انتخاب کن."), "warn");
            return;
        }

        var dialog = InputDialog.Create("Custom Login Server", "Host and port", "example.com:443");
        dialog.SetValidation(
            value => TryNormalizeServerHost(value, out _),
            _ => Localize("Enter a valid IP or hostname with port, for example 192.168.1.10:443.",
                "یک IP یا hostname معتبر همراه با پورت وارد کن، مثلاً 192.168.1.10:443."));
        var value = await dialog.ShowDialog<string>(this);
        if (!TryNormalizeServerHost(value ?? string.Empty, out var host))
        {
            if (!string.IsNullOrWhiteSpace(value))
                SetStatus(Localize("Enter a valid IP or hostname with port.", "یک IP یا hostname معتبر همراه با پورت وارد کن."), "warn");
            return;
        }

        foreach (var account in targets)
        {
            account.CustomServerHost = host;
            account.UseCustomServer = true;
            account.PersistCustomServer();
        }

        SetStatus(Localize($"Custom server enabled for {targets.Count} selected account(s): {host}",
            $"سرور سفارشی برای {targets.Count} اکانت انتخاب‌شده فعال شد: {host}"), "success");
    }

    private void DisableCustomServerMenu_Click(object? sender, RoutedEventArgs e)
    {
        DisableCustomServer_Click(sender, e);
    }

    private void SetSelectedAutoBounty(bool enabled)
    {
        var targets = GetSelectedAccounts();
        foreach (var account in targets)
        {
            account.BountyAutoEnabled = enabled;
            if (account.IsConnected)
            {
                TrySendToBackend(account, new
                {
                    action = "bounty_auto",
                    account = account.CapturePath,
                    enabled
                });
            }
        }

        SetStatus(Localize($"Auto Start Bounty Game {(enabled ? "enabled" : "disabled")} for {targets.Count} selected account(s).",
            $"شروع خودکار Bounty Game برای {targets.Count} اکانت انتخاب‌شده {(enabled ? "فعال" : "غیرفعال")} شد."),
            enabled ? "success" : "info");
        UpdateControls();
    }

    private void EnableAutoBountyMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAutoBounty(true);
    private void DisableAutoBountyMenu_Click(object? sender, RoutedEventArgs e) => SetSelectedAutoBounty(false);

    // ---- bulk actions ------------------------------------------------------

    private async void Connect_Click(object? sender, RoutedEventArgs e)
    {
        if (_bulkConnectRunning || _guildActionRunning || _disconnectAllRunning)
            return;
        if (_accounts.Count == 0)
        {
            AddLog(Localize("Add at least one account JSON file first.",
                "ابتدا حداقل یک فایل JSON اکانت اضافه کن."), "warn");
            return;
        }

        if (_accounts.Any(account => account.IsConnecting))
            return;
        var pending = GetSelectedAccounts().Where(account => !account.IsConnected).ToArray();
        if (pending.Length == 0)
        {
            AddLog(Localize("All accounts are already connected.",
                "همهٔ اکانت‌ها از قبل متصل هستند."), "info");
            return;
        }

        AccountCards.IsEnabled = false;
        RefreshUi();
        try
        {
            foreach (var account in pending)
            {
                var customServerHost = account.UseCustomServer && !string.IsNullOrWhiteSpace(account.CustomServerHost)
                    ? account.CustomServerHost
                    : null;

                SetStatus(Localize($"Connecting {account.Name} ({_accounts.Count(a => a.IsConnected)}/{pending.Length})…",
                    $"در حال اتصال {account.Name} ({_accounts.Count(a => a.IsConnected)}/{pending.Length})…"));
                await ConnectAccountAsync(account, customServerHost);
            }
        }
        finally
        {
            _bulkConnectRunning = false;
            AccountCards.IsEnabled = true;
            RefreshUi();
        }
    }

    private async void DisconnectAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_bulkConnectRunning || _guildActionRunning || _disconnectAllRunning)
            return;
        var connectedAccounts = GetSelectedAccounts().Where(account => account.IsConnected).ToArray();
        if (connectedAccounts.Length == 0)
        {
            AddLog(Localize("No connected accounts to disconnect.",
                "اکانت متصلی برای قطع اتصال وجود ندارد."), "warn");
            return;
        }

        var confirmed = await Dialogs.ConfirmAsync(this,
            Localize("Disconnect all connected", "قطع اتصال همهٔ متصل‌ها"),
            Localize(
                $"Disconnect all {connectedAccounts.Length} connected account(s), waiting a random 1-5 second delay before each?",
                $"اتصال همهٔ {connectedAccounts.Length} اکانت متصل قطع شود؟ پیش از هر مورد، تأخیر تصادفی ۱ تا ۵ ثانیه اعمال می‌شود."),
            Localizer.Instance["DialogDisconnect"], Localizer.Instance["DialogCancel"]);
        if (!confirmed)
            return;

        _disconnectAllRunning = true;
        AccountCards.IsEnabled = false;
        RefreshUi();
        try
        {
            for (var index = 0; index < connectedAccounts.Length; index++)
            {
                var account = connectedAccounts[index];
                if (!account.IsConnected)
                    continue;
                var delay = RandomHumanDelay();
                SetStatus(Localize(
                    $"Disconnecting {index + 1}/{connectedAccounts.Length} — {account.Name} in {delay.TotalSeconds:0.0}s",
                    $"قطع اتصال {index + 1}/{connectedAccounts.Length} — {account.Name} تا {delay.TotalSeconds:0.0} ثانیه"));
                await Task.Delay(delay);
                DisconnectAccount(account);
                AddLog(Localize($"Disconnected {account.Name}.",
                    $"{account.Name} قطع شد."), "success");
            }
        }
        finally
        {
            _disconnectAllRunning = false;
            AccountCards.IsEnabled = true;
            RefreshUi();
        }
    }

    private void EnableAllianceHelpForConnectedAccounts()
    {
        var disabledAccounts = _accounts
            .Where(account => account.IsConnected && account.AllianceHelpMode == "disabled")
            .ToArray();
        if (disabledAccounts.Length > 0)
        {
            // Still propagate the disabled choice: the backend account object
            // survives disconnects, so a mode picked while offline must reach
            // it on the next connect instead of leaving a stale pacing mode.
            foreach (var account in disabledAccounts)
            {
                TrySendToBackend(account, new
                {
                    action = "alliance_help_mode",
                    account = account.CapturePath,
                    mode = account.AllianceHelpMode
                });
            }

            return;
        }

        // An account does not have to wait for every other account: as soon as
        // it is in the world, its own alliance help can run. The backend keeps
        // the state per account and pauses it while the account is guildless.
        var toEnable = _accounts
            .Where(account => account.IsConnected && !account.AllianceHelpEnabled)
            .ToArray();
        if (toEnable.Length == 0)
            return;

        var enabled = 0;
        var failed = 0;
        foreach (var account in toEnable)
        {
            // A freshly connected account has to inherit the speed picker
            // choice too, so every enable also re-states the current mode.
            var modeSent = TrySendToBackend(account, new
            {
                action = "alliance_help_mode",
                account = account.CapturePath,
                mode = account.AllianceHelpMode
            });
            if (modeSent && TrySendToBackend(account, new
                {
                    action = "alliance_auto_help",
                    account = account.CapturePath,
                    enabled = true
                }))
            {
                enabled++;
            }
            else
            {
                failed++;
            }
        }

        var summary = Localize(
            $"Alliance Auto Help enabled for {enabled} connected account(s).",
            $"کمک خودکار اتحاد برای {enabled} اکانت متصل فعال شد.");
        if (failed > 0)
            summary += Localize($" {failed} account(s) failed.", $" {failed} اکانت ناموفق بود.");
        SetStatus(summary, failed == 0 ? "success" : "warn");
        AddLog(summary, failed == 0 ? "success" : "warn");
    }

    private void HelpMode_Checked(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string mode })
            return;
        SetSelectedHelpMode(mode);
    }

    private static (string English, string Persian) HelpModeLabel(string mode) => mode switch
    {
        "fast" => ("fast (random 100–500 ms delay)", "سریع (تاخیر تصادفی ۱۰۰ تا ۵۰۰ میلی‌ثانیه)"),
        "instant" => ("instant (no delay)", "بدون تاخیر (در لحظه)"),
        "disabled" => ("disabled", "غیرفعال"),
        _ => ("human-like", "شبیه‌ساز انسانی")
    };

    private void AllianceName_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateControls();
    }

    private static TimeSpan RandomHumanDelay() =>
        TimeSpan.FromSeconds(1.0 + Random.Shared.NextDouble() * 4.0);

    private void AssignAccountGroup_Click(object? sender, RoutedEventArgs e)
    {
        var selected = GetSelectedAccounts();
        if (selected.Count == 0)
        {
            AddLog(Localize("Select one or more accounts before assigning a group.",
                "برای اختصاص گروه، یک یا چند اکانت را انتخاب کن."), "warn");
            return;
        }

        var groupName = AccountGroupTextBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(groupName))
        {
            AddLog(Localize("Enter a group name.", "نام گروه را وارد کن."), "warn");
            AccountGroupTextBox.Focus();
            return;
        }

        foreach (var account in selected)
        {
            account.AccountGroup = groupName;
            account.PersistAccountGroup();
        }

        RefreshUi();
        AddLog(Localize($"Assigned {selected.Count} account(s) to group “{groupName}”.",
            $"{selected.Count} اکانت به گروه «{groupName}» اختصاص یافت."), "success");
    }

    private void RemoveAccountGroup_Click(object? sender, RoutedEventArgs e)
    {
        var selected = GetSelectedAccounts();
        if (selected.Count == 0)
        {
            AddLog(Localize("Select one or more accounts before removing a group.",
                "برای حذف از گروه، یک یا چند اکانت را انتخاب کن."), "warn");
            return;
        }

        foreach (var account in selected)
        {
            account.AccountGroup = string.Empty;
            account.PersistAccountGroup();
        }

        RefreshUi();
        AddLog(Localize($"Removed {selected.Count} account(s) from their groups.",
            $"{selected.Count} اکانت از گروه خود حذف شدند."), "success");
    }

    private async void LeaveAlliance_Click(object? sender, RoutedEventArgs e)
    {
        if (_guildActionRunning || _bulkConnectRunning || _disconnectAllRunning ||
            _accounts.Any(account => account.IsConnecting))
        {
            return;
        }

        var connectedAccounts = GetSelectedAccounts().Where(account => account.IsConnected).ToArray();
        if (connectedAccounts.Length == 0)
            return;

        var confirmed = await Dialogs.ConfirmAsync(this,
            Localize("Confirm leave alliance", "تأیید خروج از اتحاد"),
            Localize(
                $"Send a real leave-alliance request to {connectedAccounts.Length} connected account(s), one at a time with a random 1-5 second delay? This cannot be undone.",
                $"برای {connectedAccounts.Length} اکانت متصل، درخواست واقعی خروج از اتحاد ارسال شود؟ عملیات یکی‌یکی و با تأخیر تصادفی ۱ تا ۵ ثانیه انجام می‌شود و قابل بازگشت نیست."),
            Localizer.Instance["DialogLeave"], Localizer.Instance["DialogCancel"]);
        if (!confirmed)
            return;

        await RunGuildActionAsync(connectedAccounts, "leave", null);
    }

    private async void JoinAlliance_Click(object? sender, RoutedEventArgs e)
    {
        if (_guildActionRunning || _bulkConnectRunning || _disconnectAllRunning ||
            _accounts.Any(account => account.IsConnecting))
        {
            return;
        }

        var connectedAccounts = GetSelectedAccounts().Where(account => account.IsConnected).ToArray();
        if (connectedAccounts.Length == 0)
            return;
        var guildName = AllianceNameTextBox.Text?.Trim() ?? string.Empty;
        if (guildName.Length == 0)
        {
            AddLog(Localize("Enter an Alliance TAG, optionally in [TAG]Name format.",
                "TAG اتحاد را وارد کن؛ در صورت تمایل با قالب [TAG]Name."), "warn");
            AllianceNameTextBox.Focus();
            return;
        }

        var confirmed = await Dialogs.ConfirmAsync(this,
            Localize("Confirm join alliance", "تأیید پیوستن به اتحاد"),
            Localize(
                $"Search for Alliance TAG/name “{guildName}” and send a join request to {connectedAccounts.Length} connected account(s), one at a time with a random 1-5 second delay? The server may require approval.",
                $"اتحاد با TAG/نام «{guildName}» جست‌وجو و درخواست پیوستن برای {connectedAccounts.Length} اکانت متصل، یکی‌یکی و با تأخیر تصادفی ۱ تا ۵ ثانیه ارسال شود؟ ممکن است سرور تأیید مدیر اتحاد را لازم بدارد."),
            Localizer.Instance["DialogJoin"], Localizer.Instance["DialogCancel"]);
        if (!confirmed)
            return;

        await RunGuildActionAsync(connectedAccounts, "join_by_name", guildName);
    }

    private async Task RunGuildActionAsync(
        IReadOnlyList<AccountSession> accounts, string action, string? guildName)
    {
        var actionLabel = action == "leave"
            ? Localize("leave", "خروج")
            : Localize("join", "پیوستن");
        _guildActionRunning = true;
        AccountCards.IsEnabled = false;
        RefreshUi();
        var succeeded = 0;
        var failed = 0;
        try
        {
            for (var index = 0; index < accounts.Count; index++)
            {
                var account = accounts[index];
                if (!account.IsConnected)
                {
                    failed++;
                    AddLog(Localize($"{account.Name} disconnected before its alliance action.",
                        $"{account.Name} پیش از عملیات اتحاد قطع شد."), "warn");
                    continue;
                }

                if (_bridge is not { IsRunning: true })
                {
                    failed++;
                    AddLog(Localize($"Could not process {account.Name}: the shared backend is not running.",
                        $"عملیات {account.Name} انجام نشد: بک‌اند مشترک اجرا نیست."), "error");
                    continue;
                }

                var delay = RandomHumanDelay();
                SetStatus(Localize(
                    $"{(action == "leave" ? "Leaving" : "Joining")} alliance in {delay.TotalSeconds:0.0}s: {index + 1}/{accounts.Count} — {account.Name}",
                    $"{(action == "leave" ? "خروج" : "پیوستن")} به اتحاد تا {delay.TotalSeconds:0.0} ثانیه دیگر: {index + 1}/{accounts.Count} — {account.Name}"));
                AddLog(Localize(
                    $"{account.Name}: waiting {delay.TotalSeconds:0.0}s before its alliance {actionLabel} request.",
                    $"{account.Name}: {delay.TotalSeconds:0.0} ثانیه پیش از درخواست {actionLabel} اتحاد صبر می‌کنم."));
                await Task.Delay(delay);

                if (!account.IsConnected)
                {
                    failed++;
                    AddLog(Localize($"{account.Name} disconnected before its alliance action.",
                        $"{account.Name} پیش از عملیات اتحاد قطع شد."), "warn");
                    continue;
                }

                var completion = new TaskCompletionSource<GuildActionResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                account.GuildActionAttempt = completion;
                SetStatus(Localize(
                    $"{(action == "leave" ? "Leaving" : "Joining")} alliance: {index + 1}/{accounts.Count} — {account.Name}",
                    $"عملیات {actionLabel} به اتحاد: {index + 1}/{accounts.Count} — {account.Name}"));
                try
                {
                    var sent = action == "leave"
                        ? TrySendToBackend(account, new { action = "guild_leave", account = account.CapturePath })
                        : TrySendToBackend(account,
                            new { action = "guild_join_by_name", account = account.CapturePath, guild_name = guildName });
                    if (!sent)
                    {
                        failed++;
                        continue;
                    }

                    var result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    if (result.Success)
                    {
                        succeeded++;
                        var message = Localize(
                            $"{account.Name}: alliance {actionLabel}" +
                            (string.IsNullOrWhiteSpace(result.GuildName)
                                ? " confirmed by the game server"
                                : $" with {result.GuildName}") +
                            (result.GuildId is > 0 ? $" (ID {result.GuildId})." : "."),
                            $"{account.Name}: عملیات {actionLabel} اتحاد" +
                            (string.IsNullOrWhiteSpace(result.GuildName)
                                ? " توسط سرور بازی تأیید شد"
                                : $" برای {result.GuildName}") +
                            (result.GuildId is > 0 ? $" (شناسه {result.GuildId})." : "."));
                        AddLog(message, "success");
                    }
                    else
                    {
                        failed++;
                        AddLog(Localize(
                            $"{account.Name}: alliance {actionLabel} failed: {result.Error}",
                            $"{account.Name}: عملیات {actionLabel} اتحاد ناموفق بود: {result.Error}"),
                            "error");
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
                {
                    failed++;
                    AddLog(Localize(
                        $"{account.Name}: alliance {actionLabel} result is unknown: {ex.Message}. Do not retry until you verify its in-game state.",
                        $"{account.Name}: نتیجهٔ عملیات {actionLabel} اتحاد نامشخص است: {ex.Message}. تا بررسی وضعیت داخل بازی، دوباره تلاش نکن."),
                        "error");
                }
                finally
                {
                    account.GuildActionAttempt = null;
                }
            }
        }
        finally
        {
            _guildActionRunning = false;
            AccountCards.IsEnabled = true;
            var summary = Localize(
                $"Alliance {actionLabel} finished: {succeeded} confirmed, {failed} failed or unknown.",
                $"عملیات {actionLabel} اتحاد تمام شد: {succeeded} تأییدشده، {failed} ناموفق یا نامشخص.");
            SetStatus(summary, failed == 0 ? "success" : "warn");
            AddLog(summary, failed == 0 ? "success" : "warn");
            RefreshUi();
        }
    }

    // ---- backend events ----------------------------------------------------

    private void HandleBackendEvent(JsonElement message)
    {
        Dispatcher.UIThread.Post(() =>
        {
          try
          {
            if (_windowClosed || !message.TryGetProperty("type", out var typeValue))
                return;
            var type = typeValue.GetString();
            if (type == "ready")
            {
                AddLog(Localize("Shared backend service ready.",
                    "بک‌اند مشترک آماده است."));
                return;
            }

            if (type == "pong")
                return;

            var accountId = GetString(message, "account");
            var account = string.IsNullOrEmpty(accountId)
                ? null
                : _accounts.FirstOrDefault(candidate =>
                    string.Equals(candidate.CapturePath, accountId, StringComparison.OrdinalIgnoreCase));

            if (account is null)
            {
                // A global backend message that is not tied to one account.
                if (type == "gift_collect_state")
                {
                    _giftCollectEnabled =
                        message.TryGetProperty("enabled", out var giftCollectEnabled) &&
                        giftCollectEnabled.ValueKind == JsonValueKind.True;
                    var giftCollectState = GetString(message, "state") ?? string.Empty;
                    if (giftCollectState == "off")
                        AddLog(Localizer.Instance["AutoCollectRewardsOff"]);
                    else if (giftCollectState == "waiting")
                        AddLog(Localizer.Instance["AutoCollectRewardsOn"], "success");
                    else if (giftCollectState == "completed")
                    {
                        AddLog(Localizer.Instance.Format("GiftCollectPassDone",
                            GetNumber(message, "collected_accounts"),
                            GetNumber(message, "skipped_accounts"),
                            GetNumber(message, "failed_accounts")));
                    }
                    return;
                }
                if (type == "alliance_tech_state")
                {
                    _allianceTechEnabled =
                        message.TryGetProperty("enabled", out var allianceTechEnabled) &&
                        allianceTechEnabled.ValueKind == JsonValueKind.True;
                    var allianceTechState = GetString(message, "state") ?? string.Empty;
                    if (allianceTechState == "off")
                        AddLog(Localizer.Instance["AllianceTechnologyOff"]);
                    else if (allianceTechState == "waiting")
                        AddLog(Localizer.Instance["AllianceTechnologyOn"], "success");
                    else if (allianceTechState == "completed")
                    {
                        AddLog(Localizer.Instance.Format("AllianceTechPassDone",
                            GetNumber(message, "donated_accounts"),
                            GetNumber(message, "total_donated"),
                            GetNumber(message, "skipped_accounts"),
                            GetNumber(message, "failed_accounts")));
                    }
                    return;
                }
                if (type == "error")
                    AddLog(GetString(message, "message") ?? "Backend error", "error");
                else if (type == "log")
                    AddLog(GetString(message, "message") ?? "", GetString(message, "level") ?? "info");
                return;
            }

            var prefix = $"{account.Name}: ";
            switch (type)
            {
                case "connection":
                    account.IsConnected = message.TryGetProperty("connected", out var connected) &&
                                         connected.ValueKind == JsonValueKind.True;
                    account.IsConnecting = false;
                    account.ConnectionAttempt?.TrySetResult(account.IsConnected);
                    if (!account.IsConnected)
                    {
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
                        account.ClearFarmSlotStatuses();
                        if (IsTransportWindowOf(account))
                            _transportWindow!.ApplySnapshotMissing();
                        account.BountyMode = "off";
                        account.SetAutoSpin(false, "off");
                    }
                    if (account.IsConnected &&
                        message.TryGetProperty("guild_known", out var guildKnown) &&
                        guildKnown.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        account.GuildKnown = guildKnown.GetBoolean();
                        account.InGuild = message.TryGetProperty("in_guild", out var inGuild) &&
                                          inGuild.ValueKind == JsonValueKind.True;
                        account.GuildName = GetString(message, "guild_name") ?? string.Empty;
                        account.PersistGuildState();
                        RefreshUi();
                    }

                    if (message.TryGetProperty("player_id", out var player) &&
                        player.ValueKind == JsonValueKind.Number && player.TryGetInt64(out var playerIdValue))
                    {
                        AddLog(prefix + Localize($"Login accepted. Player ID: {playerIdValue}",
                            $"ورود پذیرفته شد. Player ID: {playerIdValue}"), "success");
                    }

                    if (GetString(message, "message") is { Length: > 0 } statusMessage)
                        AddLog(prefix + statusMessage, account.IsConnected ? "info" : "warn");
                    if (account.IsConnected)
                    {
                        // Start AutoFarm toggle on: a ready account farms
                        // with its saved list as soon as it connects.
                        if (_autoFarmEnabled && account.FarmReady)
                            account.AutoFarm.Enabled = true;
                        SendAutoFarmPlan(account);
                        if (account.RefineryAutoEnabled)
                        {
                            TrySendToBackend(account, new
                            {
                                action = "refinery_start",
                                account = account.CapturePath,
                                mode = DefaultRefineryMode
                            });
                        }
                        else
                        {
                            TrySendToBackend(account, new
                            {
                                action = "refinery_stop",
                                account = account.CapturePath
                            });
                        }
                    }
                    break;
                case "farm_status":
                    var farmStatus = GetString(message, "status") ?? string.Empty;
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
                    var statusDetail = GetString(message, "detail") ?? string.Empty;
                    var errorKind = GetString(message, "error_kind");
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
                    // The calm panel: with the farm running and Developer Mode
                    // off, the slot lines freeze at "Gathering" — the machinery
                    // stays out of sight. The console log carries everything.
                    var calmMode = account.AutoFarm.Enabled && !account.AutoFarm.DeveloperMode;
                    if (farmStatus == "started")
                        account.FarmRunning = true;
                    if (farmStatus == "stopped")
                        account.FarmRunning = false;
                    // "started" is a fresh worker run; drop any stale per-slot lines from a previous session.
                    if (farmStatus is "stopped" or "started")
                        account.ClearFarmSlotStatuses();
                    if (farmStatus is "started" && calmMode)
                        MarkSlotsGathering(account);
                    else if (!calmMode && slotNumber > 0 && farmMessage.Length > 0)
                        account.SetFarmSlotStatus(slotNumber - 1, farmMessage,
                            farmStatus switch
                            {
                                "sent" or "active" or "home" => "success",
                                "error" or "blocked" or "lost" => "warn",
                                _ => "info"
                            });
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
                            _autoFarmWindow is { } farmWindow &&
                            ReferenceEquals(farmWindow.Account, account))
                            farmWindow.ShowFarmStatus(farmMessage, statusLevel);
                    }
                    break;
                case "farm_state":
                {
                    var states = new List<FarmSlotState>();
                    if (message.TryGetProperty("slots", out var farmStateSlots) &&
                        farmStateSlots.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var slot in farmStateSlots.EnumerateArray())
                        {
                            DateTimeOffset? since = GetString(slot, "since") is { Length: > 0 } parsed &&
                                                    DateTimeOffset.TryParse(parsed, CultureInfo.InvariantCulture,
                                                        DateTimeStyles.RoundtripKind, out var moment)
                                ? moment
                                : null;
                            states.Add(new FarmSlotState
                            {
                                State = GetString(slot, "state") ?? "off",
                                Resource = (uint)GetNumber(slot, "resource"),
                                Level = (uint)GetNumber(slot, "level"),
                                Hero1 = GetNumber(slot, "hero1"),
                                Hero2 = GetNumber(slot, "hero2"),
                                VehicleId = (uint)GetNumber(slot, "vehicle_id"),
                                TroopId = (uint)GetNumber(slot, "troop_id"),
                                TroopCount = GetNumber(slot, "troop_count"),
                                TargetPercent = (int)GetNumber(slot, "target_percent"),
                                X = slot.TryGetProperty("x", out var stateX) && stateX.ValueKind == JsonValueKind.Number
                                    ? stateX.GetInt64()
                                    : null,
                                Y = slot.TryGetProperty("y", out var stateY) && stateY.ValueKind == JsonValueKind.Number
                                    ? stateY.GetInt64()
                                    : null,
                                Since = since,
                                Detail = GetString(slot, "detail")
                            });
                        }
                    }

                    var farmEnabled = message.TryGetProperty("enabled", out var farmStateEnabled) &&
                                      farmStateEnabled.ValueKind == JsonValueKind.True;
                    account.ApplyFarmState(farmEnabled, states);
                    account.FarmRunning = farmEnabled;
                    if (_autoFarmWindow is { } stateWindow &&
                        ReferenceEquals(stateWindow.Account, account))
                        stateWindow.RefreshSlotStates();
                    break;
                }
                case "alliance_help_state":
                    account.AllianceHelpEnabled = message.TryGetProperty("enabled", out var helpEnabled) &&
                                                  helpEnabled.ValueKind == JsonValueKind.True;
                    account.AllianceHelpState = GetString(message, "state") ?? "off";
                    account.AllianceHelpPendingCount = message.TryGetProperty("pending_count", out var pendingCount) &&
                                                       pendingCount.ValueKind == JsonValueKind.Number &&
                                                       pendingCount.TryGetInt32(out var pendingCountValue)
                        ? pendingCountValue : 0;
                    account.AllianceHelpErrorCode = message.TryGetProperty("error_code", out var errorCode) &&
                                                    errorCode.ValueKind == JsonValueKind.Number &&
                                                    errorCode.TryGetInt32(out var errorCodeValue)
                        ? errorCodeValue : 0;
                    if (message.TryGetProperty("total_helps", out var totalHelps) &&
                        totalHelps.ValueKind == JsonValueKind.Number && totalHelps.TryGetUInt64(out var helped))
                    {
                        account.SetHelpCount(helped);
                    }

                    LogAllianceHelpState(account, message, prefix);
                    break;
                case "player_base":
                    if (message.TryGetProperty("known", out var baseKnown) &&
                        baseKnown.ValueKind == JsonValueKind.True)
                    {
                        account.SetPlayerBase(
                            GetString(message, "name"),
                            GetNumber(message, "level"),
                            GetNumber(message, "might"),
                            GetNumber(message, "food"),
                            GetNumber(message, "wood"),
                            GetNumber(message, "steel"),
                            GetNumber(message, "oil"));
                    }
                    else
                    {
                        account.ResetPlayerBase();
                    }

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
                case "bounty_state":
                {
                    var bountyState = GetString(message, "state") ?? "off";
                    var bountyEnabled = message.TryGetProperty("enabled", out var bountyEnabledValue) &&
                                        bountyEnabledValue.ValueKind == JsonValueKind.True;
                    account.BountyMode = bountyState == "unavailable"
                        ? "unavailable"
                        : bountyEnabled ? "on" : "off";
                    if (bountyState == "unavailable")
                    {
                        AddLog(prefix + Localize(
                            "Bounty OFF for this account (error 14000); it is not retried, the other accounts continue.",
                            "Bounty برای این اکانت خاموش شد (خطای 14000)؛ دوباره تلاش نمی‌شود و بقیهٔ اکانت‌ها ادامه می‌دهند."),
                            "error");
                    }

                    break;
                }
                case "bounty_spin":
                {
                    var spinState = GetString(message, "state") ?? "off";
                    var spinEnabled = message.TryGetProperty("enabled", out var spinEnabledValue) &&
                                      spinEnabledValue.ValueKind == JsonValueKind.True;
                    account.SetAutoSpin(spinEnabled, spinState);
                    if (spinState == "insufficient")
                    {
                        AddLog(prefix + Localize(
                            "Bounty wheel stopped: not enough Bounty Tickets for one spin (100).",
                            "گردونه متوقف شد: Bounty Ticket کافی برای یک دور (۱۰۰) نیست."), "error");
                    }
                    else if (spinState == "error")
                    {
                        var code = GetNumber(message, "error_code");
                        AddLog(prefix + Localize(
                            $"Bounty wheel stopped after the game server error {code}.",
                            $"گردونه پس از خطای {code} سرور بازی متوقف شد."), "error");
                    }

                    break;
                }
                case "bounty_turntable":
                    // Only a routing detail of the wheel; nothing to draw.
                    return;
                case "bounty_tickets":
                    if (message.TryGetProperty("known", out var ticketsKnown) && ticketsKnown.ValueKind == JsonValueKind.True &&
                        message.TryGetProperty("tickets", out var ticketValue) &&
                        ticketValue.TryGetUInt64(out var tickets))
                    {
                        var lastReward = message.TryGetProperty("last_reward", out var rewardValue) &&
                                         rewardValue.TryGetUInt64(out var reward)
                            ? reward
                            : 0UL;
                        account.SetBountyTickets(tickets, lastReward);
                    }
                    else
                    {
                        account.ResetBountyTickets();
                    }

                    break;
                case "guild_state":
                    account.GuildKnown = !message.TryGetProperty("known", out var known) ||
                                         known.ValueKind != JsonValueKind.False;
                    account.InGuild = message.TryGetProperty("in_guild", out var guildIn) &&
                                      guildIn.ValueKind == JsonValueKind.True;
                    account.GuildName = GetString(message, "guild_name") ?? string.Empty;
                    account.PersistGuildState();
                    RefreshUi();
                    break;
                case "guild_action_result":
                {
                    ulong? actionGuildId = null;
                    if (message.TryGetProperty("guild_id", out var guildIdValue) &&
                        guildIdValue.ValueKind == JsonValueKind.Number &&
                        guildIdValue.TryGetUInt64(out var receivedGuildId))
                    {
                        actionGuildId = receivedGuildId;
                    }

                    account.GuildActionAttempt?.TrySetResult(new GuildActionResult(
                        message.TryGetProperty("success", out var actionSuccess) &&
                        actionSuccess.ValueKind == JsonValueKind.True,
                        GetString(message, "error"),
                        actionGuildId,
                        GetString(message, "guild_name")));
                    RefreshUi();
                    break;
                }
                case "bag_items":
                {
                    var bagListKnown = message.TryGetProperty("known", out var bagKnownValue) &&
                                       bagKnownValue.ValueKind == JsonValueKind.True;
                    var parsed = new List<(uint Id, ulong Count)>();
                    if (message.TryGetProperty("items", out var itemsValue) &&
                        itemsValue.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in itemsValue.EnumerateArray())
                        {
                            var entryId = GetNumber(entry, "id");
                            if (entryId is > 0 and <= uint.MaxValue)
                                parsed.Add(((uint)entryId, GetNumber(entry, "count")));
                        }
                    }

                    account.SetBagItems(parsed, bagListKnown);
                    // A bag refresh changes nothing on the card, so skip RefreshUi.
                    return;
                }
                case "bag_item":
                {
                    var changedId = GetNumber(message, "id");
                    if (changedId is > 0 and <= uint.MaxValue)
                        account.UpdateBagItem((uint)changedId, GetNumber(message, "count"));
                    return;
                }
                case "item_use_result":
                {
                    var success = message.TryGetProperty("success", out var successValue) &&
                                  successValue.ValueKind == JsonValueKind.True;
                    var usedId = GetNumber(message, "id");
                    var usedCount = GetNumber(message, "count");
                    var itemName = (usedId is > 0 and <= uint.MaxValue
                                       ? ItemCatalog.Find((uint)usedId)?.Name
                                       : null)
                                   ?? (usedId > 0 ? $"item {usedId}" : Localize("item", "آیتم"));
                    if (success)
                    {
                        AddLog(prefix + Localize(
                            $"Bag use accepted: {usedCount:N0} × {itemName}.",
                            $"استفاده از کیف تأیید شد: {usedCount:N0} عدد {itemName}."), "success");
                    }
                    else if (GetString(message, "message") is { Length: > 0 } failure)
                    {
                        AddLog(prefix + failure, "warn");
                    }
                    else
                    {
                        AddLog(prefix + Localize(
                            $"The game server rejected the bag use of {itemName} (error {GetNumber(message, "error_code")}).",
                            $"سرور بازی استفاده از {itemName} را نپذیرفت (خطای {GetNumber(message, "error_code")})."), "error");
                    }

                    return;
                }
                case "transport_info":
                {
                    var transportInfoKnown = message.TryGetProperty("known", out var transportKnown) &&
                                             transportKnown.ValueKind == JsonValueKind.True;
                    if (transportInfoKnown)
                    {
                        var snapshot = ParseTransportSnapshot(message);
                        account.SetTradingPost(snapshot.Level);
                        if (IsTransportWindowOf(account))
                            _transportWindow!.ApplyInfo(snapshot);
                    }
                    else
                    {
                        account.ResetTradingPost();
                        if (IsTransportWindowOf(account))
                            _transportWindow!.ApplySnapshotMissing();
                    }

                    return;
                }
                case "transport_capacity":
                {
                    if (!IsTransportWindowOf(account))
                        return;
                    var capacity = ParseTransportCapacity(message);
                    _transportWindow!.ApplyCapacity(capacity);
                    return;
                }
                case "transport_result":
                {
                    var success = message.TryGetProperty("success", out var transportSuccess) &&
                                  transportSuccess.ValueKind == JsonValueKind.True;
                    var report = ParseTransportReport(message);
                    if (IsTransportWindowOf(account))
                        _transportWindow!.ApplyResult(report);

                    if (success)
                    {
                        var receiver = report.TargetName.Length == 0
                            ? report.TargetId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            : report.TargetName;
                        AddLog(prefix + Localize(
                            $"Transport accepted: {report.Amount:N0} to {receiver}.",
                            $"ارسال تأیید شد: {report.Amount:N0} برای {receiver}."), "success");
                    }
                    else if (report.Message.Length > 0)
                    {
                        AddLog(prefix + report.Message, "warn");
                    }
                    else
                    {
                        AddLog(prefix + Localize(
                            $"The game server refused the transport (error {report.ErrorCode}).",
                            $"سرور بازی ارسال را رد کرد (خطای {report.ErrorCode})."), "warn");
                    }
                    return;
                }
                case "city_growth_state":
                {
                    account.CityGrowthEnabled =
                        message.TryGetProperty("enabled", out var cityGrowthEnabled) &&
                        cityGrowthEnabled.ValueKind == JsonValueKind.True;
                    var cityGrowthStatus = GetString(message, "status") ?? string.Empty;
                    var cityGrowthText = cityGrowthStatus switch
                    {
                        "started" => Localizer.Instance["CityGrowthRunning"],
                        "waiting" => Localizer.Instance["CityGrowthWaiting"],
                        "unknown" => Localizer.Instance["CityGrowthUnknown"],
                        "stale" => Localizer.Instance["CityGrowthStale"],
                        "disconnected" => Localizer.Instance["CityGrowthConnectHint"],
                        "busy" => Localizer.Instance["CityGrowthBusy"],
                        "stopped" => Localizer.Instance["CityGrowthStopped"],
                        _ => GetString(message, "message") ?? string.Empty
                    };
                    if (cityGrowthText.Length > 0)
                    {
                        AddLog(prefix + cityGrowthText,
                            cityGrowthStatus is "stopped" or "unknown" or "stale" or "busy" or "disconnected" or "error"
                                ? "warn"
                                : "info");
                    }

                    return;
                }
                case "gift_collect_result":
                {
                    var gifts = (int)GetNumber(message, "gifts_claimed");
                    var activities = (int)GetNumber(message, "activities_claimed");
                    var mall = (int)GetNumber(message, "mall_claimed");
                    var fortClaims = (int)GetNumber(message, "alliance_fort_claims");
                    var errors = (int)GetNumber(message, "errors");
                    if (gifts + activities + mall + fortClaims > 0 || errors > 0)
                    {
                        AddLog(prefix + Localizer.Instance.Format("GiftCollectResult",
                            account.Name, gifts, activities, mall, fortClaims), errors > 0 ? "warn" : "info");
                    }
                    return;
                }
                case "alliance_tech_result":
                {
                    var donated = (int)GetNumber(message, "donated");
                    var errors = (int)GetNumber(message, "errors");
                    var techId = GetNumber(message, "tech_id");
                    var note = GetString(message, "note");
                    var donationTargetCount = 0;
                    if (message.TryGetProperty("donations", out var donations) &&
                        donations.ValueKind == JsonValueKind.Array)
                    {
                        donationTargetCount = donations.GetArrayLength();
                        foreach (var donation in donations.EnumerateArray())
                        {
                            var name = GetString(donation, "tech_name") ??
                                       $"#{GetNumber(donation, "tech_id")}";
                            AddLog(prefix + Localizer.Instance.Format("AllianceTechDonationLine",
                                name,
                                GetNumber(donation, "count"),
                                GetNumber(donation, "level"),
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
                    return;
                }
                case "alliance_tech_status":
                    _allianceTechWindow?.ApplyStatus(account.CapturePath, account.Name, message);
                    return;
                case "growup_resource_consent":
                    ShowGrowUpResourceConsent(account, message);
                    return;
                case "growup_state":
                {
                    var growUpEnabled =
                        message.TryGetProperty("enabled", out var growUpEnabledValue) &&
                        growUpEnabledValue.ValueKind == JsonValueKind.True;
                    account.GrowUpEnabled = growUpEnabled;
                    var growUpStatus = GetString(message, "status") ?? string.Empty;
                    var growUpBackendMessage = GetString(message, "message") ?? string.Empty;
                    var growUpBuildingName = GetString(message, "building_name") ?? string.Empty;
                    var growUpTechName = GetString(message, "tech_name") ?? string.Empty;
                    var growUpHeroName = GetString(message, "hero_name") ?? string.Empty;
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
                            (uint)GetNumber(message, "kingdom_buff_id"),
                            bonusPercent,
                            (long)GetNumber(message, "buff_flat_seconds"),
                            (uint)GetNumber(message, "building_type"),
                            (uint)GetNumber(message, "level"),
                            (uint)GetNumber(message, "from_level"),
                            growUpBuildingName,
                            growUpTechName,
                            growUpHeroName,
                            (ulong)GetNumber(message, "eta_seconds"));
                    }

                    return;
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
                    return;
                }
                case "refinery_state":
                {
                    var refineryEnabled =
                        message.TryGetProperty("enabled", out var refineryEnabledValue) &&
                        refineryEnabledValue.ValueKind == JsonValueKind.True;
                    account.RefineryEnabled = refineryEnabled;
                    var refineryStatus = GetString(message, "status") ?? string.Empty;
                    var refineryBackendMessage = GetString(message, "message") ?? string.Empty;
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
                            (uint)GetNumber(message, "level"),
                            GetNumber(message, "exp"),
                            (int)GetNumber(message, "lands_total"),
                            (int)GetNumber(message, "lands_empty"),
                            (int)GetNumber(message, "lands_growing"),
                            (int)GetNumber(message, "lands_ready"),
                            (long)GetNumber(message, "next_ready_time"));
                    }

                    return;
                }
                case "heroes":
                {
                    // The hero roster the Auto Farm panel picks its marches from.
                    var roster = new List<(ulong Id, ulong Level, bool Awakened)>();
                    if (message.TryGetProperty("heroes", out var heroList) &&
                        heroList.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in heroList.EnumerateArray())
                        {
                            var heroId = GetNumber(entry, "id");
                            if (heroId == 0)
                                continue;
                            roster.Add((heroId, GetNumber(entry, "level"),
                                entry.TryGetProperty("awakened", out var awakened) &&
                                awakened.ValueKind == JsonValueKind.True));
                        }
                    }

                    account.SetFarmHeroes(roster);
                    return;
                }
                case "army":
                {
                    // The troop stacks (vehicles included) the panel can send.
                    var roster = new List<(uint Id, ulong Count)>();
                    if (message.TryGetProperty("troops", out var troopList) &&
                        troopList.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in troopList.EnumerateArray())
                        {
                            var troopId = GetNumber(entry, "id");
                            if (troopId is > 0 and <= uint.MaxValue)
                                roster.Add(((uint)troopId, GetNumber(entry, "count")));
                        }
                    }

                    account.SetFarmArmy(roster);
                    return;
                }
                case "special_vehicles":
                {
                    // The permanent Custom Hub vehicles this account owns.
                    var vehicles = new List<uint>();
                    if (message.TryGetProperty("vehicles", out var vehicleList) &&
                        vehicleList.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in vehicleList.EnumerateArray())
                        {
                            var vehicleId = entry.ValueKind == JsonValueKind.Number
                                ? entry.GetUInt64()
                                : GetNumber(entry, "id");
                            if (vehicleId is > 0 and <= uint.MaxValue)
                                vehicles.Add((uint)vehicleId);
                        }
                    }

                    account.SetFarmSpecialVehicles(vehicles);
                    return;
                }
                case "log":
                    AddLog(prefix + (GetString(message, "message") ?? ""), GetString(message, "level") ?? "info");
                    // A log line changes nothing on the cards, so skip RefreshUi.
                    return;
                case "error":
                    if (account.IsConnecting)
                    {
                        account.IsConnecting = false;
                        account.ConnectionAttempt?.TrySetResult(false);
                    }

                    AddLog(prefix + (GetString(message, "message") ?? "Backend error"), "error");
                    break;
                case "notice":
                    AddLog(prefix + Localize($"Received {GetString(message, "name")} from server.",
                        $"دریافت {GetString(message, "name")} از سرور."));
                    return;
            }

            RefreshUi();
          }
          catch (Exception exception)
          {
            // A malformed backend payload must never crash the dispatcher.
            try
            {
                AddLog(Localize($"Ignored a malformed backend event: {exception.Message}",
                    $"یک رویداد نامعتبر از بک‌اند نادیده گرفته شد: {exception.Message}"), "error");
            }
            catch (Exception)
            {
                // Logging itself must never take the window down.
            }
          }
        });
    }

    private bool IsTransportWindowOf(AccountSession account) =>
        _transportWindow is { } window && ReferenceEquals(window.Account, account);

    private static TransportSnapshot ParseTransportSnapshot(JsonElement message)
    {
        var targets = new List<TransportTarget>();
        if (message.TryGetProperty("targets", out var roster) && roster.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in roster.EnumerateArray())
            {
                var playerId = GetNumber(entry, "player_id");
                if (playerId == 0)
                    continue;
                targets.Add(new TransportTarget
                {
                    PlayerId = playerId,
                    EntityId = GetNumber(entry, "entity_id"),
                    Name = GetString(entry, "name") ?? string.Empty,
                    Guild = GetString(entry, "guild") ?? string.Empty
                });
            }
        }

        return new TransportSnapshot
        {
            Known = message.TryGetProperty("known", out var known) && known.ValueKind == JsonValueKind.True,
            Connected = message.TryGetProperty("connected", out var connected) &&
                        connected.ValueKind == JsonValueKind.True,
            Level = (uint)GetNumber(message, "level"),
            PlayerName = GetString(message, "player_name") ?? string.Empty,
            Food = GetNumber(message, "food"),
            Wood = GetNumber(message, "wood"),
            Steel = GetNumber(message, "steel"),
            Oil = GetNumber(message, "oil"),
            PerSend = GetNumber(message, "per_send"),
            DailySupply = GetNumber(message, "daily_supply"),
            DailyReceive = GetNumber(message, "daily_receive"),
            TaxPermille = (int)GetNumber(message, "tax_permille"),
            SpeedPermille = (int)GetNumber(message, "speed_permille"),
            Targets = targets
        };
    }

    private static TransportCapacity ParseTransportCapacity(JsonElement message)
    {
        TransportLimit? self = null;
        TransportLimit? target = null;
        var selfId = GetNumber(message, "self_id");
        var targetId = GetNumber(message, "target_id");
        var fallback = new List<TransportLimit>();
        if (message.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in entries.EnumerateArray())
            {
                var limit = new TransportLimit
                {
                    PlayerId = GetNumber(entry, "player_id"),
                    Level = (uint)GetNumber(entry, "level"),
                    SentToday = GetNumber(entry, "sent_today"),
                    ReceivedToday = GetNumber(entry, "received_today"),
                    PerSend = GetNumber(entry, "per_send"),
                    DailySupply = GetNumber(entry, "daily_supply"),
                    DailyReceive = GetNumber(entry, "daily_receive"),
                    TaxPermille = (int)GetNumber(entry, "tax_permille")
                };

                if (selfId != 0 && limit.PlayerId == selfId)
                    self = limit;
                else if (targetId != 0 && limit.PlayerId == targetId)
                    target = limit;
                else
                    fallback.Add(limit);
            }
        }

        // Without the ids in the message the server order is the only hint: it
        // lists the sender of the request first.
        foreach (var limit in fallback)
        {
            if (self is null)
                self = limit;
            else if (target is null)
                target = limit;
        }

        return new TransportCapacity
        {
            ErrorCode = (int)GetNumber(message, "error_code"),
            TargetId = targetId,
            Self = self,
            Target = target
        };
    }

    private static TransportReport ParseTransportReport(JsonElement message) => new()
    {
        Success = message.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True,
        ErrorCode = (int)GetNumber(message, "error_code"),
        Reason = GetString(message, "reason") ?? string.Empty,
        Message = GetString(message, "message") ?? string.Empty,
        Amount = GetNumber(message, "amount"),
        SubType = (uint)GetNumber(message, "sub_type"),
        TargetId = GetNumber(message, "target_id"),
        TargetName = GetString(message, "target_name") ?? string.Empty,
        TaxPermille = (int)GetNumber(message, "tax_permille")
    };

    private void LogAllianceHelpState(AccountSession account, JsonElement message, string prefix)
    {
        switch (GetString(message, "state"))
        {
            case "help_sent":
                AddLog(prefix + Localize("Alliance Auto Help request sent.",
                    "درخواست کمک خودکار اتحاد ارسال شد."));
                break;
            case "help_confirmed":
                AddLog(prefix + Localize("Server confirmed Alliance Auto Help.",
                    "سرور کمک خودکار اتحاد را تأیید کرد."), "success");
                break;
            case "help_rejected":
                AddLog(prefix + Localize(
                    $"The game server rejected the help request (error {GetString(message, "error_code")}).",
                    $"سرور بازی درخواست کمک را نپذیرفت (خطای {GetString(message, "error_code")})."), "warn");
                break;
            case "error":
                AddLog(prefix + Localize("Alliance Auto Help stopped after an error.",
                    "کمک خودکار اتحاد پس از خطا متوقف شد."), "error");
                break;
        }
    }

    private static ulong GetNumber(JsonElement message, string property)
    {
        if (!message.TryGetProperty(property, out var value))
            return 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetUInt64(out var number) => number,
            JsonValueKind.String when ulong.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
            _ => 0
        };
    }

    private static string FarmFormation(JsonElement message)
    {
        var parts = new List<string>();
        var hero1 = GetNumber(message, "hero1_id");
        var hero2 = GetNumber(message, "hero2_id");
        var vehicleId = GetNumber(message, "vehicle_id");
        var troopId = GetNumber(message, "troop_id");
        var troopCount = GetNumber(message, "troop_count");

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

    private static string? GetString(JsonElement message, string property)
    {
        if (!message.TryGetProperty(property, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    // ---- console -----------------------------------------------------------

    private const int ConsoleLineLimit = 500;
    private const int DebugConsoleLineLimit = 2000;
    private const int ConsoleLinesPerFlush = 120;
    private const int MaxPendingLogs = 4000;

    private void ClearConsole_Click(object? sender, RoutedEventArgs e)
    {
        _pendingLogs.Clear();
        _logFlushTimer.Stop();
        _console.Clear();
        UpdateConsoleSummary();
    }

    /// <summary>
    /// Queues one console line. Filtering happens here, so a level that does
    /// not want the line costs nothing; the visual list is only touched by
    /// <see cref="FlushConsoleQueue"/>, which appends a burst of lines from every
    /// account in one batch instead of one layout pass per line.
    /// </summary>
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

    internal void AddLog(string message, string level = "info")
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
        // A sustained Debug flood must not grow the pending queue without
        // bound (the flush drains only ConsoleLinesPerFlush per tick): drop
        // the oldest queued lines beyond the cap.
        while (_pendingLogs.Count > MaxPendingLogs)
            _pendingLogs.Dequeue();
        if (!_logFlushTimer.IsEnabled)
            _logFlushTimer.Start();
    }

    private void FlushConsoleQueue()
    {
        if (AppLog.IsOff)
        {
            // Logging was switched off while lines were still queued.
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
        if (_console.Count > limit)
            _console.RemoveRange(0, _console.Count - limit);

        UpdateConsoleSummary();
        if (ConsoleList.Items.Count > 0)
            ConsoleList.ScrollIntoView(ConsoleList.Items[^1]!);
    }

    private void ConsoleToggle_Click(object? sender, RoutedEventArgs e)
    {
        _consoleVisible = !_consoleVisible;
        ApplyConsoleVisibility();
    }

    /// <summary>
    /// Shows or hides the console panel. Hiding it takes the whole row to zero,
    /// so the window does not keep an empty strip on the bottom.
    /// </summary>
    private void ApplyConsoleVisibility()
    {
        var visible = _consoleVisible;
        RootGrid.RowDefinitions[3].Height = visible ? GridLength.Auto : new GridLength(0);
        RootGrid.RowDefinitions[4].Height = visible ? new GridLength(190) : new GridLength(0);
        RootGrid.RowDefinitions[4].MinHeight = visible ? 100 : 0;
        ConsoleSplitter.IsVisible = visible;
        ConsolePanel.IsVisible = visible;
        ConsoleToggleButton.Content = Localizer.Instance[visible ? "ConsoleHide" : "ConsoleShow"];
    }

    private void LogLevel_Click(object? sender, RoutedEventArgs e)
    {
        SetLogLevel(AppLog.Level switch
        {
            LogVerbosity.Off => LogVerbosity.Normal,
            LogVerbosity.Normal => LogVerbosity.Debug,
            _ => LogVerbosity.Off
        });
    }

    private void SetLogLevel(LogVerbosity level)
    {
        AppLog.Level = level;
        AppLog.Save();
        UpdateLogLevelButton();

        if (level == LogVerbosity.Off)
        {
            _pendingLogs.Clear();
            _logFlushTimer.Stop();
            // Off means no console at all, not an empty one; the footer button
            // brings the panel back.
            _consoleVisible = false;
            ApplyConsoleVisibility();
            SetStatus(Localize("Logging is off: no log work is done for any account.",
                "لاگ خاموش است: برای هیچ اکانتی کار لاگ انجام نمی‌شود."));
            return;
        }

        _consoleVisible = true;
        ApplyConsoleVisibility();

        var message = level == LogVerbosity.Debug
            ? Localize("Log level: Debug. Every game message the server sends is written to the console.",
                "سطح لاگ: کامل. هر پیام بازی که سرور می‌فرستد در کنسول نوشته می‌شود.")
            : Localize("Log level: Normal. Events are logged; per-message game traffic is not.",
                "سطح لاگ: معمولی. رویدادها لاگ می‌شوند؛ ترافیک پیام‌به‌پیام بازی نه.");
        SetStatus(message);
        AddLog(message, "success");
    }

    private void UpdateLogLevelButton()
    {
        LogLevelButton.Content = AppLog.Level switch
        {
            LogVerbosity.Off => Localizer.Instance["LogLevelOff"],
            LogVerbosity.Debug => Localizer.Instance["LogLevelDebug"],
            _ => Localizer.Instance["LogLevelNormal"]
        };
        LogLevelButton.Classes.Set("active", AppLog.Level == LogVerbosity.Debug);
    }

    private void UpdateConsoleSummary()
    {
        ConsoleEmptyHint.IsVisible = _console.Count == 0;
        ConsoleSummary.Text = _console.Count switch
        {
            0 => string.Empty,
            1 => Localize("1 line", "۱ خط"),
            _ => Localize($"{_console.Count} lines", $"{_console.Count} خط")
        };
    }

    private string Localize(string english, string persian) => Localizer.Instance.T(english, persian);

    // ---- community links ----------------------------------------------------

    private static readonly Uri TelegramGroupUri = new("https://t.me/DoomsdayFTGroup");
    private static readonly Uri YouTubeChannelUri = new("https://www.youtube.com/@DoomsdayFT");

    private async void Telegram_Click(object? sender, RoutedEventArgs e) =>
        await OpenInBrowserAsync(TelegramGroupUri, Localize("Telegram group", "گروه تلگرام"));

    private async void YouTube_Click(object? sender, RoutedEventArgs e) =>
        await OpenInBrowserAsync(YouTubeChannelUri, Localize("YouTube channel", "کانال یوتیوب"));

    /// <summary>
    /// Opens a link with the default browser of the system. The launcher of
    /// the platform is used first, because it is the way the desktop shell
    /// wants it; a shell call is the fallback for the platforms that do not
    /// offer a launcher.
    /// </summary>
    private async Task OpenInBrowserAsync(Uri uri, string name)
    {
        try
        {
            var launcher = TopLevel.GetTopLevel(this)?.Launcher;
            if (launcher is not null && await launcher.LaunchUriAsync(uri))
            {
                AddLog(Localize($"Opened the {name} in the browser: {uri}",
                    $"{name} در مرورگر باز شد: {uri}"), "success");
                return;
            }
        }
        catch (Exception ex)
        {
            AddLog(Localize($"The {name} could not be opened by the launcher: {ex.Message}",
                $"{name} با سرویس سیستم باز نشد: {ex.Message}"), "warn");
        }

        try
        {
            using var browser = Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
            if (browser is not null)
            {
                AddLog(Localize($"Opened the {name} in the browser: {uri}",
                    $"{name} در مرورگر باز شد: {uri}"), "success");
                return;
            }
        }
        catch (Exception ex)
        {
            AddLog(Localize($"The {name} could not be opened: {ex.Message}",
                $"{name} باز نشد: {ex.Message}"), "error");
            return;
        }

        AddLog(Localize($"The {name} could not be opened: no browser was found.",
            $"{name} باز نشد: مرورگری پیدا نشد."), "error");
    }

    // ---- keyboard ----------------------------------------------------------

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        // Collection containers exist only after Opened; populate visible cards
        // and sidebar outside the constructor/startup property-change chain.
        Dispatcher.UIThread.Post(() =>
        {
            ApplyLanguage(_isPersian);
            UpdateAccountCards();
        }, DispatcherPriority.Loaded);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.Control)
            return;
        // Never hijack Ctrl+O/B/L while the user is typing in a text box
        // (for example the custom-server host or alliance TAG fields).
        if (FocusManager?.GetFocusedElement() is TextBox)
            return;

        switch (e.Key)
        {
            case Key.O:
                ImportAccount_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.B:
                BuildCapture_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.L:
                ClearConsole_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }
}
