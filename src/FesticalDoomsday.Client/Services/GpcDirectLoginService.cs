using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Services;

public sealed record GpcLoginResult(string CapturePath, long AccountId);

public sealed class GpcDirectLoginService
{
    private const string ApiBase = "https://apis-dsa.9458.com";
    private const string Secret = "xCKiHZhATFsS4ynqXopFTcMM5zJpnGxhSeeDUN4l";

    private readonly HttpClient _http = new();

    public static string GenerateUdid() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string GenerateUiid() => Guid.NewGuid().ToString("D");

    public async Task<GpcLoginResult> ExchangeAndSaveAsync(string jwt, string existingCapturePath,
        string udid, string uiid, string gameId = Protocol.DefaultGameId,
        CancellationToken cancellationToken = default, string email = "")
    {
        var bindingUrl = ApiBase + "/ums/member/binding/platform?" +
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

        var accessUrl = ApiBase + "/ums/member/access_token/platform";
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
        if (string.IsNullOrWhiteSpace(loginRequest["login_server"]?.GetValue<string>()) &&
            existingCapturePath == string.Empty)
        {
            loginRequest.Remove("login_server");
        }
        accountJson["ls_request"] = loginRequest;
        accountJson["web_session"] = accessToken;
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
        request.Headers.TryAddWithoutValidation("x-gpc-evo", "1;gpc=s2");
        request.Headers.TryAddWithoutValidation("x-gpc-trace-id", traceId);
        request.Headers.TryAddWithoutValidation("x-gpc-family", "bmbkf3");
        request.Headers.TryAddWithoutValidation("x-gpc-ver", "3.4");
        request.Headers.TryAddWithoutValidation("x-gpc-timestamp", timestamp);
        request.Headers.TryAddWithoutValidation("x-gpc-config-ver", "");
        request.Headers.TryAddWithoutValidation("x-gpc-sign-v2", "");
        request.Headers.TryAddWithoutValidation("User-Agent",
            $"Unity/2022.3.62f2 (Windows NT 10.0.26200; Windows) GPC/1.0 (Game/{gameId}_1.63.0+0; SDK/gpcsdk-unity_0.21.0-su.23-beta.1.0+286)");
        request.Headers.TryAddWithoutValidation("Charset", "UTF-8");

        var uri = new Uri(url);
        var requestLine = method.Method.ToUpperInvariant() + " " + uri.AbsolutePath;
        if (!string.IsNullOrEmpty(uri.Query))
            requestLine += uri.Query;

        var canonical = new List<string>
        {
            $"date: {date}",
            $"x-gpc-udid: {udid}",
            $"x-gpc-uiid: {uiid}",
            $"x-gpc-game-id: {gameId}",
            $"x-gpc-nonce: {nonce}",
            "x-gpc-evo: 1;gpc=s2"
        };

        var signedHeaders = "date ";
        if (!string.IsNullOrEmpty(body))
        {
            var digestBytes = SHA256.HashData(Encoding.UTF8.GetBytes(body));
            var digest = "SHA-256=" + Convert.ToBase64String(digestBytes);
            request.Headers.TryAddWithoutValidation("Digest", digest);
            canonical.Insert(1, $"digest: {digest}");
            signedHeaders += "digest ";
        }

        canonical.Add(requestLine);
        signedHeaders += "x-gpc-udid x-gpc-uiid x-gpc-game-id x-gpc-nonce x-gpc-evo request-line";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(Secret));
        var signature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(string.Join('\n', canonical))));
        request.Headers.TryAddWithoutValidation("Authorization",
            $"hmac username=\"{gameId}\", algorithm=\"hmac-sha256\", headers=\"{signedHeaders}\", signature=\"{signature}\"");
        request.Headers.TryAddWithoutValidation("x-gpc-sign", signature);

        return request;
    }

    private static string BuildForm(IEnumerable<KeyValuePair<string, string>> values) =>
        string.Join("&", values.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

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
