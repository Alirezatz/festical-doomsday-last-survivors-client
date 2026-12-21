using System.Text.Json;
using System.Text.Json.Serialization;

namespace FesticalDoomsday.Client.Backend;

public sealed record CityResourceRequirement(uint Type, uint Id, ulong Amount);

public sealed record CityBuildingRequirement(uint BuildingId, uint Level);

public sealed record CityBuildingLevelRule(
    uint BuildingId,
    uint Level,
    uint AbNumber,
    IReadOnlyList<CityResourceRequirement> Resources,
    IReadOnlyList<CityBuildingRequirement> Buildings,
    ulong TimeSeconds,
    string NameKey);

public sealed class CityGrowthCatalog
{
    private readonly Dictionary<(uint BuildingId, uint Level), CityBuildingLevelRule[]> _variants;

    [JsonConstructor]
    public CityGrowthCatalog(
        int schemaVersion,
        IReadOnlyList<CityBuildingLevelRule> rules,
        IReadOnlyDictionary<uint, string> resourceNames)
    {
        if (schemaVersion != 1)
            throw new InvalidDataException($"Unsupported city-growth catalog schema {schemaVersion}.");

        SchemaVersion = schemaVersion;
        Rules = rules ?? throw new InvalidDataException("The city-growth catalog has no rules.");
        ResourceNames = resourceNames ?? throw new InvalidDataException("The city-growth catalog has no resource map.");
        // A short/corrupt catalog entry must surface as InvalidDataException
        // (which GrowUP turns into an actionable stop), not a NullReferenceException
        // from the grouping/validation below.
        foreach (var rule in Rules)
        {
            if (rule is null || rule.Resources is null || rule.Buildings is null ||
                rule.Resources.Any(requirement => requirement is null) ||
                rule.Buildings.Any(requirement => requirement is null))
                throw new InvalidDataException("The city-growth catalog contains an incomplete rule.");
        }
        _variants = new Dictionary<(uint, uint), CityBuildingLevelRule[]>();

        foreach (var group in Rules.GroupBy(rule => (rule.BuildingId, rule.Level)))
        {
            if (group.Key.BuildingId == 0 || group.Key.Level == 0 ||
                group.Any(rule => rule.Resources.Any(requirement => requirement.Amount == 0 || requirement.Id == 0) ||
                                  rule.Buildings.Any(requirement => requirement.BuildingId == 0 || requirement.Level == 0)))
                throw new InvalidDataException("The city-growth catalog contains an invalid rule.");

            var variants = group
                .GroupBy(rule => rule.AbNumber)
                .ToArray();
            if (variants.Any(variant => variant.Count() != 1))
                throw new InvalidDataException("The city-growth catalog contains a duplicate AB variant.");
            _variants.Add(group.Key, variants.Select(variant => variant.Single()).ToArray());
        }

        _maxLevels = _variants.Keys
            .GroupBy(key => key.BuildingId)
            .ToDictionary(group => group.Key, group => group.Max(key => key.Level));
    }

    private readonly Dictionary<uint, uint> _maxLevels;

    public int SchemaVersion { get; }
    public IReadOnlyList<CityBuildingLevelRule> Rules { get; }
    public IReadOnlyDictionary<uint, string> ResourceNames { get; }

    public CityBuildingLevelRule? Find(uint buildingId, uint level, uint? abNumber = null)
    {
        if (!_variants.TryGetValue((buildingId, level), out var variants))
            return null;
        if (abNumber is { } selected)
            return variants.FirstOrDefault(rule => rule.AbNumber == selected);

        var first = variants[0];
        return variants.All(rule => EquivalentRules(first, rule)) ? first : null;
    }

    /// <summary>The highest level the catalog carries for a building (0 when unknown).</summary>
    public uint MaxLevel(uint buildingId) => _maxLevels.GetValueOrDefault(buildingId);

    public bool HasAmbiguousVariants(uint buildingId, uint level) =>
        _variants.TryGetValue((buildingId, level), out var variants) &&
        variants.Length > 1 &&
        variants.Skip(1).Any(rule => !EquivalentRules(variants[0], rule));

    public string ResourceName(uint type, uint id) =>
        type == CityResourceBalances.BaseResourceType && ResourceNames.TryGetValue(id, out var name)
            ? name
            : $"resource type {type} id {id}";

    public static CityGrowthCatalog Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(
                "City-growth data is missing. Run Update Client with the game's folder to extract it from the installed client.",
                path);

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<CityGrowthCatalog>(stream, new JsonSerializerOptions
               {
                   PropertyNameCaseInsensitive = true
               })
               ?? throw new InvalidDataException("The city-growth catalog is empty.");
    }

    /// <summary>The catalog refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "city_growth_catalog.json");

    public static CityGrowthCatalog LoadDefault()
    {
        if (File.Exists(RuntimePath))
            return Load(RuntimePath);
        using var stream = typeof(CityGrowthCatalog).Assembly.GetManifestResourceStream(
                               "FesticalDoomsday.Client.Assets.city_growth_catalog.json")
                           ?? throw new FileNotFoundException(
                               "City-growth data is missing from the application package.");
        return JsonSerializer.Deserialize<CityGrowthCatalog>(stream, new JsonSerializerOptions
               {
                   PropertyNameCaseInsensitive = true
               })
               ?? throw new InvalidDataException("The embedded city-growth catalog is empty.");
    }

    private static bool EquivalentRules(CityBuildingLevelRule left, CityBuildingLevelRule right) =>
        left.TimeSeconds == right.TimeSeconds &&
        left.Resources.SequenceEqual(right.Resources) &&
        left.Buildings.SequenceEqual(right.Buildings);
}

public sealed record CityResourceBalances(ulong Food, ulong Wood, ulong Steel, ulong Oil)
{
    public const uint BaseResourceType = 1;

    public ulong Get(uint type, uint id) =>
        type != BaseResourceType ? 0 : id switch
    {
        2 => Oil,
        3 => Food,
        4 => Wood,
        5 => Steel,
        _ => 0
    };
}

public sealed record CityResourceDeficit(uint ResourceType, uint ResourceId, ulong Required, ulong Available);

public sealed record CityGrowthRecommendation(
    ulong BuildingInstanceId,
    uint BuildingId,
    uint CurrentLevel,
    uint NextLevel,
    uint TargetBuildingId,
    uint TargetLevel,
    CityBuildingLevelRule? Rule,
    string Status,
    IReadOnlyList<CityResourceDeficit> ResourceDeficits,
    CityBuildingRequirement? MissingBuilding);

public static class CityGrowthPlanner
{
    public const uint CastleBuildingType = 1000;

    public static bool IsComplete(CityInfoSnapshot city, CityGrowthCatalog catalog)
    {
        if (city.ErrorCode != 0 || !city.CityKnown || !city.QueueKnown ||
            city.Buildings.Count == 0 || city.Works.Count > 0)
        {
            return false;
        }

        var knownBuildings = city.Buildings
            .Where(building => building.Type != 0 && catalog.MaxLevel(building.Type) > 0)
            .GroupBy(building => building.Type)
            .Select(group => (Type: group.Key, Level: group.Max(building => building.Level)))
            .ToArray();

        return knownBuildings.Length > 0 &&
               knownBuildings.All(building => building.Level >= catalog.MaxLevel(building.Type));
    }

    public static CityGrowthRecommendation? RecommendNext(
        CityInfoSnapshot city,
        CityResourceBalances resources,
        CityGrowthCatalog catalog)
    {
        if (city.ErrorCode != 0 || !city.CityKnown || city.Buildings.Count == 0)
            return null;

        if (!city.QueueKnown)
        {
            // Without queue state a building may already be upgrading: never
            // recommend it as ready on a guess.
            var focus = city.Buildings.FirstOrDefault(building => building.Type == CastleBuildingType)
                        ?? city.Buildings[0];
            // Saturate instead of wrapping: a (pathological) uint.MaxValue level
            // must not recommend "level 0" as the next target.
            var nextLevel = focus.Level == uint.MaxValue ? focus.Level : focus.Level + 1;
            return Blocked(focus.Type, focus.Level, nextLevel,
                focus.Type, nextLevel, "queue_unknown", null, null);
        }

        var buildings = city.Buildings
            .Where(building => building.Type != 0)
            .GroupBy(building => building.Type)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(building => building.Level).First());
        var activeTypes = city.QueueKnown
            ? city.Works.Select(work => city.Buildings.FirstOrDefault(building => building.Id == work.BuildingId)?.Type)
                .Where(type => type.HasValue)
                .Select(type => type!.Value)
                .ToHashSet()
            : [];
        var targets = buildings.Values
            .Where(building => building.Level < uint.MaxValue && !activeTypes.Contains(building.Type))
            .OrderBy(building => building.Type == CastleBuildingType ? 0 : 1)
            .ThenBy(building => building.Level)
            .ThenBy(building => building.Type)
            .ToList();

        CityGrowthRecommendation? firstBlocked = null;
        foreach (var target in targets)
        {
            var candidate = Resolve(target.Type, target.Level + 1, target.Type, target.Level + 1,
                buildings, activeTypes, resources, catalog, new HashSet<(uint, uint)>());
            if (candidate is null)
                continue;
            if (string.Equals(candidate.Status, "ready", StringComparison.Ordinal))
                return candidate;
            firstBlocked ??= candidate;
        }

        return firstBlocked;
    }

    private static CityGrowthRecommendation? Resolve(
        uint buildingId,
        uint targetLevel,
        uint rootBuildingId,
        uint rootLevel,
        IReadOnlyDictionary<uint, CityBuildingInfo> buildings,
        IReadOnlySet<uint> activeTypes,
        CityResourceBalances resources,
        CityGrowthCatalog catalog,
        HashSet<(uint BuildingId, uint Level)> visiting)
    {
        if (!buildings.TryGetValue(buildingId, out var building))
            return Blocked(buildingId, 0, targetLevel, rootBuildingId, rootLevel, "missing_building", null,
                new CityBuildingRequirement(buildingId, targetLevel));
        if (building.Level >= targetLevel)
            return null;
        if (activeTypes.Contains(buildingId))
            return Blocked(buildingId, building.Level, building.Level + 1, rootBuildingId, rootLevel,
                "in_progress", null, null);

        var nextLevel = building.Level + 1;
        if (!visiting.Add((buildingId, nextLevel)))
            return Blocked(buildingId, building.Level, nextLevel, rootBuildingId, rootLevel, "dependency_cycle", null, null);

        var rule = catalog.Find(buildingId, nextLevel);
        if (rule is null)
        {
            // Past the catalog maximum the building is simply done: report it
            // as satisfied so one maxed building never blocks the whole loop
            // (a missing rule below the maximum stays a precise blocker).
            if (nextLevel > catalog.MaxLevel(buildingId))
                return null;
            return Blocked(buildingId, building.Level, nextLevel, rootBuildingId, rootLevel,
                catalog.HasAmbiguousVariants(buildingId, nextLevel) ? "ambiguous_rule" : "missing_rule", null, null);
        }

        foreach (var prerequisite in rule.Buildings)
        {
            var currentLevel = buildings.TryGetValue(prerequisite.BuildingId, out var requiredBuilding)
                ? requiredBuilding.Level
                : 0;
            if (currentLevel >= prerequisite.Level)
                continue;
            if (!buildings.ContainsKey(prerequisite.BuildingId))
                return Blocked(prerequisite.BuildingId, 0, prerequisite.Level, rootBuildingId, rootLevel,
                    "missing_building", null, prerequisite);

            var dependency = Resolve(prerequisite.BuildingId, prerequisite.Level, rootBuildingId, rootLevel,
                buildings, activeTypes, resources, catalog, visiting);
            return dependency ?? Blocked(buildingId, building.Level, nextLevel, rootBuildingId, rootLevel,
                "missing_building", rule, prerequisite);
        }

        // Aggregate duplicate (type,id) requirements first: checking each
        // against the full balance would pass 60+60 against a balance of 100.
        var deficits = rule.Resources
            .GroupBy(requirement => (requirement.Type, requirement.Id))
            .Select(group => new CityResourceDeficit(
                group.Key.Type,
                group.Key.Id,
                group.Aggregate(0UL, (sum, requirement) =>
                    sum > ulong.MaxValue - requirement.Amount ? ulong.MaxValue : sum + requirement.Amount),
                resources.Get(group.Key.Type, group.Key.Id)))
            .Where(deficit => deficit.Available < deficit.Required)
            .ToArray();

        return new CityGrowthRecommendation(
            building.Id,
            buildingId,
            building.Level,
            nextLevel,
            rootBuildingId,
            rootLevel,
            rule,
            deficits.Length == 0 ? "ready" : "resources",
            deficits,
            null);
    }

    private static CityGrowthRecommendation Blocked(
        uint buildingId,
        uint currentLevel,
        uint nextLevel,
        uint rootBuildingId,
        uint rootLevel,
        string status,
        CityBuildingLevelRule? rule,
        CityBuildingRequirement? missingBuilding) =>
        new(0, buildingId, currentLevel, nextLevel, rootBuildingId, rootLevel,
            rule, status, [], missingBuilding);
}
