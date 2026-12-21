using System.Diagnostics;
using System.Text.Json;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Backend;

/// <summary>
/// Runtime view of the game's wire structure (protobuf field numbers for the
/// connection/login messages, plus the MsgType name table for wire-resolved
/// opcodes), refreshed by the Update Client flow from the installed game
/// client. When no matching layout file exists the compiled defaults at the
/// call sites are used unchanged, so the client keeps working exactly as
/// before; the layout file only ever takes over numbers the call site asks
/// about, and only when its client version equals the active opcode version.
/// </summary>
public static class ProtocolLayout
{
    private const int CurrentSchemaVersion = 1;

    private static volatile IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> _messages =
        new Dictionary<string, IReadOnlyDictionary<string, int>>();
    private static volatile IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> _enums =
        new Dictionary<string, IReadOnlyDictionary<string, int>>();
    private static volatile Dictionary<string, int>? _opcodeByName;
    private static volatile Dictionary<int, string>? _nameByOpcode;

    // Compiled value <-> MsgType name for every opcode this client sends or
    // waits for (ProtocolBindings plus the startup burst). Built once from
    // the compiled tables; the runtime side comes from the loaded table.
    private static readonly Lazy<(Dictionary<ushort, string> NameByCompiled, Dictionary<string, ushort> CompiledByName)>
        BindingMaps = new(BuildBindingMaps);

    private static int _initialized;

    public static string DefaultDataPath => ProtocolLayoutJsonWriter.LayoutPathFor(OpcodeTable.DefaultDataPath);

    /// <summary>
    /// Load the runtime layout written by Update Client. Called once from
    /// the opcode table's static initialisation, after the opcode runtime
    /// data (and with it the active client version) is known. Any problem
    /// (missing file, version mismatch, malformed JSON) leaves the compiled
    /// defaults in charge and only traces a warning.
    /// </summary>
    internal static void InitializeRuntimeData()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
            return;

        var loaded = Load(DefaultDataPath, OpcodeTable.ActiveClientVersion);
        if (!loaded)
            return;

        ResetOpcodeCache();
    }

    internal static bool Load(string path, string expectedClientVersion)
    {
        try
        {
            if (!File.Exists(path))
                return false;

            var content = File.ReadAllText(path);
            using var reader = new StringReader(content);
            var header = reader.ReadLine();
            const string headerPrefix = "// client-version: ";
            if (header is null || !header.StartsWith(headerPrefix, StringComparison.Ordinal))
                return false;

            var headerVersion = header[headerPrefix.Length..].Trim();
            var json = reader.ReadToEnd();
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schemaVersion", out var schema) ||
                schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out var schemaVersion) || schemaVersion != CurrentSchemaVersion)
                return false;
            if (!root.TryGetProperty("clientVersion", out var versionElement) ||
                versionElement.ValueKind != JsonValueKind.String)
                return false;

            var version = versionElement.GetString();
            if (string.IsNullOrEmpty(version) ||
                !string.Equals(headerVersion, version, StringComparison.Ordinal) ||
                !string.Equals(version, expectedClientVersion, StringComparison.Ordinal))
            {
                Trace.TraceWarning(
                    $"Protocol layout data ignored: its client version does not match the active opcode version.");
                return false;
            }

            _messages = ReadTable(root, "messages");
            _enums = ReadTable(root, "enums");
            return true;
        }
        catch (Exception exception) when (exception is IOException or
                                          UnauthorizedAccessException or
                                          JsonException or NotSupportedException or
                                          InvalidOperationException or FormatException or OverflowException)
        {
            Trace.TraceWarning("Protocol layout data could not be loaded; compiled defaults will be used.");
            return false;
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> ReadTable(
        JsonElement root, string property)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal);
        // Message tables carry protobuf field numbers (1..536870911); enum
        // tables carry int32 values, where 0 and negatives are legitimate.
        var fieldNumbers = property == "messages";
        if (!root.TryGetProperty(property, out var table) || table.ValueKind != JsonValueKind.Object)
            return result;

        foreach (var entry in table.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object)
                continue;

            var fields = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var field in entry.Value.EnumerateObject())
            {
                if (field.Value.ValueKind == JsonValueKind.Number &&
                    field.Value.TryGetInt32(out var number) &&
                    (!fieldNumbers || (number > 0 && 536_870_911 >= number)))
                {
                    fields[field.Name] = number;
                }
            }

            result[entry.Name] = fields;
        }

        return result;
    }

    /// <summary>
    /// Field number for one message field from the runtime layout, or the
    /// compiled default when the layout does not carry the message/field.
    /// </summary>
    public static int Field(string message, string fieldName, int compiledDefault)
    {
        var messages = _messages;
        return messages.TryGetValue(message, out var fields) &&
               fields.TryGetValue(fieldName, out var number)
            ? number
            : compiledDefault;
    }

    /// <summary>
    /// Enum member value from the runtime layout, or the compiled default.
    /// </summary>
    public static int Enum(string qualifiedEnum, string member, int compiledDefault)
    {
        var enums = _enums;
        return enums.TryGetValue(qualifiedEnum, out var members) &&
               members.TryGetValue(member, out var value)
            ? value
            : compiledDefault;
    }

    /// <summary>
    /// Resolve a MsgType constant name to its current opcode value through
    /// the runtime opcode table, falling back to the compiled default when
    /// the name is unknown. Used for the connection opcodes so a renumbering
    /// in a game update is picked up without a rebuild.
    /// </summary>
    internal static ushort OpcodeValue(string msgTypeName, ushort compiledDefault)
    {
        var byName = _opcodeByName ?? BuildOpcodeCache();
        return byName.TryGetValue(msgTypeName, out var value) && value is >= 0 and <= ushort.MaxValue
            ? (ushort)value
            : compiledDefault;
    }

    /// <summary>
    /// Translate a compiled opcode constant to the value the installed
    /// client uses, by MsgType name. Opcodes this client does not bind pass
    /// through unchanged. This is the send-side half of renumber-proofing:
    /// <see cref="Protocol.Pack"/> applies it to every frame it builds.
    /// </summary>
    internal static ushort ResolveCompiledOpcode(ushort compiled)
    {
        var (nameByCompiled, _) = BindingMaps.Value;
        return nameByCompiled.TryGetValue(compiled, out var name)
            ? OpcodeValue(name, compiled)
            : compiled;
    }

    /// <summary>
    /// Translate a wire opcode from the installed client back to the compiled
    /// constant this codebase compares against, by MsgType name. Opcodes with
    /// no binding (new server messages this build does not know) pass through
    /// unchanged. This is the receive-side half: <see cref="Protocol.FrameReader"/>
    /// applies it to every frame it decodes, so all downstream compiled-constant
    /// comparisons keep working across a game renumbering.
    /// </summary>
    internal static ushort NormalizeIncomingOpcode(ushort wire)
    {
        _ = _opcodeByName ?? BuildOpcodeCache();
        var byOpcode = _nameByOpcode;
        if (byOpcode is null || !byOpcode.TryGetValue(wire, out var name))
            return wire;

        var (_, compiledByName) = BindingMaps.Value;
        return compiledByName.TryGetValue(name, out var compiled) ? compiled : wire;
    }

    private static (Dictionary<ushort, string> NameByCompiled, Dictionary<string, ushort> CompiledByName) BuildBindingMaps()
    {
        var nameByCompiled = new Dictionary<ushort, string>();
        var compiledByName = new Dictionary<string, ushort>(StringComparer.Ordinal);
        foreach (var binding in ProtocolBindings.All.Concat(ProtocolBindings.BurstBindings))
        {
            // First binding wins on a collision: All precedes BurstBindings.
            nameByCompiled.TryAdd(binding.CompiledValue, binding.MsgTypeName);
            compiledByName.TryAdd(binding.MsgTypeName, binding.CompiledValue);
        }

        return (nameByCompiled, compiledByName);
    }

    private static Dictionary<string, int> BuildOpcodeCache()
    {
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        var byOpcode = new Dictionary<int, string>();
        foreach (var pair in Opcodes.Names)
        {
            byName.TryAdd(pair.Value, pair.Key);
            byOpcode.TryAdd(pair.Key, pair.Value);
        }

        _opcodeByName = byName;
        _nameByOpcode = byOpcode;
        return byName;
    }

    private static void ResetOpcodeCache()
    {
        _opcodeByName = null;
        _nameByOpcode = null;
    }

    // ---- test hooks --------------------------------------------------------

    internal static void InstallForTests(ProtocolLayoutSnapshot layout)
    {
        _messages = layout.Messages;
        _enums = layout.Enums;
        ResetOpcodeCache();
        Volatile.Write(ref _initialized, 1);
    }

    internal static void ResetForTests()
    {
        _messages = new Dictionary<string, IReadOnlyDictionary<string, int>>();
        _enums = new Dictionary<string, IReadOnlyDictionary<string, int>>();
        ResetOpcodeCache();
        Volatile.Write(ref _initialized, 0);
    }
}
