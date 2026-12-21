using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Updates;

/// <summary>
/// The Direct Login (IGG GPC) settings an installed game client carries.
/// Every member is optional: <c>null</c> means the value could not be read
/// from this client, and the app keeps its compiled copy for it.
/// </summary>
public sealed record GpcLoginSnapshot(
    string? SdkVersion,
    string? UnityVersion,
    string? Family,
    string? WebDomain,
    IReadOnlyList<string>? ApiPrefixes,
    string? WindowsApiSecretKey,
    string? Evolution,
    string? ApiVersion,
    string? EntryVersion,
    string? Scenario);

/// <summary><see cref="Snapshot"/> plus one line per source that was read
/// or skipped, shown in the update summary.</summary>
public sealed record GpcLoginExtraction(GpcLoginSnapshot Snapshot, IReadOnlyList<string> Notes);

public sealed record GpcCipherConstants(string Key, string Iv, string PublicKey);

/// <summary>
/// Reads the Direct Login settings from the installed game client, the way
/// the game itself obtains them:
/// <list type="bullet">
/// <item>the GPC SDK version is the <c>GPCSDKVersion</c> TextAsset of
/// <c>resources.assets</c>;</item>
/// <item>the family alias, API prefixes and the Windows API secret key live
/// in the encrypted <c>conf.toml</c> TextAsset (see
/// <see cref="GpcFamilyCipher"/>);</item>
/// <item>the protocol evolution, API/entry versions and login scenario are
/// string literals of <c>GameAssembly.dll</c>, told apart from look-alike
/// literals by the GPC method that uses them (<see cref="Il2CppLiteralIndex"/>).</item>
/// </list>
/// Each source is read on its own; one that is missing or unreadable only
/// leaves its values <c>null</c> and adds a note.
/// </summary>
public static class GpcLoginSource
{
    // Compiled copies of the values, 1.64.0 / GPC SDK 0.21.0-su.23-beta.1.0+286.
    internal const string CompiledEvolution = "1;gpc=s2";
    internal const string CompiledApiVersion = "3.4";
    internal const string CompiledEntryVersion = "3.0";
    internal const string CompiledScenario = "sign_in";

    // The GPC SDK family-profile cipher, from GPCConfigurationLoader..cctor
    // in code order: the RSA-wrapped AES key, the RSA-wrapped IV, the RSA
    // public key. Used when the binary's own copies cannot be located.
    internal const string CompiledFamilyCipherKey = "BYDMF9O4O5QRIZVu/nHyAi6Si1Buib19h5iZJKGo7yQdTDj+h6ewm+Gzl9AGPYkYH6LFoHh9kt5bUDhnqgVZmS+AhkWa+HbUj+RknO0vQGKRtXXm3Rbk3pWKnheZCHInVTNf5EF4AR9WP+0ec6/TbH6snSfoixEBpcxN+AKeko9UawozHIGeRj9I02EBrYOuk8AmxmLdyfkoUQU0XjdL+34CLkA6wrTdnfekB9df6ykKRCDtl1olEVKClo2w3QMH1VdbYFpOPjEWEAsnki1uAR2vH7AqNRaPZ+PriFhCh+EfoGKf7ls3ur8mAkJoIrQYpc6pZyhtSWF6i+DgCJGWrQ==";
    internal const string CompiledFamilyCipherIv = "coqn3OmiZeCjY6liUuQRcS579EO6POIqVHF5g45ZRdUSpROEZMoFtnFL/RE8HJujM98GuPeq6MXLYyew7eYHe9s+5gIqpKetdnGBRA7GfXDBjZbfz06GtPKEzpsC1QrDplAhfBt13u+RjKkaD//ORls09BkzXnQi/DGxRdGlawU2jLWI5NAfsXjTm6lbEMS9YezQ/2ejVeVCSEwtdeV1Sbcu8VkjRJ7ZrzzEnnTI7itwprNpocp8RryUQNeLnMLqXqds4SxxRn95ddtzUhczIVL2XjqvK8bJi8YyL20FM8WhuzwxrP8j/8as0crVl2WaCLiTXr4UY2al+nFdq9Zrbw==";
    internal const string CompiledFamilyPublicKey = "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAvy+yNAQqsGvvmx9QUqM8xmZ6dmzTln6ByDIE2NdPop+oAplXTPTqlauXNYVpzkFFmXv2VRyZzRwQ3q2Re42w34+leleBhNCSUsO/27aNtYAFRdaiy/w2VTS776F2xTPPq79tzPT6Dgp4kbLO2+DZ+W8lZWjUYyGf8YGkR3O9n7aXaSJ/DWqPeYzyoSvkhrrKQ0UdrvuvPuHLgTRQQnFV2SW7AF2m09rYAd1BRljoEC99TIJ5o97nSEiGTDFwEg3DvCxTJHr383r6OZiliIKpCAZgVpc56mj++9uwJ0CzBFoBGzW9W2WsqD1qBQSJLJcIHeE5FN0Geur7FYUmzzEGoQIDAQAB";

    private const string CipherLoaderType = "GPC.Core.Configuration.GPCConfigurationLoader";
    private const string CommonHeadsBuilderType = "GPCSignHeadersBuilder.ServiceDefaultCommonHeadsBuilder";
    private const string ApiVersionInterceptorType = "GPC.Modules.Account.Internal.Service.HTTPCryptoInterceptor";
    private const string EntryHeaderType = "GPC.Modules.Account.Internal.AccountLoginManagerHelper";

    private static readonly Regex VersionValue = new(
        @"\A\d+(?:\.\d+){1,3}(?:[A-Za-z0-9.+-]*)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NumericVersion = new(
        @"\A\d+(?:\.\d+){1,3}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EvolutionValue = new(
        @"\A\d+(?:;gpc=[a-z]\d*)+\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ScenarioValue = new(
        @"\A[a-z][a-z0-9_]*\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex UnityVersionToken = new(
        @"(?<![\d.])20\d\d\.\d+\.\d+[abfp]\d+(?![\d.])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Read every Direct Login setting the client can provide.
    /// <paramref name="dumpCsPath"/> is the Il2CppDumper output for
    /// <paramref name="client"/> (its folder also holds
    /// <c>script.json</c>), or null when no dump is available — the
    /// literal-derived values are then simply skipped.
    /// </summary>
    public static async Task<GpcLoginExtraction> ExtractAsync(
        GameClientArtifacts client,
        string? dumpCsPath,
        CancellationToken cancellationToken = default)
    {
        var notes = new List<string>();

        string? sdkVersion = null;
        string? family = null;
        string? webDomain = null;
        IReadOnlyList<string>? apiPrefixes = null;
        string? windowsApiSecretKey = null;
        IReadOnlyList<GpcCipherConstants>? cipher = null;

        var literals = await TryLoadLiteralsAsync(client, dumpCsPath, notes, cancellationToken);
        if (literals is not null)
        {
            cipher = FindCipherConstants(literals);
            if (cipher is null)
                notes.Add("GPC family cipher constants not located; using the bundled ones");
        }

        try
        {
            var resources = Path.Combine(client.DataDirectory, "resources.assets");
            if (!File.Exists(resources))
            {
                notes.Add("resources.assets not found; Direct Login settings not refreshed");
            }
            else
            {
                var assets = GameTextAssets.Read(resources, "GPCSDKVersion", "conf.toml");
                if (assets.TryGetValue("GPCSDKVersion", out var sdk) && VersionValue.IsMatch(sdk.Trim()))
                    sdkVersion = sdk.Trim();
                else
                    notes.Add("GPC SDK version asset not found");

                try
                {
                    if (assets.TryGetValue("conf.toml", out var conf))
                        (family, webDomain, apiPrefixes, windowsApiSecretKey) = ReadFamilyProfile(conf, cipher);
                }
                catch (Exception exception) when (exception is InvalidDataException or JsonException or
                                                  FormatException or CryptographicException or
                                                  ArgumentException or OverflowException)
                {
                    notes.Add("GPC family profile not decrypted (" + Shorten(exception.Message) + ")");
                }

                if (windowsApiSecretKey is null)
                    notes.Add("GPC family profile not read; family, API base and API secret key not refreshed");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                          InvalidDataException or ArgumentException or NotSupportedException or
                                          InvalidOperationException)
        {
            notes.Add("GPC text assets not read (" + Shorten(exception.Message) + ")");
        }

        var unityVersion = ReadUnityVersion(client.DataDirectory);
        if (unityVersion is null)
            notes.Add("Unity version not found");

        var hasLiterals = literals is not null;
        var snapshot = new GpcLoginSnapshot(
            SdkVersion: sdkVersion,
            UnityVersion: unityVersion,
            Family: family,
            WebDomain: webDomain,
            ApiPrefixes: apiPrefixes,
            WindowsApiSecretKey: windowsApiSecretKey,
            Evolution: hasLiterals ? Prefer(literals!, CommonHeadsBuilderType, "Build", EvolutionValue, CompiledEvolution) : null,
            ApiVersion: hasLiterals ? Prefer(literals!, ApiVersionInterceptorType, "QueryForSign", NumericVersion, CompiledApiVersion) : null,
            EntryVersion: hasLiterals ? Prefer(literals!, EntryHeaderType, "CreateHeader", NumericVersion, CompiledEntryVersion) : null,
            Scenario: hasLiterals ? Prefer(literals!, EntryHeaderType, "ScenarioType", ScenarioValue, CompiledScenario) : null);
        return new GpcLoginExtraction(snapshot, notes);
    }

    private static async Task<Il2CppLiteralIndex?> TryLoadLiteralsAsync(
        GameClientArtifacts client,
        string? dumpCsPath,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dumpCsPath))
            {
                notes.Add("no dump; GPC protocol literals not refreshed");
                return null;
            }

            var literalPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dumpCsPath))!, "script.json");
            if (!File.Exists(literalPath))
            {
                notes.Add("script.json not found; GPC protocol literals not refreshed");
                return null;
            }

            return await Il2CppLiteralIndex.LoadAsync(dumpCsPath, literalPath, client.GameAssemblyPath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                          InvalidDataException or JsonException or ArgumentException or
                                          InvalidOperationException or FormatException or OverflowException)
        {
            notes.Add("GPC protocol literals not read (" + Shorten(exception.Message) + ")");
            return null;
        }
    }

    /// <summary>
    /// Every family-profile cipher the binary's own <c>.cctor</c> could be
    /// using. The loader carries a release and a pre-release pair, but its
    /// literal slots are not touched in use order, so which wrapped key goes
    /// with which IV and public key cannot be read off: every pairing is
    /// offered and the profile itself decides. Empty when the loader no
    /// longer uses such literals.
    /// </summary>
    internal static IReadOnlyList<GpcCipherConstants> FindCipherConstants(Il2CppLiteralIndex literals)
    {
        var ordered = literals.Uses(CipherLoaderType, ".cctor").Select(use => use.Value).ToList();
        var wrapped = ordered.Where(IsWrappedSecret).ToList();
        var publicKeys = ordered.Where(IsPublicKey).ToList();
        var candidates = new List<GpcCipherConstants>();
        for (var key = 0; key < wrapped.Count; key++)
        {
            for (var iv = 0; iv < wrapped.Count; iv++)
            {
                if (key == iv)
                    continue;

                foreach (var publicKey in publicKeys)
                    candidates.Add(new GpcCipherConstants(wrapped[key], wrapped[iv], publicKey));
            }
        }

        return candidates;
    }

    private static bool IsWrappedSecret(string value) =>
        value.Length >= 300 && value.EndsWith("=", StringComparison.Ordinal) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=');

    private static bool IsPublicKey(string value) =>
        value.StartsWith("MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8A", StringComparison.Ordinal);

    /// <summary>
    /// The literal values matching <paramref name="pattern"/> in the given
    /// method: the compiled one while the method still uses it, otherwise
    /// the only candidate, otherwise nothing.
    /// </summary>
    private static string? Prefer(
        Il2CppLiteralIndex literals, string type, string method, Regex pattern, string compiled)
    {
        var candidates = literals.Values(type, method)
            .Where(value => pattern.IsMatch(value))
            .ToList();
        if (candidates.Contains(compiled))
            return compiled;
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static (string? Family, string? WebDomain, IReadOnlyList<string>? Prefixes, string? SecretKey)
        ReadFamilyProfile(string conf, IReadOnlyList<GpcCipherConstants>? cipher)
    {
        // The binary's own cipher first; the bundled one is the last resort.
        var candidates = cipher is { Count: > 0 }
            ? cipher
            : new[] { new GpcCipherConstants(CompiledFamilyCipherKey, CompiledFamilyCipherIv, CompiledFamilyPublicKey) };
        JsonDocument? document = null;
        Exception? failure = null;
        foreach (var constants in candidates)
        {
            try
            {
                var json = GpcFamilyCipher.Reveal(conf, constants);
                var parsed = JsonDocument.Parse(json);
                if (parsed.RootElement.ValueKind == JsonValueKind.Object &&
                    (parsed.RootElement.TryGetProperty("family", out _) ||
                     parsed.RootElement.TryGetProperty("system", out _)))
                {
                    document = parsed;
                    break;
                }

                parsed.Dispose();
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or
                                              FormatException or CryptographicException or
                                              ArgumentException or OverflowException)
            {
                failure = exception;
            }
        }

        if (document is null)
            throw failure ?? new InvalidDataException("No cipher of this client opens the family profile.");

        using var opened = document;
        var root = document.RootElement;

        var prefixes = new List<string>();
        if (root.TryGetProperty("system", out var system) &&
            system.TryGetProperty("apis", out var apis) &&
            apis.TryGetProperty("prefixes", out var prefixElements) &&
            prefixElements.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in prefixElements.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.String &&
                    Uri.TryCreate(element.GetString(), UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                    !prefixes.Contains(element.GetString()!, StringComparer.Ordinal))
                {
                    prefixes.Add(element.GetString()!);
                }
            }
        }

        string? secretKey = null;
        if (root.TryGetProperty("system", out system) &&
            system.TryGetProperty("apis", out apis) &&
            apis.TryGetProperty("secret_key", out var secretKeys) &&
            secretKeys.TryGetProperty("windows", out var windows) &&
            windows.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(windows.GetString()))
        {
            secretKey = windows.GetString();
        }

        string? family = null;
        string? webDomain = null;
        if (root.TryGetProperty("family", out var familyElement))
        {
            if (familyElement.TryGetProperty("id_alias", out var alias) && alias.ValueKind == JsonValueKind.String)
                family = Clean(alias.GetString());
            if (familyElement.TryGetProperty("domain", out var domain) &&
                domain.TryGetProperty("web", out var web) && web.ValueKind == JsonValueKind.String)
                webDomain = Clean(web.GetString());
        }

        return (family, webDomain, prefixes.Count > 0 ? prefixes : null, secretKey);
    }

    private static string? Clean(string? value)
    {
        value = value?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string? ReadUnityVersion(string dataDirectory)
    {
        try
        {
            var path = Path.Combine(dataDirectory, "globalgamemanagers");
            if (!File.Exists(path))
                return null;

            // The engine version is plain ASCII near the start of the file,
            // once per build.
            using var stream = File.OpenRead(path);
            var buffer = new byte[Math.Min(stream.Length, 64 * 1024)];
            stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            var text = Encoding.ASCII.GetString(buffer);
            var versions = UnityVersionToken.Matches(text)
                .Select(match => match.Value)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return versions.Count == 1 ? versions[0] : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                          ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string Shorten(string message)
    {
        var detail = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return detail.Length > 120 ? detail[..120] + "…" : detail;
    }
}

/// <summary>
/// Opens the GPC SDK family profile the way
/// <c>GPCConfigurationLoader.CreateFromCypher</c> does: the XML
/// <c>&lt;data&gt;</c> element is base64; the AES key and IV are PKCS#1
/// blocks wrapped with the RSA public key, and the body decrypts to
/// <c>[version: int32 BE = 1][signature length: int32 BE][signature][JSON]</c>.
/// The signature covers the JSON; it is skipped over, not verified.
/// </summary>
public static class GpcFamilyCipher
{
    private const int FamilyProfileVersion = 1;
    private static readonly Regex DataElement = new(
        @"<data>(?<data>.*?)</data>", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    public static string Reveal(string profileText, GpcCipherConstants constants)
    {
        var match = DataElement.Match(profileText);
        if (!match.Success)
            throw new InvalidDataException("The family profile has no <data> element.");

        var key = Unwrap(constants.Key, constants.PublicKey);
        var iv = Unwrap(constants.Iv, constants.PublicKey);
        if (key.Length is not (16 or 24 or 32))
            throw new InvalidDataException("The family profile AES key has an unexpected length.");
        if (iv.Length != 16)
            throw new InvalidDataException("The family profile AES IV has an unexpected length.");

        var body = Convert.FromBase64String(match.Groups["data"].Value.Trim());
        if (body.Length == 0 || body.Length % 16 != 0)
            throw new InvalidDataException("The family profile data has an unexpected length.");

        byte[] plain;
        using (var aes = Aes.Create())
        using (var decryptor = aes.CreateDecryptor(key, iv))
        {
            plain = decryptor.TransformFinalBlock(body, 0, body.Length);
        }

        if (plain.Length < 8 || BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0, 4)) != FamilyProfileVersion)
            throw new InvalidDataException("The family profile header is not supported.");

        var signatureLength = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(4, 4));
        if (signatureLength < 0 || 8 + signatureLength >= plain.Length)
            throw new InvalidDataException("The family profile signature length is invalid.");

        return new UTF8Encoding(false, true).GetString(plain, 8 + signatureLength, plain.Length - 8 - signatureLength);
    }

    /// <summary>Raw RSA with the public key (a public-key "decrypt"), then
    /// PKCS#1 block types 1 and 2 unpadding.</summary>
    private static byte[] Unwrap(string wrapped, string publicKey)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        var parameters = rsa.ExportParameters(false);
        var modulus = new BigInteger(parameters.Modulus, isBigEndian: true, isUnsigned: true);
        var exponent = new BigInteger(parameters.Exponent, isBigEndian: true, isUnsigned: true);
        var cipher = new BigInteger(Convert.FromBase64String(wrapped), isBigEndian: true, isUnsigned: true);
        if (cipher >= modulus)
            throw new InvalidDataException("A wrapped family profile key is out of range.");

        var block = BigInteger.ModPow(cipher, exponent, modulus)
            .ToByteArray(isBigEndian: true, isUnsigned: true);
        // The leading 0x00 of the block may have been dropped.
        var start = block.Length > 0 && block[0] == 0 ? 1 : 0;
        if (block.Length - start < 3 || block[start] is not (1 or 2))
            throw new CryptographicException("A wrapped family profile key is not PKCS#1 padded.");

        var separator = Array.IndexOf(block, (byte)0, start + 2);
        if (separator < 0)
            throw new CryptographicException("A wrapped family profile key is not PKCS#1 padded.");

        return block[(separator + 1)..];
    }
}
