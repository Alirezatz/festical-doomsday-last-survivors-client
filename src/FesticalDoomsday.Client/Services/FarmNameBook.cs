using System.Collections.Generic;
using System.Text.Json;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// The display names of the heroes and units the account owns.
///
/// Update Client extracts them from the installed game client
/// (<c>CatalogExtractors.ExtractNameBook</c>): hero/troop ids key into the pooled
/// English string table as <c>hero_name{id}</c> / <c>troop_name{id}</c>,
/// resolved with the game's string-key hash. A runtime copy in the per-user
/// data folder is merged over the embedded snapshot (runtime wins per id),
/// so a name the current extraction cannot resolve still keeps its embedded
/// text.
///
/// An id that is not in the book simply has no name; the panel then shows its
/// number instead of inventing one.
/// </summary>
public static class FarmNameBook
{
    private static readonly Dictionary<uint, string> Heroes = Load("heroes");
    private static readonly Dictionary<uint, string> Troops = Load("troops");

    /// <summary>The hero's name, or null when the book does not know it.</summary>
    public static string? Hero(ulong heroId) =>
        heroId is > 0 and <= uint.MaxValue && Heroes.TryGetValue((uint)heroId, out var name)
            ? name
            : null;

    /// <summary>The unit's name (vehicle or troop), or null when unknown.</summary>
    public static string? Troop(uint troopId) =>
        Troops.TryGetValue(troopId, out var name) ? name : null;

    /// <summary>The name book refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "name_book.json");

    private static Dictionary<uint, string> Load(string section)
    {
        var names = LoadSection(section, () => typeof(FarmNameBook).Assembly.GetManifestResourceStream(
            "FesticalDoomsday.Client.Assets.name_book.json"));
        foreach (var (id, name) in LoadSection(section, () => File.Exists(RuntimePath) ? File.OpenRead(RuntimePath) : null))
        {
            names[id] = name;
        }

        return names;
    }

    private static Dictionary<uint, string> LoadSection(string section, Func<Stream?> open)
    {
        try
        {
            using var stream = open();
            if (stream is null)
                return [];
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty(section, out var rows) ||
                rows.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            var names = new Dictionary<uint, string>();
            foreach (var row in rows.EnumerateObject())
            {
                if (!uint.TryParse(row.Name, out var id) ||
                    row.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = (row.Value.GetString() ?? string.Empty).Trim();
                if (name.Length > 0)
                    names[id] = name;
            }

            return names;
        }
        catch (Exception)
        {
            // A build without the book still runs; rows then show their ids.
            return [];
        }
    }
}
