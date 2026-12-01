using System.Collections.Generic;
using System.Text.Json;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// The display names of the heroes and units the account owns.
///
/// The game's own string table cannot be joined to hero ids offline: the hero
/// tables store plain keys (<c>hero_name1004</c>) while every localized row is
/// keyed by a hash of that key whose algorithm is not part of this build. The
/// only place the game writes an id next to a readable name is the auto-farm
/// mod's settings file, so those pairs are harvested by
/// <c>tools/build_name_book.py</c> into <c>Assets/name_book.json</c>.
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

    private static Dictionary<uint, string> Load(string section)
    {
        try
        {
            using var stream = typeof(FarmNameBook).Assembly.GetManifestResourceStream(
                "FesticalDoomsday.Client.Assets.name_book.json");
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
