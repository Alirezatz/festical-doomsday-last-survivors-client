using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Updates;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// Section A regressions: untrusted wire bytes (field numbers, nested
/// messages, package containers, login replies), runtime layout bounds,
/// send-failure socket state, tshark streaming failure handling, and the
/// EdgeRoute fallback candidate filter.
/// </summary>
public class SectionAProtocolTransportTests
{
    private static byte[] FieldWithNumber(ulong fieldNumber)
    {
        // Length-delimited field carrying one byte.
        return Protocol.Concat(
            Protocol.EncVarint((fieldNumber << 3) | 2UL),
            Protocol.EncVarint(1),
            new byte[] { 0xAB });
    }

    [Fact]
    public void Parse_AcceptsMaximumProtobufFieldNumber()
    {
        var fields = Protocol.Parse(FieldWithNumber(536_870_911UL));
        Assert.Equal(536_870_911, Assert.Single(fields).Number);
    }

    [Theory]
    [InlineData(536_870_912UL)]
    [InlineData((1UL << 32) | 5UL)]
    [InlineData((1UL << 40) | 7UL)]
    public void Parse_RejectsFieldNumbersAboveProtobufMaximum(ulong fieldNumber)
    {
        // Above 2^29-1 the field number is not representable in a protobuf
        // tag; casting it to int truncates it and can alias a real field.
        Assert.Throws<ProtocolError>(() => Protocol.Parse(FieldWithNumber(fieldNumber)));
    }

    [Fact]
    public void Dump_TruncatesDeeplyNestedMessageWithoutStackOverflow()
    {
        var shallow = Protocol.FMsg(1, Protocol.FVarint(1, 42));
        Assert.Contains("f1 = 42", Protocol.Dump(shallow));

        var nested = Array.Empty<byte>();
        for (var depth = 0; depth < 2000; depth++)
            nested = Protocol.FBytes(1, nested);

        var dump = Protocol.Dump(nested);
        Assert.False(string.IsNullOrEmpty(dump));
        // Recursion stops at a bounded depth and the remainder is shown as
        // raw bytes instead of recursing until the stack overflows.
        Assert.Contains("bytes(", dump);
    }

    private static byte[] Package(byte[] payload, int count, int? declaredLength = null, byte[]? extraBody = null)
    {
        byte[] RawPackage()
        {
            var head = new byte[Protocol.PkgHeader];
            BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(0, 2), (ushort)(declaredLength ?? payload.Length));
            BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(2, 2), (ushort)count);
            BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(4, 2), Protocol.PkgRaw);
            BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(6, 2), 0);
            return Protocol.Concat(head, payload);
        }

        return extraBody is null ? RawPackage() : Protocol.Concat(RawPackage(), extraBody);
    }

    [Fact]
    public void UnpackPackage_AcceptsExactlyFormedPackage()
    {
        var frame = Protocol.Pack(0x1001, new byte[] { 1, 2, 3 });
        var frames = Protocol.UnpackPackage(Package(frame, 1), out var meta);
        Assert.Equal(1, meta.MessageCount);
        Assert.Equal(0x1001, Assert.Single(frames).Opcode);
    }

    [Fact]
    public void UnpackPackage_RejectsTrailingGarbageInsidePayload()
    {
        var frame = Protocol.Pack(0x1001, new byte[] { 1, 2, 3 });
        var payload = Protocol.Concat(frame, new byte[] { 0xFF });
        Assert.Throws<ProtocolError>(() => Protocol.UnpackPackage(Package(payload, 1), out _));
    }

    [Fact]
    public void UnpackPackage_RejectsIncompleteTrailingFrameInsidePayload()
    {
        // Header claims count 0 but the payload holds the start of a frame
        // that never completes: silently dropping it hides truncation.
        var payload = new byte[] { 100, 0, 1, 0, 7, 7 };
        Assert.Throws<ProtocolError>(() => Protocol.UnpackPackage(Package(payload, 0), out _));
    }

    [Fact]
    public void UnpackPackage_RejectsBodyLongerThanDeclaredPayload()
    {
        var frame = Protocol.Pack(0x1001, new byte[] { 1, 2, 3 });
        var body = Package(frame, 1, extraBody: new byte[] { 0xEE, 0xEE });
        Assert.Throws<ProtocolError>(() => Protocol.UnpackPackage(body, out _));
    }

    private static LsLoginReply LsReplyWithPort(ulong port)
    {
        var netAddress = Protocol.Concat(
            Protocol.FVarint(1, port),
            Protocol.FBytes(2, "40.0.0.8"));
        var body = Protocol.Concat(
            Protocol.FVarint(1, 777),
            Protocol.FMsg(2, netAddress),
            Protocol.FBytes(3, "sessiondata123"));
        return Protocol.ParseLsLoginReply(body);
    }

    [Fact]
    public void ParseLsLoginReply_IgnoresZeroNetPort()
    {
        Assert.Null(LsReplyWithPort(0).NetPort);
        Assert.Equal(11000, LsReplyWithPort(11000).NetPort);
    }

    private static string WriteLayoutFile(string messagesJson, string enumsJson)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "SectionAProtocolLayout-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path,
            "// client-version: 1.0\n" +
            "{\"schemaVersion\":1,\"clientVersion\":\"1.0\"," +
            $"\"messages\":{messagesJson},\"enums\":{enumsJson}}}");
        return path;
    }

    [Fact]
    public void ProtocolLayout_LoadDropsOutOfRangeMessageFieldNumbers()
    {
        var path = WriteLayoutFile(
            "{\"MsgCL2GSLoginRequest\":{\"PlayerId\":536870912}}", "{}");
        try
        {
            Assert.True(ProtocolLayout.Load(path, "1.0"));
            // The out-of-range entry must not take over: the compiled
            // default (1) stays in charge, so builders keep emitting a
            // parseable field 1 instead of wrapping to field 0.
            var field = ProtocolLayout.Field("MsgCL2GSLoginRequest", "PlayerId", 1);
            Assert.Equal(1, field);
            var reparsed = Protocol.Parse(Protocol.FVarint(field, 42));
            Assert.Equal(42UL, Assert.Single(reparsed).Varint);
        }
        finally
        {
            ProtocolLayout.ResetForTests();
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public void ProtocolLayout_LoadKeepsZeroAndNegativeEnumValues()
    {
        var path = WriteLayoutFile("{}", "{\"SomeEnum\":{\"Zero\":0,\"Neg\":-1,\"Pos\":5}}");
        try
        {
            Assert.True(ProtocolLayout.Load(path, "1.0"));
            Assert.Equal(0, ProtocolLayout.Enum("SomeEnum", "Zero", 999));
            Assert.Equal(-1, ProtocolLayout.Enum("SomeEnum", "Neg", 999));
            Assert.Equal(5, ProtocolLayout.Enum("SomeEnum", "Pos", 999));
        }
        finally
        {
            ProtocolLayout.ResetForTests();
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public void Protocol_EnumPropertiesFollowRuntimeLayoutRenumbering()
    {
        ProtocolLayout.InstallForTests(new ProtocolLayoutSnapshot(
            new Dictionary<string, IReadOnlyDictionary<string, int>>(),
            new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                ["IGG.Game.Data.Cache.Bag.BaseResType"] = new Dictionary<string, int>
                {
                    ["Food"] = 42
                },
                ["Protomsg.EntityType"] = new Dictionary<string, int>
                {
                    ["KEntityTypeCollect"] = 900
                },
                ["Protomsg.MarchCommandTarget"] = new Dictionary<string, int>
                {
                    ["KMarchCommandTargetCollect"] = 77
                }
            }));
        try
        {
            Assert.Equal(42u, Protocol.FoodSubType);
            Assert.Equal(900u, Protocol.CollectEntityKind);
            Assert.Equal(77UL, Protocol.MarchTargetCollect);
            // Members the layout does not carry keep their compiled defaults.
            Assert.Equal(4u, Protocol.WoodSubType);
            Assert.Equal(101u, Protocol.CastleEntityKind);
        }
        finally
        {
            ProtocolLayout.ResetForTests();
        }

        Assert.Equal(3u, Protocol.FoodSubType);
        Assert.Equal(103u, Protocol.CollectEntityKind);
    }

    [Fact]
    public void Pack_AndFrameReader_FollowRenumberedOpcodes()
    {
        var saved = new Dictionary<int, string>(Opcodes.Names);
        try
        {
            // Simulate a game update that renumbers Ping, LoginAck and one
            // startup-burst opcode in the runtime MsgType table.
            Opcodes.Names.Remove(Protocol.Ping);
            Opcodes.Names[0x9999] = "KMsgCl2GskeepLiveRequest";
            Opcodes.Names.Remove(Protocol.LoginAck);
            Opcodes.Names[0x9998] = "KMsgGs2ClloginReply";
            Opcodes.Names.Remove(0x3224);
            Opcodes.Names[0x9997] = "KMsgCl2GsteamBargainActivityDataRequest";
            ProtocolLayout.ResetForTests();
            ProtocolLayout.InstallForTests(new ProtocolLayoutSnapshot(
                new Dictionary<string, IReadOnlyDictionary<string, int>>(),
                new Dictionary<string, IReadOnlyDictionary<string, int>>()));

            // Send side: Pack translates the compiled constant by name.
            var packed = Protocol.Pack(Protocol.Ping, new byte[] { 1 });
            Assert.Equal(0x9999, BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(2, 2)));
            var burst = Protocol.Pack(0x3224);
            Assert.Equal(0x9997, BinaryPrimitives.ReadUInt16LittleEndian(burst.AsSpan(2, 2)));

            // Receive side: the packed frame round-trips back to the compiled
            // constant, and a hand-built wire frame is normalised the same way.
            Assert.Equal(Protocol.Ping,
                Assert.Single(new Protocol.FrameReader().Feed(packed)).Opcode);
            var wire = new byte[] { 6, 0, 0x98, 0x99, 7, 8 };
            Assert.Equal(Protocol.LoginAck,
                Assert.Single(new Protocol.FrameReader().Feed(wire)).Opcode);
        }
        finally
        {
            Opcodes.Names.Clear();
            foreach (var pair in saved)
                Opcodes.Names[pair.Key] = pair.Value;
            ProtocolLayout.ResetForTests();
        }
    }

    [Fact]
    public void GameClient_SendFailureClosesConnectionSoItCannotBeReused()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(() =>
        {
            try
            {
                var accepted = listener.AcceptTcpClient();
                Thread.Sleep(150);
                try { accepted.Client.LingerState = new LingerOption(true, 0); } catch (SocketException) { }
                accepted.Close();
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
            }
        });

        GameClient? client = null;
        try
        {
            client = new GameClient("127.0.0.1", port, 2.0);
            client.Connect();
            var frame = Protocol.Pack(0x1001, new byte[60000]);
            Exception? failure = null;
            for (var attempt = 0; attempt < 50 && failure is null; attempt++)
            {
                try
                {
                    client.Send(frame);
                    Thread.Sleep(25);
                }
                catch (Exception exception) when (exception is SocketException or IOException)
                {
                    failure = exception;
                }
            }

            Assert.NotNull(failure);
            // The failed send may have put a partial frame on the wire, so
            // the stream is desynchronised: the client must be closed, not
            // left usable for further sends/receives on a dead socket.
            var closed = Assert.Throws<IOException>(() => client.Send(frame));
            Assert.Contains("closed", closed.Message);
            Assert.Throws<IOException>(() => client.Recv(0.2));
        }
        finally
        {
            client?.Dispose();
            listener.Stop();
            server.Wait(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void TsharkRunStreaming_CallbackFailureAbortsProcessAndSurfacesError()
    {
        if (!OperatingSystem.IsWindows())
        {
            // The test project targets Windows; this harness needs PowerShell.
            return;
        }

        var powerShell = Path.Combine(
            Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powerShell))
        {
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        var lines = 0;
        var error = Assert.Throws<InvalidOperationException>(() =>
            Tshark.RunStreaming(powerShell, new[]
            {
                "-NoProfile", "-Command",
                "for($i=0;$i -lt 50000;$i++){ '0123456789' }"
            }, timeoutSeconds: 10, onLine: _ =>
            {
                if (Interlocked.Increment(ref lines) == 1)
                    throw new InvalidOperationException("boom-line");
            }));
        Assert.Equal("boom-line", error.Message);
        // The callback failure must abort the producer instead of letting
        // the reader stop draining stdout and burning the whole timeout.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(8),
            $"took {stopwatch.Elapsed} despite the callback failing on the first line");
    }

    [Fact]
    public async Task ResolveRoute_EncodedPrivateIpFallbackIsNotUsed()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepting = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    var accepted = await listener.AcceptTcpClientAsync();
                    accepted.Close();
                }
                catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
                {
                    break;
                }
            }
        });

        try
        {
            EdgeRoute.ClearRouteCache();
            // The hostname encodes 127.0.0.1. That fallback must obey the
            // same global-address rule as DNS answers for a named edge
            // host: a loopback listener must never win the route.
            await Assert.ThrowsAsync<RouteError>(() =>
                EdgeRoute.ResolveRouteAsync("127-0-0-1.example.com", port, timeout: 0.5));
        }
        finally
        {
            listener.Stop();
            await accepting;
        }
    }
}
