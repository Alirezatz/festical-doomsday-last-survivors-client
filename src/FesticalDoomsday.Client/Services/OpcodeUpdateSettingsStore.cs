using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FesticalDoomsday.Client.Updates;

public sealed record OpcodeUpdateSettings(string GamePath);

public sealed class OpcodeUpdateSettingsStore
{
    private readonly string _settingsPath;

    public OpcodeUpdateSettingsStore(string? settingsPath = null)
    {
        _settingsPath = settingsPath ?? DefaultSettingsPath;
    }

    public static string DefaultSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "settings.json");

    public OpcodeUpdateSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath) ||
                JsonNode.Parse(File.ReadAllText(_settingsPath)) is not JsonObject settings)
            {
                return new OpcodeUpdateSettings(string.Empty);
            }

            return new OpcodeUpdateSettings(ReadString(settings, "opcode_game_path"));
        }
        catch (Exception exception) when (exception is IOException or
                                          UnauthorizedAccessException or
                                          JsonException)
        {
            return new OpcodeUpdateSettings(string.Empty);
        }
    }

    public OperationResult<OpcodeUpdateSettings> Save(OpcodeUpdateSettings value)
    {
        // settings.json is shared with AppLog: serialise the whole
        // read-modify-write under the same lock so neither store can revert
        // the other's key.
        lock (FesticalDoomsday.Client.Services.AppLog.SharedSettingsLock)
        {
            return SaveLocked(value);
        }
    }

    private OperationResult<OpcodeUpdateSettings> SaveLocked(OpcodeUpdateSettings value)
    {
        string? temporaryPath = null;
        try
        {
            JsonObject settings;
            if (!File.Exists(_settingsPath))
            {
                settings = new JsonObject();
            }
            else
            {
                JsonObject? parsed = null;
                try
                {
                    parsed = JsonNode.Parse(File.ReadAllText(_settingsPath)) as JsonObject;
                }
                catch (JsonException)
                {
                    // Corrupt settings must be repairable, not a permanent
                    // failure: set the file aside and start from a fresh one.
                }

                if (parsed is not null)
                {
                    settings = parsed;
                }
                else if (TryQuarantineCorrupt(_settingsPath))
                {
                    settings = new JsonObject();
                }
                else
                {
                    return OperationResult<OpcodeUpdateSettings>.Failure(
                        "InvalidSettings", "The local settings file is not a JSON object; update paths were not saved.");
                }
            }

            settings["opcode_game_path"] = value.GamePath;
            settings.Remove("opcode_dump_path");

            var directory = Path.GetDirectoryName(Path.GetFullPath(_settingsPath));
            if (string.IsNullOrEmpty(directory))
            {
                return OperationResult<OpcodeUpdateSettings>.Failure(
                    "SettingsWriteFailure", "The local settings location is invalid.");
            }

            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(directory, $".settings.{Guid.NewGuid():N}.tmp");
            WriteText(temporaryPath, settings.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true
            }));
            File.Move(temporaryPath, _settingsPath, overwrite: true);
            return OperationResult<OpcodeUpdateSettings>.Success(value);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<OpcodeUpdateSettings>.Failure(
                "SettingsWriteFailure", "Permission was denied while saving update preferences.");
        }
        catch (Exception exception) when (exception is IOException or
                                          JsonException or
                                          ArgumentException or
                                          NotSupportedException)
        {
            return OperationResult<OpcodeUpdateSettings>.Failure(
                "SettingsWriteFailure", "The update preferences could not be saved.");
        }
        finally
        {
            if (temporaryPath is not null && File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static string ReadString(JsonObject settings, string key) =>
        settings[key] is JsonValue value &&
        value.TryGetValue<string>(out var text) &&
        text is not null
            ? text
            : string.Empty;

    private static bool TryQuarantineCorrupt(string path)
    {
        try
        {
            var quarantinePath = path + ".corrupt-" +
                DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" +
                Guid.NewGuid().ToString("N")[..8];
            File.Move(path, quarantinePath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static void WriteText(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }
}
