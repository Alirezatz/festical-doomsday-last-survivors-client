using System.Diagnostics;
using System.IO;

namespace FesticalDoomsday.Client.Backend;

/// <summary>Runs the Wireshark command line tool (tshark).</summary>
internal static class Tshark
{
    private static readonly string[] Candidates =
    {
        @"C:\Program Files\Wireshark\tshark.exe",
        @"C:\Program Files (x86)\Wireshark\tshark.exe",
        "/usr/bin/tshark",
        "/usr/local/bin/tshark",
        "/opt/homebrew/bin/tshark",
        "tshark"
    };

    /// <summary>Finds tshark on the machine, or explains how to install it.</summary>
    public static string Find()
    {
        foreach (var candidate in Candidates)
        {
            if (Path.IsPathRooted(candidate))
            {
                if (File.Exists(candidate))
                    return candidate;
                continue;
            }

            var found = SearchPath(candidate);
            if (found is not null)
                return found;
        }

        throw new FileNotFoundException(
            "tshark not found - install Wireshark (npcap is already running).");
    }

    private static string? SearchPath(string executable)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(directory.Trim('"'), executable);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (File.Exists(candidate))
                return candidate;
            if (File.Exists(candidate + ".exe"))
                return candidate + ".exe";
        }

        return null;
    }

    private static ProcessStartInfo StartInfo(string executable, IEnumerable<string> args)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in args)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private static string Truncate(string text, int limit) =>
        text.Length <= limit ? text : text[..limit];

    private static void KillQuietly(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // Already exited / no permission: the timeout being reported is
            // still the useful error, never mask it with a kill failure.
        }
    }

    /// <summary>Run tshark and return its standard output.</summary>
    public static string Run(string executable, IEnumerable<string> args, int timeoutSeconds = 180)
    {
        using var process = Process.Start(StartInfo(executable, args))
            ?? throw new InvalidOperationException("tshark could not be started.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutSeconds * 1000))
        {
            KillQuietly(process);
            throw new TimeoutException("tshark did not finish in time.");
        }

        var stdout = output.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            var stderr = error.GetAwaiter().GetResult();
            throw new InvalidOperationException(
                $"tshark exited with code {process.ExitCode}: {Truncate(stderr.Trim(), 400)}");
        }

        return stdout;
    }

    /// <summary>
    /// Run tshark and deliver stdout one line at a time, so a large capture is
    /// never buffered whole (several times over) in memory.
    /// </summary>
    public static void RunStreaming(string executable, IEnumerable<string> args,
        int timeoutSeconds, Action<string> onLine)
    {
        using var process = Process.Start(StartInfo(executable, args))
            ?? throw new InvalidOperationException("tshark could not be started.");
        var error = process.StandardError.ReadToEndAsync();
        Exception? lineFailure = null;
        var reader = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
                    onLine(line);
            }
            catch (Exception exception)
            {
                lineFailure = exception;
                // Stop the producer: without this it blocks forever on a
                // full stdout pipe that nobody drains any more, and the
                // caller only learns about it at the outer timeout.
                KillQuietly(process);
            }
        });

        if (!process.WaitForExit(timeoutSeconds * 1000))
        {
            KillQuietly(process);
            try
            {
                reader.Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception)
            {
                // The timeout below is the error that matters.
            }

            throw new TimeoutException("tshark did not finish in time.");
        }

        reader.GetAwaiter().GetResult();
        if (lineFailure is not null)
            throw lineFailure;
        if (process.ExitCode != 0)
        {
            var stderr = error.GetAwaiter().GetResult();
            throw new InvalidOperationException(
                $"tshark exited with code {process.ExitCode}: {Truncate(stderr.Trim(), 400)}");
        }
    }
}

/// <summary>One reassembled TCP stream of a capture.</summary>
public sealed class TcpStream
{
    public TcpStream((string Ip, int Port) a, (string Ip, int Port) b)
    {
        A = a;
        B = b;
    }

    public (string Ip, int Port) A { get; }
    public (string Ip, int Port) B { get; }

    /// <summary>Contiguous byte runs of the A→B direction (split at sequence gaps).</summary>
    public List<byte[]> RunsA { get; set; } = new();

    /// <summary>Contiguous byte runs of the B→A direction (split at sequence gaps).</summary>
    public List<byte[]> RunsB { get; set; } = new();
}

/// <summary>
/// LiveCapture.cs - read the traffic of a capture file.
///
/// The login is two-stage and both stages travel as plain TCP protobuf, so a
/// capture sees them in clear text. This module reassembles the TCP streams of
/// a capture and decodes them with the game's own message names. Ported from
/// live_capture.py.
/// </summary>
internal static class LiveCapture
{
    public static string FindTshark() => Tshark.Find();

    private sealed record Segment(string SourceIp, int SourcePort, long Sequence, byte[] Data);

    /// <summary>
    /// Reassemble every TCP stream of a capture into contiguous runs.
    /// NOTE: ip.src/ip.dst (and their IPv6 twins) are used - tcp.src/tcp.dst
    /// are not valid field names in current tshark builds (they silently
    /// produce an empty table).
    /// </summary>
    public static Dictionary<int, TcpStream> ReadStreams(string tshark, string pcapPath)
    {
        var streams = new Dictionary<int, TcpStream>();
        var segments = new Dictionary<int, List<Segment>>();

        Tshark.RunStreaming(tshark, new[]
        {
            "-r", pcapPath, "-Y", "tcp.len > 0", "-T", "fields",
            "-e", "tcp.stream", "-e", "ip.src", "-e", "ipv6.src", "-e", "tcp.srcport",
            "-e", "ip.dst", "-e", "ipv6.dst", "-e", "tcp.dstport",
            "-e", "tcp.seq_raw", "-e", "tcp.payload",
            "-E", "separator=|"
        }, timeoutSeconds: 180, onLine: line =>
        {
            var parts = line.TrimEnd('\r').Split('|');
            if (parts.Length < 9)
                return;
            var sidText = parts[0];
            var src = parts[1].Length > 0 ? parts[1] : parts[2];
            var sport = parts[3];
            var dst = parts[4].Length > 0 ? parts[4] : parts[5];
            var dport = parts[6];
            var seqRaw = parts[7];
            var payload = parts[8];
            if (string.IsNullOrEmpty(sidText) || string.IsNullOrEmpty(payload))
                return;
            if (!int.TryParse(sidText, out var sid))
                return;
            // tcp.seq_raw is a decimal field (FT_UINT32 BASE_DEC in tshark's
            // field table); parsing it as hex made contiguous segments look
            // gapped at every decimal carry and split valid runs in two.
            if (!long.TryParse(seqRaw, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var sequence))
            {
                return;
            }

            byte[] data;
            try
            {
                // tshark builds differ on hex separators; tolerate colons/spaces
                // and skip (don't abort the whole extraction on) a bad line.
                var cleaned = payload.Replace(":", string.Empty).Replace(" ", string.Empty);
                if (cleaned.Length % 2 != 0)
                    return;
                data = Convert.FromHexString(cleaned);
            }
            catch (FormatException)
            {
                return;
            }

            if (!streams.TryGetValue(sid, out var stream))
            {
                stream = new TcpStream((src, ParsePort(sport)), (dst, ParsePort(dport)));
                streams[sid] = stream;
                segments[sid] = new List<Segment>();
            }

            segments[sid].Add(new Segment(src, ParsePort(sport), sequence, data));
        });

        foreach (var (sid, stream) in streams)
        {
            var list = segments[sid];
            stream.RunsA = AssembleRuns(list, stream.A);
            stream.RunsB = AssembleRuns(list, stream.B);
        }

        return streams;
    }

    /// <summary>
    /// Merge one direction's segments into contiguous runs: overlaps are
    /// trimmed (the longest segment wins a given offset), sequence wraparound
    /// is handled with signed 32-bit offsets from the first observed segment,
    /// and gaps split runs instead of splicing unrelated bytes together.
    /// </summary>
    private static List<byte[]> AssembleRuns(List<Segment> segments, (string Ip, int Port) endpoint)
    {
        var direction = segments
            .Where(segment => segment.SourceIp == endpoint.Ip && segment.SourcePort == endpoint.Port)
            .ToList();
        if (direction.Count == 0)
            return new List<byte[]>();

        var baseSequence = unchecked((uint)direction[0].Sequence);
        var ordered = direction
            .Select(segment => (
                Offset: (long)unchecked((int)(unchecked((uint)segment.Sequence) - baseSequence)),
                Data: segment.Data))
            .OrderBy(item => item.Offset)
            .ThenByDescending(item => item.Data.Length);

        var runs = new List<byte[]>();
        MemoryStream? current = null;
        long currentEnd = 0;
        foreach (var (offset, data) in ordered)
        {
            if (data.Length == 0)
                continue;
            var end = offset + data.Length;
            if (current is null || offset > currentEnd)
            {
                if (current is not null)
                    runs.Add(current.ToArray());
                current = new MemoryStream();
                current.Write(data, 0, data.Length);
                currentEnd = end;
                continue;
            }

            if (end <= currentEnd)
                continue; // fully covered by what we already have
            var skip = (int)(currentEnd - offset);
            current.Write(data, skip, data.Length - skip);
            currentEnd = end;
        }

        if (current is not null)
            runs.Add(current.ToArray());
        return runs;
    }

    private static int ParsePort(string value) =>
        int.TryParse(value, out var port) ? port : 0;

    /// <summary>
    /// Feed a reassembled TCP run through the frame reader; return the frames.
    /// Frames decoded before a desync in the same run are salvaged, not lost.
    /// </summary>
    public static List<(ushort Opcode, byte[] Body)> DecodeStream(byte[] blob, Action<string>? log = null)
    {
        var reader = new Protocol.FrameReader();
        try
        {
            return reader.Feed(blob);
        }
        catch (ProtocolError exception)
        {
            var salvaged = reader.DrainPending();
            log?.Invoke(salvaged.Count > 0
                ? $"    (frame reader stopped: {exception.Message}; salvaged {salvaged.Count} frame(s))"
                : $"    (frame reader stopped: {exception.Message})");
            return salvaged;
        }
    }
}
