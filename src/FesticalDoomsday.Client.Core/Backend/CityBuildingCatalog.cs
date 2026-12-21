using System.Text.Json;

namespace FesticalDoomsday.Client.Backend;

/// <summary>
/// Display names and footprint sizes of the city building types, cut from
/// <c>gameconfig_city_building</c> by Update Client (<c>city_buildings.json</c>).
/// GrowUP uses the names in every log line and statistics entry, and the
/// footprint size when it searches a free tile for a building that is not
/// placed yet. A type the catalog does not know falls back to its numeric id
/// and an unknown (0) size, so a stale catalog degrades to the old behaviour
/// instead of breaking.
/// </summary>
public sealed class CityBuildingCatalog
{
    private readonly Dictionary<uint, (string Name, uint Size)> _buildings;

    private CityBuildingCatalog(Dictionary<uint, (string Name, uint Size)> buildings) =>
        _buildings = buildings;

    /// <summary>The catalog refreshed by Update Client from the installed game client.</summary>
    public static string RuntimePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "city_buildings.json");

    public static string DefaultPath => Path.Combine(
        AppContext.BaseDirectory, "Assets", "city_buildings.json");

    public static CityBuildingCatalog LoadDefault()
    {
        if (File.Exists(RuntimePath))
            return Load(() => File.OpenRead(RuntimePath));
        if (File.Exists(DefaultPath))
            return Load(() => File.OpenRead(DefaultPath));
        return Load(() => typeof(CityBuildingCatalog).Assembly.GetManifestResourceStream(
            "FesticalDoomsday.Client.Assets.city_buildings.json"));
    }

    private static CityBuildingCatalog Load(Func<Stream?> open)
    {
        using var stream = open()
            ?? throw new InvalidDataException("City building data is missing from the application package.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out var version) || version != 1 ||
            !root.TryGetProperty("buildings", out var buildings) || buildings.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The city buildings catalog has an unsupported shape.");
        }

        var result = new Dictionary<uint, (string Name, uint Size)>();
        foreach (var entry in buildings.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object ||
                !entry.TryGetProperty("id", out var idValue) || !idValue.TryGetUInt32(out var id) || id == 0)
            {
                continue;
            }

            var name = entry.TryGetProperty("name", out var nameValue) && nameValue.ValueKind == JsonValueKind.String
                ? nameValue.GetString() ?? string.Empty
                : string.Empty;
            var size = entry.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetUInt32(out var parsed)
                ? parsed
                : 0u;
            result[id] = (name, size);
        }

        if (result.Count == 0)
            throw new InvalidDataException("The city buildings catalog is empty.");
        return new CityBuildingCatalog(result);
    }

    /// <summary>The display name of a building type, or its numeric id when unknown.</summary>
    public string NameOf(uint buildingType) =>
        _buildings.TryGetValue(buildingType, out var entry) &&
        entry.Name.Length > 0 && entry.Name != "null"
            ? entry.Name
            : $"#{buildingType}";

    /// <summary>The footprint size of a building type (0 when the catalog does not know it).</summary>
    public uint SizeOf(uint buildingType) =>
        _buildings.TryGetValue(buildingType, out var entry) ? entry.Size : 0;

    public bool Contains(uint buildingType) => _buildings.ContainsKey(buildingType);
}
