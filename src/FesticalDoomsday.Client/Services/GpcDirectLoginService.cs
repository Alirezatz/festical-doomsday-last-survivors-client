using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FesticalDoomsday.Client.Backend; // check Protocol namespace

namespace FesticalDoomsday.Client.Services;

public sealed record GpcLoginResult(string CapturePath, long AccountId);
public sealed record GpcDirectLoginContext(string ExistingCapturePath, string Udid, string Uiid, string GameId, string Email, long AccountId);

public sealed class GpcDirectLoginService
{

    private readonly HttpClient _http = new();

    public static string GenerateUdid() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public static string GenerateUiid() => Guid.NewGuid().ToString("D");

    public static GpcDirectLoginContext CreateContext(string existingCapturePath = "",
        string gameId = GpcLogin.DefaultGameId)
    {
        var udid = GenerateUdid();
        var uiid = GenerateUiid();
        var email = string.Empty;
        var accountId = 0L;

        if (!string.IsNullOrWhiteSpace(existingCapturePath) && File.Exists(existingCapturePath))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(existingCapturePath));
                var root = document.RootElement;
                if (root.TryGetProperty("ls_request", out var request))
                {
                    if (request.TryGetProperty("udid", out var udidElement) && udidElement.ValueKind == JsonValueKind.String)
                        udid = udidElement.GetString() ?? udid;
                    if (request.TryGetProperty("uiid", out var uiidElement) && uiidElement.ValueKind == JsonValueKind.String)
                        uiid = uiidElement.GetString() ?? uiid;
                    if (request.TryGetProperty("game_id", out var gameIdElement) && gameIdElement.ValueKind == JsonValueKind.String)
                        gameId = gameIdElement.GetString() ?? gameId;
                    else if (gameIdElement.ValueKind == JsonValueKind.Number)
                        gameId = gameIdElement.GetInt64().ToString(CultureInfo.InvariantCulture);
                    if (request.TryGetProperty("account", out var accountElement))
                    {
                        if (accountElement.ValueKind == JsonValueKind.Number)
                            accountId = accountElement.GetInt64();
                        else if (accountElement.ValueKind == JsonValueKind.String)
                            long.TryParse(accountElement.GetString(), out accountId);
                    }
                }
                if (root.TryGetProperty("igg_email", out var emailElement) && emailElement.ValueKind == JsonValueKind.String)
                    email = emailElement.GetString() ?? string.Empty;
            }
            catch
            {
                // Malformed or partially restored account files keep generated identity defaults.
            }
        }

        return new GpcDirectLoginContext(existingCapturePath, udid, uiid, gameId, email, accountId);
    }

    public static string BuildEntryUrl(string udid, string uiid, string gameId = GpcLogin.DefaultGameId) =>
        GpcLogin.BuildEntryUrl(udid, uiid, gameId);

    public static IReadOnlyList<Cookie> ReadCookieJar(string capturePath)
    {
        if (string.IsNullOrWhiteSpace(capturePath) || !File.Exists(capturePath))
            return Array.Empty<Cookie>();

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(capturePath));
            if (!document.RootElement.TryGetProperty("igg_cookie_jar", out var jar) ||
                jar.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<Cookie>();
            }

            var cookies = new List<Cookie>();
            foreach (var item in jar.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var nameElement) ||
                    nameElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = nameElement.GetString();
                if (string.IsNullOrEmpty(name) ||
                    !item.TryGetProperty("value", out var valueElement) ||
                    valueElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var cookie = new Cookie(name, valueElement.GetString() ?? string.Empty);
                if (item.TryGetProperty("domain", out var domainElement) && domainElement.ValueKind == JsonValueKind.String)
                    cookie.Domain = domainElement.GetString() ?? string.Empty;
                if (item.TryGetProperty("path", out var pathElement) && pathElement.ValueKind == JsonValueKind.String)
                    cookie.Path = pathElement.GetString() ?? "/";
                if (item.TryGetProperty("expires", out var expiresElement) && expiresElement.ValueKind == JsonValueKind.String &&
                    DateTime.TryParse(expiresElement.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var expires))
                {
                    cookie.Expires = expires;
                }
                if (item.TryGetProperty("httpOnly", out var httpOnlyElement) && httpOnlyElement.ValueKind == JsonValueKind.True)
                    cookie.HttpOnly = true;
                if (item.TryGetProperty("secure", out var secureElement) && secureElement.ValueKind == JsonValueKind.True)
                    cookie.Secure = true;

                cookies.Add(cookie);
            }

            return cookies;
        }
        catch
        {
            return Array.Empty<Cookie>();
        }
    }

    public async Task<GpcLoginResult> ExchangeAndSaveAsync(string jwt, string existingCapturePath,
        string udid, string uiid, string gameId = GpcLogin.DefaultGameId,
        CancellationToken cancellationToken = default, string email = "",
        IReadOnlyList<Cookie>? cookieJar = null)
    {
        var bindingUrl = GpcLogin.GpcBindingEndpoint + "?" +
                         BuildForm(new Dictionary<string, string>
                         {
                             ["type"] = "gpcaccount",
                             ["platform_token"] = JsonSerializer.Serialize(new { token = jwt })
                         });

        using (var bindingRequest = CreateRequest(HttpMethod.Get, bindingUrl, udid, uiid, gameId, ""))
        {
            using var bindingResponse = await _http.SendAsync(bindingRequest, cancellationToken);
            var bindingBody = await bindingResponse.Content.ReadAsStringAsync(cancellationToken);
            if (!bindingResponse.IsSuccessStatusCode)
                throw new InvalidOperationException($"GPC binding failed: HTTP {(int)bindingResponse.StatusCode}: {bindingBody}");
        }

        var accessUrl = GpcLogin.GpcAccessTokenEndpoint;
        var platformToken = JsonSerializer.Serialize(new { token = jwt });
        var body = BuildForm(new Dictionary<string, string>
        {
            ["type"] = "gpcaccount",
            ["platform_token"] = platformToken
        });

        using var accessRequest = CreateRequest(HttpMethod.Post, accessUrl, udid, uiid, gameId, body);
        accessRequest.Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
        using var accessResponse = await _http.SendAsync(accessRequest, cancellationToken);
        var accessBody = await accessResponse.Content.ReadAsStringAsync(cancellationToken);
        if (!accessResponse.IsSuccessStatusCode)
            throw new InvalidOperationException($"GPC access exchange failed: HTTP {(int)accessResponse.StatusCode}: {accessBody}");

        using var responseDocument = JsonDocument.Parse(accessBody);
        var root = responseDocument.RootElement;
        if (!root.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("access_token", out var accessTokenElement) ||
            accessTokenElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("GPC access exchange did not return an access_token.");
        }

        var accessToken = accessTokenElement.GetString() ?? throw new InvalidOperationException("GPC access_token is empty.");
        var accountId = 0L;
        if (data.TryGetProperty("token_info", out var tokenInfo) &&
            tokenInfo.TryGetProperty("user_id", out var userIdElement))
        {
            if (userIdElement.ValueKind == JsonValueKind.Number)
                accountId = userIdElement.GetInt64();
            else if (userIdElement.ValueKind == JsonValueKind.String)
                long.TryParse(userIdElement.GetString(), out accountId);
        }
        if (accountId <= 0)
            accountId = ReadJwtSubject(jwt);
        if (accountId <= 0)
            throw new InvalidOperationException("GPC response did not contain a valid user_id.");

        string capturePath;
        if (!string.IsNullOrWhiteSpace(existingCapturePath))
        {
            capturePath = Path.GetFullPath(existingCapturePath);
        }
        else
        {
            var accountDirectory = AccountStore.DefaultAccountsDirectory;
            Directory.CreateDirectory(accountDirectory);
            capturePath = Path.GetFullPath(Path.Combine(accountDirectory, $"{accountId}.json"));
        }

        JsonObject accountJson;
        if (File.Exists(capturePath))
        {
            var original = File.ReadAllText(capturePath);
            var backup = capturePath + ".bak";
            File.Copy(capturePath, backup, overwrite: true);
            accountJson = JsonNode.Parse(original) as JsonObject
                          ?? throw new InvalidDataException("Account JSON root must be an object.");
        }
        else
        {
            accountJson = new JsonObject();
        }

        var loginRequest = accountJson["ls_request"] as JsonObject ?? new JsonObject();
        loginRequest["account"] = accountId;
        loginRequest["web_session"] = accessToken;
        loginRequest["udid"] = udid;
        loginRequest["uiid"] = uiid;
        loginRequest["game_id"] = gameId;
        accountJson["ls_request"] = loginRequest;
        accountJson["web_session"] = accessToken;
        if (cookieJar is not null)
        {
            var savedCookies = new JsonArray();
            foreach (var cookie in cookieJar)
            {
                if (cookie.Expired)
                    continue;

                savedCookies.Add(new JsonObject
                {
                    ["name"] = cookie.Name,
                    ["value"] = cookie.Value,
                    ["domain"] = cookie.Domain,
                    ["path"] = cookie.Path,
                    ["expires"] = cookie.Expires == DateTime.MinValue
                        ? null
                        : JsonValue.Create(cookie.Expires.ToUniversalTime()),
                    ["httpOnly"] = cookie.HttpOnly,
                    ["secure"] = cookie.Secure,
                    ["session"] = cookie.Expires == DateTime.MinValue
                });
            }
            accountJson["igg_cookie_jar"] = savedCookies;
        }
        if (!string.IsNullOrWhiteSpace(email))
            accountJson["igg_email"] = email.Trim();
        accountJson["device_id"] = accountJson["device_id"]?.GetValue<string>()
                                     ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

        var output = new JsonSerializerOptions { WriteIndented = true };
        Directory.CreateDirectory(Path.GetDirectoryName(capturePath)!);
        File.WriteAllText(capturePath,
            accountJson.ToJsonString(output) + Environment.NewLine,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return new GpcLoginResult(capturePath, accountId);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url, string udid, string uiid,
        string gameId, string body)
    {
        var nonce = RandomNumberGenerator.GetInt32(1, 2_000_000_000).ToString();
        var traceId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var date = DateTimeOffset.FromUnixTimeSeconds(long.Parse(timestamp)).UtcDateTime.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("date", date);
        request.Headers.TryAddWithoutValidation("x-gpc-udid", udid);
        request.Headers.TryAddWithoutValidation("x-gpc-uiid", uiid);
        request.Headers.TryAddWithoutValidation("x-gpc-game-id", gameId);
        request.Headers.TryAddWithoutValidation("x-gpc-nonce", nonce);
        request.Headers.TryAddWithoutValidation("x-gpc-evo", GpcLogin.GpcEvolution);
        request.Headers.TryAddWithoutValidation("x-gpc-trace-id", traceId);
        request.Headers.TryAddWithoutValidation("x-gpc-family", GpcLogin.GpcFamily);
        request.Headers.TryAddWithoutValidation("x-gpc-ver", GpcLogin.GpcApiVersion);
        request.Headers.TryAddWithoutValidation("x-gpc-timestamp", timestamp);
        request.Headers.TryAddWithoutValidation("x-gpc-config-ver", "");
        request.Headers.TryAddWithoutValidation("x-gpc-sign-v2", "");
        request.Headers.TryAddWithoutValidation("User-Agent",
            GpcLogin.BuildApiUserAgent(gameId));
        request.Headers.TryAddWithoutValidation("Charset", "UTF-8");

        var requestLine = BuildRequestLine(method, url);
        var digest = string.IsNullOrEmpty(body) ? null : BuildDigest(body);
        if (digest is not null)
            request.Headers.TryAddWithoutValidation("Digest", digest);

        var canonical = BuildApiCanonical(date, digest, udid, uiid, gameId, nonce, requestLine);
        var signedHeaders = BuildSignedHeaders(digest is not null);
        var signature = ComputeApiSignature(canonical);
        request.Headers.TryAddWithoutValidation("Authorization",
            GpcLogin.BuildAuthorization(gameId, signedHeaders, signature));
        request.Headers.TryAddWithoutValidation("x-gpc-sign", signature);
        
        return request;
    }

    private static string BuildRequestLine(HttpMethod method, string url)
    {
        var uri = new Uri(url);
        var requestLine = method.Method.ToUpperInvariant() + " " + uri.AbsolutePath;
        return string.IsNullOrEmpty(uri.Query) ? requestLine : requestLine + uri.Query;
    }

    private static string BuildDigest(string body)
    {
        var digestBytes = SHA256.HashData(Encoding.UTF8.GetBytes(body));
        return "SHA-256=" + Convert.ToBase64String(digestBytes);
    }

    private static IReadOnlyList<string> BuildApiCanonical(string date, string? digest,
        string udid, string uiid, string gameId, string nonce, string requestLine)
    {
        var canonical = new List<string> { $"date: {date}" };
        if (digest is not null)
            canonical.Add($"digest: {digest}");

        canonical.Add($"x-gpc-udid: {udid}");
        canonical.Add($"x-gpc-uiid: {uiid}");
        canonical.Add($"x-gpc-game-id: {gameId}");
        canonical.Add($"x-gpc-nonce: {nonce}");
        canonical.Add($"x-gpc-evo: {GpcLogin.GpcEvolution}");
        canonical.Add(requestLine);
        return canonical;
    }

    private static string BuildSignedHeaders(bool hasDigest)
    {
        var signedHeaders = hasDigest ? "date digest " : "date ";
        return signedHeaders + "x-gpc-udid x-gpc-uiid x-gpc-game-id x-gpc-nonce x-gpc-evo request-line";
    }

    private static string ComputeApiSignature(IReadOnlyList<string> canonical)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(GpcLogin.GpcHmacSecret));
        var signatureBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(string.Join('\n', canonical)));
        return Convert.ToBase64String(signatureBytes);
    }

    private static string BuildForm(IEnumerable<KeyValuePair<string, string>> values) =>
        string.Join("&", values.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

    public static bool TryExtractJwt(string url, out string jwt)
    {
        jwt = string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[0] == "token")
            {
                jwt = Uri.UnescapeDataString(pair[1]);
                return !string.IsNullOrEmpty(jwt);
            }
        }

        return false;
    }

    public static bool TryExtractEmail(string jwt, out string email)
    {
        email = string.Empty;
        var parts = jwt.Split('.');
        if (parts.Length < 2)
            return false;

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
            FindEmail(document.RootElement, out email);
            return !string.IsNullOrWhiteSpace(email);
        }
        catch
        {
            return false;
        }
    }

    private static void FindEmail(JsonElement element, out string email)
    {
        email = string.Empty;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String &&
                    (property.Name.Contains("email", StringComparison.OrdinalIgnoreCase) ||
                     property.Name.Contains("mail", StringComparison.OrdinalIgnoreCase)))
                {
                    var candidate = property.Value.GetString()?.Trim() ?? string.Empty;
                    if (candidate.Contains('@'))
                    {
                        email = candidate;
                        return;
                    }
                }

                FindEmail(property.Value, out email);
                if (!string.IsNullOrEmpty(email))
                    return;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                FindEmail(item, out email);
                if (!string.IsNullOrEmpty(email))
                    return;
            }
        }
    }

    private static long ReadJwtSubject(string jwt)
    {
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2)
                return 0;
            var raw = parts[1].Replace('-', '+').Replace('_', '/');
            raw += new string('=', (4 - raw.Length % 4) % 4);
            using var document = JsonDocument.Parse(Convert.FromBase64String(raw));
            var root = document.RootElement;
            if (root.TryGetProperty("sub", out var sub) && sub.ValueKind == JsonValueKind.Number)
                return sub.GetInt64();
            if (root.TryGetProperty("sub", out sub) && sub.ValueKind == JsonValueKind.String &&
                long.TryParse(sub.GetString(), out var accountId))
                return accountId;
            return 0;
        }
        catch
        {
            return 0;
        }
    }
}
