using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace FesticalDoomsday.Client.Backend;

/// <summary>Monotonic clock in seconds, the counterpart of Python's time.monotonic().</summary>
internal static class Monotonic
{
    public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
}

/// <summary>Raised when the game server closed the connection.</summary>
public sealed class ServerClosedException : IOException
{
    public ServerClosedException(string message) : base(message)
    {
    }
}

/// <summary>
/// GameClient.cs - a small raw-TCP client for the [len][opcode][protobuf] protocol.
///
/// It is host/port agnostic. Ported from client.py; the socket work stays
/// blocking, exactly like the Python original, because the backend drives every
/// account from its own thread.
/// </summary>
internal sealed class GameClient : IDisposable
{
    private readonly object _sendLock = new();
    private readonly object _recvLock = new();
    private readonly Protocol.FrameReader _reader = new();
    private readonly Queue<(ushort Opcode, byte[] Body)> _queue = new();
    private readonly byte[] _recvBuffer = new byte[65536];

    private Socket? _socket;

    /// <summary>The socket a Connect is still waiting on, so Close() can end that wait.</summary>
    private Socket? _pendingSocket;

    /// <summary>Bumped by every Close(): a Connect can tell it was closed while connecting.</summary>
    private int _closeVersion;

    public GameClient(string host, int port, double timeout = 5.0)
    {
        Host = host;
        Port = port;
        Timeout = timeout;
    }

    public string Host { get; }
    public int Port { get; }
    public double Timeout { get; }

    /// <summary>Optional callback for decoded game-server frames.</summary>
    public Action<ushort, byte[]>? OnFrame { get; set; }

    /// <summary>Learned from the server's world pushes.</summary>
    public ulong? ArmyId { get; private set; }

    /// <summary>Server build string from the login reply.</summary>
    public string? Build { get; private set; }

    /// <summary>ErrorCode of the login reply (0 = accepted).</summary>
    public ulong? LoginError { get; private set; }

    /// <summary>COMPRESS_PACKAGE (0x04B3) containers seen.</summary>
    public int Packages { get; private set; }

    /// <summary>Frames that arrived inside those containers.</summary>
    public int PackageFrames { get; private set; }

    /// <summary>Containers we could not unpack (kept opaque).</summary>
    public int PackageErrors { get; private set; }

    // ---- connection -------------------------------------------------------

    /// <param name="timeout">
    /// Seconds the TCP connection may take; defaults to <see cref="Timeout"/>.
    /// </param>
    public GameClient Connect(double? timeout = null)
    {
        // Reconnecting this instance must not leak the previous socket or
        // carry stale queued frames/learned state into the new session.
        Close();
        var closeVersion = Volatile.Read(ref _closeVersion);
        IPAddress[] addresses;
        try
        {
            addresses = Dns.GetHostAddresses(Host);
        }
        catch (Exception exception)
        {
            throw new SocketException((int)SocketError.HostNotFound, exception.Message);
        }

        if (addresses.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        Exception? last = null;
        foreach (var address in addresses
                     .OrderBy(item => item.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            // Published before connecting: Close() from another thread (a
            // cancelled connect) disposes it, which ends the wait right there
            // instead of at the connect timeout.
            Volatile.Write(ref _pendingSocket, socket);
            try
            {
                var connect = socket.ConnectAsync(address, Port);
                if (!connect.Wait(TimeSpan.FromSeconds(Math.Max(0.1, timeout ?? Timeout))))
                    throw new TimeoutException($"connection to {Host}:{Port} timed out");
                connect.GetAwaiter().GetResult();
                // Take the socket back. The pending slot no longer holds it
                // when Close() disposed it while it was connecting.
                if (!ReferenceEquals(Interlocked.CompareExchange(ref _pendingSocket, null, socket), socket) ||
                    Volatile.Read(ref _closeVersion) != closeVersion)
                    throw new IOException("the connection was closed while it was being established.");
                socket.ReceiveTimeout = TimeoutMilliseconds;
                socket.SendTimeout = TimeoutMilliseconds;
                lock (_recvLock)
                {
                    _queue.Clear();
                    _reader.Reset();
                }
                ArmyId = null;
                LoginError = null;
                Build = null;
                Packages = 0;
                PackageFrames = 0;
                PackageErrors = 0;
                _socket = socket;
                // Close() may have run between the check above and the
                // publication; it would have missed this socket.
                if (Volatile.Read(ref _closeVersion) != closeVersion)
                {
                    Close();
                    throw new IOException("the connection was closed while it was being established.");
                }

                return this;
            }
            catch (Exception exception)
            {
                socket.Dispose();
                Interlocked.CompareExchange(ref _pendingSocket, null, socket);
                last = exception is AggregateException aggregate
                    ? aggregate.InnerException ?? exception
                    : exception;
                // Closed while connecting: no other address is worth trying.
                if (Volatile.Read(ref _closeVersion) != closeVersion)
                    break;
            }
        }

        // Closed from another thread while the attempt was under way: report
        // that, not the low-level failure of the disposed socket.
        if (Volatile.Read(ref _closeVersion) != closeVersion)
            throw new IOException("the connection was closed while it was being established.");
        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    private int TimeoutMilliseconds => (int)Math.Clamp(Timeout * 1000.0, 1.0, int.MaxValue);

    public void Close()
    {
        lock (_sendLock)
        {
            Interlocked.Increment(ref _closeVersion);
            // A Connect that is still waiting for its TCP handshake keeps its
            // socket here; disposing it ends that wait now.
            Interlocked.Exchange(ref _pendingSocket, null)?.Dispose();
            var socket = Interlocked.Exchange(ref _socket, null);
            if (socket is null)
                return;
            try
            {
                socket.Shutdown(SocketShutdown.Both);
            }
            catch (SocketException)
            {
                // The peer may already be gone; closing is all that matters.
            }
            catch (ObjectDisposedException)
            {
            }

            socket.Dispose();
        }
    }

    public void Dispose() => Close();

    // ---- raw frames -------------------------------------------------------

    public void Send(byte[] frame)
    {
        lock (_sendLock)
        {
            var socket = _socket ?? throw new IOException("the game connection is closed.");
            try
            {
                var sent = 0;
                while (frame.Length > sent)
                {
                    var n = socket.Send(frame, sent, frame.Length - sent, SocketFlags.None);
                    if (n == 0)
                        throw new IOException("connection closed during send");
                    sent += n;
                }
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException or IOException)
            {
                // A failed send may already have put part of the frame on
                // the wire, which desynchronises the stream beyond repair.
                // Close instead of leaving a zombie socket that later
                // sends would keep scribbling half-frames onto.
                Close();
                throw;
            }
        }
    }

    /// <summary>Return the next (opcode, body); throws TimeoutException if nothing arrives.</summary>
    public (ushort Opcode, byte[] Body) Recv(double? timeout = null)
    {
        lock (_recvLock)
        {
            if (_queue.Count > 0)
                return _queue.Dequeue();

            var socket = _socket ?? throw new IOException("the game connection is closed.");
            var deadline = Monotonic.Now + (timeout ?? Timeout);
            while (_queue.Count == 0)
            {
                var left = deadline - Monotonic.Now;
                if (left <= 0)
                    throw new TimeoutException("no frame received in time");
                int read;
                try
                {
                    socket.ReceiveTimeout = (int)Math.Clamp(left * 1000.0, 1.0, int.MaxValue);
                    read = socket.Receive(_recvBuffer, SocketFlags.None);
                }
                catch (SocketException exception) when (exception.SocketErrorCode is SocketError.TimedOut
                                                           or SocketError.WouldBlock)
                {
                    throw new TimeoutException("no frame received in time");
                }
                catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
                {
                    // Close()/Dispose() from another thread while Receive is
                    // blocked, or a reset by the remote peer: surface this as
                    // the documented closed-connection error (which KeepAlive
                    // and the reader loop already catch) instead of leaking a
                    // raw Socket/ObjectDisposed exception.
                    throw new ServerClosedException("server closed the connection");
                }

                if (read == 0)
                    throw new ServerClosedException("server closed the connection");
                List<(ushort Opcode, byte[] Body)> frames;
                try
                {
                    frames = _reader.Feed(_recvBuffer.AsSpan(0, read));
                }
                catch (ProtocolError exception)
                {
                    // A desynchronised frame stream cannot be resynchronised:
                    // close cleanly and surface an IOException (which the
                    // reader thread already handles) instead of letting a
                    // ProtocolError escape and kill the process.
                    Close();
                    throw new IOException($"game frame stream desynchronised: {exception.Message}", exception);
                }
                Expand(frames);
            }

            return _queue.Dequeue();
        }
    }

    /// <summary>
    /// Unwrap COMPRESS_PACKAGE containers so callers see the real frames.
    /// Almost everything the server sends after enterGame travels inside 0x04B3,
    /// so without this the client would look like it is receiving nothing.
    /// A container that fails to unpack is queued as-is instead of being lost.
    /// </summary>
    private void Expand(List<(ushort Opcode, byte[] Body)> frames)
    {
        foreach (var (opcode, body) in frames)
        {
            if (opcode != Protocol.CompressPackage)
            {
                _queue.Enqueue((opcode, body));
                NotifyFrame(opcode, body);
                continue;
            }

            Packages++;
            List<(ushort Opcode, byte[] Body)> inner;
            try
            {
                inner = Protocol.UnpackPackage(body, out _);
            }
            catch (ProtocolError)
            {
                PackageErrors++;
                _queue.Enqueue((opcode, body));
                continue;
            }

            PackageFrames += inner.Count;
            foreach (var entry in inner)
            {
                _queue.Enqueue(entry);
            }

            foreach (var (innerOpcode, innerBody) in inner)
            {
                NotifyFrame(innerOpcode, innerBody);
            }
        }
    }

    /// <summary>
    /// Run the passive observers (Learn + OnFrame) for one frame. A failure
    /// here must never abort the batch: the frame is already queued for the
    /// caller, and later frames in the same chunk still deserve their callbacks.
    /// </summary>
    private void NotifyFrame(ushort opcode, byte[] body)
    {
        try
        {
            Learn(opcode, body);
        }
        catch (Exception)
        {
            // Learning is best-effort; a malformed push must not lose the rest.
        }

        try
        {
            OnFrame?.Invoke(opcode, body);
        }
        catch (Exception)
        {
            // OnFrame is a passive observer; its failure must not abort Recv
            // or skip the remaining frames' callbacks.
        }
    }

    /// <summary>Wait for a specific opcode; other frames (state-sync pushes) are returned in skipped.</summary>
    public (byte[] Body, List<(ushort Opcode, byte[] Body)> Skipped) WaitFor(ushort opcode, double? timeout = null)
    {
        var skipped = new List<(ushort, byte[])>();
        var deadline = Monotonic.Now + (timeout ?? Timeout);
        while (true)
        {
            var (op, body) = Recv(Math.Max(0.0, deadline - Monotonic.Now));
            if (op == opcode)
                return (body, skipped);
            skipped.Add((op, body));
        }
    }

    // ---- high-level calls -------------------------------------------------

    /// <summary>
    /// Extract known values from the server's world pushes.
    /// 'army id' is the 48-bit id the client also echoes in its march requests
    /// (0x2790 f3); the server states it in 0x2EEF f1 and again inside the
    /// 0x298D sync-entities notice. 0x2870 is only a mock-server convenience.
    /// </summary>
    private void Learn(ushort opcode, byte[] body)
    {
        if (body.Length == 0)
            return;
        var armyField = opcode switch
        {
            0x2870 => 1,         // mock server shortcut
            0x2BBB => 1,         // G2ClintoRegionNotice
            0x2EEF => 1,         // Gs2ClguildCaptrueActiveBuildingNotice
            0x288B => 3,         // Gs2ClguildTempleAndPassReply
            0x298D => 3,         // Gs2ClsyncEntitiesDataNotice
            _ => -1
        };
        if (armyField < 0)
            return;
        List<PbField> fields;
        try
        {
            fields = Protocol.Parse(body);
        }
        catch (ProtocolError)
        {
            return;
        }

        var value = Protocol.Get(fields, armyField);
        if (value is { IsVarint: true } && value.Varint > (1UL << 40))
            ArmyId = value.Varint;
    }

    /// <param name="armyTimeout">
    /// Seconds to wait for the world pushes that follow the enter-game request
    /// (default 60; the wait also ends at the first quiet second).
    /// </param>
    public string? Login(ulong playerId, string sessionToken, string deviceId, string? version = null,
        double? armyTimeout = null)
    {
        Send(Protocol.BuildLogin(playerId, sessionToken, deviceId, version));
        var (body, _) = WaitFor(Protocol.LoginAck);
        // MsgGS2CLLoginReply is {ServerVersion(3), ErrorCode(99)} per the
        // game's own layout: a non-zero
        var loginReply = Protocol.ParseGsLoginReply(body);
        Build = loginReply.ServerVersion;
        LoginError = loginReply.ErrorCode;
        // ErrorCode means the login itself was refused - report it, do not
        // blindly continue into the world. The caller reads LoginError.
        if (LoginError is { } loginError && loginError != 0)
            return Build;
        // The REAL client asks to enter the game within ~30ms. Without it the
        // server never sends the world and eventually drops the connection.
        Send(Protocol.BuildEnterGame());
        // Collect the pushes that follow and learn the army id if announced.
        var deadline = Monotonic.Now + (armyTimeout ?? 60.0);
        try
        {
            while (ArmyId is null && Monotonic.Now < deadline)
            {
                var (op, b) = Recv(1.0);
                Learn(op, b);
            }
        }
        catch (TimeoutException)
        {
            // The server did not announce an army id yet; the caller still
            // completes the full world handshake, which keeps learning it
            // from the pushes it drains.
        }

        return Build;
    }

    /// <summary>
    /// Wait for the world, then send the novice-record request.
    /// With burst=false only the novice-record step is done.
    /// </summary>
    public HandshakeResult Handshake(ulong configVersion = 10112001, double timeout = 8.0, double quiet = 0.6,
        bool burst = false, ulong? playerId = null, ulong? guildId = null, string? publicIp = null,
        Action<string>? log = null)
    {
        void Say(string message) => log?.Invoke(message);
        var stats = new Dictionary<int, int>();
        var deadline = Monotonic.Now + timeout;

        // Phase A: drain pushes until a quiet gap (the real client waited ~1.2s)
        var last = Monotonic.Now;
        while (Monotonic.Now - last < quiet && Monotonic.Now < deadline)
        {
            (ushort Opcode, byte[] Body) frame;
            try
            {
                // Wait only as long as the quiet gap still needs. Until the
                // gap, the whole remaining timeout was waited for whenever
                // the server had already said everything: ten idle seconds
                // on every connect.
                frame = Recv(Math.Min(quiet - (Monotonic.Now - last), deadline - Monotonic.Now));
            }
            catch (TimeoutException)
            {
                break;
            }

            stats[frame.Opcode] = stats.GetValueOrDefault(frame.Opcode) + 1;
            Learn(frame.Opcode, frame.Body);
            last = Monotonic.Now;
        }

        // Phase B: novice-record request (0x2C96)
        Send(Protocol.BuildNoviceRecord(configVersion));
        Say($"[handshake] sent NOVICE_RECORD guide_id={configVersion}");
        var gotAck = false;
        try
        {
            var (body, _) = WaitFor(
                Protocol.NoviceRecordAck, 3.0);
            gotAck = true;
            var fields = Protocol.Parse(body);
            // MsgGS2CLNoviceRecordReply is {GuideId(1), ErrorCode(99)}.
            Say($"[handshake] NOVICE_RECORD_ACK guide_id={Protocol.GetVarint(fields, Protocol.LayoutField("MsgGS2CLNoviceRecordReply", "GuideId", 1))} " +
                $"error={Protocol.GetVarint(fields, Protocol.LayoutField("MsgGS2CLNoviceRecordReply", "ErrorCode", 99))}");
        }
        catch (Exception exception) when (exception is TimeoutException or ProtocolError)
        {
            // A garbled ack must degrade like a missing one, not abort setup.
            Say("[handshake] no NOVICE_RECORD_ACK within 3s (continuing)");
        }

        // Phase C: the startup burst (only if asked; the real client sends it)
        if (burst)
        {
            var frames = Protocol.StartupBurst(ArmyId, guildId, playerId, publicIp);
            Send(frames);
            Say($"[handshake] sent startup burst ({frames.Length} bytes)");
        }

        // Phase D: brief drain of whatever follows
        var end = Monotonic.Now + 0.5;
        while (Monotonic.Now < end)
        {
            try
            {
                var (op, body) = Recv(end - Monotonic.Now);
                stats[op] = stats.GetValueOrDefault(op) + 1;
                Learn(op, body);
            }
            catch (TimeoutException)
            {
                break;
            }
        }

        return new HandshakeResult(ArmyId, gotAck, stats, Packages, PackageFrames, PackageErrors);
    }

    /// <summary>
    /// Hold the connection open like the real client: drain server pushes
    /// continuously, send PING every pingInterval seconds and answer a
    /// server-side PING with PONG if one ever arrives.
    /// </summary>
    public Dictionary<string, int> KeepAlive(double seconds, double pingInterval = 15.0,
        Action<ushort, byte[]>? onFrame = null)
    {
        var stats = new Dictionary<string, int>();
        void Bump(string key) => stats[key] = stats.GetValueOrDefault(key) + 1;

        var end = Monotonic.Now + seconds;
        var nextPing = Monotonic.Now + Math.Min(pingInterval, seconds);
        while (Monotonic.Now < end)
        {
            var now = Monotonic.Now;
            if (now >= nextPing)
            {
                Send(Protocol.BuildPing());
                Bump("ping_sent");
                nextPing = now + pingInterval;
            }

            (ushort Opcode, byte[] Body) frame;
            try
            {
                frame = Recv(Math.Min(0.5, Math.Max(0.05, end - now)));
            }
            catch (TimeoutException)
            {
                continue;
            }
            catch (ServerClosedException)
            {
                Bump("closed");
                break;
            }

            Bump(frame.Opcode.ToString());
            if (frame.Opcode == Protocol.Ping)
            {
                Send(Protocol.BuildPong());
                Bump("pong_sent");
            }

            if (frame.Opcode == Protocol.Pong)
            {
                Bump("pong_seen");
            }

            Learn(frame.Opcode, frame.Body);
            onFrame?.Invoke(frame.Opcode, frame.Body);
        }

        return stats;
    }

    public double Ping()
    {
        var start = Monotonic.Now;
        Send(Protocol.BuildPing());
        WaitFor(Protocol.Pong);
        return (Monotonic.Now - start) * 1000.0;
    }

    // ---- movement helpers -------------------------------------------------

    private byte[] MoveFrame(byte[] frame)
    {
        Send(frame);
        return WaitFor(Protocol.MoveAck).Body;
    }

    public byte[] Move(long x, long y, ulong? armyId = null) =>
        MoveFrame(Protocol.MoveSimple(x, y, armyId ?? ArmyId ?? 0));

    public byte[] MoveToTarget(long x, long y, ulong targetId, ulong? armyId = null) =>
        MoveFrame(Protocol.MoveToTarget(x, y, targetId, armyId ?? ArmyId ?? 0));

    public byte[] ReturnToShelter(ulong? armyId = null) =>
        MoveFrame(Protocol.ReturnToShelter(armyId ?? ArmyId ?? 0));
}

/// <summary>Summary of one handshake run.</summary>
public sealed class HandshakeResult
{
    public HandshakeResult(ulong? armyId, bool configAck, Dictionary<int, int> frames, int packages,
        int packageFrames, int packageErrors)
    {
        ArmyId = armyId;
        ConfigAck = configAck;
        Frames = frames;
        Packages = packages;
        PackageFrames = packageFrames;
        PackageErrors = packageErrors;
    }

    public ulong? ArmyId { get; }
    public bool ConfigAck { get; }
    public Dictionary<int, int> Frames { get; }
    public int Packages { get; }
    public int PackageFrames { get; }
    public int PackageErrors { get; }
}
