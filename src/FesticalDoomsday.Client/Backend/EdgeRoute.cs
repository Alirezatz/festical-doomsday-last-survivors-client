using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Net;
using System.Text.Json;
using System.Text;

namespace FesticalDoomsday.Client.Backend;

/// <summary>Mirrors the Python <c>RouteError(OSError)</c>: no candidate accepted a TCP connection.</summary>
public sealed class RouteError : IOException
{
    public RouteError(string message) : base(message)
    {
    }
}

/// <summary>One row of the game's <c>vn_server_edge</c> table.</summary>
public sealed class EdgeRow
{
    public long KingdomId { get; init; }
    public string InternalHost { get; init; } = string.Empty;
    public string EdgeHost { get; init; } = string.Empty;
    public int InternalGamePort { get; init; }
    public int EdgeGamePort { get; init; }
    public int InternalChatPort { get; init; }
    public int EdgeChatPort { get; init; }
}

/// <summary>The decoded edge table plus the lookups the backend needs.</summary>
public sealed class EdgeTable
{
    public EdgeTable(string? source, string defaultEdgeHost, Dictionary<string, EdgeRow> byHost,
        Dictionary<long, EdgeRow> byKingdom)
    {
        Source = source;
        DefaultEdgeHost = defaultEdgeHost;
        ByHost = byHost;
        ByKingdom = byKingdom;
    }

    public string? Source { get; }
    public string DefaultEdgeHost { get; }
    public Dictionary<string, EdgeRow> ByHost { get; }
    public Dictionary<long, EdgeRow> ByKingdom { get; }
}

/// <summary>The public GameServer endpoint derived from a LoginServer route.</summary>
public sealed class Route
{
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; }
    public int ChatPort { get; init; }
    public string InternalHost { get; init; } = string.Empty;
    public int InternalPort { get; init; }
    public int InternalGamePort { get; init; }
    public int EdgeGamePort { get; init; }
    public long KingdomId { get; init; }
    public string Source { get; init; } = string.Empty;
}

/// <summary>A resolved and verified address for an edge host.</summary>
public sealed class RouteChoice
{
    public RouteChoice(string host, int port, string ip, string source,
        List<(string Ip, string Source)> candidates)
    {
        Host = host;
        Port = port;
        Ip = ip;
        Source = source;
        Candidates = candidates;
    }

    public string Host { get; }
    public int Port { get; }
    public string Ip { get; }
    public string Source { get; }
    public List<(string Ip, string Source)> Candidates { get; }
}

/// <summary>
/// EdgeRoute.cs - resolve the public GameServer endpoint the real client would use.
///
/// The client never connects to the private address that the LoginServer puts in
/// MsgLS2CLLoginReply.NetAddress. It looks the address up in the
/// <c>vn_server_edge</c> config table and rewrites it. The public IP is not
/// fixed: that hostname is resolved with DNS on the network you are on.
///
/// DNS alone is not enough on filtered or split-tunnel networks, so
/// <see cref="ResolveRoute"/> collects answers from the system resolver,
/// DNS-over-HTTPS and public UDP resolvers, probes every candidate with a short
/// TCP connect, and returns the first address that actually accepts a
/// connection. Ported from edge_route.py.
/// </summary>
internal static class EdgeRoute
{
    public const string DefaultEdgeHost = "204-141-172-33.dls.igotgames.net";

    public static readonly HashSet<int> LoginPorts = new() { 11030, 11031, 11032, 11033, 9030 };

    /// <summary>LoginServer routes from the game's own server_config.</summary>
    public static readonly (string Host, int Port)[] LoginServers =
    {
        ("192-243-42-109.ip.igotgames.net", 11032),
        ("192-243-42-109.ip.igotgames.net", 11031),
        ("192-243-42-109.ip.igotgames.net", 11030),
        ("192-243-42-109.ip.igotgames.net", 11033),
        ("192-243-44-147.ip.igotgames.net", 11030),
        ("192-243-44-147.ip.igotgames.net", 11031)
    };

    private static readonly string[] PublicDns = { "1.1.1.1", "8.8.8.8", "9.9.9.9" };

    /// <summary>
    /// Last-resort addresses seen in captures for the current edge hostname. They
    /// are only probed when both the system resolver and the public resolvers
    /// yield nothing reachable.
    /// </summary>
    private static readonly Dictionary<string, string[]> HistoricEdgeIps = new(StringComparer.OrdinalIgnoreCase)
    {
        // The hostname itself encodes .33; .24 and .254 were seen in captures.
        ["204-141-172-33.dls.igotgames.net"] = new[]
        {
            "204.141.172.33", "204.141.172.24", "34.187.190.254"
        }
    };

    private static readonly HttpClient DohHttpClient = new();

    private static readonly (string Label, string Template)[] DohEndpoints =
    {
        ("doh:cloudflare", "https://cloudflare-dns.com/dns-query?name={name}&type=A"),
        ("doh:google", "https://dns.google/resolve?name={name}&type=A")
    };

    private static readonly object RouteCacheLock = new();
    private static readonly Dictionary<(string Host, int Port), CacheEntry> RouteCache = new();

    /// <summary>The resolution under way for a key, joined by every caller asking for the same route.</summary>
    private static readonly Dictionary<(string Host, int Port), Task<RouteChoice>> RouteResolutions = new();

    private sealed class CacheEntry
    {
        public required RouteChoice Route { get; init; }
        public required double Expires { get; init; }

        /// <summary>Monotonic time the route was last verified, by its resolution or by a probe.</summary>
        public double Verified { get; set; }
    }

    private static double RouteCacheTtl
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("DLS_ROUTE_CACHE_TTL");
            if (!string.IsNullOrWhiteSpace(configured) &&
                double.TryParse(configured, NumberStyles.Float, CultureInfo.InvariantCulture, out var ttl))
            {
                return ttl;
            }

            return 600.0;
        }
    }

    /// <summary>
    /// How long a verified route is used without probing it again. Probing
    /// on every connect opened, and dropped, one extra TCP connection per
    /// account: a fleet going online together looked like a scan of the
    /// edge. An address that stops working inside this window fails the
    /// connect, and the caller's own fallback resolves a fresh one.
    /// </summary>
    private static double FreshRouteSeconds
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("DLS_ROUTE_FRESH_SECONDS");
            if (!string.IsNullOrWhiteSpace(configured) &&
                double.TryParse(configured, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            {
                return Math.Max(0.0, seconds);
            }

            return 60.0;
        }
    }

    // Test seams. The route resolution is only reachable through the public
    // network, so tests substitute its two network steps. Each delegate
    // returns null to decline, which keeps the real step for that call.
    /// <summary>Replaces the system resolver for a host; returns the answers, or null to use the real resolver.</summary>
    internal static Func<string, List<(string Ip, string Source)>?>? SystemResolverOverride;

    /// <summary>Replaces the TCP probe of an address; returns whether it accepts connections, or null to probe for real.</summary>
    internal static Func<string, int, double, Task<bool?>>? ProbeOverride;

    // --------------------------------------------------------------------------
    // table
    // --------------------------------------------------------------------------

    /// <summary>
    /// The edge table that ships inside the executable, so the client does not
    /// need any file next to it. A newer table dropped next to the executable
    /// still wins, which keeps the game config refreshable without a rebuild.
    /// </summary>
    /// <summary>
    /// The edge table refreshed by Update Client from the installed game
    /// client (same runtime folder as opcodes.json). It wins over the loose
    /// copy next to the executable and the embedded snapshot, so a game
    /// update that moves edge hosts takes effect without a rebuild.
    /// </summary>
    public static string RuntimeTablePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "edge_servers.json");

    public static EdgeTable LoadTable()
    {
        foreach (var path in new[] { RuntimeTablePath(), DefaultTablePath() })
        {
            if (!File.Exists(path))
                continue;
            try
            {
                return LoadTable(path);
            }
            catch (Exception)
            {
                // A broken override must not stop the next source from working.
            }
        }

        using var stream = OpenEmbeddedTable();
        return LoadTable(stream);
    }

    public static EdgeTable LoadTable(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return BuildTable(document.RootElement);
    }

    public static EdgeTable LoadTable(Stream stream)
    {
        using var document = JsonDocument.Parse(stream);
        return BuildTable(document.RootElement);
    }

    private static Stream OpenEmbeddedTable()
    {
        var assembly = typeof(EdgeRoute).Assembly;
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(item => item.EndsWith("edge_servers.json", StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            throw new InvalidOperationException(
                "The edge server table is missing from the executable.");
        }

        return assembly.GetManifestResourceStream(name)
               ?? throw new InvalidOperationException("The edge server table is missing from the executable.");
    }

    private static EdgeTable BuildTable(JsonElement root)
    {
        var columns = new List<string>();
        foreach (var column in root.GetProperty("columns").EnumerateArray())
            columns.Add(column.GetString() ?? string.Empty);

        var byHost = new Dictionary<string, EdgeRow>(StringComparer.Ordinal);
        var byKingdom = new Dictionary<long, EdgeRow>();
        foreach (var row in root.GetProperty("rows").EnumerateArray())
        {
            var values = row.EnumerateArray().ToList();
            var item = new Dictionary<string, JsonElement>();
            for (var index = 0; index < columns.Count && index < values.Count; index++)
                item[columns[index]] = values[index];

            var edge = new EdgeRow
            {
                KingdomId = GetInt64(item, "kingdom_id"),
                InternalHost = GetString(item, "internal_host"),
                EdgeHost = GetString(item, "edge_host"),
                InternalGamePort = CheckedPort(GetInt64(item, "internal_game_port")),
                EdgeGamePort = CheckedPort(GetInt64(item, "edge_game_port")),
                InternalChatPort = CheckedPort(GetInt64(item, "internal_chat_port")),
                EdgeChatPort = CheckedPort(GetInt64(item, "edge_chat_port"))
            };
            if (string.IsNullOrEmpty(edge.InternalHost) || string.IsNullOrEmpty(edge.EdgeHost))
                continue;
            // First row wins for duplicates instead of silently overwriting.
            byHost.TryAdd(edge.InternalHost, edge);
            byKingdom.TryAdd(edge.KingdomId, edge);
        }

        var source = root.TryGetProperty("source", out var sourceValue)
            ? sourceValue.GetString()
            : null;
        var defaultHost = byKingdom.Count > 0
            ? byKingdom.OrderBy(pair => pair.Key).First().Value.EdgeHost
            : DefaultEdgeHost;
        return new EdgeTable(source, defaultHost, byHost, byKingdom);
    }

    private static int CheckedPort(long value) =>
        value is >= 1 and <= 65535
            ? (int)value
            : throw new InvalidDataException($"Edge table port {value} is outside 1-65535.");

    private static long GetInt64(IReadOnlyDictionary<string, JsonElement> item, string key) =>
        item.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var number)
            ? number
            : 0;

    private static string GetString(IReadOnlyDictionary<string, JsonElement> item, string key) =>
        item.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>
    /// Return the public GameServer route for a LoginServer route.
    /// When the table cannot be loaded, the current client's rule (kingdom id to
    /// edge port, one global edge host) is used instead.
    /// </summary>
    public static Route RouteFor(string netIp, int netPort, long? kingdomId, EdgeTable? table)
    {
        if (table is null)
        {
            try
            {
                table = LoadTable(DefaultTablePath());
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException
                                              or KeyNotFoundException or ArgumentException or InvalidOperationException)
            {
                // Any broken/missing override falls back to the formula route
                // (matching LoadTable()'s embedded fallback semantics).
                table = new EdgeTable("built-in formula", DefaultEdgeHost,
                    new Dictionary<string, EdgeRow>(StringComparer.Ordinal),
                    new Dictionary<long, EdgeRow>());
            }
        }

        EdgeRow? row = table.ByHost.GetValueOrDefault(netIp);
        var source = "table:host";
        if (row is null && kingdomId is not null)
        {
            row = table.ByKingdom.GetValueOrDefault(kingdomId.Value);
            source = "table:kingdom";
        }

        if (row is null)
        {
            if (kingdomId is null)
            {
                throw new KeyNotFoundException(
                    $"internal host {netIp} is not in {table.Source} and no kingdom id was given");
            }

            // Current client config: Id == kingdom id and edge game port is
            // 10000 + 10 * id for every row; the edge host is global.
            if (kingdomId.Value is < 0 or > 5553)
            {
                throw new ArgumentException(
                    $"kingdom id {kingdomId.Value} cannot produce a valid edge port by the formula");
            }

            row = new EdgeRow
            {
                KingdomId = kingdomId.Value,
                InternalHost = netIp,
                EdgeHost = table.DefaultEdgeHost,
                InternalGamePort = 11000,
                EdgeGamePort = 10000 + (int)(kingdomId.Value * 10),
                InternalChatPort = 21000,
                EdgeChatPort = 10000 + (int)(kingdomId.Value * 10) + 8
            };
            source = "formula:kingdom";
        }

        var port = row.EdgeGamePort + (netPort - row.InternalGamePort);
        if (port is <= 0 or > 65535)
            throw new ArgumentException($"computed public port {port} is invalid");
        var chatPort = row.EdgeChatPort + (row.InternalChatPort - 21000);
        if (chatPort is <= 0 or > 65535)
            throw new ArgumentException($"computed public chat port {chatPort} is invalid");
        return new Route
        {
            Host = row.EdgeHost,
            Port = port,
            ChatPort = chatPort,
            InternalHost = row.InternalHost,
            InternalPort = netPort,
            InternalGamePort = row.InternalGamePort,
            EdgeGamePort = row.EdgeGamePort,
            KingdomId = row.KingdomId,
            Source = source
        };
    }

    public static string DefaultTablePath() =>
        Path.Combine(AppContext.BaseDirectory, "Backend", "edge_servers.json");

    // --------------------------------------------------------------------------
    // resolution
    // --------------------------------------------------------------------------

    /// <summary>Return the addresses the operating system resolver gives for host.</summary>
    public static List<string> ResolveHost(string host)
    {
        var result = new List<string>();
        IPAddress[] addresses;
        try
        {
            addresses = Dns.GetHostAddresses(host);
        }
        catch (Exception exception) when (exception is SocketException or ArgumentException)
        {
            return result;
        }

        foreach (var address in addresses
                     .OrderBy(item => item.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var ip = address.ToString();
            if (!result.Contains(ip))
                result.Add(ip);
        }

        return result;
    }

    private static List<(string Ip, string Source)> Dedup(IEnumerable<(string Ip, string Source)> candidates)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(string Ip, string Source)>();
        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate.Ip))
                continue;
            result.Add(candidate);
        }

        return result;
    }

    /// <summary>
    /// Return the IPv4 encoded in a hostname like 204-141-172-33.dls...
    /// IGG names its edge hosts after one of their addresses, which can be missing
    /// from the DNS answer set, so it is a useful extra candidate.
    /// </summary>
    public static string? EncodedEdgeIp(string host)
    {
        var labels = host.Split('.', 2)[0].Split('-');
        if (labels.Length != 4 || labels.Any(label => !label.All(char.IsDigit)))
            return null;
        var numbers = new int[4];
        for (var index = 0; index < 4; index++)
        {
            if (!int.TryParse(labels[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[index]))
                return null;
            if (numbers[index] is < 0 or > 255)
                return null;
        }

        return string.Join(".", numbers.Select(number => number.ToString(CultureInfo.InvariantCulture)));
    }

    // ---- DNS-over-HTTPS and public UDP resolvers --------------------------

    private static async Task<List<string>> DohLookupAsync(string template, string host, double timeout)
    {
        var url = template.Replace("{name}", Uri.EscapeDataString(host));
        var client = DohHttpClient;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("accept", "application/dns-json");
        request.Headers.TryAddWithoutValidation("user-agent", "dls-route/1");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        using var response = await client.SendAsync(request, cancellation.Token);
        response.EnsureSuccessStatusCode();
        // A dns-json answer for one host is a few hundred bytes; cap the body
        // so a hostile/compromised endpoint cannot stream unbounded memory
        // into the process inside the timeout window.
        const int maxDohBodyBytes = 256 * 1024;
        await using var bodyStream = await response.Content.ReadAsStreamAsync(cancellation.Token);
        using var body = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await bodyStream.ReadAsync(chunk, cancellation.Token)) > 0)
        {
            if (body.Length + read > maxDohBodyBytes)
                throw new InvalidDataException("DoH response exceeds the size limit.");
            body.Write(chunk, 0, read);
        }

        var payload = Encoding.UTF8.GetString(body.ToArray());
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (!root.TryGetProperty("Status", out var status) || status.ValueKind != JsonValueKind.Number ||
            status.GetInt32() != 0)
        {
            return new List<string>();
        }

        var addresses = new List<string>();
        if (!root.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array)
            return addresses;
        foreach (var answer in answers.EnumerateArray())
        {
            if (!answer.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.Number ||
                type.GetInt32() != 1)
            {
                continue;
            }

            if (answer.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
            {
                var value = data.GetString();
                if (!string.IsNullOrEmpty(value) && IPAddress.TryParse(value, out var parsed))
                    addresses.Add(parsed.ToString());
            }
        }

        return addresses;
    }

    private static byte[] BuildDnsQuery(string host, ushort queryId)
    {
        var labels = host.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        var name = new List<byte>();
        foreach (var label in labels)
        {
            var mapped = new IdnMapping().GetAscii(label);
            var bytes = Encoding.ASCII.GetBytes(mapped);
            if (bytes.Length is < 1 or > 63)
                throw new ArgumentException($"DNS label '{label}' has invalid length {bytes.Length}.");
            name.Add((byte)bytes.Length);
            name.AddRange(bytes);
        }

        if (name.Count > 253)
            throw new ArgumentException("DNS name is too long.");

        name.Add(0);
        var packet = new byte[12 + name.Count + 4];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), queryId);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2, 2), 0x0100);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4, 2), 1);
        name.CopyTo(packet, 12);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(packet.Length - 4, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(packet.Length - 2, 2), 1);
        return packet;
    }

    private static (string Name, int Offset) ReadDnsName(byte[] data, int offset)
    {
        var labels = new List<string>();
        var jumps = 0;
        int? end = null;
        while (true)
        {
            if (offset >= data.Length)
                throw new ArgumentException("truncated DNS name");
            var length = data[offset];
            if (length == 0)
                return (string.Join(".", labels), end ?? offset + 1);
            if ((length & 0xC0) == 0xC0)
            {
                if (offset + 1 >= data.Length)
                    throw new ArgumentException("truncated DNS pointer");
                var pointer = ((length & 0x3F) << 8) | data[offset + 1];
                end ??= offset + 2;
                jumps++;
                if (jumps > 16)
                    throw new ArgumentException("DNS compression loop");
                offset = pointer;
                continue;
            }

            if (offset + 1 + length > data.Length)
                throw new ArgumentException("truncated DNS label");
            labels.Add(Encoding.ASCII.GetString(data, offset + 1, length));
            offset += 1 + length;
        }
    }

    internal static List<string> ParseDnsAnswers(byte[] data, ushort? queryId)
    {
        if (data.Length < 12)
            return new List<string>();
        var qid = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(0, 2));
        if (queryId is not null && qid != queryId.Value)
            return new List<string>();
        var flags = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2, 2));
        if ((flags & 0x8000) == 0 || (flags & 0x000F) != 0)
            return new List<string>();
        var questions = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4, 2));
        var answers = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6, 2));

        var offset = 12;
        for (var index = 0; index < questions; index++)
        {
            try
            {
                (_, offset) = ReadDnsName(data, offset);
            }
            catch (ArgumentException)
            {
                return new List<string>();
            }

            offset += 4;
            if (offset > data.Length)
                return new List<string>();
        }

        var result = new List<string>();
        for (var index = 0; index < answers; index++)
        {
            try
            {
                (_, offset) = ReadDnsName(data, offset);
            }
            catch (ArgumentException)
            {
                break;
            }

            if (offset + 10 > data.Length)
                break;
            var rtype = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));
            // Answer RR: TYPE(2) CLASS(2) TTL(4) RDLENGTH(2) — length is the
            // u16 at offset+8, not a u32 at offset+6 (that folded TTL bytes in
            // and silently disabled every public UDP resolver).
            var rdlength = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset + 8, 2));
            offset += 10;
            if (offset + rdlength > data.Length)
                break;
            if (rtype == 1 && rdlength == 4)
                result.Add(string.Join(".", data.Skip(offset).Take(4).Select(b => b.ToString(CultureInfo.InvariantCulture))));
            offset += rdlength;
        }

        return result;
    }

    private static async Task<List<string>> UdpLookupAsync(string server, string host, double timeout)
    {
        var queryId = (ushort)Random.Shared.Next(0, 65536);
        var packet = BuildDnsQuery(host, queryId);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        try
        {
            // Connect first: the kernel then discards datagrams from any other
            // sender, and loop until a reply with our query id arrives instead
            // of accepting the first packet that shows up.
            await socket.ConnectAsync(IPAddress.Parse(server), 53, cancellation.Token);
            await socket.SendAsync(packet, SocketFlags.None, cancellation.Token);
            var buffer = new byte[4096];
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeout);
            while (DateTime.UtcNow < deadline)
            {
                var received = await socket.ReceiveAsync(buffer, SocketFlags.None, cancellation.Token);
                if (received < 2 ||
                    BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(0, 2)) != queryId)
                {
                    continue;
                }

                return ParseDnsAnswers(buffer.AsSpan(0, received).ToArray(), queryId);
            }

            return new List<string>();
        }
        catch (OperationCanceledException)
        {
            return new List<string>();
        }
        catch (SocketException)
        {
            return new List<string>();
        }
    }

    /// <summary>Ask public DoH/UDP resolvers in parallel and return all A records.</summary>
    public static async Task<List<(string Ip, string Source)>> PublicCandidatesAsync(string host, double timeout = 4.0)
    {
        var jobs = new List<(string Label, Func<Task<List<string>>> Work)>();
        foreach (var (label, template) in DohEndpoints)
            jobs.Add((label, () => DohLookupAsync(template, host, timeout)));
        foreach (var server in PublicDns)
            jobs.Add(($"udp:{server}", () => UdpLookupAsync(server, host, timeout)));

        var tasks = jobs.Select(async job =>
        {
            try
            {
                var addresses = await job.Work();
                return (job.Label, addresses);
            }
            catch (Exception)
            {
                return (job.Label, (List<string>)new List<string>());
            }
        }).ToList();

        var completed = await Task.WhenAny(Task.WhenAll(tasks),
            Task.Delay(TimeSpan.FromSeconds(timeout + 0.5)));
        List<(string Ip, string Source)> results = new();
        foreach (var task in tasks)
        {
            if (!task.IsCompleted)
                continue;
            var (label, addresses) = task.Result;
            foreach (var address in addresses)
                results.Add((address, label));
        }

        _ = completed;
        return Dedup(results);
    }

    // ---- reachability ---------------------------------------------------------

    private static async Task<bool> ProbeAsync(string ip, int port, double timeout,
        CancellationToken cancellationToken = default)
    {
        var overridden = ProbeOverride?.Invoke(ip, port, timeout);
        if (overridden is not null)
        {
            return await overridden ?? false;
        }

        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeout));
            await client.ConnectAsync(IPAddress.Parse(ip), port, timeoutCts.Token);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Return the highest-priority candidate that accepts a TCP connection, or
    /// null. Probes run in parallel, but selection honours list order: a fast
    /// low-priority listener must not beat the preferred address.
    /// </summary>
    public static async Task<(string Ip, string Source)?> ProbeCandidatesAsync(
        IEnumerable<(string Ip, string Source)> candidates, int port, double timeout = 5.0)
    {
        var unique = Dedup(candidates);
        if (unique.Count == 0)
            return null;
        using var winnerCts = new CancellationTokenSource();
        var tasks = unique
            .Select(async candidate =>
            {
                var reachable = await ProbeAsync(candidate.Ip, port, timeout, winnerCts.Token);
                return reachable ? (ValueTuple<string, string>?)candidate : null;
            })
            .ToList();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeout + 1.0);
        try
        {
            foreach (var task in tasks)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    break;
                (string, string)? result;
                try
                {
                    result = await task.WaitAsync(remaining);
                }
                catch (TimeoutException)
                {
                    break; // deadline reached: report "no candidate", let fallbacks run
                }

                if (result is not null)
                    return result.Value;
            }

            return null;
        }
        finally
        {
            winnerCts.Cancel(); // abandon losing probes instead of letting them linger
        }
    }

    /// <summary>
    /// Resolve and verify a GameServer route, independent of the network.
    /// The system resolver is tried first. If none of its answers accepts a TCP
    /// connection, public DoH/UDP resolvers are asked and every answer is probed.
    /// </summary>
    public static async Task<RouteChoice> ResolveRouteAsync(string host, int port, double timeout = 5.0,
        bool useCache = true)
    {
        if (IPAddress.TryParse(host, out var literalAddress))
        {
            if (await ProbeAsync(literalAddress.ToString(), port, timeout))
            {
                return new RouteChoice(host, port, literalAddress.ToString(), "literal",
                    new List<(string, string)> { (literalAddress.ToString(), "literal") });
            }

            throw new RouteError($"{host}:{port} did not accept a TCP connection");
        }

        var key = (host, port);
        if (useCache)
        {
            CacheEntry? entry;
            Task<RouteChoice>? shared;
            lock (RouteCacheLock)
            {
                RouteCache.TryGetValue(key, out entry);
                RouteResolutions.TryGetValue(key, out shared);
            }

            if (entry is not null && entry.Expires > Monotonic.Now)
            {
                // Re-validate briefly: switching VPN/network must not keep
                // using an address that is no longer reachable. A route
                // verified within the last moments is used as is (see
                // FreshRouteSeconds).
                var fresh = Monotonic.Now - entry.Verified < FreshRouteSeconds;
                if (fresh || await ProbeAsync(entry.Route.Ip, port, Math.Min(timeout, 3.0)))
                {
                    if (!fresh)
                    {
                        lock (RouteCacheLock)
                        {
                            entry.Verified = Monotonic.Now;
                        }
                    }

                    return entry.Route;
                }

                lock (RouteCacheLock)
                {
                    RouteCache.Remove(key);
                }
            }

            if (shared is not null && !shared.IsCompleted)
                return await shared;
        }

        // A fleet going online together asks for the same route many times at
        // once. The callers share one resolution instead of each running the
        // DNS queries and the probes (and asking the public resolvers) again.
        var resolution = StartResolution(host, port, timeout, useCache);
        try
        {
            return await resolution;
        }
        finally
        {
            if (useCache)
            {
                lock (RouteCacheLock)
                {
                    if (RouteResolutions.TryGetValue(key, out var current) && ReferenceEquals(current, resolution))
                        RouteResolutions.Remove(key);
                }
            }
        }
    }

    /// <summary>
    /// The resolution under way for the route, or a new one that later
    /// callers join. Without the cache every caller resolves on its own.
    /// </summary>
    private static Task<RouteChoice> StartResolution(string host, int port, double timeout, bool useCache)
    {
        if (!useCache)
            return Task.Run(() => ResolveUncachedAsync(host, port, timeout, cache: false));
        lock (RouteCacheLock)
        {
            if (RouteResolutions.TryGetValue((host, port), out var running) && !running.IsCompleted)
                return running;
            // Started off this thread: the resolution begins with a DNS
            // lookup, which must not run while the cache lock is held.
            var resolution = Task.Run(() => ResolveUncachedAsync(host, port, timeout, cache: true));
            RouteResolutions[(host, port)] = resolution;
            return resolution;
        }
    }

    /// <summary>Resolve and verify a route, ignoring the cache.</summary>
    private static async Task<RouteChoice> ResolveUncachedAsync(string host, int port, double timeout, bool cache)
    {
        // Only globally routable answers may win for a named edge host: a
        // poisoned/split-DNS answer pointing at a LAN listener would otherwise
        // receive the live login credentials. (Literal-IP hosts above are
        // explicit user input and keep their private-address path.)
        var answers = SystemResolverOverride?.Invoke(host);
        var system = (answers ?? ResolveHost(host).Select(ip => (Ip: ip, Source: "system")))
            .Where(answer => IsGlobalIp(answer.Ip))
            .ToList();
        List<(string Ip, string Source)> candidates = new(system);
        var chosen = await ProbeCandidatesAsync(system, port, timeout);
        if (chosen is null && host.Contains('.'))
        {
            var tried = system.Select(item => item.Item1).ToHashSet(StringComparer.Ordinal);
            var extra = (await PublicCandidatesAsync(host, timeout))
                .Where(item => !tried.Contains(item.Ip) && IsGlobalIp(item.Ip))
                .ToList();
            candidates = Dedup(candidates.Concat(extra));
            chosen = await ProbeCandidatesAsync(extra, port, timeout);
        }

        if (chosen is null)
        {
            var tried = candidates.Select(item => item.Item1).ToHashSet(StringComparer.Ordinal);
            List<(string Ip, string Source)> fallback = new();
            // Fallbacks obey the same global-address rule as DNS answers.
            var encoded = EncodedEdgeIp(host);
            if (encoded is not null && IsGlobalIp(encoded) && !tried.Contains(encoded))
                fallback.Add((encoded, "hostname"));
            if (HistoricEdgeIps.TryGetValue(host, out var historic))
            {
                foreach (var ip in historic)
                {
                    if (!tried.Contains(ip) && IsGlobalIp(ip))
                        fallback.Add((ip, "historic"));
                }
            }

            fallback = Dedup(fallback);
            if (fallback.Count > 0)
            {
                candidates = Dedup(candidates.Concat(fallback));
                chosen = await ProbeCandidatesAsync(fallback, port, timeout);
            }
        }

        if (chosen is null)
        {
            var detail = candidates.Count > 0
                ? string.Join(", ", candidates.Select(item => $"{item.Ip} ({item.Source})"))
                : "no DNS answers";
            throw new RouteError(
                $"no address for {host}:{port} accepted a TCP connection; tried {detail}");
        }

        var result = new RouteChoice(host, port, chosen.Value.Ip, chosen.Value.Source, candidates);
        if (cache)
        {
            lock (RouteCacheLock)
            {
                RouteCache[(host, port)] = new CacheEntry
                {
                    Route = result,
                    Expires = Monotonic.Now + RouteCacheTtl,
                    Verified = Monotonic.Now
                };
            }
        }

        return result;
    }

    /// <summary>Drop cached routes (used by tests and by an explicit reconnect).</summary>
    public static void ClearRouteCache()
    {
        lock (RouteCacheLock)
        {
            RouteCache.Clear();
        }
    }

    /// <summary>Backwards-compatible helper: return the reachable IP for a route.</summary>
    public static async Task<string> TcpProbeAsync(string host, int port, double timeout = 5.0) =>
        (await ResolveRouteAsync(host, port, timeout, false)).Ip;

    /// <summary>True when the address is a public (globally routable) IP. Unparseable input is never global.</summary>
    public static bool IsGlobalIp(string value)
    {
        if (!IPAddress.TryParse(value, out var address))
            return false;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address))
            return false;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var octets = address.GetAddressBytes();
            if (octets[0] == 0 || octets[0] == 10 || octets[0] == 127)
                return false;
            if (octets[0] == 169 && octets[1] == 254)
                return false;
            if (octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31)
                return false;
            if (octets[0] == 192 && octets[1] == 168)
                return false;
            if (octets[0] == 100 && octets[1] >= 64 && octets[1] <= 127)
                return false;
            if (octets[0] == 192 && octets[1] == 0 && octets[2] == 0)
                return false;
            // Documentation ranges (RFC 5737): never real endpoints.
            if (octets[0] == 192 && octets[1] == 0 && octets[2] == 2)
                return false;
            if (octets[0] == 198 && octets[1] == 51 && octets[2] == 100)
                return false;
            if (octets[0] == 203 && octets[1] == 0 && octets[2] == 113)
                return false;
            if (octets[0] == 198 && (octets[1] == 18 || octets[1] == 19))
                return false;
            if (octets[0] >= 224)
                return false;
            return true;
        }

        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            return false;
        if (address.Equals(IPAddress.IPv6Any))
            return false;
        var bytes = address.GetAddressBytes();
        if ((bytes[0] & 0xFE) == 0xFC)
            return false;
        // 2001:db8::/32 documentation range (RFC 3849).
        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8)
            return false;
        return true;
    }
}
