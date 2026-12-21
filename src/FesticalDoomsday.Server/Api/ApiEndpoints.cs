using System.Globalization;
using System.Text.Json;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Server.Backend;
using FesticalDoomsday.Server.Events;

namespace FesticalDoomsday.Server.Api;

internal static class ApiResults
{
    public static IResult Error(int statusCode, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: statusCode);

    public static IResult ValidationError(string message) =>
        Error(400, "validation_error", message);

    public static IResult BackendUnavailable() =>
        Error(503, "backend_unavailable", "The shared backend is not running.");
}

public static class ApiEndpoints
{
    private static readonly string[] AllianceHelpModes = ["human", "fast", "instant", "disabled"];

    public static IEndpointRouteBuilder MapApiEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");

        MapSystem(api);
        MapEvents(api);
        MapAccounts(api);
        MapAlliance(api);
        MapAutomation(api);
        MapFarm(api);
        MapBounty(api);
        MapRefinery(api);
        MapGrowUp(api);
        MapTransport(api);

        return app;
    }

    // ---- system -------------------------------------------------------------

    private static void MapSystem(RouteGroupBuilder api)
    {
        api.MapGet("/health", () => Results.Json(new
            {
                status = "ok",
                service = ApiServer.ServiceName,
                version = ApiServer.Version,
                timestampUtc = DateTimeOffset.UtcNow
            }))
            .WithName("GetHealth")
            .WithTags("System")
            .WithSummary("Minimal liveness check.");

        api.MapGet("/status", (ServerSettings settings, BackendHost backend) =>
            {
                var status = backend.GetStatus();
                var connected = status.Accounts
                    .Where(pair => pair.Value.Connected)
                    .Select(pair => pair.Key)
                    .OrderBy(account => account, StringComparer.Ordinal)
                    .ToArray();
                var connecting = status.Accounts
                    .Where(pair => pair.Value.Connecting && !pair.Value.Connected)
                    .Select(pair => pair.Key)
                    .OrderBy(account => account, StringComparer.Ordinal)
                    .ToArray();

                return Results.Json(new
                {
                    status = "ok",
                    service = ApiServer.ServiceName,
                    version = ApiServer.Version,
                    timestampUtc = DateTimeOffset.UtcNow,
                    startedAtUtc = status.StartedAtUtc,
                    uptimeSeconds = (long)(DateTimeOffset.UtcNow - status.StartedAtUtc).TotalSeconds,
                    listen = new { host = settings.Host, port = settings.Port },
                    apiKeyRequired = settings.ApiKeyRequired,
                    backend = new
                    {
                        running = status.Running,
                        eventCount = status.EventCount,
                        lastEventAtUtc = status.LastEventAtUtc,
                        connectedAccountCount = connected.Length,
                        connectingAccountCount = connecting.Length,
                        connectedAccounts = connected,
                        connectingAccounts = connecting
                    },
                    automation = new
                    {
                        rewardCollectionEnabled = AppLog.GiftCollectEnabled,
                        allianceTechEnabled = AppLog.AllianceTechEnabled
                    }
                });
            })
            .WithName("GetServerStatus")
            .WithTags("System")
            .WithSummary("Server, backend and connection status.");

        api.MapPost("/system/ping", (BackendHost backend) =>
                SendCommand(backend, "ping", new { action = "ping" }))
            .WithName("PingBackend")
            .WithTags("System")
            .WithSummary("Queues a backend ping; the pong event is delivered on the event stream.");
    }

    // ---- events / logs ------------------------------------------------------

    private static void MapEvents(RouteGroupBuilder api)
    {
        api.MapGet("/events", async (HttpContext context, string? account, string? type,
                EventHub hub, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-cache";
                context.Response.Headers.Connection = "keep-alive";
                context.Response.Headers["X-Accel-Buffering"] = "no";
                context.Response.ContentType = "text/event-stream";

                var accountFilter = string.IsNullOrWhiteSpace(account) ? null : account.Trim();
                var typeFilter = string.IsNullOrWhiteSpace(type) ? null : type.Trim();

                try
                {
                    using var subscription = hub.Subscribe();
                    await context.Response.WriteAsync(": connected\n\n", cancellationToken);
                    await context.Response.Body.FlushAsync(cancellationToken);

                    Task<bool>? pendingRead = null;
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        pendingRead ??= subscription.Reader.WaitToReadAsync(cancellationToken).AsTask();
                        var keepAlive = Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
                        var completed = await Task.WhenAny(pendingRead, keepAlive);
                        if (completed == keepAlive)
                        {
                            await context.Response.WriteAsync(": keepalive\n\n", cancellationToken);
                            await context.Response.Body.FlushAsync(cancellationToken);
                            continue;
                        }

                        var hasData = await pendingRead;
                        pendingRead = null;
                        if (!hasData)
                            break;

                        while (subscription.Reader.TryRead(out var line))
                        {
                            if (!MatchesFilter(line, accountFilter, typeFilter))
                                continue;
                            await context.Response.WriteAsync($"data: {line}\n\n", cancellationToken);
                        }

                        await context.Response.Body.FlushAsync(cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Client disconnected.
                }
                catch (IOException)
                {
                    // Client disconnected.
                }
            })
            .WithName("StreamEvents")
            .WithTags("Events")
            .WithSummary("Server-Sent Events stream of backend JSON events (optional account and type filters).");

        api.MapGet("/events/recent", (EventHub hub, int? limit) =>
            {
                var count = Math.Clamp(limit ?? 50, 1, EventHub.MaxRecentEvents);
                return Results.Json(new { events = ParseJsonLines(hub.GetRecent(count)) });
            })
            .WithName("GetRecentEvents")
            .WithTags("Events")
            .WithSummary("Most recent backend events kept in memory.");

        api.MapGet("/logs", (EventHub hub, string? account, int? limit) =>
            {
                var count = Math.Clamp(limit ?? 100, 1, EventHub.MaxRecentEvents);
                var accountFilter = string.IsNullOrWhiteSpace(account) ? null : account.Trim();
                var lines = hub.GetRecent(count, line => MatchesFilter(line, accountFilter, "log"));
                return Results.Json(new { logs = ParseJsonLines(lines) });
            })
            .WithName("GetLogs")
            .WithTags("Events")
            .WithSummary("Recent backend log events.");
    }

    // ---- accounts -----------------------------------------------------------

    private static void MapAccounts(RouteGroupBuilder api)
    {
        api.MapGet("/accounts", (AccountStore store, BackendHost backend) =>
            {
                var accounts = store.Load()
                    .Select(path => BuildAccountSummary(path, backend))
                    .ToArray();
                return Results.Json(new { accounts });
            })
            .WithName("ListAccounts")
            .WithTags("Accounts")
            .WithSummary("Registered account files and their last known state.");

        api.MapPost("/accounts", (AccountRequest request, AccountStore store, BackendHost backend) =>
                RegisterAccount(request, store, backend))
            .WithName("RegisterAccount")
            .WithTags("Accounts")
            .WithSummary("Validates an account JSON file and adds it to the remembered account list.");

        api.MapDelete("/accounts", (string? account, AccountStore store, BackendHost backend) =>
                RemoveAccount(account, store, backend))
            .WithName("RemoveAccount")
            .WithTags("Accounts")
            .WithSummary("Removes an account from the remembered list and, if known, from the backend.");

        api.MapPost("/accounts/connect", (ConnectRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;

                var capturePath = string.IsNullOrWhiteSpace(request.CapturePath)
                    ? account
                    : request.CapturePath.Trim();

                string? customServerHost = null;
                if (!string.IsNullOrWhiteSpace(request.CustomServerHost))
                {
                    try
                    {
                        customServerHost = BackendService.NormalizeCustomServerHost(request.CustomServerHost);
                    }
                    catch (ArgumentException exception)
                    {
                        return ApiResults.ValidationError(exception.Message);
                    }
                }

                return SendCommand(backend, "connect", new
                {
                    action = "connect",
                    account,
                    capture_path = capturePath,
                    custom_server_host = customServerHost
                });
            })
            .WithName("ConnectAccount")
            .WithTags("Accounts")
            .WithSummary("Connects one account through the shared backend.");

        api.MapPost("/accounts/disconnect", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "disconnect", backend))
            .WithName("DisconnectAccount")
            .WithTags("Accounts")
            .WithSummary("Disconnects one account.");

        api.MapPost("/accounts/bag", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "bag_items", backend))
            .WithName("RequestBagItems")
            .WithTags("Accounts")
            .WithSummary("Requests the account's bag contents.");

        api.MapPost("/accounts/items/use", (ItemUseRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.ItemId is null or 0)
                    return ApiResults.ValidationError("itemId is required and must be greater than 0.");
                if (request.Count is null or 0)
                    return ApiResults.ValidationError("count is required and must be greater than 0.");

                return SendCommand(backend, "item_use", new
                {
                    action = "item_use",
                    account,
                    item_id = request.ItemId.Value,
                    count = request.Count.Value
                });
            })
            .WithName("UseItem")
            .WithTags("Accounts")
            .WithSummary("Uses an item from the account's bag.");

        api.MapPost("/accounts/statistics", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "account_stats", backend))
            .WithName("RequestAccountStatistics")
            .WithTags("Accounts")
            .WithSummary("Requests account session statistics (power/resource growth, march gathers).");

        api.MapPost("/accounts/city-growth/toggle", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "city_growth_toggle", backend))
            .WithName("ToggleCityGrowth")
            .WithTags("Automation")
            .WithSummary("Toggles city growth for one account.");

        api.MapPost("/accounts/city-growth/poll", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "city_growth_poll", backend))
            .WithName("PollCityGrowth")
            .WithTags("Automation")
            .WithSummary("Requests one city growth poll for one account.");

        api.MapPost("/accounts/city-growth/stop", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "city_growth_stop", backend))
            .WithName("StopCityGrowth")
            .WithTags("Automation")
            .WithSummary("Stops city growth for one account.");

        api.MapPost("/accounts/city/queue/refresh", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "city_queue_refresh", backend))
            .WithName("RefreshCityQueue")
            .WithTags("Automation")
            .WithSummary("Refreshes the account's city build queue state.");
    }

    // ---- alliance -----------------------------------------------------------

    private static void MapAlliance(RouteGroupBuilder api)
    {
        api.MapPost("/accounts/alliance/refresh", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "guild_refresh", backend))
            .WithName("RefreshAlliance")
            .WithTags("Alliance")
            .WithSummary("Asks the server for the account's current alliance.");

        api.MapPost("/accounts/alliance/join", (GuildJoinRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.GuildId is null or 0)
                    return ApiResults.ValidationError("guildId is required and must be greater than 0.");

                return SendCommand(backend, "guild_join", new
                {
                    action = "guild_join",
                    account,
                    guild_id = request.GuildId.Value
                });
            })
            .WithName("JoinAlliance")
            .WithTags("Alliance")
            .WithSummary("Joins an alliance by numeric id.");

        api.MapPost("/accounts/alliance/join-by-name", (GuildJoinByNameRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (string.IsNullOrWhiteSpace(request.GuildName))
                    return ApiResults.ValidationError("guildName is required (an Alliance TAG or [TAG]Name).");

                return SendCommand(backend, "guild_join_by_name", new
                {
                    action = "guild_join_by_name",
                    account,
                    guild_name = request.GuildName.Trim()
                });
            })
            .WithName("JoinAllianceByName")
            .WithTags("Alliance")
            .WithSummary("Joins an alliance by TAG or [TAG]Name.");

        api.MapPost("/accounts/alliance/leave", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "guild_leave", backend))
            .WithName("LeaveAlliance")
            .WithTags("Alliance")
            .WithSummary("Leaves the account's alliance.");

        api.MapPost("/accounts/alliance/auto-help", (AccountEnabledRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.Enabled is null)
                    return ApiResults.ValidationError("enabled is required.");

                return SendCommand(backend, "alliance_auto_help", new
                {
                    action = "alliance_auto_help",
                    account,
                    enabled = request.Enabled.Value
                });
            })
            .WithName("SetAllianceAutoHelp")
            .WithTags("Alliance")
            .WithSummary("Enables or disables Alliance Auto Help for one account.");

        api.MapPost("/accounts/alliance/help-mode", (ModeRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                var mode = request.Mode?.Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(mode) || !AllianceHelpModes.Contains(mode))
                    return ApiResults.ValidationError(
                        "mode must be one of: human, fast, instant, disabled.");

                return SendCommand(backend, "alliance_help_mode", new
                {
                    action = "alliance_help_mode",
                    account,
                    mode
                });
            })
            .WithName("SetAllianceHelpMode")
            .WithTags("Alliance")
            .WithSummary("Sets the Alliance Auto Help pacing mode for one account.");

        api.MapPost("/accounts/alliance/technology/status", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "alliance_tech_status", backend))
            .WithName("RequestAllianceTechStatus")
            .WithTags("Alliance")
            .WithSummary("Requests alliance technology status for one account.");

        api.MapPost("/accounts/alliance/technology/donate", (AllianceTechDonateRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.Count is 0)
                    return ApiResults.ValidationError("count must be greater than 0 when provided.");

                return SendCommand(backend, "alliance_tech_donate", new
                {
                    action = "alliance_tech_donate",
                    account,
                    count = request.Count
                });
            })
            .WithName("DonateAllianceTechnology")
            .WithTags("Alliance")
            .WithSummary("Runs one alliance technology donation pass for one account.");
    }

    // ---- fleet automation ---------------------------------------------------

    private static void MapAutomation(RouteGroupBuilder api)
    {
        api.MapPost("/automation/auto-connect", (ToggleRequest request, BackendHost backend) =>
                SendToggle("auto_connect_set", request, backend))
            .WithName("SetAutoConnect")
            .WithTags("Automation")
            .WithSummary("Toggles fleet Auto Connect.");

        api.MapPost("/automation/rewards/collect", (ToggleRequest request, BackendHost backend) =>
                SendToggle("gift_collect_set", request, backend))
            .WithName("SetRewardCollection")
            .WithTags("Automation")
            .WithSummary("Toggles fleet Auto Collect Rewards.");

        api.MapPost("/automation/alliance-tech", (ToggleRequest request, BackendHost backend) =>
                SendToggle("alliance_tech_set", request, backend))
            .WithName("SetAllianceTechnology")
            .WithTags("Automation")
            .WithSummary("Toggles fleet Alliance Technology donation.");
    }

    // ---- auto farm ----------------------------------------------------------

    private static void MapFarm(RouteGroupBuilder api)
    {
        api.MapPost("/accounts/farm/plan", (FarmPlanRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.Plan is null || request.Plan.Value.ValueKind != JsonValueKind.Object)
                    return ApiResults.ValidationError("plan is required and must be a JSON object.");

                return SendCommand(backend, "farm_plan", new
                {
                    action = "farm_plan",
                    account,
                    plan = request.Plan.Value.Clone()
                });
            })
            .WithName("SetFarmPlan")
            .WithTags("Auto Farm")
            .WithSummary("Sends the saved Auto Farm plan of one account.");

        api.MapPost("/accounts/farm/state", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "farm_state", backend))
            .WithName("RequestFarmState")
            .WithTags("Auto Farm")
            .WithSummary("Requests the Auto Farm state and roster of one account.");

        api.MapPost("/accounts/farm/recall", (FarmSlotRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;

                return SendCommand(backend, "farm_recall", new
                {
                    action = "farm_recall",
                    account,
                    sub_type = request.SubType
                });
            })
            .WithName("RecallFarmMarch")
            .WithTags("Auto Farm")
            .WithSummary("Recalls one Auto Farm slot, or all slots when subType is omitted.");

        api.MapPost("/accounts/farm/resume", (FarmSlotRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;

                return SendCommand(backend, "farm_resume", new
                {
                    action = "farm_resume",
                    account,
                    sub_type = request.SubType
                });
            })
            .WithName("ResumeFarmSlot")
            .WithTags("Auto Farm")
            .WithSummary("Resumes one Auto Farm slot, or all slots when subType is omitted.");
    }

    // ---- auto bounty --------------------------------------------------------

    private static void MapBounty(RouteGroupBuilder api)
    {
        api.MapPost("/accounts/bounty/auto", (AccountEnabledRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.Enabled is null)
                    return ApiResults.ValidationError("enabled is required.");

                return SendCommand(backend, "bounty_auto", new
                {
                    action = "bounty_auto",
                    account,
                    enabled = request.Enabled.Value
                });
            })
            .WithName("SetBountyAuto")
            .WithTags("Auto Bounty")
            .WithSummary("Enables or disables Auto Bounty for one account.");

        api.MapPost("/accounts/bounty/spin", (AccountEnabledRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.Enabled is null)
                    return ApiResults.ValidationError("enabled is required.");

                return SendCommand(backend, "bounty_spin", new
                {
                    action = "bounty_spin",
                    account,
                    enabled = request.Enabled.Value
                });
            })
            .WithName("SetBountySpin")
            .WithTags("Auto Bounty")
            .WithSummary("Turns the Bounty wheel auto-spin of one account on or off.");
    }

    // ---- auto refinery ------------------------------------------------------

    private static void MapRefinery(RouteGroupBuilder api)
    {
        api.MapPost("/accounts/refinery/start", (ModeRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.Mode is { Length: > 256 })
                    return ApiResults.ValidationError("mode is too long.");

                return SendCommand(backend, "refinery_start", new
                {
                    action = "refinery_start",
                    account,
                    mode = string.IsNullOrWhiteSpace(request.Mode) ? null : request.Mode.Trim()
                });
            })
            .WithName("StartRefinery")
            .WithTags("Auto Refinery")
            .WithSummary("Starts the Refinery automation for one account (optional mode like plant=1;harvest=1;levelup=1).");

        api.MapPost("/accounts/refinery/stop", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "refinery_stop", backend))
            .WithName("StopRefinery")
            .WithTags("Auto Refinery")
            .WithSummary("Stops the Refinery automation for one account.");

        api.MapPost("/accounts/refinery/query", (ModeRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.Mode is { Length: > 256 })
                    return ApiResults.ValidationError("mode is too long.");

                return SendCommand(backend, "refinery_query", new
                {
                    action = "refinery_query",
                    account,
                    mode = string.IsNullOrWhiteSpace(request.Mode) ? null : request.Mode.Trim()
                });
            })
            .WithName("QueryRefinery")
            .WithTags("Auto Refinery")
            .WithSummary("Requests one refinery state event for one account.");
    }

    // ---- GrowUP -------------------------------------------------------------

    private static void MapGrowUp(RouteGroupBuilder api)
    {
        api.MapPost("/accounts/growup/start", (GrowUpStartRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;

                var mode = string.IsNullOrWhiteSpace(request.Mode)
                    ? null
                    : request.Mode.Trim().ToLowerInvariant();
                if (mode is not null && mode != "city")
                    return ApiResults.ValidationError("mode must be \"city\" when provided.");

                var research = request.Research ?? false;
                var heroes = request.Heroes ?? false;
                var useBagResources = request.UseBagResources ?? false;
                if (mode != "city" && !research && !heroes)
                {
                    return ApiResults.ValidationError(
                        "Select at least one target: mode \"city\", research, or heroes.");
                }

                return SendCommand(backend, "growup_start", new
                {
                    action = "growup_start",
                    account,
                    mode,
                    research,
                    heroes,
                    use_bag_resources = useBagResources
                });
            })
            .WithName("StartGrowUp")
            .WithTags("GrowUP")
            .WithSummary("Starts GrowUP for one account (city upgrades, research queue and/or hero EXP feeding).");

        api.MapPost("/accounts/growup/stop", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "growup_stop", backend))
            .WithName("StopGrowUp")
            .WithTags("GrowUP")
            .WithSummary("Stops GrowUP for one account.");

        api.MapPost("/accounts/growup/resource-decision", (GrowUpDecisionRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (string.IsNullOrWhiteSpace(request.RequestId))
                    return ApiResults.ValidationError("requestId is required.");
                if (request.Approved is null)
                    return ApiResults.ValidationError("approved is required.");

                return SendCommand(backend, "growup_resource_decision", new
                {
                    action = "growup_resource_decision",
                    account,
                    request_id = request.RequestId.Trim(),
                    approved = request.Approved.Value
                });
            })
            .WithName("ResolveGrowUpResourceDecision")
            .WithTags("GrowUP")
            .WithSummary("Answers a GrowUP bag-resource prompt.");
    }

    // ---- transport ----------------------------------------------------------

    private static void MapTransport(RouteGroupBuilder api)
    {
        api.MapPost("/accounts/transport/info", (AccountRequest request, BackendHost backend) =>
                SendAccountCommand(request.Account, "transport_info", backend))
            .WithName("RequestTransportInfo")
            .WithTags("Transport")
            .WithSummary("Requests Trading Post transport information for one account.");

        api.MapPost("/accounts/transport/capacity", (TransportCapacityRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.TargetId is null or 0)
                    return ApiResults.ValidationError("targetId is required and must be greater than 0.");

                return SendCommand(backend, "transport_capacity", new
                {
                    action = "transport_capacity",
                    account,
                    target_id = request.TargetId.Value
                });
            })
            .WithName("RequestTransportCapacity")
            .WithTags("Transport")
            .WithSummary("Requests the transport capacity of a target player.");

        api.MapPost("/accounts/transport/send", (TransportSendRequest request, BackendHost backend) =>
            {
                if (!TryRequireAccount(request.Account, out var account, out var error))
                    return error;
                if (request.TargetId is null or 0)
                    return ApiResults.ValidationError("targetId is required and must be greater than 0.");
                if (request.SubType is null or 0)
                    return ApiResults.ValidationError("subType is required and must be greater than 0 (1 food, 2 wood, 3 steel, 4 oil).");
                if (request.Amount is null or 0)
                    return ApiResults.ValidationError("amount is required and must be greater than 0.");

                return SendCommand(backend, "transport_send", new
                {
                    action = "transport_send",
                    account,
                    target_id = request.TargetId.Value,
                    sub_type = request.SubType.Value,
                    amount = request.Amount.Value
                });
            })
            .WithName("SendTransport")
            .WithTags("Transport")
            .WithSummary("Sends resources to a target player through the Trading Post.");
    }

    // ---- helpers ------------------------------------------------------------

    private static IResult SendToggle(string action, ToggleRequest request, BackendHost backend)
    {
        if (request.Enabled is null)
            return ApiResults.ValidationError("enabled is required.");

        return SendCommand(backend, action, new { action, enabled = request.Enabled.Value });
    }

    private static IResult SendAccountCommand(string? accountValue, string action, BackendHost backend)
    {
        if (!TryRequireAccount(accountValue, out var account, out var error))
            return error;

        return SendCommand(backend, action, new { action, account });
    }

    private static IResult SendCommand(BackendHost backend, string action, object command)
    {
        if (!backend.TrySend(command))
            return ApiResults.BackendUnavailable();

        return Results.Json(new { accepted = true, action }, statusCode: 202);
    }

    private static bool TryRequireAccount(string? value, out string account, out IResult error)
    {
        account = value?.Trim() ?? string.Empty;
        if (account.Length == 0)
        {
            error = ApiResults.ValidationError("account is required (the account JSON file path).");
            return false;
        }

        error = Results.Empty;
        return true;
    }

    private static IResult RegisterAccount(AccountRequest request, AccountStore store, BackendHost backend)
    {
        if (string.IsNullOrWhiteSpace(request.Account))
            return ApiResults.ValidationError("account is required (the account JSON file path).");

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(request.Account.Trim());
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ApiResults.ValidationError("account is not a valid file path.");
        }

        try
        {
            AccountStore.Validate(fullPath);
        }
        catch (FileNotFoundException)
        {
            return ApiResults.Error(404, "account_not_found", "Account JSON file was not found.");
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or
                                          IOException or UnauthorizedAccessException)
        {
            return ApiResults.Error(400, "invalid_account_file", exception.Message);
        }

        try
        {
            var paths = store.Load().ToList();
            if (paths.Any(path => PathsEqual(path, fullPath)))
                return ApiResults.Error(409, "account_exists", "This account file is already registered.");

            paths.Add(fullPath);
            SavePaths(store, paths);
            return Results.Json(BuildAccountSummary(fullPath, backend), statusCode: 201);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                          InvalidDataException or JsonException)
        {
            return ApiResults.Error(500, "account_store_error",
                "The account list could not be saved: " + exception.Message);
        }
    }

    private static IResult RemoveAccount(string? accountValue, AccountStore store, BackendHost backend)
    {
        if (string.IsNullOrWhiteSpace(accountValue))
            return ApiResults.ValidationError("account is required (the account JSON file path).");

        var requested = accountValue.Trim();
        try
        {
            var paths = store.Load().ToList();
            var matched = paths.FirstOrDefault(path => PathsEqual(path, requested) ||
                                                       string.Equals(path, requested, StringComparison.Ordinal));
            if (matched is null)
                return ApiResults.Error(404, "account_not_found", "This account is not in the remembered account list.");

            paths.Remove(matched);
            SavePaths(store, paths);
            backend.TrySend(new { action = "remove", account = matched });
            backend.ForgetAccount(matched);
            return Results.Json(new { removed = true, account = matched });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                          InvalidDataException or JsonException)
        {
            return ApiResults.Error(500, "account_store_error",
                "The account list could not be saved: " + exception.Message);
        }
    }

    private static void SavePaths(AccountStore store, IEnumerable<string> paths) =>
        store.Save(paths.Select(path => new AccountSession(path)));

    private static object BuildAccountSummary(string path, BackendHost backend)
    {
        AccountSession? session = null;
        try
        {
            session = new AccountSession(path);
        }
        catch
        {
            // A broken account file still appears in the list with minimal data.
        }

        var status = backend.GetStatus();
        var state = status.Accounts
            .Where(pair => PathsEqual(pair.Key, path))
            .Select(pair => (AccountConnectionState?)pair.Value)
            .FirstOrDefault();

        return new
        {
            account = path,
            fileName = Path.GetFileName(path),
            accountId = session?.AccountId ?? string.Empty,
            name = session?.Name ?? string.Empty,
            customName = session?.CustomName ?? string.Empty,
            guildKnown = session?.GuildKnown ?? false,
            inGuild = session?.InGuild ?? false,
            guildName = session?.GuildName ?? string.Empty,
            group = session?.AccountGroup ?? string.Empty,
            loginRequired = session?.LoginRequired ?? false,
            connected = state?.Connected ?? false,
            connecting = state?.Connecting ?? false
        };
    }

    private static bool PathsEqual(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;

        string? leftFull = null;
        string? rightFull = null;
        try { leftFull = Path.GetFullPath(left); } catch { }
        try { rightFull = Path.GetFullPath(right); } catch { }
        if (leftFull is null || rightFull is null)
            return false;

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(leftFull, rightFull, comparison);
    }

    private static bool MatchesFilter(string line, string? account, string? type)
    {
        if (account is null && type is null)
            return true;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;
            if (type is not null &&
                (!root.TryGetProperty("type", out var typeElement) ||
                 !string.Equals(typeElement.GetString(), type, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (account is not null &&
                (!root.TryGetProperty("account", out var accountElement) ||
                 !string.Equals(accountElement.GetString(), account, StringComparison.Ordinal)))
            {
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static List<JsonElement> ParseJsonLines(IEnumerable<string> lines)
    {
        var result = new List<JsonElement>();
        foreach (var line in lines)
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                result.Add(document.RootElement.Clone());
            }
            catch (JsonException)
            {
                result.Add(JsonSerializer.SerializeToElement(new { raw = line }));
            }
        }

        return result;
    }
}
