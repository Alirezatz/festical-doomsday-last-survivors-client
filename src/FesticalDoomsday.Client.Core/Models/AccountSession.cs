using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Models;

/// <summary>
/// One managed game account. The account JSON path doubles as this account's id
/// in the shared backend, so the UI and the backend always talk about the same
/// account with the same key.
/// </summary>
public sealed class AccountSession : INotifyPropertyChanged
{
    private bool _isConnected;
    private bool _isConnecting;
    private bool _farmRunning;
    private bool _farmPlanSaved;
    private bool _cityGrowthEnabled;
    private bool _growUpEnabled;
    private bool _refineryEnabled;
    private bool _refineryKnown;
    private bool _refineryPresent;
    private bool _allianceHelpEnabled;
    private string _allianceHelpState = "off";
    private int _allianceHelpPendingCount;
    private int _allianceHelpErrorCode;
    private ulong _helpCount;
    private ulong _bountyTickets;
    private ulong _bountyTicketLastReward;
    private bool _bountyTicketKnown;
    private bool _isInvalid;
    private string _loginStatus = string.Empty;
    private bool _guildKnown;
    private bool _inGuild;
    private string _guildName = string.Empty;
    private string _accountGroup = string.Empty;
    private string _customServerHost = string.Empty;
    private bool _useCustomServer;
    private bool _isSelected = true;
    private string _allianceHelpMode = "human";
    private bool _bountyAutoEnabled;
    private bool _refineryAutoEnabled;
    private string _customName = string.Empty;
    private string _accountId = string.Empty;
    private bool _playerKnown;
    private string _playerName = string.Empty;
    private ulong _level;
    private ulong _might;
    private ulong _food;
    private ulong _wood;
    private ulong _steel;
    private ulong _oil;
    private string _bountyMode = "unknown";
    private bool _autoSpinOn;
    private string _spinState = "off";
    private readonly Dictionary<uint, ulong> _bagCounts = new();
    private bool _bagKnown;
    private bool _tradingPostKnown;
    private uint _tradingPostLevel;

    /// <summary>Per-slot farm status lines shown on the Auto Farm cards.</summary>
    private readonly FarmSlotStatus[] _farmSlotStatuses =
        Enumerable.Range(0, AutoFarmSettings.MaxSlots).Select(_ => new FarmSlotStatus()).ToArray();

    public AccountSession(string capturePath)
    {
        CapturePath = capturePath;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(capturePath));
            if (document.RootElement.TryGetProperty("festical_status", out var status) &&
                status.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                _loginStatus = status.GetString() ?? string.Empty;
                _isInvalid = _loginStatus is "invalid" or "expired";
            }

            if (document.RootElement.TryGetProperty("ls_request", out var loginRequest) &&
                loginRequest.TryGetProperty("account", out var accountId) &&
                (accountId.ValueKind == System.Text.Json.JsonValueKind.String ||
                 accountId.ValueKind == System.Text.Json.JsonValueKind.Number))
                _accountId = accountId.ValueKind == System.Text.Json.JsonValueKind.String
                    ? accountId.GetString()?.Trim() ?? string.Empty
                    : accountId.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);

            if (document.RootElement.TryGetProperty("custom_name", out var customName) &&
                customName.ValueKind == System.Text.Json.JsonValueKind.String)
                _customName = customName.GetString()?.Trim() ?? string.Empty;

            _guildKnown = document.RootElement.TryGetProperty("guild_known", out var guildKnown) &&
                          guildKnown.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False &&
                          guildKnown.GetBoolean();
            _inGuild = document.RootElement.TryGetProperty("in_guild", out var inGuild) &&
                       inGuild.ValueKind == System.Text.Json.JsonValueKind.True;
            if (document.RootElement.TryGetProperty("guild_name", out var guildName) &&
                guildName.ValueKind == System.Text.Json.JsonValueKind.String)
                _guildName = guildName.GetString() ?? string.Empty;
            if (document.RootElement.TryGetProperty("account_group", out var accountGroup) &&
                accountGroup.ValueKind == System.Text.Json.JsonValueKind.String)
                _accountGroup = accountGroup.GetString()?.Trim() ?? string.Empty;
            if (document.RootElement.TryGetProperty("custom_server_host", out var customServerHost) &&
                customServerHost.ValueKind == System.Text.Json.JsonValueKind.String)
                _customServerHost = customServerHost.GetString()?.Trim() ?? string.Empty;
            _useCustomServer = document.RootElement.TryGetProperty("use_custom_server", out var useCustomServer) &&
                               useCustomServer.ValueKind == System.Text.Json.JsonValueKind.True;
            if (document.RootElement.TryGetProperty("alliance_help_mode", out var helpMode) &&
                helpMode.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var mode = helpMode.GetString()?.Trim().ToLowerInvariant();
                if (mode is "human" or "fast" or "instant" or "disabled")
                    _allianceHelpMode = mode;
            }
            _bountyAutoEnabled = document.RootElement.TryGetProperty("bounty_auto_enabled", out var bountyAuto) &&
                                 bountyAuto.ValueKind == System.Text.Json.JsonValueKind.True;
            _refineryAutoEnabled = document.RootElement.TryGetProperty("refinery_auto_enabled", out var refineryAuto) &&
                                   refineryAuto.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch
        {
            _loginStatus = string.Empty;
            _isInvalid = false;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The account JSON path, which doubles as this account's id in the shared backend.</summary>
    public string CapturePath { get; }

    public string CaptureFileName => Path.GetFileName(CapturePath);

    public string AccountId => _accountId;

    public string Name => string.IsNullOrWhiteSpace(CustomName)
        ? (string.IsNullOrWhiteSpace(AccountId)
            ? string.Empty
            : AccountId)
        : CustomName;

    public string CustomName
    {
        get => _customName;
        set
        {
            var next = value?.Trim() ?? string.Empty;
            if (Set(ref _customName, next))
            {
                Raise(nameof(Name));
                Raise(nameof(DisplayName));
                PersistCustomName();
            }
        }
    }

    public string DisplayName => Name +
        (IsConnected ? " (" + Localizer.Instance["DisplayConnected"] + ")"
            : IsConnecting ? " (" + Localizer.Instance["DisplayConnecting"] + ")"
            : "");

    /// <summary>The state of the account, in the language of the window.</summary>
    public string StatusText => Localizer.Instance[
        IsConnected ? "StatusOnline" : IsConnecting ? "StatusConnecting" : "StatusOffline"];

    /// <summary>The label of the connect button of the account card.</summary>
    public string ActionText => Localizer.Instance[
        IsConnected ? "ActionDisconnect" : IsConnecting ? "ActionConnecting" : "ActionConnect"];

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (Set(ref _isConnected, value) && !value)
            {
                FarmRunning = false;
                CityGrowthEnabled = false;
                GrowUpEnabled = false;
                RefineryEnabled = false;
                ResetRefineryBuilding();
            }
        }
    }

    public bool IsConnecting
    {
        get => _isConnecting;
        set => Set(ref _isConnecting, value);
    }

    public string CustomServerHost
    {
        get => _customServerHost;
        set
        {
            if (Set(ref _customServerHost, value?.Trim() ?? string.Empty))
            {
                Raise(nameof(CustomServerDisplayText));
                Raise(nameof(CustomServerStatusText));
                PersistCustomServer();
            }
        }
    }

    public bool UseCustomServer
    {
        get => _useCustomServer;
        set
        {
            if (value)
            {
                try
                {
                    CustomServerHost = BackendService.NormalizeCustomServerHost(CustomServerHost);
                }
                catch (ArgumentException)
                {
                    value = false;
                }
            }

            if (Set(ref _useCustomServer, value))
            {
                Raise(nameof(CustomServerStatusText));
                PersistCustomServer();
            }
            else if (!value)
            {
                PersistCustomServer();
            }
        }
    }

    public string CustomServerStatusText => UseCustomServer && !string.IsNullOrWhiteSpace(CustomServerHost)
        ? Localizer.Instance["CustomServerOn"]
        : Localizer.Instance["CustomServerOff"];

    public string CustomServerDisplayText => string.IsNullOrWhiteSpace(CustomServerHost)
        ? Localizer.Instance["CustomServerLabelShort"]
        : $"{Localizer.Instance["CustomServerLabelShort"]} · {CustomServerHost}";

    public void PersistCustomServer()
    {
        try
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(CapturePath))
                       as System.Text.Json.Nodes.JsonObject
                       ?? throw new InvalidDataException("Account JSON root must be an object.");
            root["custom_server_host"] = CustomServerHost;
            root["use_custom_server"] = UseCustomServer;
            File.WriteAllText(CapturePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
        }
        catch
        {
            // The in-memory setting remains available even if the file cannot be updated.
        }
    }

    public void PersistCustomName()
    {
        try
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(CapturePath))
                       as System.Text.Json.Nodes.JsonObject
                       ?? throw new InvalidDataException("Account JSON root must be an object.");
            if (string.IsNullOrEmpty(CustomName))
                root.Remove("custom_name");
            else
                root["custom_name"] = CustomName;
            File.WriteAllText(CapturePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
        }
        catch
        {
        }
    }

    public string AllianceHelpMode
    {
        get => _allianceHelpMode;
        set
        {
            var next = value?.Trim().ToLowerInvariant();
            if (next is not ("human" or "fast" or "instant" or "disabled"))
                next = "human";
            if (Set(ref _allianceHelpMode, next))
                PersistPerAccountAutomation();
        }
    }

    public bool BountyAutoEnabled
    {
        get => _bountyAutoEnabled;
        set
        {
            if (Set(ref _bountyAutoEnabled, value))
                PersistPerAccountAutomation();
        }
    }

    public bool RefineryAutoEnabled
    {
        get => _refineryAutoEnabled;
        set
        {
            if (Set(ref _refineryAutoEnabled, value))
                PersistPerAccountAutomation();
        }
    }

    public void PersistPerAccountAutomation()
    {
        try
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(CapturePath))
                       as System.Text.Json.Nodes.JsonObject
                       ?? throw new InvalidDataException("Account JSON root must be an object.");
            root["alliance_help_mode"] = AllianceHelpMode;
            root["bounty_auto_enabled"] = BountyAutoEnabled;
            root["refinery_auto_enabled"] = RefineryAutoEnabled;
            File.WriteAllText(CapturePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
        }
        catch
        {
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public bool LoginRequired
    {
        get => _isInvalid;
        set
        {
            if (Set(ref _isInvalid, value))
            {
                Raise(nameof(StatusText));
                Raise(nameof(ActionText));
                Raise(nameof(DisplayName));
            }
        }
    }

    public void MarkLoginInvalid(bool expired = false)
    {
        _loginStatus = expired ? "expired" : "invalid";
        LoginRequired = true;
    }

    public void MarkLoginValid()
    {
        _loginStatus = string.Empty;
        LoginRequired = false;
    }

    public void PersistLoginStatus()
    {
        try
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(CapturePath))
                       as System.Text.Json.Nodes.JsonObject
                       ?? throw new InvalidDataException("Account JSON root must be an object.");
            if (string.IsNullOrEmpty(_loginStatus))
                root.Remove("festical_status");
            else
                root["festical_status"] = _loginStatus;
            File.WriteAllText(CapturePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
        }
        catch
        {
        }
    }

    /// <summary>
    /// True while the backend's farm worker is running this account's enabled
    /// plan: the card's AUTO FARM button lights up green while it farms.
    /// </summary>
    public bool FarmRunning
    {
        get => _farmRunning;
        set
        {
            if (Set(ref _farmRunning, value))
            {
                Raise(nameof(FarmRunningTip));
                Raise(nameof(FarmChipText));
                Raise(nameof(FarmChipTip));
            }
        }
    }

    /// <summary>
    /// True once the user pressed Save in the Auto Farm panel (or a complete
    /// plan was restored from the plan store): the army list is configured
    /// and the account's farm chip stands green, ready for the toolbar
    /// Start AutoFarm toggle. Editing the panel without saving does not set
    /// this — the saved list is what the toggle runs.
    /// </summary>
    public bool FarmPlanSaved
    {
        get => _farmPlanSaved;
        set
        {
            if (Set(ref _farmPlanSaved, value))
            {
                Raise(nameof(FarmReady));
                Raise(nameof(FarmNotReady));
                Raise(nameof(FarmChipText));
                Raise(nameof(FarmChipTip));
            }
        }
    }

    /// <summary>True when at least one saved slot has a complete march composition.</summary>
    public bool FarmHasCompleteSlot => AutoFarm.Slots.Any(slot =>
        slot.Enabled && slot.Hero1 != 0 && slot.TroopId != 0 && slot.TroopCount > 0);

    /// <summary>True when a saved, complete army list is ready for Start AutoFarm.</summary>
    public bool FarmReady => FarmPlanSaved && FarmHasCompleteSlot;

    /// <summary>True while no saved army list is ready (the card chip stands red).</summary>
    public bool FarmNotReady => !FarmReady;

    /// <summary>The card chip text: running, ready (green) or not ready (red).</summary>
    public string FarmChipText => FarmRunning
        ? Localizer.Instance["AutoFarmChipRunning"]
        : FarmReady
            ? Localizer.Instance["AutoFarmReady"]
            : Localizer.Instance["AutoFarmNotReady"];

    /// <summary>The card chip tooltip.</summary>
    public string FarmChipTip => FarmRunning
        ? Localizer.Instance["AutoFarmChipTipRunning"]
        : FarmReady
            ? Localizer.Instance["AutoFarmChipTipReady"]
            : Localizer.Instance["AutoFarmChipTipNotReady"];

    /// <summary>Repaints the chip bindings after slot edits that bypass property notifications.</summary>
    public void RefreshFarmChip()
    {
        Raise(nameof(FarmReady));
        Raise(nameof(FarmNotReady));
        Raise(nameof(FarmChipText));
        Raise(nameof(FarmChipTip));
    }

    public bool CityGrowthEnabled
    {
        get => _cityGrowthEnabled;
        set
        {
            if (Set(ref _cityGrowthEnabled, value))
            {
                Raise(nameof(CityGrowthButtonText));
                Raise(nameof(CityGrowthTip));
            }
        }
    }

    public string CityGrowthButtonText => Localizer.Instance[
        CityGrowthEnabled ? "CityGrowthStop" : "CityGrowthStart"];

    public string CityGrowthTip => Localizer.Instance[
        CityGrowthEnabled ? "CityGrowthTipRunning" : "CityGrowthTip"];

    /// <summary>True while the backend's GrowUP loop is upgrading this account's city.</summary>
    public bool GrowUpEnabled
    {
        get => _growUpEnabled;
        set
        {
            if (Set(ref _growUpEnabled, value))
                Raise(nameof(GrowUpTip));
        }
    }

    public string GrowUpTip => Localizer.Instance[
        GrowUpEnabled ? "GrowUpTipRunning" : "GrowUpTip"];

    /// <summary>True while the backend's Refinery automation is refining this account's vats.</summary>
    public bool RefineryEnabled
    {
        get => _refineryEnabled;
        set
        {
            if (Set(ref _refineryEnabled, value))
                Raise(nameof(RefineryTip));
        }
    }

    public string RefineryTip => RefineryEnabled
        ? Localizer.Instance["RefineryTipRunning"]
        : RefineryMissing
            ? Localizer.Instance["RefineryNoRefinery"]
            : Localizer.Instance["RefineryTip"];

    /// <summary>True once the server reported this account's city (building presence known).</summary>
    public bool RefineryKnown => _refineryKnown;

    /// <summary>True when the Refinery building stands in this account's city.</summary>
    public bool HasRefinery => _refineryKnown && _refineryPresent;

    /// <summary>
    /// True only when the server said this account has no Refinery building:
    /// the card button then turns red and locks, instead of offering a
    /// panel whose Start would only be refused by the server (error 24107).
    /// </summary>
    public bool RefineryMissing => _refineryKnown && !_refineryPresent;

    /// <summary>The Refinery button is usable only once the building is known to exist.</summary>
    public bool RefineryUsable => HasRefinery;

    /// <summary>The city reply of the server: whether the Refinery building stands, or not.</summary>
    public void SetRefineryBuilding(bool known, bool present)
    {
        if (_refineryKnown == known && _refineryPresent == present)
            return;
        _refineryKnown = known;
        _refineryPresent = present;
        Raise(nameof(RefineryKnown));
        Raise(nameof(HasRefinery));
        Raise(nameof(RefineryMissing));
        Raise(nameof(RefineryUsable));
        Raise(nameof(RefineryTip));
    }

    /// <summary>The session ended: whether the building exists is unknown again.</summary>
    public void ResetRefineryBuilding() => SetRefineryBuilding(false, false);

    /// <summary>The AUTO FARM button's tooltip: what the farm is doing right now.</summary>
    public string FarmRunningTip => Localizer.Instance[
        FarmRunning ? "AutoFarmTipRunning" : "AutoFarmTip"];

    public bool AllianceHelpEnabled
    {
        get => _allianceHelpEnabled;
        set => Set(ref _allianceHelpEnabled, value);
    }

    public string AllianceHelpState
    {
        get => _allianceHelpState;
        set => Set(ref _allianceHelpState, value);
    }

    public int AllianceHelpPendingCount
    {
        get => _allianceHelpPendingCount;
        set => Set(ref _allianceHelpPendingCount, value);
    }

    public int AllianceHelpErrorCode
    {
        get => _allianceHelpErrorCode;
        set => Set(ref _allianceHelpErrorCode, value);
    }

    /// <summary>True once the backend has read the account's Alliance from the game server.</summary>
    public bool GuildKnown
    {
        get => _guildKnown;
        set
        {
            if (Set(ref _guildKnown, value))
                Raise(nameof(GuildStatusText));
            Raise(nameof(ShowGuildStatus));
        }
    }

    /// <summary>Whether the account currently belongs to an Alliance.</summary>
    public bool InGuild
    {
        get => _inGuild;
        set
        {
            if (Set(ref _inGuild, value))
                Raise(nameof(GuildStatusText));
        }
    }

    /// <summary>The Alliance name/tag shown on the card.</summary>
    public string GuildName
    {
        get => _guildName;
        set
        {
            if (Set(ref _guildName, value))
                Raise(nameof(GuildStatusText));
        }
    }

    public string AccountGroup
    {
        get => _accountGroup;
        set => Set(ref _accountGroup, value?.Trim() ?? string.Empty);
    }

    public string AccountGroupDisplay => string.IsNullOrWhiteSpace(AccountGroup)
        ? "No Group"
        : AccountGroup;

    public void PersistAccountGroup()
    {
        try
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(CapturePath))
                       as System.Text.Json.Nodes.JsonObject
                       ?? throw new InvalidDataException("Account JSON root must be an object.");
            root["account_group"] = AccountGroup;
            File.WriteAllText(CapturePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
        }
        catch
        {
            // The in-memory group remains available even if the file cannot be updated.
        }
    }

    public bool ShowGuildStatus => IsConnected && GuildKnown;

    public void PersistGuildState()
    {
        try
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(CapturePath))
                       as System.Text.Json.Nodes.JsonObject
                       ?? throw new InvalidDataException("Account JSON root must be an object.");
            root["guild_known"] = GuildKnown;
            root["in_guild"] = InGuild;
            root["guild_name"] = GuildName;
            File.WriteAllText(CapturePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
        }
        catch
        {
            // Runtime state remains available even if the file cannot be updated.
        }
    }

    public string GuildStatusText => !GuildKnown
        ? Localizer.Instance["GuildUnknown"]
        : InGuild
            ? Localizer.Instance.Format("GuildStatus", GuildName)
            : Localizer.Instance["GuildNone"];

    // ---- account identity and bag resources --------------------------------

    /// <summary>True once the server reported the account's own base data.</summary>
    public bool PlayerKnown
    {
        get => _playerKnown;
        set
        {
            if (!Set(ref _playerKnown, value))
                return;
            RaisePlayerTexts();
        }
    }

    public bool ShowPlayerInfo => IsConnected && PlayerKnown;

    /// <summary>The in-game name of the account, straight from the server.</summary>
    public string PlayerNameText => PlayerKnown && !string.IsNullOrWhiteSpace(_playerName)
        ? _playerName
        : "—";

    /// <summary>Might (the game calls the same number Power) in a short form.</summary>
    public string MightText => PlayerKnown ? Compact(_might) : "—";

    public string MightFullText => PlayerKnown ? Full(_might) : "—";

    public string LevelText => PlayerKnown ? Full(_level) : "—";

    public string FoodText => PlayerKnown ? Compact(_food) : "—";

    public string WoodText => PlayerKnown ? Compact(_wood) : "—";

    public string SteelText => PlayerKnown ? Compact(_steel) : "—";

    public string OilText => PlayerKnown ? Compact(_oil) : "—";

    public string FoodFullText => PlayerKnown ? Full(_food) : "—";

    public string WoodFullText => PlayerKnown ? Full(_wood) : "—";

    public string SteelFullText => PlayerKnown ? Full(_steel) : "—";

    public string OilFullText => PlayerKnown ? Full(_oil) : "—";

    /// <summary>Name, level, Might and the four bag resources of the account.</summary>
    public void SetPlayerBase(string? name, ulong level, ulong might,
        ulong food, ulong wood, ulong steel, ulong oil)
    {
        _playerName = name ?? string.Empty;
        _level = level;
        _might = might;
        _food = food;
        _wood = wood;
        _steel = steel;
        _oil = oil;
        _playerKnown = true;
        Raise(nameof(PlayerKnown));
        Raise(nameof(ShowPlayerInfo));
        RaisePlayerTexts();
    }

    public void ResetPlayerBase()
    {
        _playerName = string.Empty;
        _level = 0;
        _might = 0;
        _food = 0;
        _wood = 0;
        _steel = 0;
        _oil = 0;
        _playerKnown = false;
        Raise(nameof(PlayerKnown));
        Raise(nameof(ShowPlayerInfo));
        RaisePlayerTexts();
    }

    private void RaisePlayerTexts()
    {
        Raise(nameof(CastleLevel));
        Raise(nameof(PlayerNameText));
        Raise(nameof(MightText));
        Raise(nameof(MightFullText));
        Raise(nameof(LevelText));
        Raise(nameof(FoodText));
        Raise(nameof(WoodText));
        Raise(nameof(SteelText));
        Raise(nameof(OilText));
        Raise(nameof(FoodFullText));
        Raise(nameof(WoodFullText));
        Raise(nameof(SteelFullText));
        Raise(nameof(OilFullText));
    }

    // ---- the real bag (the stacks the game server reports) -----------------

    /// <summary>Every usable resource stack of the account's bag.</summary>
    public ObservableCollection<BagStack> BagStacks { get; } = [];

    /// <summary>True once the server sent the whole bag of this session.</summary>
    public bool BagKnown
    {
        get => _bagKnown;
        private set
        {
            if (_bagKnown == value)
                return;
            _bagKnown = value;
            RaiseBagTexts();
        }
    }

    public bool HasBagStacks => BagStacks.Count > 0;

    public string BagStacksSummaryText => !BagKnown
        ? Localizer.Instance["BagWaiting"]
        : BagStacks.Count == 0
            ? Localizer.Instance["BagNoStacks"]
            : Localizer.Instance.Format("BagStacksCount", BagStacks.Count);

    public string BagFoodText => BagTotal("food");

    public string BagWoodText => BagTotal("wood");

    public string BagSteelText => BagTotal("steel");

    public string BagOilText => BagTotal("oil");

    private string BagTotal(string resource)
    {
        if (!BagKnown)
            return "—";
        ulong total = 0;
        foreach (var stack in BagStacks)
        {
            if (stack.ResourceKey == resource)
            {
                var value = stack.TotalValue;
                total = total > ulong.MaxValue - value ? ulong.MaxValue : total + value;
            }
        }

        return total.ToString("N0", CultureInfo.InvariantCulture);
    }

    /// <summary>Replaces the whole bag with the list the backend just reported.</summary>
    public void SetBagItems(IEnumerable<(uint Id, ulong Count)> items, bool known)
    {
        _bagCounts.Clear();
        foreach (var (id, count) in items)
        {
            if (id != 0)
                _bagCounts[id] = count;
        }

        _bagKnown = known;
        RebuildBag();
    }

    /// <summary>One stack changed, for example after a Use the server accepted.</summary>
    public void UpdateBagItem(uint id, ulong count)
    {
        if (count == 0)
            _bagCounts.Remove(id);
        else
            _bagCounts[id] = count;

        if (ItemCatalog.Find(id)?.Resource is null)
            return;

        var existing = BagStacks.FirstOrDefault(stack => stack.ItemId == id);
        if (count == 0)
        {
            if (existing is not null)
                BagStacks.Remove(existing);
        }
        else if (existing is not null)
        {
            existing.Count = count;
        }
        else
        {
            RebuildBag();
            return;
        }

        RaiseBagTexts();
    }

    /// <summary>The account was disconnected: the bag of the session is gone.</summary>
    public void ResetBag()
    {
        _bagCounts.Clear();
        _bagKnown = false;
        BagStacks.Clear();
        RaiseBagTexts();
    }

    private void RebuildBag()
    {
        BagStacks.Clear();
        foreach (var pair in _bagCounts.OrderBy(pair => ResourceOrder(pair.Key))
                     .ThenByDescending(pair => ItemCatalog.Find(pair.Key)?.Amount ?? 0))
        {
            if (ItemCatalog.Find(pair.Key) is { } definition && definition.Resource is not null)
                BagStacks.Add(new BagStack(definition, pair.Value));
        }

        RaiseBagTexts();
    }

    private static int ResourceOrder(uint itemId) => ItemCatalog.Find(itemId)?.Resource switch
    {
        "food" => 0,
        "wood" => 1,
        "steel" => 2,
        "oil" => 3,
        _ => 4
    };

    private void RaiseBagTexts()
    {
        Raise(nameof(BagKnown));
        Raise(nameof(HasBagStacks));
        Raise(nameof(BagStacksSummaryText));
        Raise(nameof(BagFoodText));
        Raise(nameof(BagWoodText));
        Raise(nameof(BagSteelText));
        Raise(nameof(BagOilText));
    }

    // ---- Bounty mode and the wheel ----------------------------------------

    /// <summary>
    /// "on" while the account keeps starting Bounty matches, "unavailable"
    /// after the game answered error 14000 for it, otherwise "off".
    /// </summary>
    public string BountyMode
    {
        get => _bountyMode;
        set
        {
            if (!Set(ref _bountyMode, value))
                return;
            Raise(nameof(BountyChipText));
            Raise(nameof(BountyOn));
            Raise(nameof(BountyUnavailable));
            Raise(nameof(BountyChipTip));
        }
    }

    public bool BountyOn => _bountyMode == "on";

    public bool BountyUnavailable => _bountyMode == "unavailable";

    public string BountyChipText => BountyOn
        ? Localizer.Instance["BountyOn"]
        : Localizer.Instance["BountyOff"];

    public string BountyChipTip => BountyUnavailable
        ? Localizer.Instance["BountyUnavailableTip"]
        : Localizer.Instance["BountyChipTip"];

    /// <summary>True while the wheel is spending this account's Bounty Tickets.</summary>
    public bool AutoSpinOn => _autoSpinOn;

    public string SpinState => _spinState;

    public void SetAutoSpin(bool enabled, string state)
    {
        if (_autoSpinOn != enabled)
        {
            _autoSpinOn = enabled;
            Raise(nameof(AutoSpinOn));
            Raise(nameof(AutoSpinLabel));
        }

        if (_spinState == state)
            return;
        _spinState = state;
        Raise(nameof(SpinState));
    }

    /// <summary>The label of the tiny wheel button of the card.</summary>
    public string AutoSpinLabel => Localizer.Instance[AutoSpinOn ? "SpinStop" : "SpinStart"];

    // ---- Trading Post (sending resources to another Commander) -------------

    /// <summary>True once the server reported this account's own city.</summary>
    public bool TradingPostKnown => _tradingPostKnown;

    /// <summary>The Trading Post level of the account; 0 means it is not built.</summary>
    public uint TradingPostLevel => _tradingPostLevel;

    /// <summary>
    /// True only when the server said the account has no Trading Post. An
    /// account whose city is not known yet is not flagged: it may well have one.
    /// </summary>
    public bool TransportMissing => _tradingPostKnown && _tradingPostLevel == 0;

    /// <summary>What the Transport Resource button says.</summary>
    public string TransportTip => TransportMissing
        ? Localizer.Instance["TransportNoBuilding"]
        : Localizer.Instance["TransportTip"];

    /// <summary>The city reply of the server: the Trading Post level, or none.</summary>
    public void SetTradingPost(uint level)
    {
        var changed = !_tradingPostKnown || _tradingPostLevel != level;
        _tradingPostKnown = true;
        _tradingPostLevel = level;
        Raise(nameof(TradingPostKnown));
        Raise(nameof(TradingPostLevel));
        if (!changed)
            return;
        Raise(nameof(TransportMissing));
        Raise(nameof(TransportTip));
    }

    public void ResetTradingPost()
    {
        if (!_tradingPostKnown)
            return;
        _tradingPostKnown = false;
        _tradingPostLevel = 0;
        Raise(nameof(TradingPostKnown));
        Raise(nameof(TradingPostLevel));
        Raise(nameof(TransportMissing));
        Raise(nameof(TransportTip));
    }

    /// <summary>Alliance helps this account completed since the app started.</summary>
    public string HelpCountText => _helpCount.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Current Bounty Ticket balance, or a dash until the server reports it.</summary>
    public string BountyTicketText => _bountyTicketKnown
        ? _bountyTickets.ToString("N0", CultureInfo.InvariantCulture)
        : "—";

    /// <summary>The whole Bounty Ticket balance, for the bag form.</summary>
    public string BountyTicketsFullText => _bountyTicketKnown ? Full(_bountyTickets) : "—";

    /// <summary>Bounty Tickets the last finished Bounty Ground match paid.</summary>
    public string LastRewardText => HasLastReward
        ? "+" + _bountyTicketLastReward.ToString("N0", CultureInfo.InvariantCulture)
        : string.Empty;

    public bool HasLastReward => _bountyTicketKnown && _bountyTicketLastReward > 0;

    public void SetHelpCount(ulong count)
    {
        if (_helpCount == count)
            return;
        _helpCount = count;
        Raise(nameof(HelpCountText));
    }

    public void SetBountyTickets(ulong total, ulong lastReward)
    {
        _bountyTickets = total;
        _bountyTicketLastReward = lastReward;
        _bountyTicketKnown = true;
        Raise(nameof(BountyTicketText));
        Raise(nameof(BountyTicketsFullText));
        Raise(nameof(LastRewardText));
        Raise(nameof(HasLastReward));
    }

    public void ResetBountyTickets()
    {
        _bountyTickets = 0;
        _bountyTicketLastReward = 0;
        _bountyTicketKnown = false;
        Raise(nameof(BountyTicketText));
        Raise(nameof(BountyTicketsFullText));
        Raise(nameof(LastRewardText));
        Raise(nameof(HasLastReward));
    }

    // ---- Auto Farm ---------------------------------------------------------

    /// <summary>The plan the SET AUTO FARM form of this account saved.</summary>
    public AutoFarmSettings AutoFarm { get; } = new();

    /// <summary>The Auto Farm health line of each slot, oldest state last-written; index 0-4.</summary>
    public IReadOnlyList<FarmSlotStatus> FarmSlotStatuses => _farmSlotStatuses;

    /// <summary>Set the visible state of one slot; no-op for an out-of-range index.</summary>
    public void SetFarmSlotStatus(int slotIndex, string text, string level, Func<string>? textFactory = null)
    {
        if (slotIndex < 0 || slotIndex >= _farmSlotStatuses.Length)
            return;
        _farmSlotStatuses[slotIndex].Set(text, level, textFactory);
        Raise(nameof(FarmSlotStatuses));
    }

    /// <summary>Clear every slot status (plan stopped / disconnected).</summary>
    public void ClearFarmSlotStatuses()
    {
        foreach (var status in _farmSlotStatuses)
            status.Clear();
        Raise(nameof(FarmSlotStatuses));
    }

    /// <summary>
    /// The latest per-slot state snapshot ("farm_state"), rebuilt whole on every
    /// backend reply; the Auto Farm panel renders its cards from this.
    /// </summary>
    private readonly FarmSlotState[] _farmSlotStates =
        Enumerable.Range(0, AutoFarmSettings.MaxSlots).Select(_ => new FarmSlotState()).ToArray();

    public IReadOnlyList<FarmSlotState> FarmSlotStates => _farmSlotStates;

    /// <summary>Replace the whole snapshot from a "farm_state" event.</summary>
    public void ApplyFarmState(bool enabled, IReadOnlyList<FarmSlotState> states)
    {
        for (var index = 0; index < _farmSlotStates.Length; index++)
        {
            _farmSlotStates[index] = index < states.Count
                ? states[index]
                : new FarmSlotState { State = enabled ? "empty" : "off" };
        }

        Raise(nameof(FarmSlotStates));
    }

    /// <summary>The heroes the game reported for this session.</summary>
    public ObservableCollection<AutoFarmHeroRow> FarmHeroes { get; } = [];

    /// <summary>The troop stacks the game reported, vehicles included.</summary>
    public ObservableCollection<AutoFarmTroopRow> FarmArmy { get; } = [];

    /// <summary>The special (Custom Hub) vehicles the game reported for this session.</summary>
    public ObservableCollection<AutoFarmSpecialVehicleRow> FarmSpecialVehicles { get; } = [];

    /// <summary>True once the server has sent the owned special-vehicle list this session.</summary>
    public bool SpecialVehiclesKnown { get; private set; }

    /// <summary>True once the account's heroes or army are known.</summary>
    public bool HasFarmRoster => FarmHeroes.Count > 0 || FarmArmy.Count > 0 || FarmSpecialVehicles.Count > 0;

    /// <summary>The castle level the server reported; the farm slots follow it.</summary>
    public ulong CastleLevel => _level;

    /// <summary>Replaces the hero roster of the session with what the server sent.</summary>
    public void SetFarmHeroes(IEnumerable<(ulong Id, ulong Level, bool Awakened)> heroes)
    {
        FarmHeroes.Clear();
        foreach (var (id, level, awakened) in heroes.OrderByDescending(hero => hero.Level))
            FarmHeroes.Add(new AutoFarmHeroRow { Id = id, Level = level, Awakened = awakened });
        Raise(nameof(HasFarmRoster));
    }

    /// <summary>Replaces the army of the session with what the server sent.</summary>
    public void SetFarmArmy(IEnumerable<(uint Id, ulong Count)> troops)
    {
        FarmArmy.Clear();
        foreach (var (id, count) in troops.Where(troop => troop.Count > 0).OrderByDescending(troop => troop.Count))
            FarmArmy.Add(new AutoFarmTroopRow { Id = id, Count = count });
        Raise(nameof(HasFarmRoster));
    }

    /// <summary>Replaces the special-vehicle list with what the server just sent.</summary>
    public void SetFarmSpecialVehicles(IEnumerable<uint> vehicleIds)
    {
        FarmSpecialVehicles.Clear();
        foreach (var id in vehicleIds.Distinct().OrderBy(id => id))
            FarmSpecialVehicles.Add(new AutoFarmSpecialVehicleRow { Id = id });
        SpecialVehiclesKnown = true;
        Raise(nameof(SpecialVehiclesKnown));
        Raise(nameof(HasFarmRoster));
    }

    /// <summary>The session ended: its heroes and army are gone with it.</summary>
    public void ResetFarmRoster()
    {
        FarmHeroes.Clear();
        FarmArmy.Clear();
        FarmSpecialVehicles.Clear();
        SpecialVehiclesKnown = false;
        Raise(nameof(SpecialVehiclesKnown));
        Raise(nameof(HasFarmRoster));
    }

    /// <summary>True while the account is not connected, so the forms can say so.</summary>
    public bool ShowOfflineHint => !IsConnected;

    /// <summary>Completed when the backend reports the outcome of a connect attempt.</summary>
    public TaskCompletionSource<bool>? ConnectionAttempt { get; set; }

    /// <summary>Completed when the backend reports the outcome of an alliance action.</summary>
    public TaskCompletionSource<GuildActionResult>? GuildActionAttempt { get; set; }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Raise(propertyName);
        return true;
    }

    private void Raise(string? propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName is not (nameof(IsConnected) or nameof(IsConnecting)))
            return;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActionText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowGuildStatus)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowPlayerInfo)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowOfflineHint)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BountyChipText)));
    }

    /// <summary>Refreshes the texts that depend on the language of the window.</summary>
    public void RefreshLocalizedText()
    {
        Raise(nameof(DisplayName));
        Raise(nameof(StatusText));
        Raise(nameof(ActionText));
        Raise(nameof(GuildStatusText));
        Raise(nameof(BountyChipText));
        Raise(nameof(BountyChipTip));
        Raise(nameof(AutoSpinLabel));
        Raise(nameof(TransportTip));
        Raise(nameof(FarmRunningTip));
        Raise(nameof(CityGrowthButtonText));
        Raise(nameof(CityGrowthTip));
        Raise(nameof(GrowUpTip));
        Raise(nameof(RefineryTip));
        Raise(nameof(FarmChipText));
        Raise(nameof(FarmChipTip));
        Raise(nameof(FarmSlotStatuses));
        foreach (var status in _farmSlotStatuses)
            status.RefreshLocalizedText();
        RaiseBagTexts();
        foreach (var stack in BagStacks)
            stack.RefreshLocalizedText();
    }

    /// <summary>Short form of a big number: 1.2M, 845K, 12,300.</summary>
    private static string Compact(ulong value)
    {
        var culture = CultureInfo.InvariantCulture;
        if (value >= 1_000_000_000)
            return (value / 1_000_000_000d).ToString("0.##", culture) + "B";
        if (value >= 1_000_000)
            return (value / 1_000_000d).ToString("0.##", culture) + "M";
        if (value >= 10_000)
            return (value / 1_000d).ToString("0.#", culture) + "K";
        return value.ToString("N0", culture);
    }

    private static string Full(ulong value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
