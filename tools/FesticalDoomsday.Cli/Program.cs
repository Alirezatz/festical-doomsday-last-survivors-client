using System.Text;
using System.Text.Json;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Updates;

// Optional log-level override for diagnostics (the GUI persists its level in
// settings.json; the CLI stays at Normal unless asked explicitly). Applied
// before the update-client branch too, so both modes honor it.
if (Enum.TryParse<FesticalDoomsday.Client.Services.LogVerbosity>(
        Environment.GetEnvironmentVariable("FESTICALDOOMSDAY_LOG_LEVEL"),
        ignoreCase: true, out var cliLogLevel))
{
    FesticalDoomsday.Client.Services.AppLog.Level = cliLogLevel;
}

if (args.Length > 0
    && (string.Equals(args[0], "update-client", StringComparison.OrdinalIgnoreCase)
        || string.Equals(args[0], "opcodes-update", StringComparison.OrdinalIgnoreCase)))
{
    return await RunUpdateClientAsync(args[1..]);
}

if (args.Length > 0)
{
    if (args[0] is "--help" or "-h")
    {
        PrintHelp();
        return 0;
    }

    Console.Error.WriteLine("Unknown arguments. Run with --help for usage.");
    return 2;
}

// JSON lines are UTF-8 (RFC 8259). Console.In otherwise decodes redirected
// input with the OEM code page on Windows, which mangles non-ASCII account
// paths and turns a UTF-8 BOM into three stray characters. Detecting the
// byte-order mark also accepts UTF-16 input files.
if (Console.IsInputRedirected)
{
    Console.SetIn(new StreamReader(
        Console.OpenStandardInput(),
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        detectEncodingFromByteOrderMarks: true));
}

const int MaxCommandLineCharacters = 1_048_576;

var writeLock = new object();
using var cancellation = new CancellationTokenSource();
using var backend = new BackendBridge(element =>
{
    try
    {
        lock (writeLock)
            Console.WriteLine(element.GetRawText());
    }
    catch (IOException)
    {
        // Downstream closed the pipe (e.g. `| head -1`): stop reading instead
        // of crashing the backend output thread.
        cancellation.Cancel();
    }
});

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

backend.Start();
var shutdownSent = false;
try
{
    while (true)
    {
        var (line, oversized) = await ReadBoundedLineAsync(
            Console.In, MaxCommandLineCharacters, cancellation.Token);
        if (oversized)
        {
            lock (writeLock)
            {
                Console.Error.WriteLine(
                    $"Invalid command JSON: line exceeds the maximum length of {MaxCommandLineCharacters} characters.");
            }

            continue;
        }

        if (line is null)
            break;

        line = line.TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(line))
            continue;

        try
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("Each command must be a JSON object.");
            backend.Send(document.RootElement.Clone());
            if (document.RootElement.TryGetProperty("action", out var action) &&
                action.ValueKind == JsonValueKind.String &&
                action.GetString() == "shutdown")
            {
                // The backend stops at shutdown; later lines would be queued
                // forever without ever being answered, so exit now instead
                // of waiting for stdin to close.
                shutdownSent = true;
                break;
            }
        }
        catch (JsonException exception)
        {
            lock (writeLock)
            {
                Console.Error.WriteLine($"Invalid command JSON: {exception.Message}");
            }
        }
    }
}
catch (OperationCanceledException)
{
}
catch (IOException)
{
    // Stdin itself failed (broken pipe/device): treat it like EOF.
}

if (!shutdownSent)
    backend.Send(new { action = "shutdown" });
return 0;

static void PrintHelp()
{
    Console.WriteLine("""
        Festical Doomsday Client CLI

        Reads backend commands as JSON objects, one per line, from standard input.
        Writes backend events as JSON objects, one per line, to standard output.
        Use the account JSON file path as the "account" value in commands.

        Supported actions:
          ping, shutdown
          connect, disconnect, remove
          alliance_auto_help, alliance_help_mode
          bounty_auto, bounty_spin
          guild_refresh, guild_join, guild_join_by_name, guild_leave
          bag_items, item_use
          transport_info, transport_capacity, transport_send
          city_growth_toggle, city_growth_poll, city_growth_stop
          growup_start, growup_stop
          refinery_start, refinery_stop, refinery_query
          gift_collect_set (global, no account needed)
          alliance_tech_set (global, no account needed), alliance_tech_donate
          auto_connect_set (global, no account needed)
          farm_plan, farm_state, farm_recall, farm_resume
          account_stats (session statistics: power/resource growth, march gathers)

        Account commands use "account" (the account JSON file path). Optional
        fields are action-specific: enabled, mode, guild_id, guild_name,
        item_id, count, target_id, sub_type, amount, custom_server_host,
        building_id, queue_index, capture_path and plan. growup_start takes
        mode "city" (place missing buildings, then upgrade the account's city
        buildings automatically) plus optional "research": true (Research Lab
        queue, one technology at a time) and "heroes": true (feed EXP manuals
        to heroes), reporting progress as growup_state events.
        gift_collect_set takes "enabled" and toggles the fleet-wide reward
        collection (alliance gifts, activity rewards and shop rewards every
        30 minutes on every connected account, one at a time).
        auto_connect_set takes "enabled" and toggles the fleet-wide Auto
        Connect (off by default): while it is on, every account that goes
        offline, for any reason, is connected again right away; a failed
        attempt is retried after a wait that grows up to half a minute.
        alliance_tech_set takes "enabled" and toggles the fleet-wide Alliance
        Technology donation (every hour, all available donation chances are
        donated to the alliance-marked technology on every connected account,
        one at a time; if none is marked, a technology that is not full yet
        is used). alliance_tech_donate runs one donation pass for a single
        account right now; optional "count" caps the number of donation chances
        spent in that pass (omit it to use all available chances).
        refinery_start takes an optional mode like
        "plant=1;harvest=1;levelup=1" and then keeps the account's Refinery
        vats busy (harvest finished, collect alloys, refill empty, level up),
        reporting progress as refinery_state events. refinery_query reports
        one refinery_info event with the full vat/seed state.

        Example:
          {"action":"connect","account":"C:\\accounts\\account.json"}
          {"action":"guild_refresh","account":"C:\\accounts\\account.json"}
          {"action":"disconnect","account":"C:\\accounts\\account.json"}

        Commands may be piped in or entered interactively. Account files contain
        live login credentials; keep them private.

        Update Client:
          update-client --game-path <folder> [--dump <dump.cs>] [--check] [--dry-run]
          (opcodes-update is kept as an alias)
          Refreshes opcodes.json and protocol-layout.json from the game
          client, then re-extracts the data catalogs (edge servers, buffs,
          items, city growth, alliance technology, farm tables,
          trading-post levels, name book, bounty parameters) in-process
          with AssetsTools.NET — no Python needed.
        """);
}

static async Task<(string? Line, bool Oversized)> ReadBoundedLineAsync(
    TextReader reader, int maxCharacters, CancellationToken cancellationToken)
{
    var builder = new StringBuilder();
    var oversized = false;
    var single = new char[1];
    while (true)
    {
        var read = await reader.ReadAsync(single.AsMemory(), cancellationToken);
        if (read == 0)
            return (oversized, builder.Length == 0) switch
            {
                (true, _) => (null, true),
                (false, true) => (null, false),
                _ => (builder.ToString(), false)
            };
        var c = single[0];
        if (c is '\n' or '\r')
            return oversized ? (null, true) : (builder.ToString(), false);
        if (builder.Length < maxCharacters)
            builder.Append(c);
        else
            oversized = true;
    }
}

/// <summary>
/// Asked by the dumper runner only when no Il2CppDumper exists next to the
/// CLI (App Data folder) or in the local cache. On a redirected stdin there
/// is nobody to ask, so the download is declined.
/// </summary>
static async Task<bool> ConfirmDumperDownloadAsync(string message, CancellationToken cancellationToken)
{
    if (Console.IsInputRedirected)
        return false;
    Console.Error.WriteLine(message);
    Console.Error.Write("Download Il2CppDumper from GitHub now? [y/N] ");
    var line = await Console.In.ReadLineAsync(cancellationToken);
    return line?.Trim().ToLowerInvariant() is "y" or "yes";
}

static async Task<int> RunUpdateClientAsync(string[] arguments)
{
    string? gamePath = null;
    string? dumpPath = null;
    var checkOnly = false;
    var dryRun = false;

    for (var index = 0; index < arguments.Length; index++)
    {
        var argument = arguments[index];
        if (argument.StartsWith("--game-path=", StringComparison.Ordinal) ||
            argument.StartsWith("--dump=", StringComparison.Ordinal))
        {
            var separator = argument.IndexOf('=');
            var option = argument[..separator];
            var value = argument[(separator + 1)..];
            if (value.Length == 0)
            {
                Console.Error.WriteLine($"Missing value for {option}.");
                return 2;
            }

            if (option == "--game-path")
                gamePath = value;
            else
                dumpPath = value;
            continue;
        }

        switch (arguments[index])
        {
            case "--help":
            case "-h":
                Console.WriteLine(
                    "Usage: update-client --game-path <folder> [--dump <dump.cs>] [--check] [--dry-run]");
                return 0;
            case "--check":
                checkOnly = true;
                break;
            case "--dry-run":
                dryRun = true;
                break;
            case "--game-path":
            case "--dump":
                if (index + 1 >= arguments.Length || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine($"Missing value for {arguments[index]}.");
                    return 2;
                }

                if (arguments[index] == "--game-path")
                    gamePath = arguments[++index];
                else
                    dumpPath = arguments[++index];
                break;
            default:
                Console.Error.WriteLine($"Unknown update-client option: {arguments[index]}.");
                return 2;
        }
    }

    if (string.IsNullOrWhiteSpace(gamePath))
    {
        Console.Error.WriteLine("--game-path is required.");
        return 2;
    }

    var service = new OpcodesUpdateService(
        new GameClientLocator(),
        new ClientVersionDetector(),
        new Il2CppDumperOpcodeSource(),
        new OpcodeJsonWriter(),
        OpcodeTable.DefaultDataPath,
        OpcodeTable.CurrentSnapshot,
        new Il2CppDumperRunner(ConfirmDumperDownloadAsync));
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler onCancelKeyPress = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += onCancelKeyPress;
    OpcodeUpdateResult result;
    try
    {
        result = await service.UpdateAsync(
            new OpcodeUpdateRequest(gamePath, dumpPath, checkOnly, dryRun),
            progress: null,
            cancellationToken: cancellation.Token);
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("Opcode update was cancelled.");
        return 130;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception.Message);
        return 2;
    }
    finally
    {
        Console.CancelKeyPress -= onCancelKeyPress;
    }

    if (result.Client is not null)
        Console.WriteLine($"Client version: {result.Client.Version}");
    if (result.CurrentVersion is not null)
        Console.WriteLine($"Opcode table version: {result.CurrentVersion}");

    switch (result.Status)
    {
        case OpcodeUpdateStatus.UpToDate:
            Console.WriteLine("Already up to date.");
            return 0;
        case OpcodeUpdateStatus.OutOfDate:
            Console.Error.WriteLine(result.Error?.Message ?? "The opcode table is out of date.");
            return 1;
        case OpcodeUpdateStatus.Updated:
        case OpcodeUpdateStatus.Preview:
            Console.WriteLine(
                $"{result.Added} added, {result.Removed} removed, {result.Renamed} renamed.");
            if (result.LayoutMessageCount > 0)
                Console.WriteLine($"Protocol layout: {result.LayoutMessageCount} messages extracted.");
            if (result.CatalogRefresh is not null)
                Console.WriteLine(result.CatalogRefresh);
            if (result.GpcLoginRefresh is not null)
                Console.WriteLine(result.GpcLoginRefresh);
            if (result.Status == OpcodeUpdateStatus.Preview)
                Console.WriteLine("Dry run complete; no files were written.");
            else if (result.BackupPath is not null)
                Console.WriteLine("Previous opcode data backed up.");
            return 0;
        case OpcodeUpdateStatus.ExtractionNotImplemented:
            Console.Error.WriteLine(result.Error?.Message ?? "Opcode extraction is not implemented.");
            return 3;
        case OpcodeUpdateStatus.Cancelled:
            Console.Error.WriteLine("Opcode update was cancelled.");
            return 130;
        default:
            Console.Error.WriteLine(result.Error?.Message ?? "Opcode update failed.");
            return 2;
    }
}
