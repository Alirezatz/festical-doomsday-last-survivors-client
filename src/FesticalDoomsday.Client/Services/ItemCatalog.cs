using System.Text.Json;

namespace FesticalDoomsday.Client.Services;

/// <summary>What the client knows about one item of the game.</summary>
public sealed class ItemDefinition
{
    public uint Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public uint Type { get; init; }

    /// <summary>The bag resource this stack pays into, or null for other items.</summary>
    public string? Resource { get; init; }

    /// <summary>How much of the resource one copy of this stack is worth.</summary>
    public ulong Amount { get; init; }

    /// <summary>Hero experience one copy grants (Battle Manual items; 0 for other items).</summary>
    public ulong HeroExp { get; init; }

    /// <summary>
    /// The only hero this manual can feed (hero-specific manuals), or 0 when
    /// any hero can use it.
    /// </summary>
    public ulong TargetHero { get; init; }

    public bool Usable => Resource is not null && Amount > 0;
}

/// <summary>
/// The name and the resource value of every bag item, cut from the game's own
/// <c>gameconfig_item</c> and English string tables and embedded in the client.
/// The bag form reads its labels from here; a stack the catalogue does not know
/// simply keeps its numeric id.
/// </summary>
public static class ItemCatalog
{
    private static readonly Dictionary<uint, ItemDefinition> Items = Load();

    public static ItemDefinition? Find(uint id) => Items.GetValueOrDefault(id);

    /// <summary>Every hero EXP manual in exp order (smallest first, so GrowUP spends fine-grained items before big ones).</summary>
    public static IReadOnlyList<ItemDefinition> HeroExpItems() =>
        Items.Values.Where(item => item.HeroExp > 0).OrderBy(item => item.HeroExp).ThenBy(item => item.Id).ToArray();

    /// <summary>Every bag item that grants a city resource.</summary>
    public static IReadOnlyList<ItemDefinition> UsableResourceItems() =>
        Items.Values.Where(item => item.Usable).OrderBy(item => item.Id).ToArray();

    /// <summary>The catalog refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "item_catalog.json");

    private static Dictionary<uint, ItemDefinition> Load()
    {
        // A table refreshed by Update Client wins over the embedded copy,
        // but a missing, broken or empty runtime table must not leave the
        // bag without names when the embedded copy is right there.
        var runtime = File.Exists(RuntimePath)
            ? LoadFrom(() => File.OpenRead(RuntimePath))
            : null;
        if (runtime is { Count: > 0 })
            return runtime;
        return LoadFrom(() => typeof(ItemCatalog).Assembly.GetManifestResourceStream(
            "FesticalDoomsday.Client.Assets.item_catalog.json")) ?? runtime ?? [];
    }

    private static Dictionary<uint, ItemDefinition>? LoadFrom(Func<Stream?> open)
    {
        try
        {
            using var stream = open();
            if (stream is null)
                return null;
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            var result = new Dictionary<uint, ItemDefinition>();
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object ||
                    !entry.TryGetProperty("id", out var idValue) || !idValue.TryGetUInt32(out var id) ||
                    id == 0)
                {
                    continue;
                }

                var resource = entry.TryGetProperty("res", out var resValue) &&
                               resValue.ValueKind == JsonValueKind.String
                    ? resValue.GetString()
                    : null;
                var amount = entry.TryGetProperty("amt", out var amountValue) &&
                             amountValue.TryGetUInt64(out var parsed)
                    ? parsed
                    : 0UL;

                result[id] = new ItemDefinition
                {
                    Id = id,
                    Name = entry.TryGetProperty("name", out var nameValue) &&
                           nameValue.ValueKind == JsonValueKind.String
                        ? nameValue.GetString() ?? string.Empty
                        : string.Empty,
                    Type = entry.TryGetProperty("type", out var typeValue) &&
                           typeValue.TryGetUInt32(out var type)
                            ? type
                            : 0,
                    Resource = resource,
                    Amount = amount,
                    HeroExp = entry.TryGetProperty("hero_exp", out var heroExpValue) &&
                              heroExpValue.TryGetUInt64(out var heroExp)
                        ? heroExp
                        : 0,
                    TargetHero = entry.TryGetProperty("target_hero", out var targetHeroValue) &&
                                 targetHeroValue.TryGetUInt64(out var targetHero)
                        ? targetHero
                        : 0
                };
            }

            return result;
        }
        catch (Exception)
        {
            // A missing or broken catalogue must never take the window down;
            // the bag then falls back to the item ids.
            return null;
        }
    }
}
