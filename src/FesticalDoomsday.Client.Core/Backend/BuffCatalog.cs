using System.Text.Json;
using System.Text.Json.Serialization;

namespace FesticalDoomsday.Client.Backend;

/// <summary>One row of the game's BuffTypeConfig table (exported by CatalogExtractors.ExtractBuffCatalog).</summary>
public sealed record BuffTypeRule(int BuffType, int NumberPercent, int IsGood, string Title);

/// <summary>One row of the game's BuffConfig table: a single buff definition.</summary>
public sealed record BuffRule(int BuffId, int BuffType, int Value, int Source, int IsGood);

/// <summary>
/// The construction-relevant effect summed over a set of active buff ids.
/// UpgradeSpeedPercent is the total BuffType-101 bonus in percent points
/// (raw values are stored divided by 10 by the game), FlatSpeedSeconds the
/// total BuffType-123 free speedup in seconds, CostRatePercent the
/// BuffType-105 cost change in percent points (negative = cheaper).
/// </summary>
public sealed record ConstructionBuffBonus(
    double UpgradeSpeedPercent,
    long FlatSpeedSeconds,
    double CostRatePercent)
{
    public static readonly ConstructionBuffBonus None = new(0, 0, 0);
}

/// <summary>
/// Local buff definitions extracted from the installed game client with
/// AssetsTools.NET (CatalogExtractors.ExtractBuffCatalog). Active buff instances and their
/// expiry still come from the server; this catalog only explains what buff
/// ids mean and how much construction time they remove. A missing or broken
/// catalog degrades to <see cref="Empty"/> (no bonus) instead of failing,
/// because the authoritative build duration always comes from the server's
/// construction-queue notice.
/// </summary>
public sealed class BuffCatalog
{
    /// <summary>BuffType 101: "Building Upgrade Speed" (percent).</summary>
    public const int BuildingUpgradeSpeedType = 101;

    /// <summary>BuffType 123: "Free Construction Speedup" (flat seconds).</summary>
    public const int FreeConstructionSpeedupType = 123;

    /// <summary>BuffType 105: construction resource-cost rate (percent, negative values discount).</summary>
    public const int ConstructionCostRateType = 105;

    private readonly Dictionary<int, BuffTypeRule> _types;
    private readonly Dictionary<int, BuffRule> _buffs;

    [JsonConstructor]
    public BuffCatalog(
        int schemaVersion,
        IReadOnlyList<BuffTypeRule> types,
        IReadOnlyList<BuffRule> buffs)
    {
        if (schemaVersion != 1)
            throw new InvalidDataException($"Unsupported buff catalog schema {schemaVersion}.");
        SchemaVersion = schemaVersion;
        Types = types ?? throw new InvalidDataException("The buff catalog has no types.");
        Buffs = buffs ?? throw new InvalidDataException("The buff catalog has no buffs.");
        _types = new Dictionary<int, BuffTypeRule>();
        foreach (var type in Types)
        {
            // A short/corrupt catalog entry must surface as InvalidDataException
            // (which LoadDefault degrades to Empty), not a NullReferenceException.
            if (type is null)
                throw new InvalidDataException("The buff catalog contains a null buff type entry.");
            if (!_types.TryAdd(type.BuffType, type))
                throw new InvalidDataException($"Duplicate buff type {type.BuffType} in the buff catalog.");
        }
        _buffs = new Dictionary<int, BuffRule>();
        foreach (var buff in Buffs)
        {
            if (buff is null)
                throw new InvalidDataException("The buff catalog contains a null buff entry.");
            if (!_buffs.TryAdd(buff.BuffId, buff))
                throw new InvalidDataException($"Duplicate buff id {buff.BuffId} in the buff catalog.");
        }
    }

    public int SchemaVersion { get; }
    public IReadOnlyList<BuffTypeRule> Types { get; }
    public IReadOnlyList<BuffRule> Buffs { get; }

    public static BuffCatalog Empty { get; } = new(1, [], []);

    public BuffRule? FindBuff(int buffId) =>
        _buffs.TryGetValue(buffId, out var buff) ? buff : null;

    public BuffTypeRule? FindType(int buffType) =>
        _types.TryGetValue(buffType, out var type) ? type : null;

    /// <summary>Human-readable title of a buff's type, or "" when unknown.</summary>
    public string TitleOfBuff(int buffId) =>
        FindBuff(buffId) is { } buff && FindType(buff.BuffType) is { } type
            ? type.Title
            : string.Empty;

    /// <summary>
    /// Sums the construction effects of the given active buff ids. Unknown ids
    /// contribute nothing. Percent-typed values follow the game's own display
    /// scaling (raw value / 10 = percent points, see BuffTypeConfig.GetValue);
    /// flat values are taken raw.
    /// </summary>
    public ConstructionBuffBonus ConstructionBonus(IEnumerable<int> activeBuffIds)
    {
        double percent = 0;
        double costRate = 0;
        long flatSeconds = 0;
        foreach (var buffId in activeBuffIds)
        {
            if (FindBuff(buffId) is not { } buff || FindType(buff.BuffType) is not { } type)
                continue;
            var scaled = type.NumberPercent == 2 ? buff.Value / 10.0 : buff.Value;
            switch (buff.BuffType)
            {
                case BuildingUpgradeSpeedType:
                    percent += scaled;
                    break;
                case FreeConstructionSpeedupType:
                    flatSeconds += buff.Value;
                    break;
                case ConstructionCostRateType:
                    costRate += scaled;
                    break;
            }
        }
        return new ConstructionBuffBonus(percent, flatSeconds, costRate);
    }

    /// <summary>
    /// Estimated effective build seconds for a base (catalog) duration after
    /// the summed buffs. This is an estimate only: the server computes the
    /// real duration (and alliance help shortens it further), and its
    /// construction-queue EndTime always wins once the upgrade has started.
    /// </summary>
    public static ulong EffectiveSeconds(ulong baseSeconds, ConstructionBuffBonus bonus)
    {
        var scaled = baseSeconds * Math.Max(0.0, 1.0 - bonus.UpgradeSpeedPercent / 100.0);
        var seconds = scaled - Math.Max(0, bonus.FlatSpeedSeconds);
        return seconds < 1 ? 1UL : (ulong)Math.Round(seconds);
    }

    public static BuffCatalog Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<BuffCatalog>(stream, new JsonSerializerOptions
               {
                   PropertyNameCaseInsensitive = true
               })
               ?? throw new InvalidDataException("The buff catalog is empty.");
    }

    public static string DefaultPath => Path.Combine(
        AppContext.BaseDirectory, "Assets", "buff_catalog.json");

    /// <summary>
    /// Load the catalog shipped with the app: a loose Assets copy next to the
    /// executable wins, otherwise the embedded resource is used. Any failure
    /// returns <see cref="Empty"/> so GrowUP still works (with a zero buff
    /// estimate) when the catalog is missing.
    /// </summary>
    /// <summary>The catalog refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "buff_catalog.json");

    public static BuffCatalog LoadDefault()
    {
        try
        {
            if (File.Exists(RuntimePath))
                return Load(RuntimePath);
            if (File.Exists(DefaultPath))
                return Load(DefaultPath);
            using var stream = typeof(BuffCatalog).Assembly.GetManifestResourceStream(
                                   "FesticalDoomsday.Client.Assets.buff_catalog.json")
                               ?? typeof(BuffCatalog).Assembly.GetManifestResourceStream(
                                   "buff_catalog.json");
            if (stream is null)
                return Empty;
            return JsonSerializer.Deserialize<BuffCatalog>(stream, new JsonSerializerOptions
                   {
                       PropertyNameCaseInsensitive = true
                   })
                   ?? Empty;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
                                          or JsonException or NotSupportedException
                                          or InvalidOperationException)
        {
            return Empty;
        }
    }
}
