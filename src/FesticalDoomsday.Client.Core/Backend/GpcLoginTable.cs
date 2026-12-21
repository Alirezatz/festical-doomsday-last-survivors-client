using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Backend;

/// <summary>
/// The effective Direct Login settings: the compiled copies, with every
/// value Update Client read from the installed game client
/// (<c>gpc-login.json</c>) taking over.
/// </summary>
internal sealed record GpcLoginValues(
    string ApiBase,
    string AccountsBase,
    string EntryBase,
    string HmacSecret,
    string Family,
    string ApiVersion,
    string EntryVersion,
    string Evolution,
    string Scenario,
    string UnityVersion,
    string SdkVersion)
{
    public static GpcLoginValues Compiled { get; } = new(
        GpcLogin.CompiledGpcApiBase,
        GpcLogin.CompiledIggAccountsBase,
        GpcLogin.CompiledIggEntryBase,
        GpcLogin.CompiledGpcHmacSecret,
        GpcLogin.CompiledGpcFamily,
        GpcLogin.CompiledGpcApiVersion,
        GpcLogin.CompiledGpcEntryVersion,
        GpcLogin.CompiledGpcEvolution,
        GpcLogin.CompiledGpcScenario,
        GpcLogin.CompiledUnityVersion,
        GpcLogin.CompiledSdkVersion);
}

/// <summary>
/// Runtime view of the Direct Login (IGG GPC) settings, refreshed by the
/// Update Client flow from the installed game client. When no usable file
/// exists the compiled copies stay in charge, so the client keeps working
/// exactly as before; the file only takes over the values it carries.
/// </summary>
internal static class GpcLoginTable
{
    private const int CurrentSchemaVersion = 1;
    private const int MaxValueLength = 512;

    private static volatile GpcLoginValues _active = GpcLoginValues.Compiled;
    private static int _initialized;

    public static string DefaultDataPath => GpcLoginJsonWriter.DataPathFor(OpcodeTable.DefaultDataPath);

    public static GpcLoginValues Active => _active;

    /// <summary>
    /// Load the runtime settings written by Update Client. Called once from
    /// the opcode table's static initialisation, after the active client
    /// version is known. Any problem (missing file, version too old,
    /// malformed JSON, unusable value) leaves the compiled copies in charge
    /// and only traces a warning.
    /// </summary>
    internal static void InitializeRuntimeData()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
            return;

        Load(DefaultDataPath, Opcodes.CompiledClientVersion, warningCode =>
            Trace.TraceWarning($"Direct Login runtime data warning: {warningCode}."));
    }

    internal static bool Load(string path, string compiledClientVersion, Action<string>? warning = null)
    {
        try
        {
            if (!File.Exists(path))
            {
                warning?.Invoke("MissingRuntimeData");
                return false;
            }

            if (!Accepts(File.ReadAllText(path), compiledClientVersion, out var resolved, warning))
                return false;

            _active = resolved!;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warning?.Invoke("InvalidRuntimeData");
            return false;
        }
    }

    /// <summary>
    /// Resolve the values a <c>gpc-login.json</c> carries on top of the
    /// compiled copies. False — with a warning code — when the file is
    /// malformed or predates <paramref name="compiledClientVersion"/>.
    /// </summary>
    internal static bool Accepts(
        string content, string compiledClientVersion, out GpcLoginValues? resolved, Action<string>? warning = null)
    {
        resolved = null;
        try
        {
            using var reader = new StringReader(content ?? string.Empty);
            var header = reader.ReadLine();
            const string headerPrefix = "// client-version: ";
            if (header is null || !header.StartsWith(headerPrefix, StringComparison.Ordinal))
            {
                warning?.Invoke("InvalidRuntimeHeader");
                return false;
            }

            var headerVersion = header[headerPrefix.Length..].Trim();
            var document = JsonSerializer.Deserialize<GpcLoginDocument>(reader.ReadToEnd());
            if (document is null ||
                document.SchemaVersion != CurrentSchemaVersion ||
                !ClientVersionFormat.IsValid(document.ClientVersion) ||
                !string.Equals(headerVersion, document.ClientVersion, StringComparison.Ordinal))
            {
                warning?.Invoke("InvalidRuntimeData");
                return false;
            }

            // The file may be older than the active opcode table (the game
            // was updated since the last run), but it is still closer to the
            // client than the compiled copies — unless it predates them.
            if (OpcodeTable.IsOlder(document.ClientVersion, compiledClientVersion))
            {
                warning?.Invoke("RuntimeDataOlderThanCompiled");
                return false;
            }

            resolved = Resolve(document, GpcLoginValues.Compiled, warning);
            return resolved is not null;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or
                                          InvalidOperationException or ArgumentException or
                                          System.Text.DecoderFallbackException)
        {
            warning?.Invoke("InvalidRuntimeData");
            return false;
        }
    }

    /// <summary>
    /// Overlay a document on the compiled copies. A value that is missing or
    /// does not look usable keeps its compiled copy; the family, API base
    /// and secret key are kept together, because a secret key of another
    /// family would only produce rejected signatures.
    /// </summary>
    private static GpcLoginValues Resolve(GpcLoginDocument document, GpcLoginValues compiled, Action<string>? warning)
    {
        var prefixes = document.ApiPrefixes?
            .Where(prefix => IsHttpUrl(prefix))
            .Select(prefix => prefix.TrimEnd('/'))
            .ToList();

        // Prefer the compiled base while the client still lists it; it is
        // the endpoint this client was verified against.
        var apiBase = prefixes is { Count: > 0 } && !prefixes.Contains(compiled.ApiBase, StringComparer.Ordinal)
            ? prefixes[0]
            : compiled.ApiBase;

        var familyUsable = IsHeaderSafe(document.Family) && IsHeaderSafe(document.HmacSecret);
        if (document.Family is not null && document.HmacSecret is not null && !familyUsable)
            warning?.Invoke("InvalidFamilyData");

        var webDomain = IsHostName(document.WebDomain) ? document.WebDomain : null;
        var domainChanged = webDomain is not null &&
                            !string.Equals(webDomain, HostOf(compiled.EntryBase), StringComparison.OrdinalIgnoreCase);

        return new GpcLoginValues(
            ApiBase: IsHttpUrl(apiBase) ? apiBase : compiled.ApiBase,
            AccountsBase: domainChanged ? $"https://accounts.{webDomain}" : compiled.AccountsBase,
            EntryBase: domainChanged ? $"https://account.{webDomain}" : compiled.EntryBase,
            HmacSecret: familyUsable ? document.HmacSecret! : compiled.HmacSecret,
            Family: familyUsable ? document.Family! : compiled.Family,
            ApiVersion: Pick(document.ApiVersion, compiled.ApiVersion),
            EntryVersion: Pick(document.EntryVersion, compiled.EntryVersion),
            Evolution: Pick(document.Evolution, compiled.Evolution),
            Scenario: Pick(document.Scenario, compiled.Scenario),
            UnityVersion: Pick(document.UnityVersion, compiled.UnityVersion),
            SdkVersion: Pick(document.SdkVersion, compiled.SdkVersion));
    }

    private static string Pick(string? value, string compiled)
    {
        return IsHeaderSafe(value) ? value! : compiled;
    }

    // Every value ends up in a request header or a signed canonical string:
    // printable ASCII only, no line breaks.
    private static bool IsHeaderSafe(string? value) =>
        !string.IsNullOrEmpty(value) &&
        value.Length <= MaxValueLength &&
        value.All(c => c >= 0x21 && c <= 0x7E);

    private static bool IsHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsHostName(string? value) =>
        !string.IsNullOrEmpty(value) &&
        value.Length <= 253 &&
        value.Split('.').All(label => label.Length is > 0 and <= 63 && label.All(IsHostLabelChar));

    private static bool IsHostLabelChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '-';

    private static string HostOf(string url) => new Uri(url).Host;

    private sealed record GpcLoginDocument(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("clientVersion")] string ClientVersion,
        [property: JsonPropertyName("sdkVersion")] string? SdkVersion,
        [property: JsonPropertyName("unityVersion")] string? UnityVersion,
        [property: JsonPropertyName("family")] string? Family,
        [property: JsonPropertyName("webDomain")] string? WebDomain,
        [property: JsonPropertyName("apiPrefixes")] List<string>? ApiPrefixes,
        [property: JsonPropertyName("windowsApiSecretKey")] string? HmacSecret,
        [property: JsonPropertyName("evolution")] string? Evolution,
        [property: JsonPropertyName("apiVersion")] string? ApiVersion,
        [property: JsonPropertyName("entryVersion")] string? EntryVersion,
        [property: JsonPropertyName("scenario")] string? Scenario);
}
