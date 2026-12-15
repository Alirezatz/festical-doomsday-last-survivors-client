using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FesticalDoomsday.Client.Backend;

public sealed record GpcExchangeResult(string AccessToken, long AccountId);

public sealed class GpcLoginExchange
{
    private readonly HttpClient _http;

    public GpcLoginExchange(HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
    }

    public async Task<GpcExchangeResult> ExchangeAsync(string jwt, string udid, string uiid,
        string gameId = GpcLogin.DefaultGameId, CancellationToken cancellationToken = default)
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

        var body = BuildForm(new Dictionary<string, string>
        {
            ["type"] = "gpcaccount",
            ["platform_token"] = JsonSerializer.Serialize(new { token = jwt })
        });

        using var accessRequest = CreateRequest(HttpMethod.Post, GpcLogin.GpcAccessTokenEndpoint,
            udid, uiid, gameId, body);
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

        var accessToken = accessTokenElement.GetString() ??
                          throw new InvalidOperationException("GPC access_token is empty.");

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

        return new GpcExchangeResult(accessToken, accountId);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url, string udid, string uiid,
        string gameId, string body)
    {
        var nonce = RandomNumberGenerator.GetInt32(1, 2_000_000_000).ToString(CultureInfo.InvariantCulture);
        var traceId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var date = DateTimeOffset.FromUnixTimeSeconds(long.Parse(timestamp, CultureInfo.InvariantCulture))
            .UtcDateTime.ToString("R", CultureInfo.InvariantCulture);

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
        request.Headers.TryAddWithoutValidation("User-Agent", GpcLogin.BuildApiUserAgent(gameId));
        request.Headers.TryAddWithoutValidation("Charset", "UTF-8");

        var requestLine = BuildRequestLine(method, url);
        var digest = string.IsNullOrEmpty(body) ? null : BuildDigest(body);
        if (digest is not null)
            request.Headers.TryAddWithoutValidation("Digest", digest);

        var canonical = BuildApiCanonical(date, digest, udid, uiid, gameId, nonce, requestLine);
        var signedHeaders = BuildSignedHeaders(digest is not null);
        var signature = ComputeApiSignature(canonical);
        request.Headers.TryAddWithoutValidation("Authorization", GpcLogin.BuildAuthorization(gameId, signedHeaders, signature));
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

    private static long ReadJwtSubject(string jwt)
    {
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2)
                return 0;

            var raw = parts[1].Replace('-', '+').Replace('_', '/');
            raw = raw.PadRight(raw.Length + (4 - raw.Length % 4) % 4, '=');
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
