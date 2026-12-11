using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FesticalDoomsday.Client.Backend;

public sealed record CityUpgradeCost(uint Type, uint Id, string Name, ulong Amount);

public sealed record CityUpgradeHistoryEntry(
    DateTime AtUtc,
    ulong BuildingInstanceId,
    uint BuildingType,
    string BuildingName,
    uint FromLevel,
    uint Level,
    bool CostKnown,
    IReadOnlyList<CityUpgradeCost> Resources)
{
    public string CostSource { get; init; } = "catalog";
}

/// <summary>Durable, account-local history of building upgrades observed by this client.</summary>
public sealed class CityUpgradeHistoryStore
{
    private const int MaxEntries = 500;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly object _lock = new();
    private readonly string _path;
    private readonly List<CityUpgradeHistoryEntry> _entries = [];
    private bool _loaded;

    public CityUpgradeHistoryStore(string path)
    {
        _path = Path.GetFullPath(path);
    }

    public static CityUpgradeHistoryStore ForAccount(string accountId)
    {
        var key = Path.GetFullPath(accountId);
        if (OperatingSystem.IsWindows())
            key = key.ToUpperInvariant();
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DlsResourceFarm",
            "city-upgrades");
        return new CityUpgradeHistoryStore(Path.Combine(directory, digest + ".json"));
    }

    public IReadOnlyList<CityUpgradeHistoryEntry> Snapshot()
    {
        lock (_lock)
        {
            EnsureLoaded();
            return _entries.OrderByDescending(entry => entry.AtUtc).ToArray();
        }
    }

    public bool Record(CityUpgradeHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.BuildingInstanceId == 0 || entry.BuildingType == 0 ||
            entry.Level == 0 || entry.Resources is null)
        {
            throw new ArgumentException("A city upgrade history entry is incomplete.", nameof(entry));
        }

        lock (_lock)
        {
            EnsureLoaded();
            var index = _entries.FindIndex(existing =>
                existing.BuildingInstanceId == entry.BuildingInstanceId &&
                existing.Level == entry.Level);
            if (index >= 0)
            {
                var existing = _entries[index];
                var serverCostReplacesCatalog =
                    entry.CostKnown &&
                    string.Equals(entry.CostSource, "server", StringComparison.Ordinal) &&
                    !string.Equals(existing.CostSource, "server", StringComparison.Ordinal);
                if (!serverCostReplacesCatalog && (existing.CostKnown || !entry.CostKnown))
                    return false;

                _entries[index] = entry with { AtUtc = existing.AtUtc };
            }
            else
            {
                _entries.Add(entry);
                if (_entries.Count > MaxEntries)
                {
                    var oldest = _entries
                        .Select((value, position) => (value, position))
                        .OrderBy(item => item.value.AtUtc)
                        .First().position;
                    _entries.RemoveAt(oldest);
                }
            }

            SaveAtomically();
            return true;
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
            return;

        if (File.Exists(_path))
        {
            var entries = JsonSerializer.Deserialize<List<CityUpgradeHistoryEntry>>(
                File.ReadAllText(_path), JsonOptions);
            if (entries is null || entries.Any(entry =>
                    entry is null ||
                    entry.BuildingInstanceId == 0 ||
                    entry.BuildingType == 0 ||
                    entry.Level == 0 ||
                    entry.Resources is null ||
                    entry.Resources.Any(resource => resource is null || resource.Name is null)))
            {
                throw new InvalidDataException("The saved city upgrade history is incomplete.");
            }

            _entries.AddRange(entries);
        }

        _loaded = true;
    }

    private void SaveAtomically()
    {
        var directory = Path.GetDirectoryName(_path)
            ?? throw new InvalidDataException("The city upgrade history path has no parent directory.");
        Directory.CreateDirectory(directory);

        var temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                       temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(
                       stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(JsonSerializer.Serialize(_entries, JsonOptions));
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
