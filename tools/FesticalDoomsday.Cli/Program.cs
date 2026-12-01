using System.Text.Json;
using FesticalDoomsday.Client.Services;

if (args.Length > 0)
{
    if (args.Length == 1 && args[0] is "--help" or "-h")
    {
        PrintHelp();
        return 0;
    }

    Console.Error.WriteLine("Unknown arguments. Run with --help for usage.");
    return 2;
}

var writeLock = new object();
using var cancellation = new CancellationTokenSource();
using var backend = new BackendBridge(element =>
{
    lock (writeLock)
        Console.WriteLine(element.GetRawText());
});

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

backend.Start();
try
{
    while (await Console.In.ReadLineAsync(cancellation.Token) is { } line)
    {
        if (string.IsNullOrWhiteSpace(line))
            continue;

        try
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("Each command must be a JSON object.");
            backend.Send(document.RootElement.Clone());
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
          farm_plan, farm_state, farm_recall, farm_resume

        Account commands use "account" (the account JSON file path). Optional
        fields are action-specific: enabled, mode, guild_id, guild_name,
        item_id, count, target_id, sub_type, amount, custom_server_host,
        capture_path and plan.

        Example:
          {"action":"connect","account":"C:\\accounts\\account.json"}
          {"action":"guild_refresh","account":"C:\\accounts\\account.json"}
          {"action":"disconnect","account":"C:\\accounts\\account.json"}

        Commands may be piped in or entered interactively. Account files contain
        live login credentials; keep them private.
        """);
}
