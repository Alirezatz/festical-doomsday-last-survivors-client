using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FesticalDoomsday.Client.Backend; // check Protocol namespace

namespace FesticalDoomsday.Client.Services;

public sealed record DirectLoginResult(string CapturePath, long AccountId);
public sealed record DirectLoginContext(string ExistingCapturePath, string Udid, string Uiid, string GameId, string Email, long AccountId);

public sealed class DirectLogin
{
    private readonly GpcLoginExchange _exchange = new();

    public static string GenerateUdid() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public static string GenerateUiid() => Guid.NewGuid().ToString("D");

    public static DirectLoginContext CreateContext(string existingCapturePath = "",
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

        return new DirectLoginContext(existingCapturePath, udid, uiid, gameId, email, accountId);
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

    public async Task<DirectLoginResult> ExchangeAndSaveAsync(string jwt, string existingCapturePath,
        string udid, string uiid, string gameId = GpcLogin.DefaultGameId,
        CancellationToken cancellationToken = default, string email = "",
        IReadOnlyList<Cookie>? cookieJar = null)
    {
        var exchange = await _exchange.ExchangeAsync(jwt, udid, uiid, gameId, cancellationToken);
        var accessToken = exchange.AccessToken;
        var accountId = exchange.AccountId;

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

        return new DirectLoginResult(capturePath, accountId);
    }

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

}
