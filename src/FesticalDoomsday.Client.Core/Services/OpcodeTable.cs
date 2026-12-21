using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Updates;

public sealed record OpcodeTableLoadResult(
    IReadOnlyDictionary<int, string> Names,
    string ClientVersion,
    bool LoadedRuntimeData,
    string? WarningCode);

public static class OpcodeTable
{
    private const int CurrentSchemaVersion = 1;
    private static string _activeClientVersion = Opcodes.CompiledClientVersion;

    public static string DefaultDataPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "opcodes.json");

    public static string ActiveClientVersion
    {
        get
        {
            _ = Opcodes.Names;
            return Volatile.Read(ref _activeClientVersion);
        }
    }

    public static OpcodeSnapshot CurrentSnapshot()
    {
        var names = new Dictionary<int, string>(Opcodes.Names);
        return new OpcodeSnapshot(ActiveClientVersion, names);
    }

    public static OpcodeTableLoadResult Load(
        string path,
        IReadOnlyDictionary<int, string> compiledDefaults,
        string compiledClientVersion,
        Action<string>? warning = null)
    {
        var fallback = new Dictionary<int, string>(compiledDefaults);
        if (!File.Exists(path))
            return Fallback(fallback, compiledClientVersion, "MissingRuntimeData", warning);

        try
        {
            var content = File.ReadAllText(path);
            using var reader = new StringReader(content);
            var header = reader.ReadLine();
            const string headerPrefix = "// client-version: ";
            if (header is null || !header.StartsWith(headerPrefix, StringComparison.Ordinal))
                return Fallback(fallback, compiledClientVersion, "InvalidRuntimeHeader", warning);

            var headerVersion = header[headerPrefix.Length..].Trim();
            var json = reader.ReadToEnd();
            var document = JsonSerializer.Deserialize<OpcodeDataDocument>(json);
            if (document is null ||
                document.SchemaVersion != CurrentSchemaVersion ||
                !ClientVersionFormat.IsValid(document.ClientVersion) ||
                !string.Equals(headerVersion, document.ClientVersion, StringComparison.Ordinal) ||
                document.Opcodes is null ||
                document.Opcodes.Count == 0 ||
                document.Opcodes.Any(pair =>
                    pair.Key is < 0 or > ushort.MaxValue || string.IsNullOrWhiteSpace(pair.Value)) ||
                document.Opcodes.Values.Distinct(StringComparer.Ordinal).Count() != document.Opcodes.Count)
            {
                return Fallback(fallback, compiledClientVersion, "InvalidRuntimeData", warning);
            }

            if (IsOlder(document.ClientVersion, compiledClientVersion))
            {
                return Fallback(fallback, compiledClientVersion, "RuntimeDataOlderThanCompiled", warning);
            }

            var versionMismatch = !string.Equals(
                document.ClientVersion, compiledClientVersion, StringComparison.Ordinal);
            if (versionMismatch)
                warning?.Invoke("RuntimeOpcodeVersionDiffersFromCompiledFallback");

            return new OpcodeTableLoadResult(
                new Dictionary<int, string>(document.Opcodes),
                document.ClientVersion,
                LoadedRuntimeData: true,
                versionMismatch ? "RuntimeOpcodeVersionDiffersFromCompiledFallback" : null);
        }
        catch (Exception exception) when (exception is IOException or
                                          UnauthorizedAccessException or
                                          JsonException or
                                          NotSupportedException)
        {
            return Fallback(fallback, compiledClientVersion, "InvalidRuntimeData", warning);
        }
    }

    internal static void InitializeRuntimeData(
        Dictionary<int, string> names,
        string compiledClientVersion)
    {
        var loaded = Load(
            DefaultDataPath,
            names,
            compiledClientVersion,
            warningCode => Trace.TraceWarning($"Opcode runtime data warning: {warningCode}."));

        names.Clear();
        foreach (var pair in loaded.Names)
            names.Add(pair.Key, pair.Value);
        Volatile.Write(ref _activeClientVersion, loaded.ClientVersion);
    }

    private static OpcodeTableLoadResult Fallback(
        IReadOnlyDictionary<int, string> defaults,
        string clientVersion,
        string warningCode,
        Action<string>? warning)
    {
        warning?.Invoke(warningCode);
        return new OpcodeTableLoadResult(defaults, clientVersion, false, warningCode);
    }

    internal static bool IsOlder(string candidate, string compiled)
    {
        if (string.Equals(candidate, compiled, StringComparison.Ordinal))
            return false;

        var candidateParses = Version.TryParse(candidate, out var candidateVersion);
        var compiledParses = Version.TryParse(compiled, out var compiledVersion);
        if (candidateParses && compiledParses)
            return candidateVersion! < compiledVersion!;

        // A fingerprint candidate ("fingerprint:<sha256>") has no ordering
        // against a real compiled version: it cannot be proven newer, so the
        // compiled snapshot wins. Against an unversioned compiled default
        // ("unknown", both unparseable) the runtime table is the only update
        // source there is, so it is accepted.
        return !candidateParses && compiledParses;
    }

    private sealed record OpcodeDataDocument(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("clientVersion")] string ClientVersion,
        [property: JsonPropertyName("opcodes")] Dictionary<int, string>? Opcodes);
}
