namespace FesticalDoomsday.Client.Models;

/// <summary>
/// One march of the Auto Farm plan: which resource it gathers, the two heroes
/// and the vehicle that lead it, the troops and their count, and how much of
/// what they can carry is really wanted.
/// </summary>
public sealed class AutoFarmSlotPlan
{
    public bool Enabled { get; set; } = true;

    /// <summary>The game's resource type: 1 food, 2 wood, 3 steel, 4 oil.</summary>
    public uint Resource { get; set; } = 1;

    /// <summary>The level of the farm this slot goes to; 0 means "same as the castle".</summary>
    public uint NodeLevel { get; set; }

    /// <summary>The main hero of the march.</summary>
    public ulong Hero1 { get; set; }

    /// <summary>The second hero of the march; 0 means none.</summary>
    public ulong Hero2 { get; set; }

    /// <summary>The vehicle of the march; 0 means none.</summary>
    public uint VehicleId { get; set; }

    public uint TroopId { get; set; }

    public ulong TroopCount { get; set; }

    /// <summary>How much of the march's load to fill, from 10 to 100.</summary>
    public int TargetPercent { get; set; } = 100;
}

/// <summary>
/// The Auto Farm plan of one account: the plan switch, the castle the player
/// reported (so the panel knows how many marches and how much load the account
/// has) and the five slots.
///
/// The plan lives with the session of the account, so reopening the form shows
/// exactly what was saved; the game tables behind it come from
/// <see cref="Services.FarmCatalog"/>.
/// </summary>
public sealed class AutoFarmSettings
{
    /// <summary>The game gives five march slots at most; the panel shows five.</summary>
    public const int MaxSlots = 5;

    public bool Enabled { get; set; }

    /// <summary>
    /// The human simulator: after every march returns, the next dispatch waits
    /// a random 5–30 s, so the account's rhythm looks like a person playing.
    /// </summary>
    public bool HumanSimulate { get; set; }

    /// <summary>
    /// Developer Mode: the panel shows every march event in detail (dispatch,
    /// arrival, return, rejections). Off, the slots just show "Gathering" and
    /// never churn, so a player never sees the machinery work.
    /// </summary>
    public bool DeveloperMode { get; set; }

    /// <summary>
    /// Auto Disconnect For Next Farm: when every enabled slot's march is
    /// gathering, disconnect the account and reconnect shortly before the
    /// earliest march is due back, instead of staying online idle between
    /// farm cycles.
    /// </summary>
    public bool AutoDisconnectNextFarm { get; set; }

    /// <summary>The castle level to plan with; 0 means "use what the server reports".</summary>
    public uint CastleLevel { get; set; }

    /// <summary>Whether the account has the extra march slot of VIP 6.</summary>
    public bool VipBonus { get; set; }

    public List<AutoFarmSlotPlan> Slots { get; } = CreateSlots();

    private static List<AutoFarmSlotPlan> CreateSlots()
    {
        var slots = new List<AutoFarmSlotPlan>(MaxSlots);
        for (var i = 0; i < MaxSlots; i++)
            slots.Add(new AutoFarmSlotPlan());
        return slots;
    }
}
