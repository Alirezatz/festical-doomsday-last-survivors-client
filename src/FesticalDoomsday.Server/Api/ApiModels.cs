using System.Text.Json;

namespace FesticalDoomsday.Server.Api;

public sealed class AccountRequest
{
    public string? Account { get; init; }
}

public sealed class ConnectRequest
{
    public string? Account { get; init; }
    public string? CapturePath { get; init; }
    public string? CustomServerHost { get; init; }
}

public sealed class AccountEnabledRequest
{
    public string? Account { get; init; }
    public bool? Enabled { get; init; }
}

public sealed class ToggleRequest
{
    public bool? Enabled { get; init; }
}

public sealed class ModeRequest
{
    public string? Account { get; init; }
    public string? Mode { get; init; }
}

public sealed class GuildJoinRequest
{
    public string? Account { get; init; }
    public ulong? GuildId { get; init; }
}

public sealed class GuildJoinByNameRequest
{
    public string? Account { get; init; }
    public string? GuildName { get; init; }
}

public sealed class ItemUseRequest
{
    public string? Account { get; init; }
    public uint? ItemId { get; init; }
    public uint? Count { get; init; }
}

public sealed class AllianceTechDonateRequest
{
    public string? Account { get; init; }
    public uint? Count { get; init; }
}

public sealed class GrowUpStartRequest
{
    public string? Account { get; init; }
    public string? Mode { get; init; }
    public bool? Research { get; init; }
    public bool? Heroes { get; init; }
    public bool? UseBagResources { get; init; }
}

public sealed class GrowUpDecisionRequest
{
    public string? Account { get; init; }
    public string? RequestId { get; init; }
    public bool? Approved { get; init; }
}

public sealed class FarmPlanRequest
{
    public string? Account { get; init; }
    public JsonElement? Plan { get; init; }
}

public sealed class FarmSlotRequest
{
    public string? Account { get; init; }
    public uint? SubType { get; init; }
}

public sealed class TransportCapacityRequest
{
    public string? Account { get; init; }
    public ulong? TargetId { get; init; }
}

public sealed class TransportSendRequest
{
    public string? Account { get; init; }
    public ulong? TargetId { get; init; }
    public uint? SubType { get; init; }
    public ulong? Amount { get; init; }
}
