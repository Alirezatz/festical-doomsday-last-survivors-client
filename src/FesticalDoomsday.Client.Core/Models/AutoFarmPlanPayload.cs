using System.Text.Json.Serialization;

namespace FesticalDoomsday.Client.Models;

public sealed class AutoFarmPlanPayload
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("slot_limit")]
    public uint SlotLimit { get; set; }

    [JsonPropertyName("castle_level")]
    public uint CastleLevel { get; set; }

    /// <summary>Wait a random 5–30 s after every return before the next dispatch.</summary>
    [JsonPropertyName("human_simulate")]
    public bool HumanSimulate { get; set; }

    /// <summary>The panel shows every march event in detail instead of a calm "Gathering".</summary>
    [JsonPropertyName("developer_mode")]
    public bool DeveloperMode { get; set; }

    /// <summary>
    /// Auto Disconnect For Next Farm: once every enabled slot's march is
    /// gathering and its finish time is known, disconnect this account and
    /// reconnect shortly before the earliest march is due home, then farm on.
    /// </summary>
    [JsonPropertyName("auto_disconnect_next_farm")]
    public bool AutoDisconnectNextFarm { get; set; }

    [JsonPropertyName("slots")]
    public List<AutoFarmSlotPayload> Slots { get; set; } = [];
}

public sealed class AutoFarmSlotPayload
{
    [JsonPropertyName("index")]
    public int Index { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("resource")]
    public uint Resource { get; set; }

    [JsonPropertyName("node_level")]
    public uint NodeLevel { get; set; }

    [JsonPropertyName("hero1")]
    public ulong Hero1 { get; set; }

    [JsonPropertyName("hero2")]
    public ulong Hero2 { get; set; }

    [JsonPropertyName("vehicle_id")]
    public uint VehicleId { get; set; }

    [JsonPropertyName("troop_id")]
    public uint TroopId { get; set; }

    [JsonPropertyName("troop_count")]
    public ulong TroopCount { get; set; }

    [JsonPropertyName("target_percent")]
    public int TargetPercent { get; set; } = 100;

    [JsonIgnore]
    public ulong TroopCountForDispatch
    {
        get
        {
            var percent = (ulong)Math.Clamp(TargetPercent, 10, 100);
            return (TroopCount / 100 * percent) +
                   ((TroopCount % 100 * percent + 99) / 100);
        }
    }
}
