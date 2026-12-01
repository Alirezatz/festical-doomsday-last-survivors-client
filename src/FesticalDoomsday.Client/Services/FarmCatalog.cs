using System.Text.Json;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Services;

/// <summary>One army unit of the game: how much it carries and how it marches.</summary>
public sealed class FarmTroopDefinition
{
    public uint Id { get; init; }

    /// <summary>Unit family: 4 is a vehicle (Rover, Crusher, ...).</summary>
    public uint Type { get; init; }

    public uint Rank { get; init; }

    public uint Series { get; init; }

    /// <summary>Resources one unit of this stack can carry (the game's Capacity).</summary>
    public ulong Load { get; init; }

    /// <summary>Seconds the game adds for marching this unit type.</summary>
    public uint Time { get; init; }

    public uint Power { get; init; }
}

/// <summary>One hero of the game, as its own hero table reports it.</summary>
public sealed class FarmHeroDefinition
{
    public uint Id { get; init; }
    public uint Type { get; init; }

    /// <summary>1 to 5; higher quality heroes give the bigger gathering buffs.</summary>
    public uint Quality { get; init; }
}

/// <summary>One level of a world resource node (a farm around the castle).</summary>
public sealed class FarmNodeDefinition
{
    /// <summary>The row id in the game's world_resource table.</summary>
    public uint ConfigId { get; init; }

    /// <summary>1 food, 2 wood, 3 steel, 4 oil.</summary>
    public uint Type { get; init; }

    public uint Level { get; init; }

    /// <summary>What the node holds in total.</summary>
    public ulong Stock { get; init; }

    /// <summary>Resources one hour of gathering takes out of it.</summary>
    public ulong Hourly { get; init; }
}

/// <summary>What a castle level unlocks: march slots and the load of one march.</summary>
public sealed class FarmCastleLimit
{
    public uint Castle { get; init; }
    public uint Slots { get; init; }

    /// <summary>Troops capacity of one march at this castle level.</summary>
    public ulong Capacity { get; init; }
}

/// <summary>The extra march slot a VIP level opens.</summary>
public sealed class FarmVipLimit
{
    public uint Level { get; init; }
    public uint Slots { get; init; }
}

/// <summary>
/// The farm tables of the game itself, cut from <c>gameconfig_troop</c>,
/// <c>gameconfig_hero</c>, <c>gameconfig_world_resource</c>,
/// <c>gameconfig_city_castle_lv</c> and <c>gameconfig_vip</c> and embedded in
/// the client as <c>Assets/farm_catalog.json</c>.
///
/// This is what lets the Auto Farm panel show the real roster and its numbers:
/// the load of every unit, the march slots and troop capacity of a castle
/// level, and how fast a farm of a given level fills a march.
/// </summary>
public static class FarmCatalog
{
    /// <summary>The unit family the game calls a vehicle.</summary>
    public const uint VehicleType = 4;

    /// <summary>The four farmable resources, keyed by the game's node type.</summary>
    public const uint FoodType = 1;
    public const uint WoodType = 2;
    public const uint SteelType = 3;
    public const uint OilType = 4;

    private static readonly List<FarmTroopDefinition> TroopRows;
    private static readonly Dictionary<uint, FarmTroopDefinition> TroopById;
    private static readonly List<FarmHeroDefinition> HeroRows;
    private static readonly Dictionary<uint, FarmHeroDefinition> HeroById;
    private static readonly List<FarmNodeDefinition> NodeRows;
    private static readonly List<FarmCastleLimit> CastleRows;
    private static readonly List<FarmVipLimit> VipRows;

    static FarmCatalog()
    {
        var catalog = Load();
        TroopRows = catalog?.Troops ?? [];
        HeroRows = catalog?.Heroes ?? [];
        NodeRows = catalog?.Nodes ?? [];
        CastleRows = catalog?.Castles ?? [];
        VipRows = catalog?.Vip ?? [];
        TroopById = TroopRows.ToDictionary(troop => troop.Id);
        HeroById = HeroRows.ToDictionary(hero => hero.Id);
    }

    public static bool IsLoaded => TroopRows.Count > 0 && CastleRows.Count > 0;

    /// <summary>Every unit of the game that can march, ordered by family then rank.</summary>
    public static IReadOnlyList<FarmTroopDefinition> Troops => TroopRows;

    /// <summary>Every hero of the game.</summary>
    public static IReadOnlyList<FarmHeroDefinition> Heroes => HeroRows;

    public static FarmTroopDefinition? Troop(uint id) => TroopById.GetValueOrDefault(id);

    public static FarmHeroDefinition? Hero(uint id) => HeroById.GetValueOrDefault(id);

    public static bool IsVehicle(uint troopId) => Troop(troopId)?.Type == VehicleType;

    /// <summary>How much one unit of this stack carries; 0 for an unknown unit.</summary>
    public static ulong LoadOf(uint troopId) => Troop(troopId)?.Load ?? 0;

    /// <summary>The farm levels the game defines for one resource type.</summary>
    public static IReadOnlyList<FarmNodeDefinition> NodesOf(uint resourceType) =>
        NodeRows.Where(node => node.Type == resourceType).OrderBy(node => node.Level).ToList();

    public static FarmNodeDefinition? Node(uint resourceType, uint level) =>
        NodeRows.Where(node => node.Type == resourceType)
            .OrderBy(node => Math.Abs((long)node.Level - level))
            .FirstOrDefault();

    public static FarmNodeDefinition? NodeByConfigId(uint configId) =>
        NodeRows.FirstOrDefault(node => node.ConfigId == configId);

    /// <summary>
    /// Find the closest unoccupied node of a resource type. The farm targets the
    /// nearest node of the chosen resource whatever its level — the game spawns
    /// levels 1–7 and level is not part of the plan — so <paramref name="level"/>
    /// only narrows the match when it is greater than zero.
    /// </summary>
    public static WorldEntity? NearestFreeNode(IEnumerable<WorldEntity> entities, uint resourceType, uint level,
        long x, long y, IReadOnlySet<ulong>? excludedEntityIds = null) =>
        WorldNodeSelector.NearestFreeNode(
            entities,
            x,
            y,
            entity => entity.ResourceConfigId is uint configId &&
                      NodeByConfigId(configId) is { } definition &&
                      definition.Type == resourceType &&
                      (level == 0 || definition.Level == level),
            excludedEntityIds);

    /// <summary>The highest farm level of a resource type; 0 when the type is unknown.</summary>
    public static uint MaxNodeLevel(uint resourceType)
    {
        var levels = NodesOf(resourceType);
        return levels.Count == 0 ? 0 : levels[^1].Level;
    }

    /// <summary>
    /// The march slots of a castle level, plus the VIP slot when the account
    /// has it. The game never hands out more than five at once.
    /// </summary>
    public static uint MarchSlots(uint castleLevel, bool vipBonus)
    {
        if (CastleRows.Count == 0)
            return 5;
        var row = CastleRows.LastOrDefault(entry => entry.Castle <= castleLevel) ?? CastleRows[0];
        var slots = row.Slots;
        if (vipBonus && VipRows.Count > 0)
            slots += VipRows.Max(entry => entry.Slots);
        return Math.Clamp(slots, 1, 5);
    }

    /// <summary>The troop capacity of one march at this castle level.</summary>
    public static ulong MarchCapacity(uint castleLevel)
    {
        if (CastleRows.Count == 0)
            return 0;
        var row = CastleRows.LastOrDefault(entry => entry.Castle <= castleLevel) ?? CastleRows[0];
        return row.Capacity;
    }

    /// <summary>The castle level that first unlocks a given number of march slots.</summary>
    public static uint CastleForSlots(uint slots) =>
        CastleRows.FirstOrDefault(entry => entry.Slots >= slots)?.Castle ?? 1;

    private static FarmCatalogFile? Load()
    {
        try
        {
            using var stream = typeof(FarmCatalog).Assembly.GetManifestResourceStream(
                "FesticalDoomsday.Client.Assets.farm_catalog.json");
            if (stream is null)
                throw new InvalidOperationException("The embedded farm catalog resource is missing.");
            return JsonSerializer.Deserialize<FarmCatalogFile>(stream, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (Exception)
        {
            // A build without the catalog still runs: the panel then says the
            // game tables are missing instead of showing wrong numbers.
        }

        // Headless tools have no embedded assets: read the same JSON from the
        // source tree or from the path given in FARM_CATALOG_PATH.
        try
        {
            var path = Environment.GetEnvironmentVariable("FARM_CATALOG_PATH");
            if (string.IsNullOrWhiteSpace(path))
                path = Path.Combine("src", "FesticalDoomsday.Client", "Assets", "farm_catalog.json");
            if (!File.Exists(path))
                return null;
            return JsonSerializer.Deserialize<FarmCatalogFile>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class FarmCatalogFile
    {
        public List<FarmTroopDefinition>? Troops { get; init; }
        public List<FarmHeroDefinition>? Heroes { get; init; }
        public List<FarmNodeDefinition>? Nodes { get; init; }
        public List<FarmCastleLimit>? Slots { get; init; }
        public List<FarmVipLimit>? Vip { get; init; }

        public List<FarmCastleLimit> Castles => Slots ?? [];
    }
}
