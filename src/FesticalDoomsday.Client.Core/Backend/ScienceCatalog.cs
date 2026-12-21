namespace FesticalDoomsday.Client.Backend;

/// <summary>One personal Research Lab technology (<c>gameconfig_science_node</c>).</summary>
public sealed record ScienceTechnology(
    uint Id,
    uint Index,
    uint MaxLevel,
    ulong SwitchCdSeconds,
    string Name);

/// <summary>
/// Requirements of researching one technology to its next level
/// (<c>gameconfig_science</c>). The building requirement is per level: most
/// rows name the Research Lab, a few name the Castle HQ.
/// </summary>
public sealed record ScienceLevelRule(
    uint TechId,
    uint Level,
    IReadOnlyList<(uint TechId, uint Level)> Requires,
    uint BuildingId,
    uint BuildingLevel,
    IReadOnlyList<CityResourceRequirement> Resources,
    ulong TimeSeconds);

/// <summary>
/// The personal science catalog refreshed by Update Client
/// (<c>science_catalog.json</c>): technologies, their per-level lab/prerequisite/
/// resource requirements, and the Research Lab building type those rows name.
/// Loaded like the other runtime catalogs (runtime folder, then loose Assets,
/// then the embedded copy).
/// </summary>
public sealed class ScienceCatalog
{
    private readonly Dictionary<(uint TechId, uint Level), ScienceLevelRule> _levels;
    private readonly Dictionary<uint, ScienceTechnology> _technologies;

    public ScienceCatalog(
        uint labBuildingId,
        IReadOnlyList<ScienceTechnology> technologies,
        IReadOnlyList<ScienceLevelRule> levels)
    {
        LabBuildingId = labBuildingId;
        Technologies = technologies ?? throw new InvalidDataException("The science catalog has no technologies.");
        Levels = levels ?? throw new InvalidDataException("The science catalog has no levels.");
        // Duplicates (including the id 0 that Load manufactures for malformed
        // entries) and null entries must surface as InvalidDataException:
        // every GrowUP caller catches only that type (plus IOException /
        // JsonException) and pauses; ArgumentException from ToDictionary or a
        // NullReferenceException would spin the 500 ms retry loop forever.
        _technologies = new Dictionary<uint, ScienceTechnology>();
        foreach (var technology in Technologies)
        {
            if (technology is null || technology.Name is null ||
                !_technologies.TryAdd(technology.Id, technology))
            {
                throw new InvalidDataException("The science catalog has a duplicate or malformed technology entry.");
            }
        }

        _levels = new Dictionary<(uint TechId, uint Level), ScienceLevelRule>();
        foreach (var rule in Levels)
        {
            if (rule is null || rule.Requires is null || rule.Resources is null ||
                rule.Resources.Any(requirement => requirement is null) ||
                !_levels.TryAdd((rule.TechId, rule.Level), rule))
            {
                throw new InvalidDataException("The science catalog has a duplicate or malformed level entry.");
            }
        }
    }

    public uint LabBuildingId { get; }
    public IReadOnlyList<ScienceTechnology> Technologies { get; }
    public IReadOnlyList<ScienceLevelRule> Levels { get; }

    public ScienceTechnology? FindTechnology(uint techId) => _technologies.GetValueOrDefault(techId);

    public ScienceLevelRule? FindLevel(uint techId, uint level) => _levels.GetValueOrDefault((techId, level));

    public string NameOf(uint techId) =>
        FindTechnology(techId) is { } technology && technology.Name.Length > 0
            ? technology.Name
            : $"#{techId}";

    /// <summary>The catalog refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "science_catalog.json");

    public static string DefaultPath => Path.Combine(
        AppContext.BaseDirectory, "Assets", "science_catalog.json");

    public static ScienceCatalog LoadDefault()
    {
        if (File.Exists(RuntimePath))
            return Load(() => File.OpenRead(RuntimePath));
        if (File.Exists(DefaultPath))
            return Load(() => File.OpenRead(DefaultPath));
        return Load(() => typeof(ScienceCatalog).Assembly.GetManifestResourceStream(
            "FesticalDoomsday.Client.Assets.science_catalog.json"));
    }

    public static ScienceCatalog Load(string path) => Load(() => File.OpenRead(path));

    private static ScienceCatalog Load(Func<Stream?> open)
    {
        using var stream = open()
            ?? throw new InvalidDataException("Science data is missing from the application package.");
        using var document = System.Text.Json.JsonDocument.Parse(stream);
        var root = document.RootElement;
        static uint UInt(System.Text.Json.JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) &&
            value.ValueKind == System.Text.Json.JsonValueKind.Number &&
            value.TryGetUInt32(out var number) ? number : 0;
        static string Text(System.Text.Json.JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;

        if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out var version) || version != 1 ||
            !root.TryGetProperty("labBuildingId", out var labValue) || !labValue.TryGetUInt32(out var labBuildingId) || labBuildingId == 0 ||
            !root.TryGetProperty("technologies", out var technologies) || technologies.ValueKind != System.Text.Json.JsonValueKind.Array ||
            !root.TryGetProperty("levels", out var levels) || levels.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            throw new InvalidDataException("The science catalog has an unsupported shape.");
        }

        var technologyList = new List<ScienceTechnology>();
        foreach (var entry in technologies.EnumerateArray())
        {
            if (entry.ValueKind != System.Text.Json.JsonValueKind.Object)
                continue;
            technologyList.Add(new ScienceTechnology(
                UInt(entry, "id"), UInt(entry, "index"), UInt(entry, "maxLevel"),
                UInt(entry, "switchCd"), Text(entry, "name")));
        }

        var levelList = new List<ScienceLevelRule>();
        foreach (var entry in levels.EnumerateArray())
        {
            if (entry.ValueKind != System.Text.Json.JsonValueKind.Object)
                continue;
            var requires = new List<(uint, uint)>();
            if (entry.TryGetProperty("requires", out var requiresValue) &&
                requiresValue.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var pair in requiresValue.EnumerateArray())
                {
                    if (pair.ValueKind == System.Text.Json.JsonValueKind.Array && pair.GetArrayLength() == 2 &&
                        pair[0].ValueKind == System.Text.Json.JsonValueKind.Number &&
                        pair[1].ValueKind == System.Text.Json.JsonValueKind.Number &&
                        pair[0].TryGetUInt32(out var requiredTech) && pair[1].TryGetUInt32(out var requiredLevel))
                    {
                        requires.Add((requiredTech, requiredLevel));
                    }
                    else
                    {
                        throw new InvalidDataException("The science catalog has a malformed prerequisite entry.");
                    }
                }
            }

            var resources = new List<CityResourceRequirement>();
            if (entry.TryGetProperty("resources", out var resourcesValue) &&
                resourcesValue.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var resource in resourcesValue.EnumerateArray())
                {
                    if (resource.ValueKind == System.Text.Json.JsonValueKind.Object)
                        resources.Add(new CityResourceRequirement(
                            UInt(resource, "type"), UInt(resource, "id"), UInt(resource, "amount")));
                }
            }

            levelList.Add(new ScienceLevelRule(
                UInt(entry, "id"), UInt(entry, "level"), requires,
                UInt(entry, "reqBuildingId"), UInt(entry, "reqBuildingLevel"), resources, UInt(entry, "timeSeconds")));
        }

        if (technologyList.Count == 0 || levelList.Count == 0)
            throw new InvalidDataException("The science catalog is empty.");
        return new ScienceCatalog(labBuildingId, technologyList, levelList);
    }
}

/// <summary>
/// What the lab should do next: research one technology level, or why not
/// (lab too low, a prerequisite technology missing, resources short, or every
/// technology already maxed).
/// </summary>
public sealed record ScienceRecommendation(
    string Status,
    uint TechId,
    uint CurrentLevel,
    uint NextLevel,
    ScienceLevelRule? Rule,
    IReadOnlyList<CityResourceDeficit> ResourceDeficits,
    (uint TechId, uint Level, uint CurrentLevel)? MissingPrerequisite,
    (uint BuildingId, uint RequiredLevel, uint CurrentLevel)? MissingBuildingLevel = null);

/// <summary>
/// Picks the next personal research exactly like the city planner picks the
/// next building: technologies in tree order, the first fully affordable next
/// level wins; otherwise the first precise blocker is reported so the log can
/// say what is missing (lab level, prerequisite research, or resources).
/// </summary>
public static class SciencePlanner
{
    public static ScienceRecommendation RecommendNext(
        ScienceCatalog catalog,
        IReadOnlyDictionary<uint, uint> techLevels,
        IReadOnlyDictionary<uint, uint> buildingLevels,
        CityResourceBalances resources)
    {
        ScienceRecommendation? firstBlocked = null;
        // Tree order first; inside one tree keep the catalog's own order
        // (the game table order), which is the order the lab UI shows.
        foreach (var technology in catalog.Technologies.OrderBy(technology => technology.Index))
        {
            var current = techLevels.GetValueOrDefault(technology.Id);
            if (current >= technology.MaxLevel)
                continue;

            var next = current + 1;
            var rule = catalog.FindLevel(technology.Id, next);
            if (rule is null)
            {
                firstBlocked ??= new ScienceRecommendation(
                    "missing_rule", technology.Id, current, next, null, [], null);
                continue;
            }

            ScienceRecommendation? blocked = null;
            foreach (var (requiredId, requiredLevel) in rule.Requires)
            {
                var requiredCurrent = techLevels.GetValueOrDefault(requiredId);
                if (requiredCurrent < requiredLevel)
                {
                    blocked = new ScienceRecommendation(
                        "prerequisite", technology.Id, current, next, rule, [],
                        (requiredId, requiredLevel, requiredCurrent));
                    break;
                }
            }

            if (blocked is null &&
                buildingLevels.GetValueOrDefault(rule.BuildingId) < rule.BuildingLevel)
            {
                blocked = new ScienceRecommendation(
                    "building_level", technology.Id, current, next, rule, [], null,
                    (rule.BuildingId, rule.BuildingLevel,
                     buildingLevels.GetValueOrDefault(rule.BuildingId)));
            }

            if (blocked is null)
            {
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
                if (deficits.Length > 0)
                {
                    blocked = new ScienceRecommendation(
                        "resources", technology.Id, current, next, rule, deficits, null);
                }
            }

            if (blocked is null)
            {
                return new ScienceRecommendation(
                    "ready", technology.Id, current, next, rule, [], null);
            }

            firstBlocked ??= blocked;
        }

        return firstBlocked ?? new ScienceRecommendation("done", 0, 0, 0, null, [], null);
    }
}
