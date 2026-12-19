using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Backend;

public static class GpcLogin
{
    public const string DefaultGameId = Protocol.DefaultGameId;

    private static readonly Regex SupportedGameVersion = new(
        @"\A\d+\.\d+\.\d+(?:[abfp]\d+)?\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string GameVersion =>
        SupportedGameVersion.IsMatch(OpcodeTable.ActiveClientVersion)
            ? OpcodeTable.ActiveClientVersion
            : "unknown";
    // Compiled copies of the GPC settings, from game client 1.64.0 (GPC SDK
    // 0.21.0-su.23-beta.1.0+286). Update Client refreshes the ones the
    // installed client carries (GpcLoginTable); the rest are not in the
    // game files at all and stay as compiled.
    public const string CompiledGpcApiBase = "https://apis-dsa.9458.com";
    public const string CompiledIggAccountsBase = "https://accounts.igg.com";
    public const string CompiledIggEntryBase = "https://account.igg.com";
    public const string CompiledGpcHmacSecret = "xCKiHZhATFsS4ynqXopFTcMM5zJpnGxhSeeDUN4l";
    public const string CompiledGpcFamily = "bmbkf3";
    public const string CompiledGpcApiVersion = "3.4";
    public const string CompiledGpcEntryVersion = "3.0";
    public const string CompiledGpcEvolution = "1;gpc=s2";
    public const string CompiledGpcScenario = "sign_in";
    public const string CompiledUnityVersion = "2022.3.62f2";
    public const string CompiledSdkVersion = "0.21.0-su.23-beta.1.0+286";

    // Not present in the game files: the entry-page signing secret (it is
    // served to the web view), the web view's SDK build, the audit flag and
    // the JS bridge identifier.
    public const string GpcEntrySecret = "fe73ea9c27fcc594a152bd49e826e6a4";
    public const string GpcEntrySdkVersion = "0.21.0-su.1806-beta.3.0+219";
    public const string GpcForAuditing = "0";
    public const string GpcJsBridge = "gpc_jsbridge_common/3.0.0_3";

    public static string GpcApiBase => GpcLoginTable.Active.ApiBase;
    public static string GpcBindingEndpoint => GpcApiBase + "/ums/member/binding/platform";
    public static string GpcAccessTokenEndpoint => GpcApiBase + "/ums/member/access_token/platform";
    public static string IggAccountsBase => GpcLoginTable.Active.AccountsBase;
    public static string IggEntryBase => GpcLoginTable.Active.EntryBase;
    public static string GpcHmacSecret => GpcLoginTable.Active.HmacSecret;
    public static string GpcFamily => GpcLoginTable.Active.Family;
    public static string GpcApiVersion => GpcLoginTable.Active.ApiVersion;
    public static string GpcEntryVersion => GpcLoginTable.Active.EntryVersion;
    public static string GpcEvolution => GpcLoginTable.Active.Evolution;
    public static string GpcScenario => GpcLoginTable.Active.Scenario;
    public static string UnityVersion => GpcLoginTable.Active.UnityVersion;
    public static string SdkVersion => GpcLoginTable.Active.SdkVersion;

    public static string BuildAuthorization(string gameId, string signedHeaders, string signature) =>
        $"hmac username=\"{gameId}\", algorithm=\"hmac-sha256\", headers=\"{signedHeaders}\", signature=\"{signature}\"";

    public static string BuildEntryCanonical(string nonce, string udid, string uiid,
        string gameId = DefaultGameId) =>
        $"for_audting={GpcForAuditing}" +
        "&resource=embed/entry" +
        $"&scenario={GpcScenario}" +
        $"&x-gpc-game-id={gameId}" +
        $"&x-gpc-nonce={nonce}" +
        $"&x-gpc-udid={udid}" +
        $"&x-gpc-uiid={uiid}";

    public static string ComputeEntrySign(string nonce, string udid, string uiid,
        string gameId = DefaultGameId)
    {
        var canonical = BuildEntryCanonical(nonce, udid, uiid, gameId);
        return Convert.ToHexString(
            MD5.HashData(Encoding.UTF8.GetBytes(canonical + GpcEntrySecret))).ToLowerInvariant();
    }

    public static string BuildApiUserAgent(string gameId = DefaultGameId,
        string? version = null)
    {
        version = RequireGameVersion(version);
        return $"Unity/{UnityVersion} (Windows NT 10.0.26200; Windows) GPC/1.0 (Game/{gameId}_{version}+0; SDK/gpcsdk-unity_{SdkVersion})";
    }

    public static string BuildEntryUserAgent(string gameId = DefaultGameId,
        string? version = null)
    {
        version = RequireGameVersion(version);
        return $"{gameId}/{version} (Windows NT 10.0.26200; Unity {UnityVersion}) GPCSDK/{GpcEntrySdkVersion} Windows";
    }

    private static string RequireGameVersion(string? version)
    {
        version ??= OpcodeTable.ActiveClientVersion;
        if (!SupportedGameVersion.IsMatch(version))
        {
            throw new InvalidOperationException(
                "The active game version is unknown. Run Update Client with the installed game, then restart the app before using Direct Login.");
        }

        return version;
    }

    public static string GenerateEntryNonce() =>
        DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    public static string BuildEntryUrl(string udid, string uiid,
        string gameId = DefaultGameId)
    {
        var nonce = GenerateEntryNonce();
        return BuildEntryUrl(nonce, udid, uiid, gameId);
    }

    public static string BuildEntryUrl(string nonce, string udid, string uiid,
        string gameId = DefaultGameId)
    {
        var entrySign = ComputeEntrySign(nonce, udid, uiid, gameId);
        return $"{IggEntryBase}/embed/entry" +
            $"?scenario={GpcScenario}" +
            $"&for_audting={GpcForAuditing}" +
            $"&gpc_game_id={Uri.EscapeDataString(gameId)}" +
            $"&gpc_nonce={Uri.EscapeDataString(nonce)}" +
            $"&gpc_udid={Uri.EscapeDataString(udid)}" +
            $"&gpc_uiid={Uri.EscapeDataString(uiid)}" +
            $"&gpc_sign={Uri.EscapeDataString(entrySign)}" +
            $"&gpc_ver={GpcEntryVersion}";
    }
}
