using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FesticalDoomsday.Client.Models;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// Persists the Auto Farm plan of every account next to the account registry
/// (sibling of accounts.json / settings.json), keyed by the account file's
/// full path. Only non-secret plan fields are stored: the enabled switch, the
/// castle level, the VIP bonus and the five slot configurations. Nothing else
/// from the account file is copied, so device ids, web sessions and f3 never
/// land in this file.
///
/// The file is read-modify-write under a lock and written atomically
/// (temporary file + move), so a crash never halves it.
///
/// Back-compat: an account with no entry loads exactly the defaults
/// (Auto Farm disabled), as before this store existed.
/// </summary>
public sealed class AutoFarmPlanStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _path;

    public AutoFarmPlanStore(string path)
    {
        // Deliberately no directory creation here: an unwritable profile must
        // not kill startup before any window exists. Save creates it on demand.
        _path = path;
    }

    /// <summary>Default location: a sibling of the account registry.</summary>
    public static string PathFor(string accountsRegistryPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(accountsRegistryPath)) ?? ".";
        return Path.Combine(directory, "autofarm.json");
    }

    /// <summary>Full path of one account, used as the plan's key.</summary>
    public static string KeyFor(string capturePath) => Path.GetFullPath(capturePath);

    private static bool IsSameAccountKey(string left, string right) =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
            : string.Equals(left, right, StringComparison.Ordinal);

    private static JsonNode? FindPlan(JsonObject plans, string accountKey)
    {
        if (plans.TryGetPropertyValue(accountKey, out var exact))
            return exact;
        foreach (var entry in plans)
        {
            if (IsSameAccountKey(entry.Key, accountKey))
                return entry.Value;
        }

        return null;
    }

    private static void RemoveCaseVariant(JsonObject plans, string accountKey)
    {
        foreach (var key in plans.Select(entry => entry.Key)
                     .Where(key => !string.Equals(key, accountKey, StringComparison.Ordinal) &&
                                   IsSameAccountKey(key, accountKey))
                     .ToList())
        {
            plans.Remove(key);
        }
    }

    /// <summary>
    /// Save the plan of one account. Throws on storage failure so the caller can
    /// tell the user the save did not happen instead of claiming it did.
    /// </summary>
    public void Save(string accountKey, AutoFarmSettings settings)
    {
        if (accountKey is null || accountKey.Length == 0)
            throw new ArgumentException("The account key is missing.", nameof(accountKey));
        if (settings is null)
            throw new ArgumentNullException(nameof(settings));

        lock (_lock)
        {
            var root = ReadDocument();
            var plans = root["plans"] as JsonObject ?? new JsonObject();
            root["plans"] = plans;
            // Remove a case-variant of the same path (Windows/macOS file
            // systems are case-insensitive; the registry and drag-drop can
            // hand us different casing for the same account file).
            RemoveCaseVariant(plans, accountKey);
            plans[accountKey] = SerializePlan(settings);
            WriteDocument(root);
        }
    }

    /// <summary>
    /// Load the saved plan of one account into <paramref name="settings"/> (mutated in place).
    /// Returns true when a plan was found and applied; false leaves the defaults untouched.
    /// </summary>
    public bool LoadInto(string accountKey, AutoFarmSettings settings)
    {
        if (settings is null)
            throw new ArgumentNullException(nameof(settings));

        lock (_lock)
        {
            JsonNode? node;
            try
            {
                var root = File.Exists(_path)
                    ? JsonNode.Parse(File.ReadAllText(_path)) as JsonObject
                    : null;
                var plans = root?["plans"] as JsonObject;
                node = plans is null ? null : FindPlan(plans, accountKey);
            }
            catch (Exception)
            {
                return false; // no store or a broken store must not break account loading
            }

            if (node is null)
                return false;

            try
            {
                var plan = node.Deserialize<StoredPlan>(ReadOptions);
                if (plan is null)
                    return false;

                // Validate fully before touching the caller's settings, so a
                // broken plan really leaves the defaults untouched: null slot
                // entries and a short slot list are rejected up front and all
                // assignments afterwards are plain field copies.
                if (settings.Slots.Count < AutoFarmSettings.MaxSlots)
                    return false;
                var storedSlots = (plan.Slots ?? [])
                    .Where(entry => entry is not null)
                    .ToList();

                settings.Enabled = plan.Enabled;
                settings.CastleLevel = plan.CastleLevel;
                settings.VipBonus = plan.VipBonus;
                settings.HumanSimulate = plan.HumanSimulate;
                settings.DeveloperMode = plan.DeveloperMode;
                settings.AutoDisconnectNextFarm = plan.AutoDisconnectNextFarm;
                for (var index = 0; index < AutoFarmSettings.MaxSlots; index++)
                {
                    var slot = settings.Slots[index];
                    var stored = storedSlots.FirstOrDefault(entry => entry.Index == index);
                    if (stored is null)
                        continue;

                    slot.Enabled = stored.Enabled;
                    slot.Resource = stored.Resource == 0 ? 1 : stored.Resource;
                    slot.NodeLevel = stored.NodeLevel;
                    slot.Hero1 = stored.Hero1;
                    slot.Hero2 = stored.Hero2;
                    slot.VehicleId = stored.VehicleId;
                    slot.TroopId = stored.TroopId;
                    slot.TroopCount = stored.TroopCount;
                    slot.TargetPercent = Math.Clamp(stored.TargetPercent, 10, 100);
                }

                return true;
            }
            catch (Exception)
            {
                return false; // a broken plan must not break account loading
            }
        }
    }

    private JsonObject ReadDocument()
    {
        if (!File.Exists(_path))
            return new JsonObject();
        try
        {
            if (JsonNode.Parse(File.ReadAllText(_path)) is JsonObject document)
                return document;
        }
        catch (JsonException)
        {
            // Corrupt JSON: fall through to quarantine below. (IO errors are
            // NOT caught here: Save must fail visibly instead of overwriting
            // a document it merely failed to read.)
        }

        // Corrupt or non-object document: set it aside intact instead of
        // silently replacing every account's plan with just this one.
        QuarantineCorruptDocument();
        return new JsonObject();
    }

    private void QuarantineCorruptDocument()
    {
        var quarantinePath = _path + ".corrupt-" +
            DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" +
            Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.Move(_path, quarantinePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                "The saved Auto Farm plans file is corrupt and could not be set aside; refusing to overwrite it.",
                exception);
        }
    }

    private void WriteDocument(JsonObject root)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(root.ToJsonString(WriteOptions));
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
            throw;
        }
    }

    private static JsonObject SerializePlan(AutoFarmSettings settings)
    {
        var slots = new JsonArray();
        for (var index = 0; index < settings.Slots.Count; index++)
        {
            var slot = settings.Slots[index];
            slots.Add(new JsonObject
            {
                ["index"] = index,
                ["enabled"] = slot.Enabled,
                ["resource"] = slot.Resource,
                ["node_level"] = slot.NodeLevel,
                ["hero1"] = slot.Hero1,
                ["hero2"] = slot.Hero2,
                ["vehicle_id"] = slot.VehicleId,
                ["troop_id"] = slot.TroopId,
                ["troop_count"] = slot.TroopCount,
                ["target_percent"] = Math.Clamp(slot.TargetPercent, 10, 100)
            });
        }

        return new JsonObject
        {
            ["enabled"] = settings.Enabled,
            ["castle_level"] = settings.CastleLevel,
            ["vip_bonus"] = settings.VipBonus,
            ["human_simulate"] = settings.HumanSimulate,
            ["developer_mode"] = settings.DeveloperMode,
            ["auto_disconnect_next_farm"] = settings.AutoDisconnectNextFarm,
            ["slots"] = slots
        };
    }

    private sealed class StoredPlan
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; }

        [JsonPropertyName("castle_level")]
        public uint CastleLevel { get; set; }

        [JsonPropertyName("vip_bonus")]
        public bool VipBonus { get; set; }

        [JsonPropertyName("human_simulate")]
        public bool HumanSimulate { get; set; }

        [JsonPropertyName("developer_mode")]
        public bool DeveloperMode { get; set; }

        [JsonPropertyName("auto_disconnect_next_farm")]
        public bool AutoDisconnectNextFarm { get; set; }

        [JsonPropertyName("slots")]
        public List<StoredSlot>? Slots { get; set; }
    }

    private sealed class StoredSlot
    {
        [JsonPropertyName("index")]
        public int Index { get; set; }

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("resource")]
        public uint Resource { get; set; } = 1;

        [JsonPropertyName("node_level")]
        public uint NodeLevel { get; set; }

        [JsonPropertyName("hero1")]
        public ulong Hero1 { get; set; }

        [JsonPropertyName("hero2")]
        public ulong Hero2 { get; set; }

        [JsonPropertyName("vehicle_id")]
        public uint VehicleId { get; set; }

        [JsonPropertyName("troop_id")]
        public uint TroopId { get; set; }

        [JsonPropertyName("troop_count")]
        public ulong TroopCount { get; set; }

        [JsonPropertyName("target_percent")]
        public int TargetPercent { get; set; } = 100;
    }
}
