namespace FesticalDoomsday.Client.Models;

/// <summary>
/// One slot of the Auto Farm panel's state snapshot ("farm_state" event): what
/// the slot is doing right now and the composition of the march it holds, so
/// the card can show the dispatched heroes, troops and counts without reading
/// the plan.
/// </summary>
public sealed class FarmSlotState
{
    /// <summary>empty / marching / gathering / returning / blocked / cooldown / off.</summary>
    public string State { get; init; } = "off";

    public uint Resource { get; init; }

    /// <summary>The real node level the march went to; 0 when no march.</summary>
    public uint Level { get; init; }

    public ulong Hero1 { get; init; }
    public ulong Hero2 { get; init; }
    public uint VehicleId { get; init; }
    public uint TroopId { get; init; }
    public ulong TroopCount { get; init; }
    public int TargetPercent { get; init; } = 100;

    public long? X { get; init; }
    public long? Y { get; init; }

    public DateTimeOffset? Since { get; init; }

    public string? Detail { get; init; }

    public bool HasMarch => TroopId != 0 && TroopCount > 0;
}
