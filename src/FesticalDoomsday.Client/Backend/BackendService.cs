using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Backend;

/// <summary>One command received from the user interface.</summary>
internal sealed class BackendCommand
{
    public string Action { get; init; } = string.Empty;
    public string? Account { get; init; }
    public string? CapturePath { get; init; }
    public string? CustomServerHost { get; init; }
    public bool? Enabled { get; init; }
    public string? Mode { get; init; }
    public ulong? GuildId { get; init; }
    public string? GuildName { get; init; }
    public uint? ItemId { get; init; }
    public uint? Count { get; init; }
    public ulong? TargetId { get; init; }
    public uint? SubType { get; init; }
    public ulong? Amount { get; init; }
    public JsonElement? FarmPlan { get; init; }

    public static BackendCommand? Parse(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            return new BackendCommand
            {
                Action = GetString(root, "action") ?? string.Empty,
                Account = GetString(root, "account"),
                CapturePath = GetString(root, "capture_path"),
                CustomServerHost = GetString(root, "custom_server_host"),
                Enabled = root.TryGetProperty("enabled", out var enabled) &&
                         enabled.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? enabled.GetBoolean()
                    : null,
                Mode = GetString(root, "mode"),
                GuildId = root.TryGetProperty("guild_id", out var guildId) &&
                          guildId.ValueKind == JsonValueKind.Number &&
                          guildId.TryGetUInt64(out var id)
                    ? id
                    : null,
                GuildName = GetString(root, "guild_name"),
                ItemId = ReadUInt(root, "item_id"),
                Count = ReadUInt(root, "count"),
                TargetId = ReadULong(root, "target_id"),
                SubType = ReadUInt(root, "sub_type"),
                Amount = ReadULong(root, "amount"),
                FarmPlan = root.TryGetProperty("plan", out var farmPlan) &&
                           farmPlan.ValueKind == JsonValueKind.Object
                    ? farmPlan.Clone()
                    : null
            };
        }
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            return null;
        // A JSON null has to stay null: "no custom server" is signalled by a
        // null custom_server_host, and an empty string would be read as a
        // custom server request with an empty host.
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private static ulong? ReadULong(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetUInt64(out var number) => number,
            JsonValueKind.String when ulong.TryParse(value.GetString(), out var number) => number,
            _ => null
        };
    }

    private static uint? ReadUInt(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetUInt32(out var number) => number,
            JsonValueKind.String when uint.TryParse(value.GetString(), out var number) => number,
            _ => null
        };
    }
}

/// <summary>
/// BackendService.cs - the shared backend that serves every account.
///
/// The wire codec (Protocol.cs) and the socket client (GameClient.cs) mirror
/// the Python originals; only the orchestration changed. Instead of one
/// interpreter per account, this service keeps every account connection inside
/// a single process:
///
///   * one worker thread per account   - commands for an account stay ordered,
///   * one receiver thread per account - only while that account is connected,
///   * one output lock                 - JSON lines from all threads stay intact.
///
/// Commands arrive as JSON lines and every event is emitted as a JSON line that
/// carries an "account" id, which is the account JSON path supplied by the
/// client. Ported from wpf_backend.py.
/// </summary>
internal sealed class BackendService : IDisposable
{
    // The human-like alliance help pacing, and the mode names the speed picker
    // in the UI sends down. "human" keeps the game-looking cadence, "fast"
    // randomizes a short delay, "instant" sends as soon as the list arrives.
    private const string AllianceHelpModeHuman = "human";
    private const string AllianceHelpModeFast = "fast";
    private const string AllianceHelpModeInstant = "instant";
    private const double AllianceListRequestInterval = 2.0;
    private const double AllianceHelpCooldown = 5.0;
    private const double AllianceHelpFastMinDelay = 0.1;
    private const double AllianceHelpFastMaxDelay = 0.5;
    private const double GuildRefreshInterval = 20.0;

    private static readonly Dictionary<(string Host, int Port), int> KnownGameServerPortOffsets = new()
    {
        [("34.187.190.254", 10294)] = -710,
        [("34.187.190.254", 22475)] = 11470,
        [("34.187.190.254", 22474)] = 11470,
        [("34.187.190.254", 22355)] = 11350,
        [("34.187.190.254", 22724)] = 11720,
        [("34.187.190.254", 22725)] = 11720
    };

    private readonly BlockingCollection<string> _commands = new();
    private readonly ConcurrentDictionary<string, Account> _accounts = new();
    private readonly object _outputLock = new();
    private readonly object _accountsLock = new();
    private Thread? _mainThread;
    private volatile bool _running;
    private bool _disposed;

    /// <summary>Raised for every event; the payload is one JSON line.</summary>
    public event Action<string>? Output;

    public bool IsRunning => _running;

    public void Start()
    {
        if (_running)
            return;
        _running = true;
        _mainThread = new Thread(MainLoop) { IsBackground = true, Name = "backend-commands" };
        _mainThread.Start();
        Emit("ready", null);
    }

    /// <summary>Queue one command (a JSON line) for the backend.</summary>
    public void Send(string line)
    {
        try
        {
            _commands.Add(line);
        }
        catch (ObjectDisposedException)
        {
            // The backend is shutting down.
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _running = false;
        try
        {
            _commands.CompleteAdding();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _mainThread?.Join(2000);
        }
        catch (Exception)
        {
            // Nothing else to do while tearing down.
        }

        ShutdownAll();
        _commands.Dispose();
    }

    // --------------------------------------------------------------------------
    // output
    // --------------------------------------------------------------------------
    private void Emit(string kind, string? account, JsonObject? data = null)
    {
        var payload = new JsonObject { ["type"] = kind };
        if (account is not null)
            payload["account"] = account;
        if (data is not null)
        {
            foreach (var property in data.ToList())
                payload[property.Key] = property.Value?.DeepClone();
        }

        string line;
        try
        {
            line = payload.ToJsonString();
        }
        catch (Exception)
        {
            return;
        }

        // The whole emission is serialized so that events from all accounts
        // reach the interface in the order they were produced.
        lock (_outputLock)
        {
            Output?.Invoke(line);
        }
    }

    // --------------------------------------------------------------------------
    // command loop
    // --------------------------------------------------------------------------
    private void MainLoop()
    {
        try
        {
            foreach (var line in _commands.GetConsumingEnumerable())
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                var command = BackendCommand.Parse(line);
                if (command is null)
                {
                    Emit("error", null, new JsonObject { ["message"] = "Invalid backend command." });
                    continue;
                }

                if (command.Action == "shutdown")
                    break;
                if (command.Action == "ping")
                {
                    Emit("pong", null);
                    continue;
                }

                if (string.IsNullOrEmpty(command.Account))
                {
                    Emit("error", null, new JsonObject { ["message"] = "Backend command is missing an account id." });
                    continue;
                }

                if (command.Action == "connect")
                {
                    GetAccount(command.Account).Enqueue(command);
                    continue;
                }

                if (command.Action == "remove")
                {
                    if (!RemoveAccount(command.Account))
                        Emit("error", command.Account, new JsonObject { ["message"] = "Unknown account." });
                    continue;
                }

                var account = FindAccount(command.Account);
                if (account is null)
                {
                    Emit("error", command.Account,
                        new JsonObject { ["message"] = "Unknown account; connect it first." });
                    continue;
                }

                account.Enqueue(command);
            }
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            ShutdownAll();
        }
    }

    private Account GetAccount(string accountId)
    {
        lock (_accountsLock)
        {
            if (_accounts.TryGetValue(accountId, out var account))
                return account;
            account = new Account(accountId, Emit);
            _accounts[accountId] = account;
            return account;
        }
    }

    private Account? FindAccount(string accountId)
    {
        lock (_accountsLock)
        {
            return _accounts.GetValueOrDefault(accountId);
        }
    }

    private bool RemoveAccount(string accountId)
    {
        Account? account;
        lock (_accountsLock)
        {
            if (!_accounts.TryGetValue(accountId, out account))
                return false;
            _accounts.TryRemove(accountId, out _);
        }

        account?.Shutdown();
        return true;
    }

    private void ShutdownAll()
    {
        List<Account> accounts;
        lock (_accountsLock)
        {
            accounts = _accounts.Values.ToList();
        }

        foreach (var account in accounts)
            account.Shutdown();
    }

    // --------------------------------------------------------------------------
    // helpers shared by every account
    // --------------------------------------------------------------------------
    internal static (string Host, int Port) SplitHostPort(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains(':'))
            throw new ArgumentException("Invalid server address in capture.", nameof(value));
        var index = value.LastIndexOf(':');
        var host = value[..index];
        var portText = value[(index + 1)..];
        if (!int.TryParse(portText, out var port))
            throw new ArgumentException("Invalid server address in capture.", nameof(value));
        return (host, port);
    }

    /// <summary>
    /// Captured LoginServer first, then the game's other known login routes.
    /// A capture freezes the LoginServer that was reachable on the recording
    /// network. On another network that address can be blocked even though the
    /// rest of the game is fine, so fall back to the other routes from the
    /// game's own server_config.
    /// </summary>
    internal static List<(string Host, int Port)> LoginServerCandidates(string value)
    {
        var (host, port) = SplitHostPort(value);
        var candidates = new List<(string, int)> { (host, port) };
        foreach (var candidate in EdgeRoute.LoginServers)
        {
            if (!candidates.Contains(candidate))
                candidates.Add(candidate);
        }

        return candidates;
    }

    internal static string NormalizeCustomServerHost(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Custom server host must be a non-empty hostname or IP address.");
        var host = value.Trim();
        if (host.StartsWith('[') && host.EndsWith(']'))
            host = host[1..^1];
        if (IPAddress.TryParse(host, out var address))
            return address.ToString();
        const string label = @"[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?";
        if (host.Length > 253 || !Regex.IsMatch(host, $"^{label}(?:\\.{label})*\\.?$"))
            throw new ArgumentException("Custom server must be a hostname or IP address without a port.");
        return host;
    }

    internal static (string Host, int Port) CustomServerEndpoint(JsonElement capture, string value)
    {
        var host = NormalizeCustomServerHost(value);
        if (!capture.TryGetProperty("game_server", out var captured) || captured.ValueKind != JsonValueKind.String ||
            string.IsNullOrEmpty(captured.GetString()))
        {
            throw new ArgumentException("Custom server mode requires a GameServer port in the account JSON.");
        }

        var (_, port) = SplitHostPort(captured.GetString()!);
        if (port is <= 0 or > 65535)
            throw new ArgumentException("Account JSON contains an invalid GameServer port.");
        return (host, port);
    }

    /// <summary>
    /// Return the (host, port) for the GameServer the real client would use.
    /// The LoginServer's NetAddress is a private address; the client rewrites it
    /// with the game's vn_server_edge table (kingdom to edge host, edge base
    /// port). We do the same instead of hard-coding an IP from an old capture.
    /// </summary>
    internal static (string Host, int Port) ResolveGameServerAddress(JsonElement capture, LsLoginReply session,
        EdgeTable? table)
    {
        string? capturedAddress = null;
        if (capture.TryGetProperty("game_server", out var gameServer) &&
            gameServer.ValueKind == JsonValueKind.String)
        {
            capturedAddress = gameServer.GetString();
        }

        var netIp = session.NetIp;
        var netPort = session.NetPort;
        if (!string.IsNullOrEmpty(netIp) && netPort is not null)
        {
            if (EdgeRoute.IsGlobalIp(netIp))
                return (netIp, netPort.Value);
            try
            {
                var route = EdgeRoute.RouteFor(netIp, netPort.Value, (long?)session.KingdomId, table);
                return (route.Host, route.Port);
            }
            catch (Exception)
            {
                // Fall through to the captured address.
            }

            if (string.IsNullOrEmpty(capturedAddress))
                throw new ArgumentException(
                    "LoginServer assigned a non-public GameServer address and no edge route was found.");

            var (capturedHost, capturedPort) = SplitHostPort(capturedAddress);
            int? portOffset = null;
            if (capture.TryGetProperty("ls_reply", out var replyElement) &&
                replyElement.ValueKind == JsonValueKind.Object &&
                replyElement.TryGetProperty("net_port", out var netPortValue) &&
                netPortValue.ValueKind == JsonValueKind.Number &&
                netPortValue.TryGetInt32(out var capturedNetPort) &&
                capturedNetPort is > 0 and <= 65535)
            {
                portOffset = capturedPort - capturedNetPort;
            }
            else
            {
                KnownGameServerPortOffsets.TryGetValue((capturedHost, capturedPort), out var known);
                if (known != 0 || KnownGameServerPortOffsets.ContainsKey((capturedHost, capturedPort)))
                    portOffset = known;
            }

            if (portOffset is not null)
            {
                var publicPort = netPort.Value + portOffset.Value;
                if (publicPort is <= 0 or > 65535)
                    throw new ArgumentException("LoginServer GameServer port could not be mapped to a valid public port.");
                return (capturedHost, publicPort);
            }

            return SplitHostPort(capturedAddress);
        }

        if (!string.IsNullOrEmpty(capturedAddress))
        {
            // Old captures have no NetAddress, but the kingdom is enough to
            // replace a frozen edge IP with the current edge hostname.
            if (session.KingdomId is not null && table is not null &&
                table.ByKingdom.TryGetValue((long)session.KingdomId.Value, out var row))
            {
                var (_, port) = SplitHostPort(capturedAddress);
                return (row.EdgeHost, port);
            }

            return SplitHostPort(capturedAddress);
        }

        throw new ArgumentException("LoginServer and capture did not provide a GameServer address.");
    }

    /// <summary>Find the alliance whose TAG (or [TAG]Name) matches the user's input.</summary>
    internal static GuildInfo FindSearchedGuild(string name, List<GuildInfo> guilds)
    {
        var value = name.Trim();
        if (value.Length == 0)
            throw new ArgumentException("Enter an Alliance TAG.");
        var taggedMatch = Regex.Match(value, @"\[([^\]]+)\]\s*(.+)");
        List<GuildInfo> matches;
        if (taggedMatch.Success)
        {
            var expectedTag = taggedMatch.Groups[1].Value;
            var expectedName = taggedMatch.Groups[2].Value;
            matches = guilds
                .Where(guild => string.Equals(guild.ShortName, expectedTag, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(guild.Name, expectedName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        else
        {
            matches = guilds
                .Where(guild => string.Equals(guild.ShortName, value, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var unique = matches.GroupBy(guild => guild.Id).Select(group => group.First()).ToList();
        if (unique.Count == 0)
            throw new ArgumentException("No exact Alliance TAG/name match was found in the server's search results.");
        if (unique.Count > 1)
            throw new ArgumentException("More than one Alliance matched this TAG; enter the exact [TAG]Name.");
        return unique[0];
    }

    // --------------------------------------------------------------------------
    // one account
    // --------------------------------------------------------------------------
    private sealed class Account
    {
        private readonly Action<string, string?, JsonObject?> _emit;
        private readonly BlockingCollection<BackendCommand> _queue = new();
        private readonly BlockingCollection<(ushort Opcode, byte[] Body)> _guildReplies = new();
        private readonly object _helpLock = new();
        private readonly Thread _worker;

        private volatile GameClient? _game;
        private Thread? _reader;
        private volatile bool _stopReader;
        private bool _helpEnabled;
        private string _helpMode = AllianceHelpModeHuman;
        private double _lastListRequest;
        private double _lastHelpRequest;
        private double _lastGuildRequest;
        private readonly object _guildLock = new();
        private GuildState _guild = GuildState.Unknown;

        // ---- Bounty (Battle Royale) auto start ------------------------------
        private readonly object _bountyLock = new();
        private readonly List<HeroRecord> _heroes = new();
        private readonly List<TroopRecord> _troops = new();
        private EatChickenArmy? _bountySavedArmy;
        private EatChickenArmy? _bountyArmy;
        private BountyPhase _bountyPhase = BountyPhase.Off;
        private double _bountyNextAction;
        private int _bountyError;
        private int _bountyFailures;
        private ulong _bountyRegionId;
        private volatile bool _bountyAuto;
        private Thread? _bountyWorker;
        private volatile bool _bountyWorkerStop;

        /// <summary>
        /// Set when the game answered a Bounty registration with error 14000: the
        /// account is below the mode's power requirement (or owns no usable
        /// hero/troop). From then on this account stays Bounty OFF instead of
        /// hammering the server, while every other account keeps starting matches.
        /// A fresh connection clears it, so a fixed account may try again.
        /// </summary>
        private volatile bool _bountyUnavailable;

        // ---- account identity and bag resources -----------------------------
        private readonly object _playerLock = new();
        private PlayerBaseInfo? _playerBase;

        // ---- Trading Post (sending resources to another Commander) ----------
        /// <summary>Every castle of the loaded view, by player id.</summary>
        private readonly object _transportLock = new();
        private readonly Dictionary<ulong, WorldCastle> _castles = new();
        private uint _tradingPostLevel;
        private bool _tradingPostKnown;
        private bool _cityInfoRequested;

        // ---- Auto Farm ------------------------------------------------------
        /// <summary>
        /// The create-march reply code the server sends when it refuses the
        /// formation itself. Verified live: the same node and troops are
        /// accepted with a free main hero and rejected with one that is
        /// already leading another march.
        /// </summary>
        private const int HeroBusyMarchErrorCode = 5017;

        /// <summary>
        /// The create-march reply code the server sends when the slot's
        /// <em>army</em> is still inside its previous march (the hero-busy
        /// check's troop counterpart). Verified live (2026-11-29, the
        /// fullgether capture): the real client re-marches the same node
        /// minutes apart and is accepted every time — the refusal only ever
        /// fired for a dispatch sent while the previous march was still out.
        /// Like 5017 this says nothing about the target node, so the node
        /// must stay a candidate and the slot retries flat.
        /// </summary>
        private const int ArmyBusyMarchErrorCode = 5043;

        private readonly object _farmLock = new();
        private readonly object _farmDispatchLock = new();
        private readonly FarmNodeCache _farmNodes = new();
        private readonly FarmTargetLedger _farmTargets = new();
        private readonly FarmReplyGate _farmReplyGate = new();
        private readonly FarmMapRefreshTracker _farmMapRefresh = new();
        private readonly AutoResetEvent _farmWake = new(false);
        private AutoFarmPlanPayload? _farmPlan;
        private Thread? _farmWorker;
        private volatile bool _farmWorkerStop = true;
        private ulong _farmPlayerId;
        private ulong _farmRegionId;
        private uint _farmKingdomId;
        private long _farmCastleX;
        private long _farmCastleY;
        private bool _farmHasCastlePosition;
        private bool _farmMarchOutcomeUnknown;
        private readonly HashSet<int> _farmOutcomeUnknownSlots = new();
        private readonly HashSet<int> _farmRecalledSlots = new();
        private readonly Dictionary<ulong, (int Slot, DateTime SentAtUtc)> _farmMarchEntities = new();
        private DateTime _farmLastMapRequestUtc = DateTime.MinValue;
        private DateTime _farmLastMapRejectionUtc = DateTime.MinValue;
        private int _farmLastMapError;
        private DateTime _farmLastMapNoticeUtc = DateTime.MinValue;
        private DateTime _farmWaitingMapSinceUtc = DateTime.MinValue;
        private bool _farmMapUnknownReported;
        private DateTime _farmLastNoNodeNoticeUtc = DateTime.MinValue;
        private readonly Dictionary<int, DateTime> _farmLastIssueUtc = new();

        // ---- human simulator ------------------------------------------------
        /// <summary>The shortest pause the human simulator takes after a return.</summary>
        private const int HumanSimWaitMinSeconds = 5;
        /// <summary>The longest pause the human simulator takes after a return.</summary>
        private const int HumanSimWaitMaxSeconds = 30;
        /// <summary>
        /// Per slot: the earliest moment the human simulator allows the next
        /// dispatch. Armed when the march resolves as returned (the node freed,
        /// or the march's own home stop); cleared on the dispatch it gates.
        /// </summary>
        private readonly Dictionary<int, DateTime> _farmHumanSimDispatchAt = new();

        /// <summary>The transport the UI asked for, so its reply can name it.</summary>
        private readonly object _carriageLock = new();
        private ulong? _carriageTarget;
        private uint _carriageSubType;
        private ulong _carriageAmount;
        private ulong _carriageTargetEntity;
        private ulong _capacityQueryTarget;

        // ---- Bounty turntable (the wheel) -----------------------------------
        private readonly object _spinLock = new();
        private volatile bool _autoSpin;
        private Thread? _spinWorker;
        private volatile bool _spinWorkerStop;
        private TaskCompletionSource<BountyTurntableReply>? _spinPending;
        private uint _turntableActivityId = Protocol.BountyTurntableActivityId;
        private bool _turntableActivityFromServer;
        private string _spinStateName = "off";

        // ---- account totals ------------------------------------------------
        private readonly object _itemLock = new();
        /// <summary>Every stack the bag notice reported, item id to count.</summary>
        private readonly Dictionary<uint, ulong> _bagItems = new();
        private bool _bagKnown;
        private ulong _bountyTickets;
        private ulong _bountyTicketLastReward;
        private bool _bountyTicketKnown;
        /// <summary>
        /// Bumped every time the server states the Bounty Ticket balance. A turn
        /// of the wheel compares it before and after the draw: when it moved,
        /// the server already published the new balance and the client must not
        /// book the cost a second time.
        /// </summary>
        private ulong _ticketSeq;
        private ulong _totalHelps;

        private enum BountyPhase
        {
            Off,
            NeedInfo,
            Ready,
            Registering,
            Pairing,
            InBattle,
            Ended,
            Failed,
            Maintenance
        }

        public Account(string id, Action<string, string?, JsonObject?> emit)
        {
            Id = id;
            _emit = emit;
            _worker = new Thread(RunCommands) { IsBackground = true, Name = $"cmd-{id}" };
            _worker.Start();
        }

        public string Id { get; }

        public void Enqueue(BackendCommand command)
        {
            try
            {
                _queue.Add(command);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void RunCommands()
        {
            try
            {
                foreach (var command in _queue.GetConsumingEnumerable())
                {
                    try
                    {
                        Execute(command);
                    }
                    catch (Exception exception)
                    {
                        // One bad command must not kill the account.
                        _emit("error", Id, new JsonObject { ["message"] = exception.Message });
                    }
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void Execute(BackendCommand command)
        {
            switch (command.Action)
            {
                case "connect":
                    Connect(command.CapturePath ?? string.Empty, command.CustomServerHost);
                    break;
                case "disconnect":
                    Disconnect();
                    break;
                case "alliance_auto_help":
                    SetAllianceAutoHelp(command.Enabled);
                    break;
                case "alliance_help_mode":
                    SetAllianceHelpMode(command.Mode);
                    break;
                case "bounty_auto":
                    SetBountyAuto(command.Enabled);
                    break;
                case "bounty_spin":
                    SetAutoSpin(command.Enabled);
                    break;
                case "guild_refresh":
                    RequestGuildState();
                    break;
                case "guild_join":
                    PerformGuildAction("join", command.GuildId, null);
                    break;
                case "guild_join_by_name":
                    PerformGuildAction("join_by_name", null, command.GuildName);
                    break;
                case "guild_leave":
                    PerformGuildAction("leave", null, null);
                    break;
                case "bag_items":
                    EmitBagItems();
                    break;
                case "item_use":
                    UseItem(command.ItemId, command.Count);
                    break;
                case "transport_info":
                    EmitTransportInfo();
                    break;
                case "transport_capacity":
                    RequestTransportCapacity(command.TargetId);
                    break;
                case "transport_send":
                    SendTransport(command.TargetId, command.SubType, command.Amount);
                    break;
                case "farm_plan":
                    SetAutoFarmPlan(command.FarmPlan);
                    break;
                case "farm_state":
                    EmitAutoFarmState();
                    break;
                case "farm_recall":
                    RecallFarmMarch(command.SubType.HasValue ? (int)command.SubType.Value : -1);
                    break;
                case "farm_resume":
                    ResumeFarmSlot(command.SubType.HasValue ? (int)command.SubType.Value : -1);
                    break;
                default:
                    throw new ArgumentException("Unknown backend command.");
            }
        }

        /// <summary>
        /// Writes one console line. The level is checked first, so with logging
        /// off no JSON is built and nothing is serialized or sent to the window.
        /// </summary>
        private void Log(string message, string level = "info")
        {
            if (!AppLog.Allows(level))
                return;
            _emit("log", Id, new JsonObject { ["level"] = level, ["message"] = message });
        }

        // ---- alliance membership -------------------------------------------

        private GuildState GetGuildState()
        {
            lock (_guildLock)
            {
                return _guild;
            }
        }

        private void EmitGuildState(GuildState state)
        {
            _emit("guild_state", Id, new JsonObject
            {
                ["known"] = state.Known,
                ["in_guild"] = state.InGuild,
                ["guild_id"] = state.GuildId is null ? null : JsonValue.Create(state.GuildId.Value),
                ["guild_name"] = state.DisplayName,
                ["guild_short_name"] = state.ShortName,
                ["position"] = JsonValue.Create(state.Position),
                ["error_code"] = state.ErrorCode
            });
        }

        /// <summary>
        /// Record a fresh Alliance membership. The game only returns the assist
        /// list while the account is in an Alliance (error 1302 otherwise), and
        /// leaving/joining does not repair an already-broken session. Tracking
        /// the state lets Auto Help pause while guildless and resume the moment
        /// the server confirms a join, without reconnecting the account.
        /// </summary>
        private void SetGuildState(GuildState state, string source)
        {
            if (!state.Known)
                return;

            GuildState previous;
            lock (_guildLock)
            {
                previous = _guild;
                _guild = state;
            }

            var changed = !previous.Known || previous.GuildId != state.GuildId ||
                          !string.Equals(previous.Name, state.Name, StringComparison.Ordinal) ||
                          !string.Equals(previous.ShortName, state.ShortName, StringComparison.Ordinal);
            if (!changed)
                return;
            EmitGuildState(state);

            if (state.InGuild)
            {
                Log($"Alliance state ({source}): {state.DisplayName}" +
                    (state.GuildId is > 0 ? $" (ID {state.GuildId})." : "."));
                lock (_helpLock)
                {
                    _lastListRequest = 0.0;
                    _lastHelpRequest = 0.0;
                }

                if (IsHelpEnabled())
                {
                    EmitHelpState("waiting", true);
                    RequestAllianceAssistList(force: true);
                }
            }
            else
            {
                Log("Alliance state: this account is not in an Alliance. " +
                    "Alliance Auto Help will wait until it joins one.", "warn");
                if (IsHelpEnabled())
                    EmitHelpState("no_guild", true);
            }
        }

        private bool IsHelpEnabled()
        {
            lock (_helpLock)
            {
                return _helpEnabled;
            }
        }

        /// <summary>Ask the server for the current Alliance, answered as 0x2741.</summary>
        private void RequestGuildState(bool force = false)
        {
            GameClient? game;
            lock (_guildLock)
            {
                var now = Monotonic.Now;
                if (!force && now - _lastGuildRequest < GuildRefreshInterval)
                    return;
                _lastGuildRequest = now;
                game = _game;
            }

            if (game is null)
                return;
            try
            {
                game.Send(Protocol.BuildGuildBaseInfoRequest());
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
            {
                // The reader reports a real disconnect; a failed refresh is harmless.
            }
        }

        /// <summary>
        /// Synchronous Alliance query used while the connection is still being
        /// established (the reader thread is not running yet, so Recv is safe).
        /// </summary>
        private GuildState? QueryGuildState(GameClient game, double timeout = 3.0)
        {
            try
            {
                game.Send(Protocol.BuildGuildBaseInfoRequest());
                var (body, _) = game.WaitFor(Protocol.GuildBaseInfoReply, timeout);
                return Protocol.ParseGuildBaseInfoReply(body);
            }
            catch (Exception exception) when (exception is TimeoutException or ProtocolError or IOException
                                               or SocketException or ObjectDisposedException)
            {
                return null;
            }
        }

        private void ScheduleGuildRefresh(double seconds = 1.5)
        {
            var game = _game;
            if (game is null)
                return;
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds));
                if (!ReferenceEquals(_game, game))
                    return;
                try
                {
                    game.Send(Protocol.BuildGuildBaseInfoRequest());
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                                   or SocketException)
                {
                }
            });
        }

        private void StoreHeroes(List<HeroRecord> heroes)
        {
            if (heroes.Count == 0)
                return;
            HeroRecord[] roster;
            lock (_bountyLock)
            {
                foreach (var hero in heroes)
                {
                    var index = _heroes.FindIndex(existing => existing.Id == hero.Id);
                    if (index >= 0)
                        _heroes[index] = hero;
                    else
                        _heroes.Add(hero);
                }

                roster = _heroes.ToArray();
            }

            // The Auto Farm panel lists exactly these heroes.
            var rows = new JsonArray();
            foreach (var hero in roster)
            {
                rows.Add(new JsonObject
                {
                    ["id"] = JsonValue.Create(hero.Id),
                    ["level"] = JsonValue.Create(hero.Level),
                    ["awakened"] = hero.Awakened
                });
            }

            _emit("heroes", Id, new JsonObject { ["heroes"] = rows });
        }

        private void StoreTroops(List<TroopRecord> troops)
        {
            if (troops.Count == 0)
                return;
            TroopRecord[] roster;
            lock (_bountyLock)
            {
                foreach (var troop in troops)
                {
                    var index = _troops.FindIndex(existing => existing.Id == troop.Id);
                    if (index >= 0)
                        _troops[index] = troop;
                    else
                        _troops.Add(troop);
                }

                roster = _troops.ToArray();
            }

            // The Auto Farm panel lists exactly these stacks, vehicles included.
            var rows = new JsonArray();
            foreach (var troop in roster)
            {
                if (troop.Count == 0)
                    continue;
                rows.Add(new JsonObject
                {
                    ["id"] = JsonValue.Create(troop.Id),
                    ["count"] = JsonValue.Create(troop.Count)
                });
            }

            _emit("army", Id, new JsonObject { ["troops"] = rows });
        }

        // ---- Bounty Tickets (the Bounty Ground payout) ----------------------

        /// <summary>
        /// The full item list that arrives at login. The Bounty Ticket entry in
        /// it is the balance the card shows on the coin.
        /// </summary>
        private void StoreItems(List<ItemRecord> items)
        {
            ulong tickets = 0;
            foreach (var item in items)
            {
                if (item.Id == Protocol.BountyTicketItemId)
                    tickets = item.Count;
            }

            bool hadBalance;
            bool rewardPaid;
            lock (_itemLock)
            {
                _bagItems.Clear();
                foreach (var item in items)
                    _bagItems[item.Id] = item.Count;
                _bagKnown = true;

                hadBalance = _bountyTicketKnown;
                rewardPaid = hadBalance && tickets > _bountyTickets;
                // A balance that did not grow is not a payout, so the green +N
                // badge of the last match has to go with it.
                _bountyTicketLastReward = rewardPaid ? tickets - _bountyTickets : 0;

                _bountyTickets = tickets;
                _bountyTicketKnown = true;
                _ticketSeq++;
            }

            EmitBountyTickets(rewardPaid ? "reward" : hadBalance ? "update" : "login");
            EmitBagItems();
        }

        /// <summary>
        /// One Bounty Ticket stack changed. Every Bounty Ground match pays these
        /// by placement (the weakest finish still pays one), so a growth here is
        /// the reward of the match that just ended.
        /// </summary>
        private void StoreItemUpdate(ItemRecord item)
        {
            lock (_itemLock)
            {
                if (item.Count == 0)
                    _bagItems.Remove(item.Id);
                else
                    _bagItems[item.Id] = item.Count;
            }

            EmitBagItem(item.Id, item.Count);

            if (item.Id != Protocol.BountyTicketItemId)
                return;

            bool hadBalance;
            bool rewardPaid;
            lock (_itemLock)
            {
                hadBalance = _bountyTicketKnown;
                rewardPaid = hadBalance && item.Count > _bountyTickets;
                // Spent tickets (or any balance that did not grow) mean the
                // last payout badge is no longer the reward of this turn.
                _bountyTicketLastReward = rewardPaid ? item.Count - _bountyTickets : 0;

                _bountyTickets = item.Count;
                _bountyTicketKnown = true;
                _ticketSeq++;
            }

            EmitBountyTickets(rewardPaid ? "reward" : "update");
        }

        /// <summary>The whole bag, asked for when a bag form opens.</summary>
        private void EmitBagItems()
        {
            bool known;
            KeyValuePair<uint, ulong>[] items;
            lock (_itemLock)
            {
                known = _bagKnown;
                items = _bagItems.ToArray();
            }

            var array = new JsonArray();
            Array.Sort(items, (left, right) => left.Key.CompareTo(right.Key));
            foreach (var (id, count) in items)
            {
                array.Add(new JsonObject
                {
                    ["id"] = id,
                    ["count"] = JsonValue.Create(count)
                });
            }

            _emit("bag_items", Id, new JsonObject
            {
                ["known"] = known,
                ["items"] = array
            });
        }

        /// <summary>One stack changed: the bag form updates its tile in place.</summary>
        private void EmitBagItem(uint id, ulong count)
        {
            _emit("bag_item", Id, new JsonObject
            {
                ["id"] = id,
                ["count"] = JsonValue.Create(count)
            });
        }

        /// <summary>
        /// Use a stack from the bag. The bag form only offers the four resource
        /// families (food, wood, steel, oil), whose use needs no target: the
        /// server moves the resources into the city and answers 0x2782.
        /// </summary>
        private void UseItem(uint? itemId, uint? count)
        {
            if (itemId is null or 0)
            {
                EmitItemUseFailure(0, 0, "Choose an item from the bag first.");
                return;
            }

            var game = _game;
            if (game is null)
            {
                EmitItemUseFailure(itemId.Value, 0, "Connect this account before using an item.");
                return;
            }

            ulong? available;
            bool known;
            lock (_itemLock)
            {
                known = _bagKnown;
                available = _bagItems.TryGetValue(itemId.Value, out var stored) ? stored : null;
            }

            if (known && available is null)
            {
                EmitItemUseFailure(itemId.Value, 0, "That stack is no longer in the bag of this account.");
                return;
            }

            var requested = count is null or 0 ? 1u : count.Value;
            if (available is { } inBag && requested > inBag)
                requested = inBag == 0 ? 0 : (uint)Math.Min(inBag, uint.MaxValue);
            if (requested == 0)
            {
                EmitItemUseFailure(itemId.Value, 0, "That stack is empty.");
                return;
            }

            try
            {
                game.Send(Protocol.BuildItemUseRequest(itemId.Value, requested));
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                               or SocketException or InvalidOperationException)
            {
                EmitItemUseFailure(itemId.Value, requested, $"The bag request could not be sent: {exception.Message}");
                return;
            }

            Log($"Using {requested:N0} × item {itemId.Value} from the bag.");
        }

        private void EmitItemUseFailure(uint id, uint count, string message)
        {
            _emit("item_use_result", Id, new JsonObject
            {
                ["id"] = id,
                ["count"] = count,
                ["success"] = false,
                ["error_code"] = -1,
                ["message"] = message
            });
            Log(message, "warn");
        }

        private void HandleItemUseReply(byte[] body)
        {
            ItemUseResult result;
            try
            {
                result = Protocol.ParseItemUseReply(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the bag reply: {exception.Message}", "warn");
                return;
            }

            var rewards = new JsonArray();
            foreach (var reward in result.Rewards)
            {
                rewards.Add(new JsonObject
                {
                    ["res_type"] = reward.ResType,
                    ["sub_type"] = reward.SubType,
                    ["value"] = JsonValue.Create(reward.Value)
                });
            }

            _emit("item_use_result", Id, new JsonObject
            {
                ["id"] = result.Id,
                ["count"] = result.Count,
                ["success"] = result.Success,
                ["error_code"] = result.ErrorCode,
                ["rewards"] = rewards
            });

            if (!result.Success)
                return;

            // A resource pack puts its contents into the city; the reply says
            // how much, so book that at once instead of waiting for a base
            // notice that the server does not push.
            PlayerBaseInfo? updated = null;
            lock (_playerLock)
            {
                if (_playerBase is { } info)
                {
                    var before = info;
                    foreach (var reward in result.Rewards)
                    {
                        if (reward.ResType != Protocol.BasicResourceType)
                            continue;
                        info = ShiftResource(info, reward.SubType,
                            reward.Value > (ulong)long.MaxValue ? long.MaxValue : (long)reward.Value);
                    }

                    if (!ReferenceEquals(info, before))
                    {
                        updated = info;
                        _playerBase = updated;
                    }
                }
            }

            PublishCityResources(updated);

            // The window writes the outcome line; the frame itself is enough here.
        }

        private void EmitBountyTickets(string reason)
        {
            ulong total;
            ulong lastReward;
            bool known;
            lock (_itemLock)
            {
                total = _bountyTickets;
                lastReward = _bountyTicketLastReward;
                known = _bountyTicketKnown;
            }

            if (!known)
                return;

            _emit("bounty_tickets", Id, new JsonObject
            {
                ["item_id"] = Protocol.BountyTicketItemId,
                ["tickets"] = JsonValue.Create(total),
                ["last_reward"] = JsonValue.Create(lastReward),
                ["known"] = true
            });

            if (reason == "reward")
                Log($"Bounty Ticket reward: +{lastReward:N0} (balance {total:N0}).");
            else if (reason == "login")
                Log($"Bounty Tickets: {total:N0}.");
        }

        // ---- account identity and bag resources -----------------------------

        /// <summary>
        /// The account's own base notice: name, Might (the message calls it
        /// Power) and the four bag resources. The card shows them, and the bag
        /// form reads the same numbers.
        /// </summary>
        private void StorePlayerBase(PlayerBaseInfo info)
        {
            lock (_playerLock)
            {
                _playerBase = info;
            }

            EmitPlayerBase(info);
            // The Trading Post form shows the same four numbers, so it has to
            // hear about a new base notice too.
            EmitTransportInfo();
            Log($"Account {info.Name} · Might {info.Might:N0} · bag: food {info.Food:N0}, " +
                $"wood {info.Wood:N0}, steel {info.Steel:N0}, oil {info.Oil:N0}.");
        }

        /// <summary>One resource of the base notice, moved by <paramref name="delta"/>.</summary>
        private static PlayerBaseInfo ShiftResource(PlayerBaseInfo info, uint subType, long delta)
        {
            static ulong Shift(ulong value, long delta)
            {
                if (delta >= 0)
                {
                    var gained = (ulong)delta;
                    return value > ulong.MaxValue - gained ? ulong.MaxValue : value + gained;
                }

                var lost = (ulong)(-delta);
                return value > lost ? value - lost : 0;
            }

            return subType switch
            {
                Protocol.FoodSubType => info with { Food = Shift(info.Food, delta) },
                Protocol.WoodSubType => info with { Wood = Shift(info.Wood, delta) },
                Protocol.SteelSubType => info with { Steel = Shift(info.Steel, delta) },
                Protocol.OilSubType => info with { Oil = Shift(info.Oil, delta) },
                _ => info
            };
        }

        /// <summary>
        /// Show a resource change of the city at once: the card reads
        /// player_base and the Trading Post form reads transport_info. The game
        /// pushes no "resources changed" notice, so this is what keeps the four
        /// numbers exact after a transport or a bag use; the next
        /// PlayerBaseNotice is still the final word.
        /// </summary>
        private void PublishCityResources(PlayerBaseInfo? updated)
        {
            if (updated is null)
                return;
            EmitPlayerBase(updated);
            EmitTransportInfo();
        }

        /// <summary>Move one resource of the city and publish the new numbers.</summary>
        private void ChangeCityResources(uint subType, long delta)
        {
            if (delta == 0)
                return;

            PlayerBaseInfo? updated = null;
            lock (_playerLock)
            {
                if (_playerBase is { } info)
                {
                    updated = ShiftResource(info, subType, delta);
                    _playerBase = updated;
                }
            }

            PublishCityResources(updated);
        }

        private void EmitPlayerBase(PlayerBaseInfo? info)
        {
            _emit("player_base", Id, new JsonObject
            {
                ["known"] = info is not null,
                ["player_id"] = info is null ? null : JsonValue.Create(info.PlayerId),
                ["name"] = info?.Name ?? string.Empty,
                ["level"] = info is null ? null : JsonValue.Create(info.Level),
                ["might"] = info is null ? null : JsonValue.Create(info.Might),
                ["food"] = info is null ? null : JsonValue.Create(info.Food),
                ["wood"] = info is null ? null : JsonValue.Create(info.Wood),
                ["steel"] = info is null ? null : JsonValue.Create(info.Steel),
                ["oil"] = info is null ? null : JsonValue.Create(info.Oil)
            });
        }

        // ---- Trading Post (sending resources to another Commander) ----------

        /// <summary>
        /// Asks the server for this account's own city, which is where the
        /// Trading Post level comes from. The game sends the reply as a notice
        /// (0x272C), so nothing waits for it here.
        /// </summary>
        private void RequestCityInfo(bool force = false)
        {
            var game = _game;
            if (game is null)
                return;
            if (!force && _cityInfoRequested)
                return;

            _cityInfoRequested = true;
            try
            {
                game.Send(Protocol.BuildCityInfoRequest());
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                               or SocketException or InvalidOperationException)
            {
                Log($"Could not ask for the city of this account: {exception.Message}", "warn");
            }
        }

        /// <summary>
        /// The whole Trading Post picture of this account: its level and the
        /// limits of that level, the four city resources, and every castle the
        /// session has loaded so the form can offer a receiver.
        /// </summary>
        /// <summary>
        /// The castle roster of the loaded view (0x298D). Its entity ids are what
        /// a transport truck is addressed to, so the form can only send to a
        /// Commander it has already seen on the map.
        /// </summary>
        private void HandleSyncEntities(byte[] body)
        {
            IReadOnlyList<WorldCastle> castles = Array.Empty<WorldCastle>();
            try
            {
                castles = Protocol.ParseSyncEntitiesNotice(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the castle roster: {exception.Message}", "warn");
            }

            IReadOnlyList<WorldEntity> entities = Array.Empty<WorldEntity>();
            try
            {
                // The same notice carries every map object with its position in
                // component 1, so log what the view really holds.
                entities = Protocol.ParseWorldEntities(body);
                if (entities.Count > 1)
                {
                    var kinds = entities.GroupBy(entity => entity.Kind)
                        .Select(group => $"{group.Key}x{group.Count()}")
                        .Take(8);
                    Log($"Map view: {entities.Count} entities ({string.Join(", ", kinds)}).", "debug");
                }
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the world entities: {exception.Message}", "debug");
            }

            lock (_farmLock)
            {
                var now = DateTime.UtcNow;
                foreach (var entity in entities)
                {
                    if (entity.Kind == 103)
                        _farmNodes.InsertOrMerge(entity, now);

                    if (entity.Kind == 101 &&
                        entity.PlayerId == _farmPlayerId &&
                        entity.HasPosition)
                    {
                        _farmCastleX = entity.X;
                        _farmCastleY = entity.Y;
                        _farmHasCastlePosition = true;
                    }
                }

                // Nodes deplete and despawn; anything not refreshed within the
                // TTL is dropped so it can be rediscovered as free.
                _farmNodes.EvictStale(now);
            }

            if (entities.Count > 0)
                _farmWake.Set();

            if (castles.Count == 0)
                return;

            lock (_transportLock)
            {
                foreach (var castle in castles)
                    _castles[castle.PlayerId] = castle;
            }

            EmitTransportInfo();
        }

        private void HandleIntoRegionNotice(byte[] body)
        {
            var regionId = Protocol.ParseRegionId(body);
            if (regionId == 0)
                return;
            lock (_farmLock)
                _farmRegionId = regionId;
            _farmWake.Set();
        }

        /// <summary>
        /// A 0x2798 reply always finishes a map refresh: field 99 decides whether
        /// it succeeded. A non-zero error keeps the old map — the caller must not
        /// dispatch on stale data and must retry with backoff.
        /// </summary>
        private void HandleViewMapReply(byte[] body)
        {
            ViewMapReply reply;
            try
            {
                reply = Protocol.ParseViewMapReply(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the map reply: {exception.Message}", "warn");
                _farmMapRefresh.NoteReply(success: false, errorCode: -1);
                return;
            }

            _farmMapRefresh.NoteReply(reply.Success, reply.ErrorCode);
            if (reply.Success)
                lock (_farmLock)
                    _farmNodes.EvictStale(DateTime.UtcNow);
            else
                Log($"The server rejected the map refresh (error {reply.ErrorCode}); keeping the old map view.", "warn");
        }

        /// <summary>The account's own city, which carries the Trading Post level.</summary>
        private void HandleCityInfoReply(byte[] body)
        {
            uint? level;
            try
            {
                level = Protocol.ParseTradingPostLevel(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the city of this account: {exception.Message}", "warn");
                return;
            }

            var before = _tradingPostKnown ? _tradingPostLevel : uint.MaxValue;
            _tradingPostLevel = level ?? 0;
            _tradingPostKnown = true;
            EmitTransportInfo();
            if (before == _tradingPostLevel)
                return;

            if (_tradingPostLevel == 0)
                Log("This account has no Trading Post yet, so it cannot send resources.", "warn");
            else
                Log($"Trading Post level {_tradingPostLevel} " +
                    $"({TradingPostLevels.Find(_tradingPostLevel)?.TradingLoad ?? 0:N0} per transport).");
        }

        private void EmitTransportInfo()
        {
            WorldCastle[] castles;
            uint level;
            bool known;
            lock (_transportLock)
            {
                castles = _castles.Values.ToArray();
                level = _tradingPostLevel;
                known = _tradingPostKnown;
            }

            ulong food = 0, wood = 0, steel = 0, oil = 0;
            string playerName = string.Empty;
            lock (_playerLock)
            {
                if (_playerBase is { } player)
                {
                    food = player.Food;
                    wood = player.Wood;
                    steel = player.Steel;
                    oil = player.Oil;
                    playerName = player.Name;
                }
            }

            var roster = new JsonArray();
            foreach (var castle in castles
                         .OrderBy(castle => castle.PlayerName, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(castle => castle.PlayerId))
            {
                roster.Add(new JsonObject
                {
                    ["player_id"] = JsonValue.Create(castle.PlayerId),
                    ["entity_id"] = JsonValue.Create(castle.EntityId),
                    ["name"] = castle.PlayerName,
                    ["guild"] = castle.GuildShortName
                });
            }

            var row = TradingPostLevels.Find(level);
            _emit("transport_info", Id, new JsonObject
            {
                ["known"] = known,
                ["connected"] = _game is not null,
                ["level"] = level,
                ["player_name"] = playerName,
                ["food"] = JsonValue.Create(food),
                ["wood"] = JsonValue.Create(wood),
                ["steel"] = JsonValue.Create(steel),
                ["oil"] = JsonValue.Create(oil),
                ["per_send"] = JsonValue.Create(row?.TradingLoad ?? 0),
                ["daily_supply"] = JsonValue.Create(row?.DeliveryLoad ?? 0),
                ["daily_receive"] = JsonValue.Create(row?.ReceivingLoad ?? 0),
                ["tax_permille"] = row?.TradingTax ?? 0,
                ["speed_permille"] = row?.TransportationSpeed ?? 0,
                ["targets"] = roster
            });
        }

        /// <summary>
        /// Asks the game what this account and the receiver already moved today
        /// and which Trading Post level each of them has (0x2A6E).
        /// </summary>
        private void RequestTransportCapacity(ulong? targetId)
        {
            var game = _game;
            if (game is null)
            {
                EmitTransportFailure("offline", targetId ?? 0, "Connect this account before asking for its Trading Post limits.");
                return;
            }

            if (targetId is null or 0)
            {
                EmitTransportFailure("bad_target", 0, "Enter the Commander ID of the receiver first.");
                return;
            }

            RequestCityInfo();
            _capacityQueryTarget = targetId.Value;
            try
            {
                game.Send(Protocol.BuildCarriageCapacityRequest(targetId.Value));
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                               or SocketException or InvalidOperationException)
            {
                EmitTransportFailure("send_failed", targetId.Value,
                    $"The Trading Post request could not be sent: {exception.Message}");
                return;
            }

            Log($"Checking the Trading Post limits between this account and Commander {targetId.Value}.");
        }

        /// <summary>One transport truck: the server builds the march and answers 0x2A6D.</summary>
        private void SendTransport(ulong? targetId, uint? subType, ulong? amount)
        {
            var game = _game;
            if (game is null)
            {
                EmitTransportFailure("offline", targetId ?? 0, "Connect this account before sending resources.");
                return;
            }

            if (targetId is null or 0)
            {
                EmitTransportFailure("bad_target", 0, "Enter the Commander ID of the receiver first.");
                return;
            }

            if (amount is null or 0)
            {
                EmitTransportFailure("bad_amount", targetId.Value, "Choose how many resources to send.");
                return;
            }

            var resource = subType ?? Protocol.FoodSubType;
            if (resource is not (Protocol.FoodSubType or Protocol.WoodSubType
                or Protocol.SteelSubType or Protocol.OilSubType))
            {
                EmitTransportFailure("bad_resource", targetId.Value, "That resource cannot be transported.");
                return;
            }

            uint level;
            WorldCastle? goal;
            lock (_transportLock)
            {
                level = _tradingPostLevel;
                _castles.TryGetValue(targetId.Value, out goal);
            }

            if (_tradingPostKnown && level == 0)
            {
                EmitTransportFailure("no_trading_post", targetId.Value,
                    "You have not built a Trading Post yet, so this account cannot supply resources.");
                return;
            }

            if (goal is null)
            {
                EmitTransportFailure("target_not_found", targetId.Value,
                    $"Commander {targetId.Value} is not among the castles this session loaded. " +
                    "Open the map around the receiver once so the client knows their castle.");
                return;
            }

            var row = TradingPostLevels.Find(level);
            if (row is not null && amount.Value > row.TradingLoad)
            {
                EmitTransportFailure("over_capacity", targetId.Value,
                    $"One transport carries at most {row.TradingLoad:N0}; this account has Trading Post level {level}.");
                return;
            }

            lock (_carriageLock)
            {
                _carriageTarget = targetId.Value;
                _carriageSubType = resource;
                _carriageAmount = amount.Value;
                _carriageTargetEntity = goal.EntityId;
            }

            try
            {
                game.Send(Protocol.BuildCreateCarriageRequest(0, 0, goal.EntityId, resource, amount.Value));
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                               or SocketException or InvalidOperationException)
            {
                EmitTransportFailure("send_failed", targetId.Value,
                    $"The transport could not be sent: {exception.Message}");
                return;
            }

            Log($"Sending {amount.Value:N0} to {goal.PlayerName} (Commander {goal.PlayerId}).");
        }

        private void SetAutoFarmPlan(JsonElement? farmPlanElement)
        {
            if (farmPlanElement is null || farmPlanElement.Value.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Auto Farm plan is missing.");

            var plan = farmPlanElement.Value.Deserialize<AutoFarmPlanPayload>(
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (plan is null || plan.SlotLimit > 5 || plan.Slots.Count > 5)
                throw new ArgumentException("Auto Farm plan is invalid.");
            if (plan.Slots.Select(slot => slot.Index).Distinct().Count() != plan.Slots.Count)
                throw new ArgumentException("Auto Farm plan contains duplicate slot indexes.");
            if (plan.Enabled && !plan.Slots.Any(slot => slot.Enabled))
                throw new ArgumentException("Enable at least one Auto Farm slot.");

            // A slot participates only when its composition is complete; the
            // panel leaves untouched slots half-empty and they are skipped
            // silently instead of raising errors.
            foreach (var slot in plan.Slots.Where(slot => slot.Enabled))
            {
                if (slot.Index < 0 || slot.Index >= plan.SlotLimit ||
                    slot.Resource is < 1 or > 4 ||
                    slot.NodeLevel == 0 ||
                    slot.NodeLevel > FarmCatalog.MaxNodeLevel(slot.Resource) ||
                    slot.Hero1 == 0 || slot.Hero1 == slot.Hero2 && slot.Hero2 != 0 ||
                    slot.TroopId == 0 || slot.TroopCount == 0 || slot.TroopCount > uint.MaxValue ||
                    slot.TargetPercent is < 10 or > 100)
                {
                    slot.Enabled = false;
                    Log($"Auto Farm slot {slot.Index + 1} has no complete formation (hero/troops); it is skipped.", "debug");
                }
            }

            // A hero can lead one march at a time (the server rejects the second
            // with error 5017), so two enabled slots must not plan the same hero.
            var heroOwners = new Dictionary<ulong, int>();
            foreach (var slot in plan.Slots.Where(slot => slot.Enabled))
            {
                foreach (var hero in new[] { slot.Hero1, slot.Hero2 })
                {
                    if (hero == 0)
                        continue;
                    if (heroOwners.TryGetValue(hero, out var other))
                        throw new ArgumentException(
                            $"Auto Farm slots {other + 1} and {slot.Index + 1} share hero {hero}; a hero can lead only one march.");
                    heroOwners[hero] = slot.Index;
                }
            }

            lock (_farmLock)
            {
                if (plan.Enabled && _farmMarchOutcomeUnknown)
                    throw new InvalidOperationException(
                        "A gathering dispatch has an unknown server result; reconnect before restarting Auto Farm.");
                _farmPlan = plan;
                // Start/Stop is the user's fresh intent: re-arm every recalled
                // slot so a stopped farm can restart without stale pauses.
                _farmRecalledSlots.Clear();
                // And a fresh plan restarts the human simulator's clock.
                _farmHumanSimDispatchAt.Clear();
            }

            _farmWorkerStop = !plan.Enabled;
            _farmWake.Set();
            if (!plan.Enabled)
            {
                EmitAutoFarmStatus("stopped");
                return;
            }

            if (_farmWorker is null || !_farmWorker.IsAlive)
            {
                _farmWorker = new Thread(AutoFarmLoop)
                {
                    IsBackground = true,
                    Name = $"auto-farm-{Id}"
                };
                _farmWorker.Start();
            }

            EmitAutoFarmStatus("started");
        }

        private void AutoFarmLoop()
        {
            var mapRefreshRequired = true;
            while (!_farmWorkerStop)
            {
                AutoFarmPlanPayload? plan;
                lock (_farmLock)
                    plan = _farmPlan;

                var game = _game;
                if (plan is { Enabled: true } && game is not null)
                {
                    try
                    {
                        if (mapRefreshRequired ||
                            DateTime.UtcNow - _farmLastMapRequestUtc >= TimeSpan.FromSeconds(60))
                        {
                            // Back off harder when the server actively rejects the
                            // refresh: do not re-request every 15 seconds.
                            if (_farmLastMapRejectionUtc != DateTime.MinValue &&
                                DateTime.UtcNow - _farmLastMapRejectionUtc < TimeSpan.FromSeconds(30))
                            {
                                _farmWake.Reset();
                                _farmWake.WaitOne(TimeSpan.FromSeconds(15));
                                continue;
                            }

                            if (!RequestFarmMap(game))
                            {
                                mapRefreshRequired = true;
                                if (_farmWorkerStop)
                                    break;
                                _farmWake.Reset();
                                _farmWake.WaitOne(TimeSpan.FromSeconds(
                                    _farmLastMapRejectionUtc != DateTime.MinValue ? 45 : 15));
                                continue;
                            }

                            mapRefreshRequired = false;
                        }

                        foreach (var slot in plan.Slots
                                     .Where(slot => slot.Enabled && slot.Index < plan.SlotLimit)
                                     .OrderBy(slot => slot.Index))
                        {
                            if (_farmWorkerStop)
                                break;
                            try
                            {
                                if (ReconcileFarmSlot(slot))
                                    continue;
                                // A recalled slot is paused: its march was brought
                                // home and the panel keeps it there until Resume.
                                // It is still reconciled above, so its return is
                                // detected and the slot's state stays truthful.
                                if (_farmRecalledSlots.Contains(slot.Index))
                                    continue;
                                DispatchFarmSlot(game, slot);
                            }
                            catch (Exception exception) when (exception is IOException
                                                              or ObjectDisposedException
                                                              or SocketException
                                                              or InvalidOperationException
                                                              or ArgumentException)
                            {
                                // One slot's failure must not starve the others:
                                // report it and keep walking the plan.
                                if (ShouldReportFarmIssue(slot.Index))
                                    EmitAutoFarmStatus("error", detail: exception.Message);
                            }
                        }
                    }
                    catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                                       or SocketException or InvalidOperationException
                                                       or ArgumentException)
                    {
                        if (ShouldReportFarmIssue(-1))
                            EmitAutoFarmStatus("error", detail: exception.Message);
                    }
                    catch (Exception exception)
                    {
                        if (ShouldReportFarmIssue(-1))
                            EmitAutoFarmStatus("error", detail: exception.Message);
                    }
                }

                _farmWake.WaitOne(TimeSpan.FromSeconds(15));
            }
        }

        private bool RequestFarmMap(GameClient game)
        {
            ulong regionId;
            uint kingdomId;
            long x;
            long y;
            bool ready;
            lock (_farmLock)
            {
                regionId = _farmRegionId;
                kingdomId = _farmKingdomId;
                x = _farmCastleX;
                y = _farmCastleY;
                ready = regionId != 0 && kingdomId != 0 && _farmHasCastlePosition;
            }

            if (!ready)
            {
                // D7: never wait silently. After 60s of nothing, say exactly why.
                if (_farmWaitingMapSinceUtc == DateTime.MinValue)
                    _farmWaitingMapSinceUtc = DateTime.UtcNow;
                else if (DateTime.UtcNow - _farmWaitingMapSinceUtc >= TimeSpan.FromSeconds(60) && !_farmMapUnknownReported)
                {
                    _farmMapUnknownReported = true;
                    var missing = regionId == 0 ? "the world region (0x2BBB IntoRegionNotice was not received)"
                        : !_farmHasCastlePosition ? "this account's castle position"
                        : "the world kingdom";
                    Log($"Auto Farm: waiting for {missing} for over a minute; Auto Farm cannot find nodes. " +
                        "Reconnect to retry.", "warn");
                    EmitAutoFarmStatus("error", detail:
                        $"The game did not provide {missing} for this session, so Auto Farm cannot find nodes. " +
                        "Reconnect the account; if it keeps happening, the session is Alliance-only (world unavailable).");
                }

                if (DateTime.UtcNow - _farmLastMapNoticeUtc >= TimeSpan.FromMinutes(1))
                {
                    _farmLastMapNoticeUtc = DateTime.UtcNow;
                    EmitAutoFarmStatus("waiting_map");
                }
                return false;
            }

            _farmWaitingMapSinceUtc = DateTime.MinValue;
            _farmMapUnknownReported = false;

            _farmMapRefresh.NoteRequest();
            _farmLastMapRequestUtc = DateTime.UtcNow;
            game.Send(Protocol.BuildViewMapRequest(regionId, kingdomId, x, y));
            switch (_farmMapRefresh.AwaitOutcome(TimeSpan.FromSeconds(5)))
            {
                case FarmMapRefreshResult.Success:
                    lock (_farmLock)
                        _farmNodes.EvictStale(DateTime.UtcNow);
                    return true;
                case FarmMapRefreshResult.Rejected:
                    _farmLastMapRejectionUtc = DateTime.UtcNow;
                    _farmLastMapError = _farmMapRefresh.LastErrorCode;
                    Log($"Map refresh rejected by the server (error {_farmLastMapError}); " +
                        "the farm will not dispatch on stale data.", "warn");
                    if (DateTime.UtcNow - _farmLastMapNoticeUtc >= TimeSpan.FromMinutes(1))
                    {
                        _farmLastMapNoticeUtc = DateTime.UtcNow;
                        EmitAutoFarmStatus("waiting_map",
                            detail: $"The server rejected the map refresh (error {_farmLastMapError}); keeping the old map and retrying.");
                    }

                    return false;
                default:
                    Log("The server did not answer the map refresh in time; the farm will not dispatch on stale data.", "warn");
                    return false;
            }
        }

        private bool ReconcileFarmSlot(AutoFarmSlotPayload slot)
        {
            var now = DateTime.UtcNow;
            string? returnedDetail = null;
            string? lostDetail = null;
            string? blockedDetail = null;
            lock (_farmLock)
            {
                if (_farmTargets.TryGet(slot.Index, out var current) && current is not null)
                {
                    FarmTargetVerdict verdict;
                    if (_farmNodes.TryGet(current.EntityId, out var currentNode) && currentNode is not null)
                        verdict = current.ObserveNode(currentNode, now, _farmTargets.Durations);
                    else
                        verdict = current.ObserveMissing(now, _farmTargets.Durations);

                    switch (verdict)
                    {
                        case FarmTargetVerdict.Activated:
                            current.ActiveReported = true;
                            EmitAutoFarmStatus("active", current.Slot, current.Target, includeFormation: false);
                            return true;
                        case FarmTargetVerdict.StillActive:
                            if (!current.ActiveReported)
                            {
                                current.ActiveReported = true;
                                EmitAutoFarmStatus("active", current.Slot, current.Target, includeFormation: false);
                            }

                            return true;
                        case FarmTargetVerdict.AwaitingArrival:
                            if (ShouldReportFarmIssue(slot.Index))
                                EmitAutoFarmStatus("pending_confirm", current.Slot, current.Target,
                                    detail: "March acknowledged by the server; waiting for it to reach the node.");
                            return true;
                        case FarmTargetVerdict.EnteredReturning:
                            EmitAutoFarmStatus("returning", current.Slot, current.Target,
                                detail: "The node is depleted; the march is on its way back.");
                            return true;
                        case FarmTargetVerdict.StillReturning:
                            return true;
                        case FarmTargetVerdict.Returned:
                            _farmTargets.Resolve(slot.Index, returned: true, now);
                            ArmHumanSimWait(slot.Index, now);
                            returnedDetail =
                                "March returned; searching for the next nearest free node.";
                            break;
                        case FarmTargetVerdict.LostNodeGone:
                            _farmTargets.Resolve(slot.Index, returned: false, now);
                            // The march did not return, but the slot is about
                            // to re-dispatch: the human simulator paces it the
                            // same way, on top of the walk-home hold.
                            ArmHumanSimWait(slot.Index, now);
                            lostDetail =
                                "The target node is gone from the map view (depleted or despawned); re-dispatching to another node.";
                            break;
                        case FarmTargetVerdict.LostUnknown:
                            _farmTargets.Remove(slot.Index);
                            // Outcome unknown for THIS slot only: the march might
                            // exist on that node, so never re-dispatch it blindly.
                            // The other slots keep farming; reconnect clears the block.
                            _farmOutcomeUnknownSlots.Add(slot.Index);
                            blockedDetail =
                                "No occupied sighting of the march within 15 minutes; the outcome is unknown. Reconnect the account to resume this slot.";
                            break;
                        default:
                            return true;
                    }
                }

                // A march the server already stands behind on this node (for
                // example dispatched before a reconnect) is adopted as the
                // slot's target instead of marching twice. Skipped when this
                // pass already resolved the slot above.
                if (returnedDetail is null && lostDetail is null && blockedDetail is null &&
                    !_farmTargets.Contains(slot.Index) && _farmPlayerId != 0)
                {
                    var used = _farmTargets.TargetedIds;
                    var activeNode = _farmNodes.Values.FirstOrDefault(node =>
                        !used.Contains(node.EntityId) &&
                        node.Kind == 103 &&
                        node.PlayerId == _farmPlayerId &&
                        node.IsOccupied &&
                        NodeMatches(node, slot));
                    if (activeNode is not null)
                    {
                        _farmTargets.Adopt(slot.Index, activeNode.EntityId, slot, activeNode, now);
                        EmitAutoFarmStatus("active", slot, activeNode, includeFormation: false);
                        return true;
                    }
                }
            }

            if (returnedDetail is not null)
            {
                EmitAutoFarmStatus("returned", slot, detail: returnedDetail);
                return false;
            }

            if (lostDetail is not null)
            {
                if (ShouldReportFarmIssue(slot.Index))
                    EmitAutoFarmStatus("lost", slot, detail: lostDetail);
                return false;
            }

            if (blockedDetail is not null)
            {
                if (ShouldReportFarmIssue(slot.Index))
                    EmitAutoFarmStatus("blocked", slot, detail: blockedDetail);
                return true;
            }

            return false;
        }

        /// <summary>
        /// The human simulator arms its pause: after this march returns (or its
        /// node vanishes and the slot re-dispatches), the next dispatch waits a
        /// random 5–30 s. No-op when the plan runs with the simulator off.
        /// Called with <see cref="_farmLock"/> held.
        /// </summary>
        private void ArmHumanSimWait(int slotIndex, DateTime now)
        {
            if (_farmPlan is not { HumanSimulate: true })
                return;
            _farmHumanSimDispatchAt[slotIndex] = now.AddSeconds(
                Random.Shared.Next(HumanSimWaitMinSeconds, HumanSimWaitMaxSeconds + 1));
        }

        private void DispatchFarmSlot(GameClient game, AutoFarmSlotPayload slot)
        {
            WorldEntity? target;
            long castleX;
            long castleY;
            ulong regionId;
            lock (_farmLock)
            {
                castleX = _farmCastleX;
                castleY = _farmCastleY;
                regionId = _farmRegionId;
                if (regionId == 0 || !_farmHasCastlePosition)
                    return;
                var now = DateTime.UtcNow;
                if (_farmTargets.IsCoolingDown(slot.Index, now))
                {
                    if (ShouldReportFarmIssue(slot.Index))
                        EmitAutoFarmStatus("blocked", slot,
                            detail: $"Slot is backing off after a server rejection; retrying at {( _farmTargets.RetryAtUtc(slot.Index)?.ToString("HH:mm:ss") ?? "?")}.");
                    return;
                }

                // The human simulator: after a march returns, the next dispatch
                // waits a random 5–30 s so the account's rhythm looks like a
                // person playing. The wait rides on top of the walk-home hold.
                if (_farmPlan is { HumanSimulate: true } &&
                    _farmHumanSimDispatchAt.TryGetValue(slot.Index, out var humanDispatchAt) &&
                    now < humanDispatchAt)
                {
                    if (ShouldReportFarmIssue(slot.Index))
                        EmitAutoFarmStatus("human_wait", slot,
                            detail: $"next dispatch ≈ {humanDispatchAt.ToLocalTime():HH:mm:ss}");
                    return;
                }

                var used = _farmTargets.ExcludedIds(now);
                // Level 0: the nearest node of the chosen resource type wins,
                // whatever level the game spawned it at (levels 1-7 exist).
                target = FarmCatalog.NearestFreeNode(
                    _farmNodes.Values, slot.Resource, level: 0, castleX, castleY, used);
                if (target is not null && target.RemainingResource is null)
                    Log($"Auto Farm slot {slot.Index + 1}: no known-stock node matched; " +
                        $"targeting node {target.EntityId} with unknown remaining stock (config {target.ResourceConfigId} level {target.ResourceLevel}).",
                        "debug");
            }

            if (target is null)
            {
                if (DateTime.UtcNow - _farmLastNoNodeNoticeUtc >= TimeSpan.FromMinutes(1))
                {
                    _farmLastNoNodeNoticeUtc = DateTime.UtcNow;
                    EmitAutoFarmStatus("no_free_node", slot);
                }
                return;
            }

            lock (_farmLock)
            {
                var blocked = _farmMarchOutcomeUnknown || _farmOutcomeUnknownSlots.Contains(slot.Index);
                if (blocked)
                {
                    if (ShouldReportFarmIssue(slot.Index))
                        EmitAutoFarmStatus("blocked", slot,
                            detail: "No confirmed server result for this slot's gathering request. Reconnect the account to resume; the session shows the march outcome once the map refreshes.");
                    return;
                }
            }

            HeroRecord? hero1;
            HeroRecord? hero2 = null;
            ulong ownedTroops;
            ulong ownedVehicles = 0;
            AutoFarmSlotPayload[] activeSlots;
            lock (_farmLock)
                activeSlots = _farmTargets.Targets
                    .Where(active => active.Slot.Index != slot.Index)
                    .Select(active => active.Slot)
                    .ToArray();

            if (activeSlots.Any(active =>
                    active.Hero1 == slot.Hero1 ||
                    (slot.Hero2 != 0 && (active.Hero1 == slot.Hero2 || active.Hero2 == slot.Hero2)) ||
                    (active.Hero2 != 0 && active.Hero2 == slot.Hero1)))
            {
                if (ShouldReportFarmIssue(slot.Index))
                    EmitAutoFarmStatus("waiting_formation", slot);
                return;
            }

            lock (_bountyLock)
            {
                hero1 = _heroes.FirstOrDefault(hero => hero.Id == slot.Hero1);
                if (slot.Hero2 != 0)
                    hero2 = _heroes.FirstOrDefault(hero => hero.Id == slot.Hero2);
                ownedTroops = _troops.FirstOrDefault(troop => troop.Id == slot.TroopId)?.Count ?? 0;
                if (slot.VehicleId != 0 && slot.VehicleId != slot.TroopId)
                    ownedVehicles = _troops.FirstOrDefault(troop => troop.Id == slot.VehicleId)?.Count ?? 0;
            }

            var troopCount = slot.TroopCountForDispatch;
            if (hero1 is null || (slot.Hero2 != 0 && hero2 is null) ||
                troopCount > ownedTroops || troopCount > uint.MaxValue)
            {
                if (ShouldReportFarmIssue(slot.Index))
                    EmitAutoFarmStatus("error", slot,
                        detail: "The selected hero or troop count is not available in the current roster.");
                return;
            }

            var reservedTroops = activeSlots
                .Where(active => active.TroopId == slot.TroopId)
                .Aggregate(0UL, (total, active) => total + active.TroopCount);
            if (troopCount > ownedTroops - Math.Min(ownedTroops, reservedTroops))
            {
                if (ShouldReportFarmIssue(slot.Index))
                    EmitAutoFarmStatus("waiting_formation", slot);
                return;
            }

            var troops = new List<(uint TroopId, ulong Count)>();
            if (slot.VehicleId != 0 && slot.VehicleId != slot.TroopId)
            {
                var reservedVehicles = activeSlots
                    .Where(active => active.VehicleId == slot.VehicleId && active.VehicleId != active.TroopId)
                    .Aggregate(0UL, (total, active) => total + 1);
                if (ownedVehicles <= reservedVehicles)
                {
                    if (ShouldReportFarmIssue(slot.Index))
                        EmitAutoFarmStatus("waiting_formation", slot);
                    return;
                }
                troops.Add((slot.VehicleId, 1));
            }

            troops.Add((slot.TroopId, troopCount));
            var request = Protocol.BuildCreateMarchRequest(
                target.X,
                target.Y,
                target.EntityId,
                regionId,
                hero1.Id,
                hero1.Level,
                hero1.Awakened,
                hero2?.Id ?? 0,
                hero2?.Level ?? 0,
                hero2?.Awakened ?? false,
                troops);

            // The plan no longer pins a node level (nearest node of the chosen
            // resource type wins), so the statuses report the real level of the
            // node the march actually goes to.
            var dispatchedLevel = target.ResourceConfigId is uint targetConfig &&
                                  FarmCatalog.NodeByConfigId(targetConfig) is { } targetDefinition
                ? targetDefinition.Level
                : slot.NodeLevel;
            var dispatchedSlot = new AutoFarmSlotPayload
            {
                Index = slot.Index,
                Enabled = slot.Enabled,
                Resource = slot.Resource,
                NodeLevel = dispatchedLevel,
                Hero1 = slot.Hero1,
                Hero2 = slot.Hero2,
                VehicleId = slot.VehicleId,
                TroopId = slot.TroopId,
                TroopCount = troopCount,
                TargetPercent = 100
            };

            // The whole dispatch (register target → drain stale replies → send →
            // await this request's 0x278F) is serialized per account: two slots
            // can never consume each other's reply.
            lock (_farmDispatchLock)
            {
                FarmTargetMachine farmTarget;
                lock (_farmLock)
                {
                    if (_farmTargets.Contains(slot.Index))
                        return;
                    farmTarget = _farmTargets.Begin(slot.Index, target.EntityId, dispatchedSlot, target, DateTime.UtcNow);
                }

                try
                {
                    // D4: drop anything queued before this send; a reply taken after it is this dispatch's.
                    var discarded = _farmReplyGate.DiscardStale();
                    if (discarded > 0)
                        Log($"Discarding {discarded} stale create-march {(discarded == 1 ? "reply" : "replies")} before dispatching slot {slot.Index + 1}.", "warn");

                    game.Send(request);
                    var reply = _farmReplyGate.AwaitNext(TimeSpan.FromSeconds(12));
                    if (reply is null)
                    {
                        // D4: no fresh reply attributable to this request — the outcome is UNKNOWN, never a success.
                        lock (_farmLock)
                            _farmMarchOutcomeUnknown = true;
                        _farmWorkerStop = true;
                        Log($"Slot {slot.Index + 1}: the server did not answer the gathering request within 12s; " +
                            "the march outcome is unknown until a reconnect (no re-dispatch will be attempted).", "warn");
                        EmitAutoFarmStatus("blocked", dispatchedSlot, target,
                            "The server did not reply to the gathering request; the outcome is unknown. Reconnect the account to resume Auto Farm.");
                        return;
                    }

                    if (!reply.Success)
                    {
                        // Server rejection: the ladder backs this slot off, keyed by the error class.
                        // Errors 5017/5043 are the busy-army classes: 5017 refuses the formation
                        // itself (a hero already leading another march — verified live), 5043 fires
                        // when the slot's troops are still inside their previous march (the troop
                        // counterpart of the same check). Both say nothing about the node: the very
                        // same node and troops are accepted once the army is home. Excluding the
                        // node on them would farm further and further out while every nearby farm
                        // still holds stock, so the node stays a candidate and the slot retries on
                        // a flat 25 s instead of growing a ladder. Any other code is treated as
                        // node-suspect: the node leaves the selection for a while.
                        var heroBusy = reply.ErrorCode == HeroBusyMarchErrorCode;
                        var armyBusy = reply.ErrorCode == ArmyBusyMarchErrorCode;
                        var busyArmy = heroBusy || armyBusy;
                        var classKey = heroBusy ? "hero_busy"
                            : armyBusy ? "army_busy"
                            : $"error_{reply.ErrorCode}";
                        string? detail = null;
                        lock (_farmLock)
                        {
                            // 5017: the blocking march can stay out for hours, so its
                            // retry ladders from the 2 min floor. 5043: the army is
                            // home within minutes of the node freeing, so a flat 25 s
                            // keeps the slot on the node without hammering the server.
                            var delay = _farmTargets.NoteRejectedDispatch(slot.Index, farmTarget, target,
                                classKey, nodeSuspect: !busyArmy, DateTime.UtcNow,
                                heroBusy ? FarmTargetLedger.HeroBusyRetryFloor : null,
                                armyBusy ? TimeSpan.FromSeconds(25) : null);
                            var classes = _farmTargets.ServerErrorClasses(slot.Index);
                            detail = heroBusy
                                ? $"One of this slot's heroes is already leading another march; recall it or pick a different hero. Retry in {(int)delay.TotalSeconds}s."
                                : armyBusy
                                    ? "This slot's army is still inside its previous march; the same node is retried when the march is home. " +
                                      $"Retry in {(int)delay.TotalSeconds}s."
                                    : $"The server rejected the gathering request (error {reply.ErrorCode}); " +
                                      $"retry in {(int)delay.TotalSeconds}s.";
                            Log($"Slot {slot.Index + 1}: {detail} Rejection classes: {FormatErrorClasses(classes)}.", "warn");
                        }

                        EmitAutoFarmStatus("blocked", dispatchedSlot, target, detail,
                            errorKind: heroBusy ? "hero_busy" : armyBusy ? "army_busy" : null);
                        return;
                    }

                    lock (_farmLock)
                    {
                        _farmTargets.NoteDispatchAccepted(slot.Index);
                        _farmLastIssueUtc.Remove(slot.Index);
                        _farmHumanSimDispatchAt.Remove(slot.Index);
                        farmTarget.MarchIndex = reply.MarchIndex;
                        farmTarget.MarchEntityId = reply.MarchEntityId;
                        if (reply.MarchEntityId != 0)
                            _farmMarchEntities[reply.MarchEntityId] = (slot.Index, DateTime.UtcNow);
                    }

                    EmitAutoFarmStatus("sent", dispatchedSlot, target);
                }
                catch
                {
                    lock (_farmLock)
                        _farmTargets.Remove(slot.Index);
                    throw;
                }
            }
        }

        private static string FormatErrorClasses(IReadOnlyDictionary<string, int> classes) =>
            classes.Count == 0
                ? "none"
                : string.Join(", ", classes.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key}={pair.Value}"));

        private static bool NodeMatches(WorldEntity node, AutoFarmSlotPayload slot)
        {
            // The farm targets the nearest node of the chosen resource type
            // whatever its level (the game spawns levels 1-7; level is not part
            // of the plan), so adoption matches on the type alone.
            if (node.ResourceConfigId is not uint configId)
                return false;
            var definition = FarmCatalog.NodeByConfigId(configId);
            return definition is not null && definition.Type == slot.Resource;
        }

        private bool ShouldReportFarmIssue(int slotIndex)
        {
            lock (_farmLock)
            {
                var now = DateTime.UtcNow;
                if (_farmLastIssueUtc.TryGetValue(slotIndex, out var last) &&
                    now - last < TimeSpan.FromMinutes(1))
                    return false;
                _farmLastIssueUtc[slotIndex] = now;
                return true;
            }
        }

        private void EmitAutoFarmStatus(string status, AutoFarmSlotPayload? slot = null,
            WorldEntity? target = null, string? detail = null, bool includeFormation = true,
            string? errorKind = null)
        {
            var data = new JsonObject
            {
                ["status"] = status,
                ["slot_index"] = slot?.Index ?? -1,
                ["resource"] = slot?.Resource ?? 0,
                ["level"] = slot?.NodeLevel ?? 0,
                ["x"] = target is null ? null : JsonValue.Create(target.X),
                ["y"] = target is null ? null : JsonValue.Create(target.Y),
                ["detail"] = detail,
                ["error_kind"] = errorKind,
                ["hero1_id"] = includeFormation && slot is not null ? JsonValue.Create(slot.Hero1) : null,
                ["hero2_id"] = includeFormation && slot is not null ? JsonValue.Create(slot.Hero2) : null,
                ["vehicle_id"] = includeFormation && slot is not null ? JsonValue.Create(slot.VehicleId) : null,
                ["troop_id"] = includeFormation && slot is not null ? JsonValue.Create(slot.TroopId) : null,
                ["troop_count"] = includeFormation && slot is not null ? JsonValue.Create(slot.TroopCount) : null
            };
            _emit("farm_status", Id, data);
        }

        /// <summary>
        /// The dispatched march's own entity stopped moving: standing at the
        /// node it reached the resource (the walk-home hold is now measured
        /// exactly), and standing next to the castle it is back home — the
        /// hero is free, the walk-home pause is lifted and the slot may march
        /// again immediately.
        /// </summary>
        private void HandleEntityStopMove(byte[] body)
        {
            Protocol.EntityStopMove stop;
            try
            {
                stop = Protocol.ParseEntityStopMove(body);
            }
            catch (ProtocolError)
            {
                return;
            }

            if (stop.EntityId == 0)
                return;
            lock (_farmLock)
            {
                // Purge stale entries lazily; a march never walks longer than
                // a few minutes in practice.
                var expired = _farmMarchEntities
                    .Where(pair => DateTime.UtcNow - pair.Value.SentAtUtc > TimeSpan.FromMinutes(30))
                    .Select(pair => pair.Key)
                    .ToList();
                foreach (var key in expired)
                    _farmMarchEntities.Remove(key);

                var machine = _farmTargets.Targets
                    .FirstOrDefault(target => target.MarchEntityId == stop.EntityId);
                var isOurs = machine is not null || _farmMarchEntities.ContainsKey(stop.EntityId);
                if (!isOurs)
                    return;

                // Arriving at the node and arriving home are told apart by which
                // place the stop stands nearer to. A resource node right next to
                // the castle (every nearest-free node can be) must not be mistaken
                // for "back home": an outbound march that stops on it is arriving,
                // not returning. The old ±20000 castle box tested nearCastle first
                // and resolved gathering marches as returned, which freed the slot
                // to dispatch a busy army straight into error 5043.
                var where = FarmMarchGeometry.ClassifyStop(stop.X, stop.Y,
                    _farmHasCastlePosition, _farmCastleX, _farmCastleY,
                    machine is not null && machine.Target.HasPosition,
                    machine?.Target.X ?? 0, machine?.Target.Y ?? 0);
                switch (where)
                {
                    case FarmMarchStop.AtNode:
                    {
                        // The march reached its node: the exact arrival, and the
                        // walk-home measurement starts here.
                        if (machine is not null && machine.ActivatedAtUtc is null)
                            machine.MarkActivated(DateTime.UtcNow);
                        break;
                    }

                    case FarmMarchStop.Home:
                    {
                        // Back home: the hero is free — the walk-home hold drops and
                        // the march resolves (a recalled slot simply stays paused).
                        // The registry entry survives the machine's own resolution,
                        // which happens the moment the node frees.
                        var slotIndex = machine?.Slot.Index
                            ?? (_farmMarchEntities.TryGetValue(stop.EntityId, out var march) ? march.Slot : -1);
                        _farmMarchEntities.Remove(stop.EntityId);
                        if (machine is not null)
                        {
                            _farmTargets.Resolve(machine.Slot.Index, returned: true, DateTime.UtcNow);
                            ArmHumanSimWait(machine.Slot.Index, DateTime.UtcNow);
                        }
                        _farmTargets.ClearSlotCooldown(slotIndex);
                        Log($"Auto Farm slot {slotIndex + 1}: the march is back home; the slot can march again.", "debug");
                        if (machine is not null)
                            EmitAutoFarmStatus("home", machine.Slot);
                        _farmWake.Set();
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Recall the march of one slot: the game's own MoveBack command,
        /// addressed by the march slot the dispatch reply assigned. The slot is
        /// paused afterwards — the farm must not immediately send the troops
        /// out again; Resume re-arms it.
        /// </summary>
        private void RecallFarmMarch(int slotIndex)
        {
            ulong marchIndex;
            lock (_farmLock)
            {
                if (slotIndex < 0 ||
                    !_farmTargets.TryGet(slotIndex, out var machine) ||
                    machine is null ||
                    machine.MarchIndex == 0)
                {
                    return;
                }

                marchIndex = machine.MarchIndex;
                _farmRecalledSlots.Add(slotIndex);
            }

            var game = _game;
            if (game is null)
                return;
            try
            {
                game.Send(Protocol.Pack(Protocol.Move, Protocol.Concat(
                    Protocol.FVarint(1, marchIndex),
                    Protocol.FMsg(2, Protocol.FVarint(3, 3), Protocol.FVarint(5, 1)),
                    Protocol.FVarint(3, _farmRegionId))));
                Log($"Auto Farm slot {slotIndex + 1}: the march was recalled; the slot stays paused until resumed.", "info");
                EmitAutoFarmState();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                               or SocketException or InvalidOperationException)
            {
                Log($"Auto Farm slot {slotIndex + 1}: the recall could not be sent: {exception.Message}", "warn");
            }
        }

        /// <summary>Re-arm a recalled slot so the farm marches it out again.</summary>
        private void ResumeFarmSlot(int slotIndex)
        {
            lock (_farmLock)
                _farmRecalledSlots.Remove(slotIndex);
            _farmWake.Set();
            EmitAutoFarmState();
        }

        /// <summary>
        /// The one snapshot the Auto Farm panel asks for when it opens: every
        /// slot with its live state (empty / marching / gathering / returning /
        /// blocked / cooling down) and the composition of the march it holds.
        /// </summary>
        private void EmitAutoFarmState()
        {
            AutoFarmPlanPayload? plan;
            var slotData = new JsonArray();
            lock (_farmLock)
            {
                plan = _farmPlan;
                var machines = _farmTargets.Targets
                    .ToDictionary(machine => machine.Slot.Index);
                var now = DateTime.UtcNow;
                for (var index = 0; index < AutoFarmSettings.MaxSlots; index++)
                {
                    AutoFarmSlotPayload? composition;
                    string state;
                    var detail = (string?)null;
                    long? x = null, y = null;
                    var since = (string?)null;
                    if (_farmRecalledSlots.Contains(index))
                    {
                        // The recall is on its way home; the slot stays paused
                        // (no re-dispatch) until the panel resumes it.
                        composition = plan?.Slots.FirstOrDefault(slot => slot.Index == index);
                        state = "paused";
                        detail = "Recalled by the panel; the march is on its way home until resumed.";
                    }
                    else if (machines.TryGetValue(index, out var machine))
                    {
                        composition = machine.Slot;
                        state = machine.Phase switch
                        {
                            FarmTargetPhase.PendingConfirm => "marching",
                            FarmTargetPhase.Active => "gathering",
                            _ => "returning"
                        };
                        if (plan is not { Enabled: true })
                        {
                            // The farm is stopped but its march is still out;
                            // Start reconciles and re-arms the slot.
                            state = "off";
                            detail = "The farm is stopped; the march is still out.";
                        }
                        x = machine.Target.X;
                        y = machine.Target.Y;
                        since = machine.PhaseSinceUtc.ToString("O");
                    }
                    else if (_farmOutcomeUnknownSlots.Contains(index))
                    {
                        composition = plan?.Slots.FirstOrDefault(slot => slot.Index == index);
                        state = "blocked";
                        detail = "The march outcome is unknown; reconnect the account to resume this slot.";
                    }
                    else if (_farmTargets.IsCoolingDown(index, now))
                    {
                        composition = plan?.Slots.FirstOrDefault(slot => slot.Index == index);
                        state = "cooldown";
                        var retry = _farmTargets.RetryAtUtc(index);
                        detail = retry is null ? null
                            : $"The server rejected the last march; retrying at {retry.Value.ToLocalTime():HH:mm:ss}.";
                    }
                    else if (plan is { Enabled: true } &&
                             index < plan.SlotLimit &&
                             plan.Slots.Any(slot => slot.Index == index && slot.Enabled))
                    {
                        composition = plan.Slots.FirstOrDefault(slot => slot.Index == index);
                        state = "empty";
                    }
                    else
                    {
                        composition = null;
                        state = "off";
                    }

                    slotData.Add(new JsonObject
                    {
                        ["index"] = index,
                        ["state"] = state,
                        ["resource"] = composition?.Resource ?? 0,
                        ["level"] = composition?.NodeLevel ?? 0,
                        ["hero1"] = composition?.Hero1 ?? 0,
                        ["hero2"] = composition?.Hero2 ?? 0,
                        ["vehicle_id"] = composition?.VehicleId ?? 0,
                        ["troop_id"] = composition?.TroopId ?? 0,
                        ["troop_count"] = composition?.TroopCount ?? 0,
                        ["target_percent"] = composition?.TargetPercent ?? 100,
                        ["x"] = x is null ? null : JsonValue.Create(x.Value),
                        ["y"] = y is null ? null : JsonValue.Create(y.Value),
                        ["since"] = since,
                        ["detail"] = detail
                    });
                }
            }

            _emit("farm_state", Id, new JsonObject
            {
                ["enabled"] = plan is { Enabled: true },
                ["developer_mode"] = plan is { DeveloperMode: true },
                ["slots"] = slotData
            });
        }

        private void HandleCreateMarchReply(byte[] body)
        {
            CreateMarchResult reply;
            try
            {
                reply = Protocol.ParseCreateMarchReply(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the gathering-march reply: {exception.Message}", "warn");
                return;
            }

            _farmReplyGate.Enqueue(reply);
        }

        private void EmitTransportFailure(string reason, ulong targetId, string message)
        {
            _emit("transport_result", Id, new JsonObject
            {
                ["success"] = false,
                ["reason"] = reason,
                ["error_code"] = -1,
                ["message"] = message,
                ["target_id"] = JsonValue.Create(targetId)
            });
            Log(message, "warn");
        }

        private void HandleTransportCapacityReply(byte[] body)
        {
            CarriageCapacityReply reply;
            try
            {
                reply = Protocol.ParseCarriageCapacityReply(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the Trading Post limits: {exception.Message}", "warn");
                return;
            }

            var entries = new JsonArray();
            foreach (var entry in reply.Entries)
            {
                var row = TradingPostLevels.Find(entry.TradingPostLevel);
                entries.Add(new JsonObject
                {
                    ["player_id"] = JsonValue.Create(entry.PlayerId),
                    ["level"] = entry.TradingPostLevel,
                    ["sent_today"] = JsonValue.Create(entry.SentToday),
                    ["received_today"] = JsonValue.Create(entry.ReceivedToday),
                    ["per_send"] = JsonValue.Create(row?.TradingLoad ?? 0),
                    ["daily_supply"] = JsonValue.Create(row?.DeliveryLoad ?? 0),
                    ["daily_receive"] = JsonValue.Create(row?.ReceivingLoad ?? 0),
                    ["tax_permille"] = row?.TradingTax ?? 0
                });
            }

            ulong selfId = 0;
            lock (_playerLock)
            {
                if (_playerBase is { } player)
                    selfId = player.PlayerId;
            }

            _emit("transport_capacity", Id, new JsonObject
            {
                ["error_code"] = reply.ErrorCode,
                ["self_id"] = JsonValue.Create(selfId),
                ["target_id"] = JsonValue.Create(_capacityQueryTarget),
                ["entries"] = entries
            });
        }

        private void HandleTransportCreateReply(byte[] body)
        {
            CarriageCreateResult result;
            try
            {
                result = Protocol.ParseCreateCarriageReply(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the transport reply: {exception.Message}", "warn");
                return;
            }

            ulong target;
            uint subType;
            ulong requested;
            lock (_carriageLock)
            {
                target = _carriageTarget ?? 0;
                subType = _carriageSubType;
                requested = _carriageAmount;
                _carriageTarget = null;
            }

            var targetName = string.Empty;
            lock (_transportLock)
            {
                if (_castles.TryGetValue(target, out var castle))
                    targetName = castle.PlayerName;
            }

            var amount = result.Success && result.Value > 0 ? result.Value : requested;
            _emit("transport_result", Id, new JsonObject
            {
                ["success"] = result.Success,
                ["error_code"] = result.ErrorCode,
                ["amount"] = JsonValue.Create(amount),
                ["sub_type"] = subType,
                ["target_id"] = JsonValue.Create(target),
                ["target_name"] = targetName,
                ["tax_permille"] = result.Tax,
                ["march_entity"] = JsonValue.Create(result.EntityId)
            });

            if (result.Success)
            {
                Log($"Transport accepted: {amount:N0} to {(targetName.Length == 0 ? "the receiver" : targetName)}" +
                    (result.Tax > 0 ? $" (tax {result.Tax / 10.0:0.#}%)." : "."));
                // The resources left the city when the server took the truck:
                // take them off the shown numbers now instead of waiting for a
                // base notice that never comes.
                ChangeCityResources(subType,
                    -(long)Math.Min(amount, (ulong)long.MaxValue));
            }
            else
            {
                Log($"The game server refused the transport (error {result.ErrorCode}).", "warn");
            }
        }

        // ---- Bounty turntable (the wheel) -----------------------------------

        /// <summary>
        /// The wheel spends Bounty Tickets, 100 per spin, at most 5 spins in one
        /// request. While it is on it keeps spending until the balance can no
        /// longer pay a single spin; then it stops itself and the button of the
        /// card goes back to its normal colour.
        /// </summary>
        private void SetAutoSpin(bool? enabled)
        {
            if (enabled is null)
                throw new ArgumentException("Bounty wheel enabled must be a boolean.");

            if (!enabled.Value)
            {
                _autoSpin = false;
                lock (_spinLock)
                {
                    _spinPending = null;
                }

                _spinWorkerStop = true;
                EmitSpinState("off", false);
                Log("Bounty wheel stopped.");
                return;
            }

            if (_game is null)
                throw new ArgumentException("Connect this account before spinning the Bounty wheel.");

            _autoSpin = true;
            EnsureSpinWorker();
            EmitSpinState("spinning");
            Log($"Bounty wheel on: each spin spends {Protocol.BountySpinCost:N0} Bounty Tickets, " +
                $"up to {Protocol.BountyMaxSpinsPerRequest} spins per turn.");
        }

        private void EmitSpinState(string state, bool? enabled = null, int errorCode = 0, uint spent = 0)
        {
            _spinStateName = state;
            _emit("bounty_spin", Id, new JsonObject
            {
                ["enabled"] = enabled ?? _autoSpin,
                ["state"] = state,
                ["error_code"] = errorCode,
                ["spent"] = JsonValue.Create(spent),
                ["activity_id"] = JsonValue.Create(_turntableActivityId)
            });
        }

        private void EnsureSpinWorker()
        {
            if (_spinWorker is { IsAlive: true })
                return;
            _spinWorkerStop = false;
            _spinWorker = new Thread(SpinLoop) { IsBackground = true, Name = $"spin-{Id}" };
            _spinWorker.Start();
        }

        private void SpinLoop()
        {
            while (!_spinWorkerStop)
            {
                try
                {
                    SpinTick();
                }
                catch (Exception exception)
                {
                    // A bad tick must never kill the account thread.
                    Log($"Bounty wheel tick failed: {exception.Message}", "warn");
                }

                Thread.Sleep(400);
            }
        }

        private void SpinTick()
        {
            if (!_autoSpin)
                return;
            var game = _game;
            if (game is null)
                return;

            ulong tickets;
            bool known;
            ulong seqBefore;
            lock (_itemLock)
            {
                tickets = _bountyTickets;
                known = _bountyTicketKnown;
                seqBefore = _ticketSeq;
            }

            if (!known)
            {
                // The item list that carries the balance has not arrived yet.
                if (_spinStateName != "waiting")
                    EmitSpinState("waiting");
                return;
            }

            if (tickets < Protocol.BountySpinCost)
            {
                _autoSpin = false;
                EmitSpinState("insufficient", false);
                Log($"Bounty wheel stopped: {tickets:N0} Bounty Ticket(s) left, but one spin costs " +
                    $"{Protocol.BountySpinCost:N0}. Bounty Tickets are not enough to spin.", "error");
                return;
            }

            var spins = SpinsForBalance(tickets);

            TaskCompletionSource<BountyTurntableReply> pending;
            lock (_spinLock)
            {
                if (_spinPending is not null)
                    return; // a draw is already in flight
                pending = new TaskCompletionSource<BountyTurntableReply>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _spinPending = pending;
            }

            try
            {
                game.Send(Protocol.BuildChickenTurntableRequest(_turntableActivityId, spins));
                EmitSpinState("spinning");
                Log($"Bounty wheel: spinning {spins} time(s) for " +
                    $"{spins * Protocol.BountySpinCost:N0} Bounty Tickets.");
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                               or SocketException)
            {
                lock (_spinLock)
                {
                    _spinPending = null;
                }

                _autoSpin = false;
                EmitSpinState("error", false);
                Log($"Bounty wheel stopped: {exception.Message}", "error");
                return;
            }

            BountyTurntableReply reply;
            try
            {
                if (!pending.Task.Wait(TimeSpan.FromSeconds(20)))
                    throw new TimeoutException("Timed out waiting for the Bounty wheel reply.");
                reply = pending.Task.Result;
            }
            catch (Exception exception)
            {
                lock (_spinLock)
                {
                    _spinPending = null;
                }

                _autoSpin = false;
                EmitSpinState("error", false);
                Log($"Bounty wheel stopped: {exception.Message}", "error");
                return;
            }

            lock (_spinLock)
            {
                _spinPending = null;
            }

            if (reply.ErrorCode != 0)
            {
                _autoSpin = false;
                EmitSpinState("error", false, reply.ErrorCode);
                Log($"Bounty wheel stopped: the game server rejected the spin " +
                    $"(error {reply.ErrorCode}).", "error");
                return;
            }

            var drawn = reply.Count > 0 ? reply.Count : spins;
            var rewards = reply.Rewards.Count > 0
                ? string.Join(", ", reply.Rewards.Select(reward => reward.Describe()))
                : $"{reply.RewardIds.Count} reward(s)";
            Log($"Bounty wheel: {drawn} spin(s) done; rewards {rewards}.");

            // The server spends the tickets itself and publishes the new balance
            // as an item update. When that update already arrived, the balance is
            // exact and booking the cost here would take it off twice (168, one
            // spin: 68 from the server, then 68 - 100 clamped to 0). Only a turn
            // whose update has not arrived is booked locally, and always for the
            // spins that were requested: reply.Count is the wheel's own count,
            // not how many spins were paid for.
            ulong seqAfter;
            ulong balance;
            lock (_itemLock)
            {
                seqAfter = _ticketSeq;
                balance = _bountyTickets;
            }

            if (seqAfter == seqBefore)
                SpendBountyTickets((ulong)spins * Protocol.BountySpinCost);
            else
                Log($"Bounty Tickets after the spin: {balance:N0} (reported by the server).");

            // Human-like pacing between turns instead of hammering the server.
            Thread.Sleep(700);
        }

        /// <summary>
        /// How many spins one turn asks for: one per 100 Bounty Tickets, never
        /// more than the 5 the game accepts in a single request. The caller has
        /// already checked that the balance pays at least one spin.
        /// </summary>
        internal static uint SpinsForBalance(ulong tickets) =>
            (uint)Math.Min(tickets / Protocol.BountySpinCost, Protocol.BountyMaxSpinsPerRequest);

        /// <summary>Spend Bounty Tickets and publish the new balance at once.</summary>
        private void SpendBountyTickets(ulong amount)
        {
            lock (_itemLock)
            {
                _bountyTickets = _bountyTickets > amount ? _bountyTickets - amount : 0;
                _bountyTicketLastReward = 0;
                _bountyTicketKnown = true;
            }

            EmitBountyTickets("spend");
        }

        private void HandleChickenTurntableNotice(byte[] body)
        {
            BountyTurntableInfo info;
            try
            {
                info = Protocol.ParseChickenTurntableNotice(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the Bounty wheel state: {exception.Message}", "warn");
                return;
            }

            if (info.ActivityId == 0)
                return;

            _turntableActivityId = info.ActivityId;
            if (!_turntableActivityFromServer)
            {
                _turntableActivityFromServer = true;
                Log($"Bounty wheel activity id from the server: {info.ActivityId}.");
            }

            _emit("bounty_turntable", Id, new JsonObject
            {
                ["activity_id"] = JsonValue.Create(info.ActivityId),
                ["refresh_count"] = JsonValue.Create(info.RefreshCount)
            });
        }

        private void HandleChickenTurntableReply(byte[] body)
        {
            BountyTurntableReply reply;
            try
            {
                reply = Protocol.ParseChickenTurntableReply(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the Bounty wheel reply: {exception.Message}", "warn");
                return;
            }

            TaskCompletionSource<BountyTurntableReply>? pending;
            lock (_spinLock)
            {
                pending = _spinPending;
                _spinPending = null;
            }

            pending?.TrySetResult(reply);
        }

        // ---- alliance auto help --------------------------------------------

        private void EmitHelpState(string state, bool? enabled = null, int pendingCount = 0, int errorCode = 0)
        {
            bool currentEnabled;
            ulong totalHelps;
            string currentMode;
            lock (_helpLock)
            {
                currentEnabled = _helpEnabled;
                totalHelps = _totalHelps;
                currentMode = _helpMode;
            }

            _emit("alliance_help_state", Id, new JsonObject
            {
                ["enabled"] = enabled ?? currentEnabled,
                ["state"] = state,
                ["mode"] = currentMode,
                ["pending_count"] = pendingCount,
                ["total_helps"] = JsonValue.Create(totalHelps),
                ["error_code"] = errorCode
            });
        }

        private void DisableAllianceAutoHelp(string state = "off")
        {
            lock (_helpLock)
            {
                _helpEnabled = false;
            }

            EmitHelpState(state, false);
        }

        /// <summary>Switches the Auto Help pacing the UI speed picker picked.</summary>
        private void SetAllianceHelpMode(string? mode)
        {
            if (string.IsNullOrWhiteSpace(mode))
                throw new ArgumentException(
                    "Alliance Auto Help mode must be \"human\", \"fast\" or \"instant\".");
            mode = mode.Trim().ToLowerInvariant();
            if (mode is not (AllianceHelpModeHuman or AllianceHelpModeFast or AllianceHelpModeInstant))
                throw new ArgumentException(
                    "Alliance Auto Help mode must be \"human\", \"fast\" or \"instant\".");

            lock (_helpLock)
            {
                _helpMode = mode;
                // Apply the new pacing right away instead of waiting out the
                // delay the previous mode put on the timers.
                _lastListRequest = 0.0;
                _lastHelpRequest = 0.0;
            }

            Log($"Alliance Auto Help speed set to {DescribeHelpMode(mode)}.");
            EmitHelpState(IsHelpEnabled() ? "waiting" : "off");
        }

        /// <summary>The pace between assistance-list refreshes; call under <see cref="_helpLock"/>.</summary>
        private double HelpListIntervalSeconds()
        {
            return _helpMode switch
            {
                AllianceHelpModeFast => RandomHelpDelay(),
                AllianceHelpModeInstant => 0.0,
                _ => AllianceListRequestInterval
            };
        }

        /// <summary>The pace between help sends; call under <see cref="_helpLock"/>.</summary>
        private double HelpCooldownSeconds()
        {
            return _helpMode switch
            {
                AllianceHelpModeFast => RandomHelpDelay(),
                AllianceHelpModeInstant => 0.0,
                _ => AllianceHelpCooldown
            };
        }

        private static double RandomHelpDelay() =>
            AllianceHelpFastMinDelay +
            Random.Shared.NextDouble() * (AllianceHelpFastMaxDelay - AllianceHelpFastMinDelay);

        private static string DescribeHelpMode(string mode) => mode switch
        {
            AllianceHelpModeFast => "fast (random 100-500 ms delay)",
            AllianceHelpModeInstant => "instant (no delay)",
            _ => "human-like (2 s list refresh, 5 s help cooldown)"
        };

        private bool RequestAllianceAssistList(bool force = false)
        {
            var guild = GetGuildState();
            if (guild.Known && !guild.InGuild)
            {
                EmitHelpState("no_guild", true);
                return false;
            }

            GameClient? game;
            lock (_helpLock)
            {
                if (!_helpEnabled)
                    return false;
                var now = Monotonic.Now;
                if (!force && now - _lastListRequest < HelpListIntervalSeconds())
                    return false;
                game = _game;
                if (game is null)
                    return false;
                _lastListRequest = now;
            }

            try
            {
                game.Send(Protocol.BuildGuildAssistListRequest());
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
            {
                Log($"Alliance Auto Help list request failed: {exception.Message}", "error");
                DisableAllianceAutoHelp("error");
                return false;
            }

            return true;
        }

        private void SetAllianceAutoHelp(bool? enabled)
        {
            if (enabled is null)
                throw new ArgumentException("Alliance Auto Help enabled must be a boolean.");
            if (!enabled.Value)
            {
                DisableAllianceAutoHelp();
                Log("Alliance Auto Help stopped.");
                return;
            }

            if (_game is null)
                throw new ArgumentException("Connect this account before starting Alliance Auto Help.");
            lock (_helpLock)
            {
                _helpEnabled = true;
                _lastListRequest = 0.0;
                _lastHelpRequest = 0.0;
            }

            var guild = GetGuildState();
            if (guild.Known && !guild.InGuild)
            {
                EmitHelpState("no_guild", true);
                Log("Alliance Auto Help is on; this account is not in an Alliance yet. " +
                    "It will start helping as soon as the server confirms a join.", "warn");
                return;
            }

            EmitHelpState("waiting", true);
            if (!guild.Known)
                RequestGuildState(force: true);
            if (!RequestAllianceAssistList(true))
            {
                // A guildless account is a waiting state, not a failure: joining
                // the Alliance later must resume help without a reconnect.
                if (IsHelpEnabled())
                    EmitHelpState("waiting", true);
                return;
            }

            Log("Alliance Auto Help started; monitoring this account's alliance.");
        }

        private void HandleAllianceAssistFrame(ushort opcode, byte[] body)
        {
            bool enabled;
            lock (_helpLock)
            {
                enabled = _helpEnabled;
            }

            if (!enabled)
                return;

            if (opcode == Protocol.GuildAssistHelpOtherReply)
            {
                GuildAssistHelpReply result;
                try
                {
                    result = Protocol.ParseGuildAssistHelpOtherReply(body);
                }
                catch (ProtocolError exception)
                {
                    Log($"Could not decode Alliance Auto Help reply: {exception.Message}", "warn");
                    return;
                }

                var errorCode = result.ErrorCode;
                var assistCount = result.AssistCount;
                if (errorCode != 0)
                {
                    Log($"Game server rejected Alliance Auto Help (error {errorCode}).", "warn");
                    EmitHelpState("help_rejected", true, 0, (int)errorCode);
                }
                else
                {
                    lock (_helpLock)
                    {
                        _totalHelps += assistCount;
                    }

                    EmitHelpState("help_confirmed", true, (int)assistCount);
                    Log($"Game server accepted Alliance Auto Help for {assistCount} assist(s) " +
                        $"(contribution {result.Contribution}).");
                    RequestAllianceAssistList();
                }

                return;
            }

            if (opcode == Protocol.GuildAssistUpdateNotice)
            {
                RequestAllianceAssistList();
                return;
            }

            if (opcode == Protocol.GuildAssistListReply)
            {
                GuildAssistListReply result;
                try
                {
                    result = Protocol.ParseGuildAssistListReply(body);
                }
                catch (ProtocolError exception)
                {
                    Log($"Could not decode alliance assistance list: {exception.Message}", "warn");
                    return;
                }

                if (result.ErrorCode != 0)
                {
                    if (result.ErrorCode == Protocol.GuildNotJoinedError)
                    {
                        // The account left its Alliance (or has not joined one
                        // yet). Keep Auto Help enabled and paused; the join
                        // notice will resume it without restarting the client.
                        SetGuildState(new GuildState { Known = true, ErrorCode = (int)result.ErrorCode },
                            "assist list");
                        EmitHelpState("no_guild", true);
                        return;
                    }

                    Log($"Alliance assistance list returned error {result.ErrorCode}.", "warn");
                    EmitHelpState("error", false);
                    lock (_helpLock)
                    {
                        _helpEnabled = false;
                    }

                    return;
                }

                var pendingCount = result.PendingCount;
                foreach (var detail in result.Details)
                    Log($"Alliance assist record: {detail.Describe()}");
                Log($"Alliance assistance list: {result.DetailsCount} request record(s), " +
                    $"{pendingCount} eligible request record(s).");
                if (pendingCount <= 0)
                {
                    EmitHelpState("no_pending", true);
                    if (result.DetailsCount == 0)
                        Log("The game returned no active assistance request records.");
                    return;
                }

                GameClient? game;
                lock (_helpLock)
                {
                    if (!_helpEnabled)
                        return;
                    if (Monotonic.Now - _lastHelpRequest < HelpCooldownSeconds())
                        return;
                    game = _game;
                    if (game is null)
                        return;
                    _lastHelpRequest = Monotonic.Now;
                }

                try
                {
                    game.Send(Protocol.BuildGuildAssistHelpOther());
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
                {
                    Log($"Alliance Auto Help request failed: {exception.Message}", "error");
                    DisableAllianceAutoHelp("error");
                    return;
                }

                EmitHelpState("help_sent", true, pendingCount);
                Log($"Sent an Alliance Auto Help request for {pendingCount} pending assist(s).");
            }
        }

        // ---- Bounty (Battle Royale) auto start -----------------------------

        private void SetBountyAuto(bool? enabled)
        {
            if (enabled is null)
                throw new ArgumentException("Bounty auto start enabled must be a boolean.");

            if (enabled.Value && _bountyUnavailable)
            {
                // Error 14000 already told us this account cannot enter the mode.
                // Keep it out instead of retrying: the other accounts continue.
                _bountyAuto = false;
                EmitBountyState("unavailable", Protocol.EatChickenUnknownError);
                Log("Bounty stays OFF for this account (error 14000 on registration); " +
                    "the other accounts keep starting matches.", "warn");
                return;
            }

            _bountyAuto = enabled.Value;
            if (!enabled.Value)
            {
                SetBountyPhase(BountyPhase.Off, 0, "off");
                Log("Bounty auto start stopped. A match already in progress is left untouched.");
                return;
            }

            lock (_bountyLock)
            {
                _bountyPhase = BountyPhase.NeedInfo;
                _bountyNextAction = 0;
                _bountyFailures = 0;
                _bountyError = 0;
                _bountyStateName = "scanning";
            }

            if (_game is null)
            {
                EmitBountyState("waiting_for_connection");
                Log("Bounty auto start is on; connect the account to start matches.", "warn");
                return;
            }

            EnsureBountyWorker();
            EmitBountyState("scanning");
            Log("Bounty auto start enabled; scanning this account's Battle Royale state.");
        }

        private void EnsureBountyWorker()
        {
            if (_bountyWorker is { IsAlive: true })
                return;
            _bountyWorkerStop = false;
            _bountyWorker = new Thread(BountyLoop) { IsBackground = true, Name = $"bounty-{Id}" };
            _bountyWorker.Start();
        }

        private void BountyLoop()
        {
            while (!_bountyWorkerStop)
            {
                try
                {
                    BountyTick();
                }
                catch (Exception exception)
                {
                    // A bad tick must never kill the account thread.
                    Log($"Bounty auto start tick failed: {exception.Message}", "warn");
                }

                Thread.Sleep(750);
            }
        }

        private void BountyTick()
        {
            if (!_bountyAuto)
                return;
            var game = _game;
            if (game is null)
                return;

            BountyPhase phase;
            double nextAction;
            lock (_bountyLock)
            {
                phase = _bountyPhase;
                nextAction = _bountyNextAction;
            }

            if (Monotonic.Now < nextAction)
                return;

            switch (phase)
            {
                case BountyPhase.Off:
                case BountyPhase.NeedInfo:
                case BountyPhase.Pairing:
                case BountyPhase.InBattle:
                    SendBountyInfo(game);
                    break;
                case BountyPhase.Ended:
                case BountyPhase.Failed:
                    // The backoff expired; ask again and accept the answer.
                    SetBountyPhase(BountyPhase.NeedInfo, Monotonic.Now + 5.0, "scanning");
                    SendBountyInfo(game);
                    break;
                case BountyPhase.Ready:
                {
                    var army = GetBountyArmy();
                    if (army is null)
                        SendBountyInfo(game);
                    else
                        SendBountyRegister(game, army);
                    break;
                }
                case BountyPhase.Registering:
                    // No reply within the window: ask again instead of hanging.
                    SetBountyPhase(BountyPhase.NeedInfo, Monotonic.Now + 15, "scanning");
                    break;
                case BountyPhase.Maintenance:
                    lock (_bountyLock)
                    {
                        _bountyNextAction = Monotonic.Now + 30;
                    }
                    break;
            }
        }

        private void SendBountyInfo(GameClient game)
        {
            try
            {
                game.Send(Protocol.BuildEatChickenPairingInfoRequest());
                lock (_bountyLock)
                {
                    _bountyNextAction = Monotonic.Now + 5.0;
                }
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
            {
                // The reader thread reports the disconnect.
            }
        }

        private void SendBountyRegister(GameClient game, EatChickenArmy army)
        {
            try
            {
                game.Send(Protocol.BuildEatChickenPairingRegister(army));
                SetBountyPhase(BountyPhase.Registering, Monotonic.Now + 15.0, "starting");
                Log($"Starting Bounty with 1 troop (type {army.TroopId}) and 1 hero " +
                    $"(hero {army.HeroId}).");
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
            {
                Log($"Bounty registration could not be sent: {exception.Message}", "warn");
            }
        }

        private EatChickenArmy? GetBountyArmy()
        {
            lock (_bountyLock)
            {
                if (_bountyArmy is not null)
                    return _bountyArmy;

                var saved = _bountySavedArmy;
                if (saved is { HeroId: > 0, TroopId: > 0 })
                {
                    _bountyArmy = new EatChickenArmy
                    {
                        HeroId = saved.HeroId,
                        HeroLevel = saved.HeroLevel,
                        HeroAwakened = saved.HeroAwakened,
                        TroopId = saved.TroopId,
                        TroopCount = 1
                    };
                    return _bountyArmy;
                }

                var hero = _heroes
                    .OrderByDescending(item => item.Level)
                    .ThenByDescending(item => item.Awakened)
                    .FirstOrDefault();
                var troop = _troops
                    .Where(item => item.Count >= 1)
                    .OrderBy(item => item.Count)
                    .FirstOrDefault();
                if (hero is null || troop is null)
                    return null;

                _bountyArmy = new EatChickenArmy
                {
                    HeroId = hero.Id,
                    HeroLevel = hero.Level,
                    HeroAwakened = hero.Awakened,
                    TroopId = troop.Id,
                    TroopCount = 1
                };
                return _bountyArmy;
            }
        }

        private void SetBountyPhase(BountyPhase phase, double nextAction, string stateName,
            string? message = null, string level = "info")
        {
            bool changed;
            lock (_bountyLock)
            {
                changed = _bountyStateName != stateName;
                _bountyPhase = phase;
                _bountyNextAction = nextAction;
                _bountyStateName = stateName;
            }

            if (!changed)
                return;
            EmitBountyState(stateName);
            if (!string.IsNullOrEmpty(message))
                Log(message, level);
        }

        private string _bountyStateName = "off";

        private void EmitBountyState(string state, int errorCode = 0)
        {
            ulong region;
            lock (_bountyLock)
            {
                region = _bountyRegionId;
            }

            if (errorCode == 0 && state is "error" or "unavailable")
            {
                lock (_bountyLock)
                {
                    errorCode = _bountyError;
                }
            }

            _emit("bounty_state", Id, new JsonObject
            {
                ["enabled"] = _bountyAuto,
                ["state"] = state,
                ["region_id"] = region == 0 ? null : JsonValue.Create(region),
                ["error_code"] = errorCode
            });
        }

        private void HandleBountyPairingInfo(byte[] body)
        {
            // A poll sent before the registration may answer late. Ignore it
            // while the registration reply is still pending, otherwise it
            // could start a second matchmaking request.
            lock (_bountyLock)
            {
                if (_bountyPhase is BountyPhase.Registering or BountyPhase.Failed
                    or BountyPhase.Maintenance or BountyPhase.Ended)
                    return;
            }

            EatChickenPairingInfo info;
            try
            {
                info = Protocol.ParseEatChickenPairingInfoReply(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the Battle Royale pairing state: {exception.Message}", "warn");
                return;
            }

            if (info.ErrorCode != 0)
            {
                SetBountyPhase(BountyPhase.NeedInfo, Monotonic.Now + 30, "scanning");
                Log($"Battle Royale pairing state returned error {info.ErrorCode}.", "warn");
                return;
            }

            if (info.Army is { HeroId: > 0, TroopId: > 0 } saved)
            {
                lock (_bountyLock)
                {
                    _bountySavedArmy = saved;
                    _bountyArmy = null;
                }
            }

            switch (info.Status)
            {
                case 1: // NotPairing
                    lock (_bountyLock)
                    {
                        _bountyRegionId = 0;
                    }

                    SetBountyPhase(BountyPhase.Ready, Monotonic.Now + RandomDelay(4, 9), "ready",
                        "Bounty state: not in a match; preparing the one-troop start.");
                    break;
                case 2: // InPairing
                    lock (_bountyLock)
                    {
                        _bountyRegionId = 0;
                    }

                    SetBountyPhase(BountyPhase.Pairing, Monotonic.Now + 15.0, "pairing",
                        "Bounty state: already in the matchmaking queue.");
                    break;
                case 3: // InBattle
                    SetBountyPhase(BountyPhase.InBattle, Monotonic.Now + RandomDelay(25, 40), "in_battle",
                        "Bounty state: a match is already in progress; waiting for it to end.");
                    break;
                case 4: // Maintenance
                    SetBountyPhase(BountyPhase.Maintenance, Monotonic.Now + 120.0, "maintenance",
                        "Bounty state: the mode is in maintenance; retrying later.", "warn");
                    break;
                default:
                    SetBountyPhase(BountyPhase.NeedInfo, Monotonic.Now + 30.0, "scanning");
                    break;
            }
        }

        private void HandleBountyRegisterReply(byte[] body)
        {
            EatChickenRegisterReply reply;
            try
            {
                reply = Protocol.ParseEatChickenPairingRegisterReply(body);
            }
            catch (ProtocolError exception)
            {
                Log($"Could not decode the Battle Royale registration reply: {exception.Message}", "warn");
                return;
            }

            if (reply.ErrorCode == 0)
            {
                lock (_bountyLock)
                {
                    _bountyFailures = 0;
                    _bountyError = 0;
                }

                SetBountyPhase(BountyPhase.Pairing, Monotonic.Now + 20.0, "registered",
                    "Bounty registration accepted; waiting for the match to start.");
                return;
            }

            if (reply.ErrorCode == 14012) // already in pairing
            {
                SetBountyPhase(BountyPhase.Pairing, Monotonic.Now + 20.0, "pairing",
                    "Bounty state: the account is already in the matchmaking queue.");
                return;
            }

            if (reply.ErrorCode == Protocol.EatChickenUnknownError)
            {
                // Error 14000: below the mode's power requirement, or no usable
                // hero/troop. Retrying only hammers the server, so this account
                // is marked Bounty OFF and left alone; the others keep going.
                _bountyUnavailable = true;
                _bountyAuto = false;
                lock (_bountyLock)
                {
                    _bountyError = Protocol.EatChickenUnknownError;
                }

                SetBountyPhase(BountyPhase.Off, 0, "unavailable",
                    "Bounty OFF for this account: the game reports error 14000 (below the Battle Royale " +
                    "power requirement, or no usable hero/troop). This account will not retry; " +
                    "the other accounts keep starting matches.", "error");
                return;
            }

            int failures;
            lock (_bountyLock)
            {
                _bountyFailures++;
                _bountyError = (int)reply.ErrorCode;
                failures = _bountyFailures;
            }

            var delay = failures switch
            {
                1 => 30.0,
                2 => 60.0,
                3 => 120.0,
                4 => 300.0,
                _ => 600.0
            };

            SetBountyPhase(BountyPhase.Failed, Monotonic.Now + delay, "error");
            var hint = reply.ErrorCode switch
            {
                Protocol.EatChickenFormError =>
                    "the game rejected the one-hero formation; this account may need a different hero/troop setup",
                Protocol.EatChickenUnknownError =>
                    "the account may be below the Battle Royale power requirement or own no usable hero/troop",
                14004 or 14005 => "the account already has a Battle Royale march or reached its march limit",
                14001 or 14002 => "the Battle Royale mode is not accepting entries right now",
                _ => "the game refused the registration"
            };
            Log($"Bounty registration failed (error {reply.ErrorCode}): {hint}. " +
                $"Retrying in {delay:0}s.", "warn");
        }

        private void HandleBountyPairingSucceed(byte[] body)
        {
            ulong regionId;
            try
            {
                regionId = Protocol.ParseEatChickenRegionId(body);
            }
            catch (ProtocolError)
            {
                return;
            }

            lock (_bountyLock)
            {
                _bountyRegionId = regionId;
            }

            SetBountyPhase(BountyPhase.InBattle, Monotonic.Now + 30.0, "in_battle",
                $"Bounty match started (region {regionId}); entering with the one-troop formation.");

            var game = _game;
            if (game is null || regionId == 0)
                return;
            try
            {
                game.Send(Protocol.BuildEatChickenIntoInstanceRequest(regionId));
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or SocketException)
            {
                Log($"Could not enter the Bounty match: {exception.Message}", "warn");
            }
        }

        private void HandleBountyGameEnd(byte[] body)
        {
            ulong regionId = 0;
            try
            {
                regionId = Protocol.ParseEatChickenRegionId(body);
            }
            catch (ProtocolError)
            {
            }

            var delay = RandomDelay(20, 60);
            SetBountyPhase(BountyPhase.Ended, Monotonic.Now + delay, "ended",
                $"Bounty match ended{(regionId > 0 ? $" (region {regionId})" : string.Empty)}; " +
                $"next start in {delay:0}s.");
            lock (_bountyLock)
            {
                // The Bounty Ticket payout arrives as an item update just after
                // the end notice; that update feeds the last-reward number.
                _bountyRegionId = 0;
            }
        }

        private void HandleBountyPlayerDead()
        {
            // The march died but the match is still running. Wait for the match
            // to end instead of registering into a second game.
            SetBountyPhase(BountyPhase.InBattle, Monotonic.Now + RandomDelay(25, 40), "in_battle",
                "Bounty march was eliminated; waiting for the match to end.");
        }

        private static double RandomDelay(double minSeconds, double maxSeconds) =>
            minSeconds + Random.Shared.NextDouble() * Math.Max(0.0, maxSeconds - minSeconds);

        // ---- protocol frame routing ----------------------------------------

        // Debug frame logging is capped per account: a busy account (a big item
        // list, a map sync) would otherwise flood the window when 60 accounts
        // run at once. Dropped lines are reported instead of piling up.
        private const double DebugFrameLinesPerSecond = 12.0;
        private const double DebugFrameBurst = 40.0;
        private const int DebugFrameDumpBytes = 512;

        // The fleet-wide budget protects the window when many accounts run in
        // Debug at the same time; the per-account bucket below keeps one busy
        // account from using all of it.
        private const double DebugFleetLinesPerSecond = 180.0;
        private const double DebugFleetBurst = 200.0;

        private static readonly object DebugFleetLock = new();
        private static double _debugFleetAllowance;
        private static double _debugFleetLast;

        private readonly object _frameLogLock = new();
        private double _frameLogAllowance;
        private double _frameLogLast;
        private int _frameLogDropped;

        /// <summary>
        /// Debug-only: prints the decoded game message - the game's own name for
        /// the opcode plus its protobuf fields - which is what troubleshooting a
        /// protocol change needs. At any other level this returns immediately.
        /// </summary>
        private void LogFrame(ushort opcode, byte[] body)
        {
            if (!AppLog.IsDebug)
                return;
            if (opcode is Protocol.Ping or Protocol.Pong)
                return;

            int dropped;
            lock (_frameLogLock)
            {
                var now = Monotonic.Now;
                if (_frameLogLast <= 0)
                {
                    _frameLogLast = now;
                    _frameLogAllowance = DebugFrameBurst;
                }

                _frameLogAllowance = Math.Min(DebugFrameBurst,
                    _frameLogAllowance + (now - _frameLogLast) * DebugFrameLinesPerSecond);
                _frameLogLast = now;

                if (_frameLogAllowance < 1.0 || !TakeFleetDebugBudget())
                {
                    _frameLogDropped++;
                    return;
                }

                _frameLogAllowance -= 1.0;
                dropped = _frameLogDropped;
                _frameLogDropped = 0;
            }

            if (dropped > 0)
                Log($"{dropped} game message(s) skipped by the debug rate limit.", "debug");

            var fields = DescribeBody(body);
            Log(fields.Length == 0
                    ? $"0x{opcode:x4} {Protocol.Name(opcode)}"
                    : $"0x{opcode:x4} {Protocol.Name(opcode)} {fields}",
                "debug");
        }

        /// <summary>
        /// Shared across every account: how many debug lines the whole client
        /// may write per second. Without it, 60 accounts in Debug could queue
        /// thousands of lines while the window repaints.
        /// </summary>
        private static bool TakeFleetDebugBudget()
        {
            lock (DebugFleetLock)
            {
                var now = Monotonic.Now;
                if (_debugFleetLast <= 0)
                {
                    _debugFleetLast = now;
                    _debugFleetAllowance = DebugFleetBurst;
                }

                _debugFleetAllowance = Math.Min(DebugFleetBurst,
                    _debugFleetAllowance + (now - _debugFleetLast) * DebugFleetLinesPerSecond);
                _debugFleetLast = now;
                if (_debugFleetAllowance < 1.0)
                    return false;

                _debugFleetAllowance -= 1.0;
                return true;
            }
        }

        /// <summary>One-line protobuf description, bounded so a big frame stays one line.</summary>
        private static string DescribeBody(byte[] body)
        {
            if (body.Length == 0)
                return string.Empty;

            var slice = body.Length > DebugFrameDumpBytes
                ? body[..DebugFrameDumpBytes]
                : body;
            try
            {
                var dump = Protocol.Dump(slice)
                    .Replace("\r", string.Empty)
                    .Replace("\n", "; ");
                if (body.Length > slice.Length)
                    dump += $"; {body.Length - slice.Length} more byte(s)";
                return dump.Length <= 600 ? dump : dump[..600] + "…";
            }
            catch (Exception)
            {
                // A debug line must never be able to break the account thread.
                return $"bytes({body.Length}): {Convert.ToHexString(slice).ToLowerInvariant()}";
            }
        }

        private void ReceiveFrame(ushort opcode, byte[] body)
        {
            LogFrame(opcode, body);
            switch (opcode)
            {
                case Protocol.PlayerBaseNotice:
                    try
                    {
                        StorePlayerBase(Protocol.ParsePlayerBaseNotice(body));
                    }
                    catch (ProtocolError exception)
                    {
                        Log($"Could not decode the account base data: {exception.Message}", "warn");
                    }

                    break;
                case Protocol.SyncEntitiesNotice:
                    HandleSyncEntities(body);
                    break;
                case Protocol.ViewMapReply:
                    HandleViewMapReply(body);
                    break;
                case Protocol.CreateMarchReply:
                    HandleCreateMarchReply(body);
                    break;
                case Protocol.IntoRegionNotice:
                    HandleIntoRegionNotice(body);
                    break;
                case Protocol.EntityStopMoveNotice:
                    HandleEntityStopMove(body);
                    break;
                case Protocol.CityInfoReply:
                    HandleCityInfoReply(body);
                    break;
                case Protocol.CarriageCapacityReply:
                    HandleTransportCapacityReply(body);
                    break;
                case Protocol.CarriageCreateReply:
                    HandleTransportCreateReply(body);
                    break;
                case Protocol.ChickenTurntableNotice:
                    HandleChickenTurntableNotice(body);
                    break;
                case Protocol.ChickenTurntableReply:
                    HandleChickenTurntableReply(body);
                    break;
                case Protocol.GuildBaseInfoReply:
                    try
                    {
                        SetGuildState(Protocol.ParseGuildBaseInfoReply(body), "server");
                    }
                    catch (ProtocolError exception)
                    {
                        Log($"Could not decode the Alliance state: {exception.Message}", "warn");
                    }

                    break;
                case Protocol.GuildJoinNotice:
                    try
                    {
                        SetGuildState(Protocol.ParseGuildJoinNoticeState(body), "join notice");
                    }
                    catch (ProtocolError exception)
                    {
                        Log($"Could not decode the Alliance join notice: {exception.Message}", "warn");
                    }

                    break;
                case Protocol.GuildQuitNotice:
                    SetGuildState(new GuildState { Known = true }, "quit notice");
                    break;
                case Protocol.AllHeroNotice:
                    try
                    {
                        StoreHeroes(Protocol.ParseAllHeroNotice(body));
                    }
                    catch (ProtocolError)
                    {
                    }

                    break;
                case Protocol.AllArmyNotice:
                    try
                    {
                        StoreTroops(Protocol.ParseAllArmyNotice(body));
                    }
                    catch (ProtocolError)
                    {
                    }

                    break;
                case Protocol.AllItemNotice:
                    try
                    {
                        StoreItems(Protocol.ParseAllItemNotice(body));
                    }
                    catch (ProtocolError)
                    {
                    }

                    break;
                case Protocol.ItemUseReply:
                    HandleItemUseReply(body);
                    break;
                case Protocol.UpdateItemNotice:
                    try
                    {
                        if (Protocol.ParseUpdateItemNotice(body) is { } item)
                            StoreItemUpdate(item);
                    }
                    catch (ProtocolError)
                    {
                    }

                    break;
                case Protocol.EatChickenPairingInfoReply:
                    if (_bountyAuto)
                        HandleBountyPairingInfo(body);
                    break;
                case Protocol.EatChickenPairingRegisterReply:
                    if (_bountyAuto)
                        HandleBountyRegisterReply(body);
                    break;
                case Protocol.EatChickenPairingSucceedNotice:
                    if (_bountyAuto)
                        HandleBountyPairingSucceed(body);
                    break;
                case Protocol.EatChickenGameEndDataNotice:
                    if (_bountyAuto)
                        HandleBountyGameEnd(body);
                    break;
                case Protocol.EatChickenPlayerDeadNotice:
                    if (_bountyAuto)
                        HandleBountyPlayerDead();
                    break;
            }

            if (opcode is Protocol.GuildJoinReply or Protocol.GuildQuitReply or Protocol.GuildJoinNotice
                or Protocol.GuildQuitNotice or Protocol.GuildRecommendListReply or Protocol.GuildSearchReply)
            {
                try
                {
                    _guildReplies.Add((opcode, body));
                }
                catch (InvalidOperationException)
                {
                }
            }

            if (opcode is Protocol.GuildAssistUpdateNotice or Protocol.GuildAssistListReply
                or Protocol.GuildAssistHelpOtherReply)
            {
                HandleAllianceAssistFrame(opcode, body);
                if (AppLog.Allows("info"))
                    _emit("notice", Id, new JsonObject { ["name"] = Protocol.Name(opcode) });
            }
        }

        private byte[] WaitGuildActionReply(ushort opcode, double timeout = 12.0)
        {
            var deadline = Monotonic.Now + timeout;
            while (true)
            {
                var remaining = deadline - Monotonic.Now;
                if (remaining <= 0)
                    throw new TimeoutException("Timed out waiting for the alliance action reply.");
                if (!_guildReplies.TryTake(out var entry, TimeSpan.FromSeconds(remaining)))
                    throw new TimeoutException("Timed out waiting for the alliance action reply.");
                if (entry.Opcode == opcode)
                    return entry.Body;
            }
        }

        private void PerformGuildAction(string action, ulong? guildId, string? guildName)
        {
            var game = _game;
            if (game is null)
            {
                EmitGuildActionResult(action, false, guildId, guildName,
                    "Connect this account before changing its alliance.");
                return;
            }

            byte[] request;
            ushort expectedOpcode;
            ushort expectedNotice;
            if (action is "join" or "join_by_name")
            {
                if (action == "join_by_name")
                {
                    if (string.IsNullOrWhiteSpace(guildName))
                    {
                        EmitGuildActionResult(action, false, guildId, guildName, "Enter an Alliance TAG.");
                        return;
                    }
                }
                else
                {
                    if (guildId is null)
                    {
                        EmitGuildActionResult(action, false, guildId, guildName, "Enter a numeric Alliance ID.");
                        return;
                    }

                    try
                    {
                        Protocol.BuildGuildJoinRequest(guildId.Value);
                    }
                    catch (Exception exception)
                    {
                        EmitGuildActionResult(action, false, guildId, guildName, exception.Message);
                        return;
                    }
                }

                if (action == "join_by_name")
                {
                    expectedOpcode = Protocol.GuildJoinReply;
                    expectedNotice = Protocol.GuildJoinNotice;
                    request = Array.Empty<byte>();
                }
                else
                {
                    request = Protocol.BuildGuildJoinRequest(guildId!.Value);
                    expectedOpcode = Protocol.GuildJoinReply;
                    expectedNotice = Protocol.GuildJoinNotice;
                }
            }
            else if (action == "leave")
            {
                request = Protocol.BuildGuildQuitRequest();
                expectedOpcode = Protocol.GuildQuitReply;
                expectedNotice = Protocol.GuildQuitNotice;
            }
            else
            {
                throw new ArgumentException("Unknown alliance action.");
            }

            DrainGuildReplies();
            GuildInfo? resolvedGuild = null;
            try
            {
                if (action == "join_by_name")
                {
                    var tagMatch = Regex.Match(guildName!.Trim(), @"\[([^\]]+)\]\s*(.+)");
                    var tag = tagMatch.Success ? tagMatch.Groups[1].Value : guildName!.Trim();
                    game.Send(Protocol.BuildGuildSearchRequest(tag));
                    var searchReply = WaitGuildActionReply(Protocol.GuildSearchReply);
                    var guilds = Protocol.ParseGuildSearchReply(searchReply);
                    resolvedGuild = FindSearchedGuild(guildName!, guilds);
                    guildId = resolvedGuild.Id;
                    request = Protocol.BuildGuildJoinRequest(guildId.Value);
                }

                game.Send(request);
                var gotReply = false;
                var gotNotice = false;
                var deadline = Monotonic.Now + 12.0;
                while (true)
                {
                    if (gotReply && gotNotice)
                        break;
                    var remaining = deadline - Monotonic.Now;
                    if (remaining <= 0)
                        throw new TimeoutException("Timed out waiting for the alliance action reply.");
                    if (!_guildReplies.TryTake(out var entry, TimeSpan.FromSeconds(remaining)))
                        throw new TimeoutException("Timed out waiting for the alliance action reply.");
                    if (entry.Opcode == expectedOpcode)
                    {
                        if (action is "join" or "join_by_name")
                        {
                            var (replyGuildId, replyError) = Protocol.ParseGuildJoinReplyDetails(entry.Body);
                            if (replyError != 0)
                            {
                                throw new InvalidOperationException(
                                    $"The game server rejected the Alliance join (error {replyError}).");
                            }

                            if (replyGuildId != guildId!.Value)
                            {
                                throw new InvalidOperationException(
                                    "The server reply did not confirm the requested Alliance ID.");
                            }
                        }
                        else
                        {
                            var quitError = Protocol.ParseGuildQuitReplyError(entry.Body);
                            if (quitError != 0)
                            {
                                throw new InvalidOperationException(
                                    $"The game server rejected leaving the Alliance (error {quitError}).");
                            }
                        }

                        gotReply = true;
                        continue;
                    }

                    if (entry.Opcode == expectedNotice)
                    {
                        if (action is "join" or "join_by_name")
                        {
                            var noticeGuildId = Protocol.ParseGuildJoinNotice(entry.Body);
                            if (noticeGuildId != guildId!.Value)
                                continue;
                        }

                        gotNotice = true;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or TimeoutException or ProtocolError
                                                  or InvalidOperationException or ArgumentException
                                                  or SocketException or ObjectDisposedException)
            {
                var message = exception is TimeoutException
                    ? "Timed out waiting for the alliance action reply."
                    : exception.Message;
                EmitGuildActionResult(action, false, guildId, guildName, message);
                return;
            }

            if (action is "join" or "join_by_name")
            {
                // The join notice normally arrives with the reply; refresh the
                // state anyway so a slow notice cannot leave the account guildless.
                if (IsHelpEnabled())
                    EmitHelpState("waiting", true);
                ScheduleGuildRefresh();
            }
            else
            {
                SetGuildState(new GuildState { Known = true }, "leave");
                ScheduleGuildRefresh();
            }

            EmitGuildActionResult(action, true, guildId, guildName, null, resolvedGuild?.Name);
        }

        private void EmitGuildActionResult(string action, bool success, ulong? guildId, string? guildName,
            string? error, string? resolvedGuildName = null)
        {
            var data = new JsonObject
            {
                ["action"] = action,
                ["success"] = success,
                ["guild_id"] = guildId is null ? null : JsonValue.Create(guildId.Value),
                ["guild_name"] = resolvedGuildName ?? guildName
            };
            if (error is not null)
                data["error"] = error;
            _emit("guild_action_result", Id, data);
        }

        private void DrainGuildReplies()
        {
            while (_guildReplies.TryTake(out _))
            {
            }
        }

        // ---- connection -----------------------------------------------------

        private void StartReader(GameClient game)
        {
            _stopReader = false;
            var reader = new Thread(() =>
            {
                var nextPing = Monotonic.Now + 15.0;
                var nextGuildCheck = Monotonic.Now + 30.0;
                string? disconnected = null;
                while (!_stopReader)
                {
                    (ushort Opcode, byte[] Body) frame;
                    try
                    {
                        frame = game.Recv(0.25);
                    }
                    catch (TimeoutException)
                    {
                        // Keep the Alliance state fresh: a join made while this
                        // session is open must resume Auto Help without a reconnect.
                        if (Monotonic.Now >= nextGuildCheck)
                        {
                            RequestGuildState();
                            nextGuildCheck = Monotonic.Now + 30.0;
                        }

                        if (Monotonic.Now >= nextPing)
                        {
                            try
                            {
                                game.Send(Protocol.BuildPing());
                            }
                            catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                                               or SocketException)
                            {
                                disconnected = $"Heartbeat send failed: {exception.Message}";
                                break;
                            }

                            nextPing = Monotonic.Now + 15.0;
                        }

                        continue;
                    }
                    catch (Exception exception) when (exception is ServerClosedException or IOException
                                                       or SocketException or ObjectDisposedException)
                    {
                        disconnected = $"Game server disconnected: {exception.Message}";
                        break;
                    }

                    if (frame.Opcode == Protocol.Ping)
                    {
                        try
                        {
                            game.Send(Protocol.BuildPong());
                        }
                        catch (Exception exception) when (exception is IOException or ObjectDisposedException
                                                           or SocketException)
                        {
                            disconnected = $"Heartbeat send failed: {exception.Message}";
                            break;
                        }

                        continue;
                    }

                    if (frame.Opcode == Protocol.Pong)
                        continue;
                    // Every other frame was already dispatched by
                    // GameClient.OnFrame while it was decoded. Dispatching it
                    // again here would run each notice (help, guild state,
                    // Bounty) twice.
                }

                if (disconnected is not null && !_stopReader)
                {
                    if (ReferenceEquals(_game, game))
                        _game = null;
                    game.Close();
                    DisableAllianceAutoHelp("off");
                    _emit("connection", Id, new JsonObject
                    {
                        ["connected"] = false,
                        ["message"] = disconnected
                    });
                }
            })
            { IsBackground = true, Name = $"recv-{Id}" };
            _reader = reader;
            reader.Start();
        }

        private void Connect(string capturePath, string? customServerHost)
        {
            if (_game is not null)
            {
                Log("Already connected.");
                return;
            }

            lock (_helpLock)
            {
                _helpEnabled = false;
                _lastListRequest = 0.0;
                _lastHelpRequest = 0.0;
            }

            DrainGuildReplies();
            lock (_itemLock)
            {
                // A new session starts with an empty card; the first
                // MsgGS2CLAllItemNotice fills in the real balance and the bag.
                _bountyTickets = 0;
                _bountyTicketLastReward = 0;
                _bountyTicketKnown = false;
                _bagItems.Clear();
                _bagKnown = false;
            }

            // A fresh session may be a fixed account: the 14000 lock and the
            // data of the previous session start over.
            _bountyUnavailable = false;
            _turntableActivityId = Protocol.BountyTurntableActivityId;
            _turntableActivityFromServer = false;
            lock (_playerLock)
            {
                _playerBase = null;
            }

            if (!File.Exists(capturePath))
                throw new ArgumentException("captured_f3.json not found. Import a capture file first.");
            using var captureDocument = JsonDocument.Parse(File.ReadAllText(capturePath));
            var capture = captureDocument.RootElement;
            var request = capture.TryGetProperty("ls_request", out var requestElement) &&
                          requestElement.ValueKind == JsonValueKind.Object
                ? requestElement
                : default;

            var source = capture.TryGetProperty("source", out var sourceElement) &&
                         sourceElement.ValueKind == JsonValueKind.String
                ? sourceElement.GetString()
                : null;
            if (source == "selenium_igg_embed_result" ||
                capture.TryGetProperty("platform_token", out _))
            {
                throw new ArgumentException("This is a platform-token capture, not a game LoginServer capture.");
            }

            var account = ReadIdentifier(request, "account");
            var webSession = ReadText(request, "web_session");
            var udid = ReadText(request, "udid");
            var loginServer = ReadText(request, "login_server");
            if (account is null || string.IsNullOrEmpty(webSession) || string.IsNullOrEmpty(udid) ||
                string.IsNullOrEmpty(loginServer))
            {
                throw new ArgumentException(
                    "Capture is missing the LoginServer account/session/device fields.");
            }

            var deviceId = ReadText(capture, "device_id");
            if (string.IsNullOrEmpty(deviceId))
                throw new ArgumentException("Capture is missing the GameServer device id.");
            // The client version is deliberately not required or sent: 1.62
            // servers accept the GameServer login without field 10, so a
            // capture taken on an older build keeps working after an update.

            Log("Connecting to LoginServer; session values are kept private.");
            var loginFrame = Protocol.LsLogin(account.Value, webSession!, udid!,
                campId: ReadNumber(request, "camp_id") ?? 0,
                areaId: ReadNumber(request, "area_id") ?? 0,
                gameId: ReadText(request, "game_id") ?? Protocol.DefaultGameId,
                language: ReadNumber(request, "language") ?? 1);

            byte[]? reply = null;
            Exception? lastError = null;
            var attempted = LoginServerCandidates(loginServer!);
            for (var index = 0; index < attempted.Count; index++)
            {
                var (loginHost, loginPort) = attempted[index];
                var login = new GameClient(loginHost, loginPort, index == 0 ? 10.0 : 4.0);
                try
                {
                    login.Connect();
                }
                catch (Exception exception) when (exception is SocketException or IOException or TimeoutException)
                {
                    lastError = exception;
                    if (index + 1 < attempted.Count)
                    {
                        Log($"LoginServer {loginHost}:{loginPort} is unreachable ({exception.Message}); " +
                            "trying the next known route.", "warn");
                    }

                    continue;
                }

                try
                {
                    login.Send(loginFrame);
                    try
                    {
                        var (body, _) = login.WaitFor(Protocol.LsLoginReply, 10.0);
                        reply = body;
                    }
                    catch (TimeoutException)
                    {
                        throw new InvalidOperationException(
                            "LoginServer did not reply; check capture freshness and network.");
                    }

                    break;
                }
                finally
                {
                    login.Close();
                }
            }

            if (reply is null)
            {
                var detail = lastError is not null ? $" Last error: {lastError.Message}" : string.Empty;
                throw new InvalidOperationException(
                    "No LoginServer route was reachable; check the network or record a fresh capture." + detail);
            }

            var session = Protocol.ParseLsLoginReply(reply);
            if (session.ErrorCode is not null and not 0)
                throw new InvalidOperationException($"LoginServer rejected the session (error {session.ErrorCode}).");
            if (string.IsNullOrEmpty(session.LoginSession))
                throw new InvalidOperationException("LoginServer returned no fresh game session.");
            var playerId = session.PlayerId is not null and not 0 ? session.PlayerId.Value : account.Value;
            lock (_farmLock)
            {
                _farmPlayerId = playerId;
                _farmKingdomId = session.KingdomId is ulong kingdomId && kingdomId <= uint.MaxValue
                    ? (uint)kingdomId
                    : 0;
                _farmRegionId = 0;
                _farmNodes.Clear();
                // D1: a reconnect invalidates every confirmed march from the
                // previous session. Targets that are not seen again at the node
                // are lost; the fresh session must not inherit them.
                _farmTargets.ClearTargets();
                _farmTargets.ClearExclusions();
                _farmOutcomeUnknownSlots.Clear();
                _farmRecalledSlots.Clear();
                _farmMarchEntities.Clear();
                _farmHumanSimDispatchAt.Clear();
                _farmHasCastlePosition = false;
                _farmMarchOutcomeUnknown = false;
                _farmWaitingMapSinceUtc = DateTime.MinValue;
                _farmMapUnknownReported = false;
                _farmLastMapRequestUtc = DateTime.MinValue;
                _farmLastMapNoticeUtc = DateTime.MinValue;
            }

            _farmReplyGate.DiscardStale();

            string host;
            int port;
            string? routeHost = null;
            var literal = true;
            if (customServerHost is not null)
            {
                (host, port) = CustomServerEndpoint(capture, customServerHost);
                Log($"Using custom GameServer host and the account JSON port {port}.");
            }
            else
            {
                (host, port) = ResolveGameServerAddress(capture, session, EdgeTable.Value);
                routeHost = host;
                literal = IPAddress.TryParse(host, out _);
                if (!literal)
                {
                    RouteChoice picked;
                    try
                    {
                        picked = EdgeRoute.ResolveRouteAsync(host, port).GetAwaiter().GetResult();
                    }
                    catch (RouteError exception)
                    {
                        throw new InvalidOperationException(
                            $"GameServer {routeHost}:{port} is not reachable from this network: {exception.Message}");
                    }

                    host = picked.Ip;
                    if (picked.Source == "system")
                        Log($"GameServer {routeHost}:{port} -> {host} (system DNS).");
                    else
                    {
                        Log($"GameServer {routeHost}:{port} -> {host} " +
                            $"(via {picked.Source}; system DNS answers were not reachable).", "warn");
                    }
                }
            }

            Log("Connecting to the GameServer and initializing the account session.");
            var game = new GameClient(host, port, 10.0)
            {
                OnFrame = ReceiveFrame
            };
            try
            {
                try
                {
                    game.Connect();
                }
                catch (Exception exception) when (exception is SocketException or IOException or TimeoutException)
                {
                    if (routeHost is null || literal)
                        throw;
                    EdgeRoute.ClearRouteCache();
                    var picked = EdgeRoute.ResolveRouteAsync(routeHost, port, useCache: false).GetAwaiter().GetResult();
                    if (picked.Ip == host)
                        throw;
                    Log($"First GameServer address failed; retrying {routeHost} via {picked.Ip}.", "warn");
                    host = picked.Ip;
                    game = new GameClient(host, port, 10.0) { OnFrame = ReceiveFrame };
                    game.Connect();
                }

                game.Login(playerId, session.LoginSession!, deviceId!);
                if (game.LoginError is not null and not 0)
                    throw new InvalidOperationException($"GameServer rejected login (error {game.LoginError}).");
                var worldDeadline = Monotonic.Now + 5.0;
                while (game.ArmyId is null && Monotonic.Now < worldDeadline)
                {
                    try
                    {
                        game.Recv(Math.Min(0.25, worldDeadline - Monotonic.Now));
                    }
                    catch (TimeoutException)
                    {
                        continue;
                    }
                }

                var worldAvailable = game.ArmyId is not null;
                if (worldAvailable)
                {
                    Log("Game login accepted; completing the world handshake.");
                    game.Handshake(playerId: playerId, burst: true, timeout: 10.0, quiet: 1.0);
                    var until = Monotonic.Now + 2.0;
                    while (Monotonic.Now < until)
                    {
                        try
                        {
                            game.Recv(Math.Min(0.25, until - Monotonic.Now));
                        }
                        catch (TimeoutException)
                        {
                            continue;
                        }
                    }
                }
                else
                {
                    Log("Game login accepted without world/army data. Skipping the remaining " +
                        "world-dependent handshake and startup burst; this connection is Alliance-only.", "warn");
                }

                GuildState? guild = null;
                if (worldAvailable)
                {
                    guild = QueryGuildState(game);
                    if (guild is null)
                        Log("Could not read this account's Alliance state; Auto Help will ask again later.", "warn");
                    else
                        SetGuildState(guild, "login");
                }

                _game = game;
                StartReader(game);
                if (worldAvailable)
                    RequestCityInfo();
                _emit("connection", Id, new JsonObject
                {
                    ["connected"] = true,
                    ["player_id"] = JsonValue.Create(playerId),
                    ["army_id"] = game.ArmyId is null ? null : JsonValue.Create(game.ArmyId.Value),
                    ["world_available"] = worldAvailable,
                    ["guild_known"] = guild?.Known ?? false,
                    ["in_guild"] = guild?.InGuild ?? false,
                    ["guild_name"] = guild?.DisplayName ?? string.Empty
                });
                if (worldAvailable)
                    Log("Connected and ready for Alliance actions.");
                else
                    Log("Connected in Alliance-only mode; world features are unavailable.", "warn");


            }
            catch (Exception)
            {
                game.Close();
                throw;
            }
        }

        private void Disconnect(string message = "Disconnected by user.")
        {
            _autoSpin = false;
            _spinWorkerStop = true;
            lock (_spinLock)
            {
                _spinPending = null;
            }

            if (_spinStateName != "off")
                EmitSpinState("off", false);

            bool hadPlayerBase;
            lock (_playerLock)
            {
                hadPlayerBase = _playerBase is not null;
                _playerBase = null;
            }

            if (hadPlayerBase)
                EmitPlayerBase(null);

            bool hadBag;
            lock (_itemLock)
            {
                hadBag = _bagKnown || _bagItems.Count > 0;
                _bagItems.Clear();
                _bagKnown = false;
            }

            if (hadBag)
                EmitBagItems();

            bool hadTransport;
            lock (_transportLock)
            {
                hadTransport = _tradingPostKnown || _castles.Count > 0;
                _castles.Clear();
                _tradingPostKnown = false;
                _tradingPostLevel = 0;
                _cityInfoRequested = false;
            }

            lock (_carriageLock)
            {
                _carriageTarget = null;
            }

            if (hadTransport)
                EmitTransportInfo();

            lock (_farmLock)
            {
                _farmRegionId = 0;
                _farmNodes.Clear();
                _farmHasCastlePosition = false;
                // D1: drop every target of the dead session so stale confirmed
                // marches cannot pin slots after a reconnect.
                _farmTargets.ClearTargets();
                _farmTargets.ClearExclusions();
                _farmOutcomeUnknownSlots.Clear();
                _farmHumanSimDispatchAt.Clear();
                _farmWaitingMapSinceUtc = DateTime.MinValue;
                _farmMapUnknownReported = false;
                _farmLastMapNoticeUtc = DateTime.MinValue;
                _farmLastNoNodeNoticeUtc = DateTime.MinValue;
                _farmLastMapRequestUtc = DateTime.MinValue;
                // The session the worker was dispatching on is gone: stop it so a
                // dead session can no longer request maps or emit waiting states.
                // A re-applied plan on the next connect restarts (or reuses) it.
                _farmWorkerStop = true;
            }

            _farmWake.Set();

            DisableAllianceAutoHelp();
            _stopReader = true;
            _reader = null;
            var game = _game;
            _game = null;
            DrainGuildReplies();
            lock (_guildLock)
            {
                _guild = GuildState.Unknown;
            }

            SetBountyPhase(BountyPhase.Off, 0, _bountyAuto ? "waiting_for_connection" : "off");
            if (game is not null)
            {
                game.Close();
                _emit("connection", Id, new JsonObject
                {
                    ["connected"] = false,
                    ["message"] = message
                });
            }
        }

        public void Shutdown()
        {
            _bountyWorkerStop = true;
            _bountyAuto = false;
            _spinWorkerStop = true;
            _autoSpin = false;
            _farmWorkerStop = true;
            _farmWake.Set();
            lock (_farmLock)
            {
                _farmTargets.ClearAll();
                _farmOutcomeUnknownSlots.Clear();
            }

            Disconnect();
            try
            {
                _queue.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // ---- capture helpers -------------------------------------------------

        private static string? ReadText(JsonElement element, string property)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return null;
            if (!element.TryGetProperty(property, out var value))
                return null;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        }

        private static ulong? ReadNumber(JsonElement element, string property)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return null;
            if (!element.TryGetProperty(property, out var value))
                return null;
            return value.ValueKind switch
            {
                JsonValueKind.Number when value.TryGetUInt64(out var number) => number,
                JsonValueKind.String when ulong.TryParse(value.GetString(), out var number) => number,
                _ => null
            };
        }

        private static ulong? ReadIdentifier(JsonElement element, string property)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return null;
            if (!element.TryGetProperty(property, out var value))
                return null;
            return value.ValueKind switch
            {
                JsonValueKind.Number when value.TryGetUInt64(out var number) => number,
                JsonValueKind.String when ulong.TryParse(value.GetString(), out var number) => number,
                _ => null
            };
        }
    }

    /// <summary>The decoded edge table, loaded once when the backend starts.</summary>
    private static readonly Lazy<EdgeTable?> EdgeTable = new(LoadEdgeTable);

    private static EdgeTable? LoadEdgeTable()
    {
        try
        {
            // The table is embedded in the executable; no external file is needed.
            return EdgeRoute.LoadTable();
        }
        catch (Exception)
        {
            // A missing table is not fatal: edge_route falls back to the
            // kingdom/port formula.
            return null;
        }
    }
}
