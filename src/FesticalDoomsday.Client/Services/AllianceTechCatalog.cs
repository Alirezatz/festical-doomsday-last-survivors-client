using System.Text.Json;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Services;

/// <summary>One level of an alliance technology: the points it needs and what one donation chance costs.</summary>
public sealed class AllianceTechLevelDefinition
{
    public uint Level { get; init; }

    /// <summary>Donated points required to reach this level.</summary>
    public long DonationProgress { get; init; }

    /// <summary>Basic resource ids: 2 oil, 3 food, 4 wood, 5 steel.</summary>
    public uint ResourceId { get; init; }

    /// <summary>How much of that resource one donation chance consumes.</summary>
    public ulong ResourceAmount { get; init; }

    /// <summary>The technologies (and their levels) that must be finished first.</summary>
    public IReadOnlyList<(uint TechId, uint Level)> Requires { get; init; } = Array.Empty<(uint, uint)>();
}

/// <summary>One alliance technology of the game's union_science tables.</summary>
public sealed class AllianceTechDefinition
{
    public uint Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public uint MaxLv { get; init; }

    /// <summary>The panel tab (1 development, 2 territory, 3 warfare).</summary>
    public uint Index { get; init; }

    /// <summary>1 regular technology, 2 alliance skill technology.</summary>
    public uint ScienceType { get; init; }

    public bool IsSkill => ScienceType == 2;
    /// <summary>The post-skill Sustained Battle node can receive donations repeatedly.</summary>
    public bool IsRepeatable => Id == AllianceTechCatalog.SustainedBattleTechnologyId;

    internal Dictionary<uint, AllianceTechLevelDefinition> LevelsByNumber { get; init; } = new();

    public AllianceTechLevelDefinition? Level(uint level) => LevelsByNumber.GetValueOrDefault(level);

    /// <summary>The level after the given current level; null once maxed out.</summary>
    public AllianceTechLevelDefinition? NextLevel(uint currentLevel) => Level(currentLevel + 1);
}

/// <summary>
/// The alliance technology tables of the game, cut from
/// <c>gameconfig_union_science</c>, <c>gameconfig_union_science_node</c>
/// and the GuildTech game parameters (<c>gameconfig_game_param</c> type 39)
/// and embedded as <c>Assets/alliance_tech_catalog.json</c>. This is what
/// lets the donor decide exactly like the game client which technology can
/// still receive donations, what one chance costs, and how many chances the
/// account currently has (one regenerates every RefillSeconds, up to
/// MaxChances).
/// </summary>
public static class AllianceTechCatalog
{
    // The game data's only zero-progress node is the repeatable Sustained Battle track.
    public const uint SustainedBattleTechnologyId = 25001;

    private static readonly Dictionary<uint, AllianceTechDefinition> Techs;

    /// <summary>Stored normal donation chances at most (game parameter GuildTech index 4).</summary>
    public static int MaxChances { get; private set; } = 30;

    /// <summary>Seconds one donation chance takes to regenerate (game parameter GuildTech index 5).</summary>
    public static long RefillSeconds { get; private set; } = 1200;

    static AllianceTechCatalog()
    {
        var loaded = Load();
        Techs = loaded.Techs;
        if (loaded.MaxChances > 0)
            MaxChances = loaded.MaxChances;
        if (loaded.RefillSeconds > 0)
            RefillSeconds = loaded.RefillSeconds;
    }

    public static bool IsLoaded => Techs.Count > 0;

    public static IReadOnlyList<AllianceTechDefinition> All =>
        Techs.Values.OrderBy(tech => tech.Id).ToList();

    public static AllianceTechDefinition? Find(uint techId) => Techs.GetValueOrDefault(techId);

    public static string NameOf(uint techId)
    {
        var name = Find(techId)?.Name;
        if (!string.IsNullOrWhiteSpace(name))
            return name;
        return techId == SustainedBattleTechnologyId ? "Sustained Battle" : $"#{techId}";
    }

    /// <summary>
    /// How many normal donation chances the account can spend right now: the
    /// stored count plus one per fully elapsed refill interval since the
    /// stored count's timestamp, clamped to the cap — the same computation
    /// the game client itself makes.
    /// </summary>
    public static int AvailableChances(GuildTechDonateInfoData info, long nowUnix)
    {
        var elapsed = Math.Max(0, nowUnix - info.NorDonateStartTime);
        var regenerated = RefillSeconds > 0 ? elapsed / RefillSeconds : 0;
        var total = (long)info.NorDonateLeftCnt + regenerated;
        return (int)Math.Clamp(total, 0, MaxChances);
    }

    /// <summary>The catalog refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "alliance_tech_catalog.json");

    private sealed record LoadedCatalog(
        Dictionary<uint, AllianceTechDefinition> Techs, int MaxChances, long RefillSeconds);

    private static LoadedCatalog Load()
    {
        // A table refreshed by Update Client wins over the embedded copy,
        // but a missing, broken or empty runtime table must not leave the
        // donor without data when the embedded copy is right there.
        var runtime = File.Exists(RuntimePath)
            ? LoadFrom(() => File.OpenRead(RuntimePath))
            : null;
        if (runtime is { Techs.Count: > 0 })
        {
            var embedded = LoadEmbedded();
            if (embedded is not null)
            {
                foreach (var (id, fallback) in embedded.Techs)
                {
                    if (!runtime.Techs.TryGetValue(id, out var current))
                    {
                        runtime.Techs[id] = fallback;
                    }
                    else if (string.IsNullOrWhiteSpace(current.Name))
                    {
                        var named = new AllianceTechDefinition
                        {
                            Id = current.Id,
                            Name = fallback.Name,
                            MaxLv = current.MaxLv,
                            Index = current.Index,
                            ScienceType = current.ScienceType
                        };
                        foreach (var (level, definition) in current.LevelsByNumber)
                            named.LevelsByNumber[level] = definition;
                        runtime.Techs[id] = named;
                    }
                }
            }
            return runtime;
        }
        return LoadEmbedded()
            ?? runtime
            ?? new LoadedCatalog(new Dictionary<uint, AllianceTechDefinition>(), 0, 0);
    }

    private static LoadedCatalog? LoadEmbedded() =>
        LoadFrom(() => typeof(AllianceTechCatalog).Assembly.GetManifestResourceStream(
            "FesticalDoomsday.Client.Assets.alliance_tech_catalog.json"));

    private static LoadedCatalog? LoadFrom(Func<Stream?> open)
    {
        try
        {
            using var stream = open();
            if (stream is null)
                return null;
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("techs", out var techArray) ||
                techArray.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var techs = new Dictionary<uint, AllianceTechDefinition>();
            var maxChances = 0;
            var refillSeconds = 0L;
            if (root.TryGetProperty("maxChances", out var maxValue) && maxValue.TryGetInt32(out var parsedMax))
                maxChances = parsedMax;
            if (root.TryGetProperty("refillSeconds", out var refillValue) && refillValue.TryGetInt64(out var parsedRefill))
                refillSeconds = parsedRefill;

            foreach (var techElement in techArray.EnumerateArray())
            {
                if (techElement.ValueKind != JsonValueKind.Object ||
                    !techElement.TryGetProperty("id", out var idValue) || !idValue.TryGetUInt32(out var id) ||
                    id == 0 ||
                    !techElement.TryGetProperty("levels", out var levelsArray) ||
                    levelsArray.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var definition = new AllianceTechDefinition
                {
                    Id = id,
                    Name = ReadString(techElement, "name"),
                    MaxLv = ReadUInt(techElement, "maxLv"),
                    Index = ReadUInt(techElement, "index"),
                    ScienceType = ReadUInt(techElement, "scienceType")
                };
                foreach (var levelElement in levelsArray.EnumerateArray())
                {
                    if (levelElement.ValueKind != JsonValueKind.Object)
                        continue;
                    var level = ReadUInt(levelElement, "lv");
                    if (level == 0)
                        continue;
                    definition.LevelsByNumber[level] = new AllianceTechLevelDefinition
                    {
                        Level = level,
                        DonationProgress = ReadLong(levelElement, "progress"),
                        ResourceId = ReadUInt(levelElement, "res"),
                        ResourceAmount = ReadULong(levelElement, "amount"),
                        Requires = ReadRequires(levelElement)
                    };
                }

                if (definition.LevelsByNumber.Count > 0)
                    techs[id] = definition;
            }

            return new LoadedCatalog(techs, maxChances, refillSeconds);
        }
        catch (Exception)
        {
            // A missing or broken catalogue must never take the client down;
            // the donor then falls back to the server's own answers alone.
            return null;
        }
    }

    private static uint ReadUInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetUInt32(out var parsed) ? parsed : 0;

    private static ulong ReadULong(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetUInt64(out var parsed) ? parsed : 0;

    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static long ReadLong(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetInt64(out var parsed) ? parsed : 0;

    private static IReadOnlyList<(uint TechId, uint Level)> ReadRequires(JsonElement levelElement)
    {
        if (!levelElement.TryGetProperty("requires", out var requires) ||
            requires.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<(uint, uint)>();
        }

        var result = new List<(uint, uint)>();
        foreach (var pair in requires.EnumerateArray())
        {
            if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() == 2 &&
                pair[0].TryGetUInt32(out var techId) && pair[1].TryGetUInt32(out var level))
            {
                result.Add((techId, level));
            }
        }

        return result;
    }
}
