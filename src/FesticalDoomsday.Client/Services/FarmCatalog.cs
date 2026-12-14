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

    /// <summary>The unit's march speed in the troop table (690–1095 across the marchable rows). Relative speeds order marches; the farm scales them against the measured march speed.</summary>
    public uint Speed { get; init; }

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

    /// <summary>
    /// The <c>world_resource.RequestScience</c> technology that unlocks this
    /// node (5001 steel, 5002 oil; 0 = always available). The official client
    /// locks such nodes until the technology is researched.
    /// </summary>
    public uint RequestScience { get; init; }
}

/// <summary>One Refinery seed: its config id and the ore item it refines into.</summary>
public sealed class FarmRefinerySeedDefinition
{
    public uint SeedId { get; init; }
    public uint ItemId { get; init; }
}

/// <summary>One special (workshop) vehicle and its English name.</summary>
public sealed class FarmSpecialVehicleDefinition
{
    public uint Id { get; init; }
    public string Name { get; init; } = string.Empty;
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
///
/// The catalog is refreshed by Update Client from the installed game client
/// (CatalogExtractors.ExtractFarmCatalog); a runtime copy in the per-user data
/// folder wins over the embedded snapshot, and a broken or empty runtime
/// copy falls back to the embedded one.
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
    private static readonly Dictionary<uint, ulong> RefineryOreBySeedId;
    private static readonly Dictionary<uint, string> LoadedSpecialVehicleNames;
    private static readonly bool SpecialVehiclesFromCatalog;

    /// <summary>The catalog refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "farm_catalog.json");

    /// <summary>Refinery exp needed to advance from each level (index 0 = level 1),
    /// from <c>gameconfig_troopequip_farm_lv</c>; empty when the catalog carries none.</summary>
    public static IReadOnlyList<ulong> RefineryLevelExpCosts { get; }

    /// <summary>The ore item a refinery seed produces (from
    /// <c>gameconfig_troopequip_farm_seed</c>), or <paramref name="fallback"/>
    /// when the catalog does not carry the seed.</summary>
    public static ulong RefineryOreItemId(uint seedId, ulong fallback) =>
        RefineryOreBySeedId.GetValueOrDefault(seedId, fallback);

    static FarmCatalog()
    {
        var catalog = Load();
        // Null rows deserialize fine from a corrupt/hand-edited runtime file;
        // filter them here so a bad row can never turn into a permanent
        // TypeInitializationException from this static constructor.
        TroopRows = (catalog?.Troops ?? []).Where(row => row is not null).ToList();
        HeroRows = (catalog?.Heroes ?? []).Where(row => row is not null).ToList();
        NodeRows = (catalog?.Nodes ?? []).Where(row => row is not null).ToList();
        CastleRows = (catalog?.Castles ?? []).Where(row => row is not null).ToList();
        VipRows = (catalog?.Vip ?? []).Where(row => row is not null).ToList();
        RefineryLevelExpCosts = catalog?.RefineryLevelExpCosts ?? [];
        ApproximateMaxFarmNodeResourceStock = catalog?.ApproximateMaxFarmNodeResourceStock is > 0
            ? catalog.ApproximateMaxFarmNodeResourceStock
            : 1_320_000;
        RefineryOreBySeedId = (catalog?.RefinerySeeds ?? [])
            .Where(seed => seed is not null)
            .GroupBy(seed => seed.SeedId)
            .ToDictionary(group => group.Key, group => (ulong)group.First().ItemId);
        SpecialVehiclesFromCatalog = catalog?.SpecialVehicles?.Any(vehicle => vehicle is not null) == true;
        LoadedSpecialVehicleNames = SpecialVehiclesFromCatalog
            ? catalog!.SpecialVehicles!
                .Where(vehicle => vehicle is not null)
                .GroupBy(vehicle => vehicle.Id)
                .ToDictionary(group => group.Key, group => group.First().Name)
            : new Dictionary<uint, string>(FallbackSpecialVehicleNames);
        // First row wins on a duplicate id: a regenerated catalog with one
        // duplicated row must degrade gracefully, not crash the type init.
        TroopById = TroopRows.GroupBy(troop => troop.Id).ToDictionary(group => group.Key, group => group.First());
        HeroById = HeroRows.GroupBy(hero => hero.Id).ToDictionary(group => group.Key, group => group.First());
    }

    public static bool IsLoaded => TroopRows.Count > 0 && CastleRows.Count > 0;

    /// <summary>Every unit of the game that can march, ordered by family then rank.</summary>
    public static IReadOnlyList<FarmTroopDefinition> Troops => TroopRows;

    /// <summary>Every hero of the game.</summary>
    public static IReadOnlyList<FarmHeroDefinition> Heroes => HeroRows;

    public static FarmTroopDefinition? Troop(uint id) => TroopById.GetValueOrDefault(id);

    public static FarmHeroDefinition? Hero(uint id) => HeroById.GetValueOrDefault(id);

    public static bool IsVehicle(uint troopId) => Troop(troopId)?.Type == VehicleType;

    /// <summary>
    /// Special (Custom Hub) vehicles of the game's <c>workshop_vehicle</c>
    /// table: permanent vehicles that ride in the march's scalar VehicleId
    /// field, unlike the consumable Type-4 troop vehicles above. When the
    /// catalog carries the table its ids are authoritative; the historic
    /// 30000-30012 range is only the no-catalog fallback.
    /// </summary>
    public static bool IsSpecialVehicle(uint vehicleId) =>
        SpecialVehiclesFromCatalog
            ? LoadedSpecialVehicleNames.ContainsKey(vehicleId)
            : vehicleId is >= 30000 and <= 30012;

    /// <summary>The special vehicles and their in-game names (workshop_vehicle NameKey),
    /// refreshed by Update Client; the compiled table below is the fallback.</summary>
    public static IReadOnlyDictionary<uint, string> SpecialVehicleNames => LoadedSpecialVehicleNames;

    private static readonly Dictionary<uint, string> FallbackSpecialVehicleNames =
        new Dictionary<uint, string>
        {
            [30000] = "Beetle",
            [30001] = "Bourbon 1500",
            [30002] = "Dickey Z4",
            [30003] = "Roland NA50",
            [30004] = "SV-001",
            [30005] = "Z3 Combat Tractor",
            [30006] = "Titan Roar",
            [30007] = "HEAV Craft",
            [30008] = "Sun Chariot",
            [30009] = "Tidewalker",
            [30010] = "Goalbreaker",
            [30011] = "Sail of Life"
        };

    public static string? SpecialVehicleName(uint vehicleId) =>
        SpecialVehicleNames.GetValueOrDefault(vehicleId);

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
        long x, long y, IReadOnlySet<ulong>? excludedEntityIds = null,
        Func<WorldEntity, bool>? extraFilter = null) =>
        WorldNodeSelector.NearestFreeNode(
            entities,
            x,
            y,
            entity => entity.ResourceConfigId is uint configId &&
                      NodeByConfigId(configId) is { } definition &&
                      definition.Type == resourceType &&
                      (level == 0 || definition.Level == level) &&
                      (extraFilter?.Invoke(entity) ?? true),
            excludedEntityIds);

    /// <summary>
    /// Prior march speed (world units/s, Chebyshev) for a troop stack before
    /// any trip is measured: the farm's safe default scaled by this stack's
    /// catalog Speed relative to the marchable median (805). Real trips are
    /// then learned and blended over this prior. Returns 0 for unknown units.
    /// </summary>
    public static double CatalogInitialSpeed(uint troopId, double fallback = 1000.0)
    {
        var speed = Troop(troopId)?.Speed ?? 0;
        if (speed == 0)
            return 0;
        var scaled = fallback * speed / 805.0;
        return Math.Clamp(scaled, 600.0, 1600.0);
    }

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

    /// <summary>Approximate maximum resources in one farm node, used only to estimate troop-count ceilings.</summary>
    public static ulong ApproximateMaxFarmNodeResourceStock { get; }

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
        // A table refreshed by Update Client wins over the embedded copy,
        // but a missing, broken or empty runtime table must not leave the
        // farm panel without its roster when the embedded copy is right there.
        try
        {
            if (File.Exists(RuntimePath))
            {
                var runtime = JsonSerializer.Deserialize<FarmCatalogFile>(
                    File.ReadAllText(RuntimePath), CatalogJsonOptions);
                if (runtime?.Troops is { Count: > 0 })
                    return runtime;
            }
        }
        catch (Exception)
        {
            // Fall through to the embedded copy below.
        }

        try
        {
            using var stream = typeof(FarmCatalog).Assembly.GetManifestResourceStream(
                "FesticalDoomsday.Client.Assets.farm_catalog.json");
            if (stream is not null)
            {
                return JsonSerializer.Deserialize<FarmCatalogFile>(stream, CatalogJsonOptions);
            }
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
            return JsonSerializer.Deserialize<FarmCatalogFile>(File.ReadAllText(path), CatalogJsonOptions);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions CatalogJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class FarmCatalogFile
    {
        public List<FarmTroopDefinition>? Troops { get; init; }
        public List<FarmHeroDefinition>? Heroes { get; init; }
        public List<FarmNodeDefinition>? Nodes { get; init; }
        public List<FarmCastleLimit>? Slots { get; init; }
        public List<FarmVipLimit>? Vip { get; init; }
        public List<ulong>? RefineryLevelExpCosts { get; init; }
        public ulong ApproximateMaxFarmNodeResourceStock { get; init; }
        public List<FarmRefinerySeedDefinition>? RefinerySeeds { get; init; }
        public List<FarmSpecialVehicleDefinition>? SpecialVehicles { get; init; }

        public List<FarmCastleLimit> Castles => Slots ?? [];
    }
}
