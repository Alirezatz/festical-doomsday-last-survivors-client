using System.Text.Json.Nodes;

namespace FesticalDoomsday.Client.Services;

/// <summary>How much detail the shared console shows.</summary>
public enum LogVerbosity
{
    /// <summary>No logging at all: the logging work itself is skipped.</summary>
    Off,

    /// <summary>Events only: connections, matches, alliance actions and errors.</summary>
    Normal,

    /// <summary>Everything, including every decoded game message from the server.</summary>
    Debug
}

/// <summary>
/// The one log switch of the process. The window and the shared backend read
/// the same value, so a change applies to every account immediately.
///
/// The level is checked <em>before</em> a message is formatted or a JSON event
/// is built, which is what keeps <see cref="LogVerbosity.Off"/> free: an
/// account that only produces logs costs nothing on that account's thread.
/// </summary>
public static class AppLog
{
    private static readonly object SettingsLock = new();

    /// <summary>
    /// The lock guarding the shared settings.json read-modify-write. The opcode
    /// update store shares this file (and its lock) so the two writers cannot
    /// interleave and silently revert each other's keys.
    /// </summary>
    internal static object SharedSettingsLock => SettingsLock;

    private static string? _settingsPath;
    private static int _level = (int)LogVerbosity.Normal;

    /// <summary>The current logging detail, safe to read from any thread.</summary>
    public static LogVerbosity Level
    {
        get => (LogVerbosity)Volatile.Read(ref _level);
        set => Volatile.Write(ref _level, (int)value);
    }

    public static bool IsOff => Level == LogVerbosity.Off;

    public static bool IsDebug => Level == LogVerbosity.Debug;

    /// <summary>
    /// The cheap gate every log call goes through first. Debug lines are only
    /// allowed while the level is <see cref="LogVerbosity.Debug"/>.
    /// </summary>
    public static bool Allows(string level) => Level switch
    {
        LogVerbosity.Off => false,
        LogVerbosity.Debug => true,
        _ => level != "debug"
    };

    /// <summary>The persisted UI language code from settings.json ("fa", "en", "ar"…), if one was saved.</summary>
    public static string? PersistedLanguage { get; private set; }

    private static int _giftCollectEnabled;

    /// <summary>
    /// The persisted Auto Collect Rewards switch (collect alliance gifts,
    /// activity rewards and shop rewards every 30 minutes on every connected
    /// account). The backend seeds its scheduler from this at startup.
    /// </summary>
    public static bool GiftCollectEnabled
    {
        get => Volatile.Read(ref _giftCollectEnabled) != 0;
        private set => Volatile.Write(ref _giftCollectEnabled, value ? 1 : 0);
    }

    private static int _allianceTechEnabled;

    /// <summary>
    /// The persisted Alliance Technology switch (donate every available
    /// donation chance to the alliance-recommended technology every hour on
    /// every connected account). The backend seeds its scheduler from this
    /// at startup.
    /// </summary>
    public static bool AllianceTechEnabled
    {
        get => Volatile.Read(ref _allianceTechEnabled) != 0;
        private set => Volatile.Write(ref _allianceTechEnabled, value ? 1 : 0);
    }

    /// <summary>Reads the remembered level next to the account list.</summary>
    public static void Load(string accountsRegistryPath)
    {
        var directory = Path.GetDirectoryName(accountsRegistryPath);
        lock (SettingsLock)
        {
            if (string.IsNullOrEmpty(directory))
            {
                _settingsPath = null;
                return;
            }

            _settingsPath = Path.Combine(directory, "settings.json");
            try
            {
                if (!File.Exists(_settingsPath))
                    return;
                if (JsonNode.Parse(File.ReadAllText(_settingsPath)) is not JsonObject settings)
                    return;
                if (settings["log_level"] is JsonValue value &&
                    value.TryGetValue<string>(out var text) &&
                    Enum.TryParse<LogVerbosity>(text, ignoreCase: true, out var level))
                {
                    Level = level;
                }

                if (settings["gift_collect_enabled"] is JsonValue giftCollect &&
                    giftCollect.TryGetValue<bool>(out var giftCollectEnabled))
                {
                    GiftCollectEnabled = giftCollectEnabled;
                }

                if (settings["alliance_tech_enabled"] is JsonValue allianceTech &&
                    allianceTech.TryGetValue<bool>(out var allianceTechEnabled))
                {
                    AllianceTechEnabled = allianceTechEnabled;
                }

                if (settings["ui_language"] is JsonValue language &&
                    language.TryGetValue<string>(out var languageText))
                {
                    // Older builds wrote "true"/"false" for the two-language UI.
                    PersistedLanguage = languageText.Trim().ToLowerInvariant() switch
                    {
                        "persian" or "true" => "fa",
                        "english" or "false" => "en",
                        var code when code.Length > 0 => code,
                        _ => null
                    };
                }
            }
            catch (Exception)
            {
                // A broken settings file simply falls back to the default level.
            }
        }
    }

    private static bool TryQuarantineCorrupt(string path)
    {
        try
        {
            var quarantinePath = path + ".corrupt-" +
                DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" +
                System.Guid.NewGuid().ToString("N")[..8];
            File.Move(path, quarantinePath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Stores the picked level so the next run starts with it.</summary>
    public static void Save()
    {
        lock (SettingsLock)
        {
            if (_settingsPath is null)
                return;
            try
            {
                var settings = ReadSettingsForWriteLocked();
                if (settings is null)
                    return;
                settings["log_level"] = Level.ToString().ToLowerInvariant();
                WriteSettingsLocked(settings);
            }
            catch (Exception)
            {
                // Logging must never be able to take the window down.
            }
        }
    }

    /// <summary>Stores the picked UI language so the next run starts in it.</summary>
    /// <summary>Stores the Auto Collect Rewards switch so the next run starts with it.</summary>
    public static void SaveGiftCollect(bool enabled)
    {
        GiftCollectEnabled = enabled;
        lock (SettingsLock)
        {
            if (_settingsPath is null)
                return;
            try
            {
                var settings = ReadSettingsForWriteLocked();
                if (settings is null)
                    return;
                settings["gift_collect_enabled"] = enabled;
                WriteSettingsLocked(settings);
            }
            catch (Exception)
            {
                // A settings preference must never take the caller down.
            }
        }
    }

    /// <summary>Stores the Alliance Technology switch so the next run starts with it.</summary>
    public static void SaveAllianceTech(bool enabled)
    {
        AllianceTechEnabled = enabled;
        lock (SettingsLock)
        {
            if (_settingsPath is null)
                return;
            try
            {
                var settings = ReadSettingsForWriteLocked();
                if (settings is null)
                    return;
                settings["alliance_tech_enabled"] = enabled;
                WriteSettingsLocked(settings);
            }
            catch (Exception)
            {
                // A settings preference must never take the caller down.
            }
        }
    }

    /// <summary>Stores the picked UI language code so the next run starts in it.</summary>
    public static void SaveLanguage(string code)
    {
        PersistedLanguage = code;
        lock (SettingsLock)
        {
            if (_settingsPath is null)
                return;
            try
            {
                var settings = ReadSettingsForWriteLocked();
                if (settings is null)
                    return;
                settings["ui_language"] = code;
                WriteSettingsLocked(settings);
            }
            catch (Exception)
            {
                // A language preference must never take the window down.
            }
        }
    }

    /// <summary>Read the shared settings for a read-modify-write, quarantining a corrupt file. Caller holds SettingsLock. Null means "leave the file untouched".</summary>
    private static JsonObject? ReadSettingsForWriteLocked()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath!)!);
        if (!File.Exists(_settingsPath))
            return new JsonObject();
        JsonObject? parsed = null;
        try
        {
            parsed = JsonNode.Parse(File.ReadAllText(_settingsPath)) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            // Corrupt settings: set the file aside and start fresh below,
            // instead of failing every save forever.
        }

        if (parsed is not null)
            return parsed;
        return TryQuarantineCorrupt(_settingsPath) ? new JsonObject() : null;
    }

    private static void WriteSettingsLocked(JsonObject settings)
    {
        var temporaryPath = _settingsPath + "." + System.Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(settings.ToJsonString());
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _settingsPath!, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
            throw;
        }
    }
}
