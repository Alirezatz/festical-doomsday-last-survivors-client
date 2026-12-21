using System.IO;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;

namespace FesticalDoomsday.Client.Backend;

/// <summary>
/// CaptureExtractor.cs - read the game's own login out of a packet capture and
/// save its session data to an account JSON.
///
/// The capture has to contain the LoginServer request and the GameServer login
/// of the real game. Ported from capture_f3.py; the JSON contains live account
/// credentials, so it must be kept private.
/// </summary>
public static class CaptureExtractor
{
    private sealed record GsCandidate(JsonObject Data, ulong PlayerId, ulong Account, bool ClientToServer, int Order);
    private sealed record LsRequestCandidate(JsonObject Data, ulong? Account);
    private sealed record LsReplyCandidate(JsonObject Data, ulong? PlayerId);

    /// <summary>
    /// Extract the login fields from a capture file. Frames from every login
    /// attempt are collected first and ONE coherent attempt is selected: the
    /// GameServer login must have a LoginServer request for the same account,
    /// and a captured LoginServer reply must name the same player. Mixing
    /// fields across attempts would produce a file that routes to the wrong
    /// kingdom or fails the fresh login.
    /// </summary>
    public static JsonObject? ExtractLogin(string tshark, string pcapPath, Action<string>? log = null)
    {
        var streams = LiveCapture.ReadStreams(tshark, pcapPath);
        var gsCandidates = new List<GsCandidate>();
        var lsRequests = new List<LsRequestCandidate>();
        var lsReplies = new List<LsReplyCandidate>();
        var order = 0;

        foreach (var stream in streams.OrderBy(item => item.Key).Select(item => item.Value))
        {
            foreach (var side in new[] { "a", "b" })
            {
                var runs = side == "a" ? stream.RunsA : stream.RunsB;
                if (runs.Count == 0)
                    continue;
                var peer = side == "a" ? stream.B : stream.A;
                foreach (var blob in runs)
                {
                    foreach (var (opcode, body) in LiveCapture.DecodeStream(blob, log))
                    {
                        if (opcode == Protocol.LsLoginReq)
                        {
                            List<PbField> fields;
                            try
                            {
                                fields = Protocol.Parse(body);
                            }
                            catch (ProtocolError)
                            {
                                continue;
                            }

                            if (!Protocol.LooksLikeLsRequest(fields))
                                continue;
                            var loginFields = Protocol.LsLoginFieldsOf(fields);
                            var request = BuildLsRequest(loginFields);
                            // The LoginServer the client actually talked to.
                            request["login_server"] = $"{peer.Ip}:{peer.Port}";
                            lsRequests.Add(new LsRequestCandidate(request, loginFields.Account));
                        }
                        else if (opcode == Protocol.LsLoginReply)
                        {
                            List<PbField> fields;
                            try
                            {
                                fields = Protocol.Parse(body);
                            }
                            catch (ProtocolError)
                            {
                                continue;
                            }

                            if (!Protocol.LooksLikeLsReply(fields))
                                continue;
                            var reply = Protocol.ParseLsLoginReply(body);
                            lsReplies.Add(new LsReplyCandidate(BuildLsReply(reply), reply.PlayerId));
                        }
                        else if (opcode == Protocol.GsLogin)
                        {
                            List<PbField> fields;
                            try
                            {
                                fields = Protocol.Parse(body);
                            }
                            catch (ProtocolError)
                            {
                                continue;
                            }

                            if (!Protocol.LooksLikeGsLogin(fields))
                                continue;
                            // Strict UTF-8: a session with replacement
                            // characters in it is a corrupted/false frame.
                            // Field numbers follow MsgCL2GSLoginRequest in the
                            // runtime layout (compiled defaults shown).
                            const string gsLogin = "MsgCL2GSLoginRequest";
                            var session = Protocol.DecodeTextStrict(
                                Protocol.GetBytes(fields, Protocol.LayoutField(gsLogin, "LoginSession", 3)));
                            var playerId = Protocol.Get(fields, Protocol.LayoutField(gsLogin, "PlayerId", 1)) is { IsVarint: true } player ? player.Varint : 0;
                            var accountField = Protocol.Get(fields, Protocol.LayoutField(gsLogin, "Account", 2));
                            var account = accountField is { IsVarint: true } && accountField.Varint != 0
                                ? accountField.Varint
                                : playerId;
                            if (session is null || playerId == 0 || account == 0)
                                continue;
                            gsCandidates.Add(new GsCandidate(new JsonObject
                            {
                                ["game_server"] = $"{peer.Ip}:{peer.Port}",
                                ["f3"] = session,
                                ["account"] = JsonValue.Create(account),
                                ["player_id"] = JsonValue.Create(playerId),
                                ["device_id"] = ToJsonValue(Protocol.Get(fields, Protocol.LayoutField(gsLogin, "Udid", 9))),
                                ["version"] = VersionText(Protocol.Get(fields, Protocol.LayoutField(gsLogin, "ClientVersion", 10)))
                            }, playerId, account, ClientToServer: side == "a", order++));
                        }
                    }
                }
            }
        }

        // One coherent attempt: matching LS request is mandatory; a matching
        // LS reply, client→server direction, then capture order break ties.
        GsCandidate? best = null;
        LsRequestCandidate? bestRequest = null;
        LsReplyCandidate? bestReply = null;
        var bestScore = -1;
        foreach (var candidate in gsCandidates)
        {
            var request = lsRequests.FirstOrDefault(item => item.Account == candidate.Account);
            if (request is null)
                continue;
            var reply = lsReplies.FirstOrDefault(item => item.PlayerId == candidate.PlayerId);
            var score = (reply is not null ? 2 : 0) + (candidate.ClientToServer ? 1 : 0);
            if (score > bestScore)
            {
                best = candidate;
                bestRequest = request;
                bestReply = reply;
                bestScore = score;
            }
        }

        if (best is null)
            return null;
        var result = best.Data;
        if (bestReply is not null)
            result["ls_reply"] = bestReply.Data;
        if (bestRequest is not null)
        {
            result["ls_request"] = bestRequest.Data;
            result["web_session"] = bestRequest.Data["web_session"]?.DeepClone();
        }

        return result;
    }

    private static string VersionText(PbField? field)
    {
        var text = Protocol.DecodeText(field?.Data);
        return string.IsNullOrEmpty(text) ? string.Empty : text;
    }

    private static JsonNode? ToJsonValue(PbField? field)
    {
        if (field is null)
            return null;
        return field.Kind switch
        {
            PbKind.Varint => JsonValue.Create(field.Varint),
            PbKind.Bytes => JsonValue.Create(field.Text()),
            _ => JsonValue.Create(Convert.ToHexString(field.Data).ToLowerInvariant())
        };
    }

    /// <summary>
    /// Name the fields of MsgCL2LSLoginRequest (0x279D) as seen on the wire and
    /// keep only the ones the account JSON needs.
    /// </summary>
    private static JsonObject BuildLsRequest(LsLoginFields fields)
    {
        var allowed = new HashSet<string>
        {
            "account", "web_session", "udid", "game_id",
            "language", "area_id", "camp_id", "mac", "ai_robot", "be_managed_id"
        };
        var source = new Dictionary<string, JsonNode?>
        {
            ["account"] = fields.Account is null ? null : JsonValue.Create(fields.Account.Value),
            ["web_session"] = fields.WebSession is null ? null : JsonValue.Create(Protocol.DecodeText(fields.WebSession) ?? string.Empty),
            ["mac"] = fields.Mac is null ? null : JsonValue.Create(Protocol.DecodeText(fields.Mac) ?? string.Empty),
            ["language"] = fields.Language is null ? null : JsonValue.Create(fields.Language.Value),
            ["area_id"] = fields.AreaId is null ? null : JsonValue.Create(fields.AreaId.Value),
            ["game_id"] = fields.GameId is null ? null : JsonValue.Create(Protocol.DecodeText(fields.GameId) ?? string.Empty),
            ["camp_id"] = fields.CampId is null ? null : JsonValue.Create(fields.CampId.Value),
            ["udid"] = fields.Udid is null ? null : JsonValue.Create(Protocol.DecodeText(fields.Udid) ?? string.Empty),
            ["be_managed_id"] = fields.BeManagedId is null ? null : JsonValue.Create(fields.BeManagedId.Value),
            ["ai_robot"] = fields.AiRobot is null ? null : JsonValue.Create(fields.AiRobot.Value)
        };

        var result = new JsonObject();
        foreach (var (key, value) in source)
        {
            if (allowed.Contains(key))
                result[key] = value?.DeepClone();
        }

        return result;
    }

    private static JsonObject BuildLsReply(LsLoginReply reply) => new()
    {
        ["player_id"] = reply.PlayerId is null ? null : JsonValue.Create(reply.PlayerId.Value),
        ["net_ip"] = reply.NetIp,
        ["net_port"] = reply.NetPort is null ? null : JsonValue.Create(reply.NetPort.Value),
        ["login_session"] = reply.LoginSession,
        ["server_version"] = reply.ServerVersion,
        ["kingdom_id"] = reply.KingdomId is null ? null : JsonValue.Create(reply.KingdomId.Value),
        ["country"] = reply.Country,
        ["error_code"] = reply.ErrorCode is null ? null : JsonValue.Create(reply.ErrorCode.Value)
    };

    /// <summary>Write the account JSON without ever leaving a half-written file behind.</summary>
    public static string WriteJsonAtomic(string path, JsonObject data)
    {
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        SweepStaleTemporaryFiles(directory);
        var temporaryPath = Path.Combine(directory ?? string.Empty,
            $".capture_f3_{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            var streamOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporaryPath, streamOptions))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(data.ToJsonString(options) + "\n");
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
            throw;
        }

        return path;
    }

    /// <summary>Remove credential-bearing temp files orphaned by a killed extraction.</summary>
    private static void SweepStaleTemporaryFiles(string? directory)
    {
        if (string.IsNullOrEmpty(directory))
            return;
        try
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-10);
            foreach (var stale in Directory.EnumerateFiles(directory, ".capture_f3_*.tmp"))
            {
                if (File.GetLastWriteTimeUtc(stale) < cutoff)
                    File.Delete(stale);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    /// <summary>
    /// The full "build an account JSON from a capture" flow the client's
    /// "Build from capture" button runs.
    /// </summary>
    public static string ExtractToJson(string pcapPath, string jsonPath, Action<string>? log = null)
    {
        var tshark = LiveCapture.FindTshark();
        log?.Invoke("[capture] decoding the game's login frames...");
        var result = ExtractLogin(tshark, pcapPath, log);
        if (result is null)
        {
            throw new InvalidDataException(
                "no complete GameServer login was found. Make sure the game " +
                "reached the world before the capture ended, then retry.");
        }

        var outputPath = WriteJsonAtomic(jsonPath, result);
        log?.Invoke("[capture] login found; session values were not printed.");
        log?.Invoke($"[capture] account/player/device fields present: " +
                   $"{Truthy(result["account"])}/{Truthy(result["player_id"])}/{Truthy(result["device_id"])}");
        log?.Invoke($"[capture] LoginServer request captured: {Truthy(result["ls_request"])}");
        log?.Invoke($"[capture] saved: {outputPath}");
        log?.Invoke("Treat this JSON as a password; it contains live login credentials.");
        return outputPath;
    }

    private static bool Truthy(JsonNode? node)
    {
        if (node is null)
            return false;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var boolean))
                return boolean;
            if (value.TryGetValue<ulong>(out var number))
                return number != 0;
            if (value.TryGetValue<string>(out var text))
                return text.Length > 0;
        }

        return true;
    }
}
