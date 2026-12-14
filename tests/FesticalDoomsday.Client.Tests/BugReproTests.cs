using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Updates;
using FesticalDoomsday.Client.Views;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// Reproduction tests for bugs found in the full-project audit. Each test
/// pins the contract the fix must restore (mostly: corrupt runtime data must
/// surface as InvalidDataException, which is the only exception type the
/// catalog/GrowUP callers catch and degrade on).
/// </summary>
public class BugReproTests
{
    private static ScienceTechnology Tech(uint id) => new(id, 0, 10, 0, "tech");

    private static ScienceLevelRule Level(uint techId, uint level) =>
        new(techId, level, [], 1001, 1, [], 60);

    [Fact]
    public void ScienceCatalog_DuplicateTechnologyId_ThrowsInvalidData()
    {
        Assert.Throws<InvalidDataException>(() =>
            new ScienceCatalog(1001, [Tech(1), Tech(1)], [Level(1, 1)]));
    }

    [Fact]
    public void ScienceCatalog_DuplicateLevelRule_ThrowsInvalidData()
    {
        Assert.Throws<InvalidDataException>(() =>
            new ScienceCatalog(1001, [Tech(1)], [Level(1, 1), Level(1, 1)]));
    }

    [Fact]
    public void ScienceCatalog_NullEntries_ThrowInvalidData()
    {
        Assert.Throws<InvalidDataException>(() =>
            new ScienceCatalog(1001, [null!], [Level(1, 1)]));
        Assert.Throws<InvalidDataException>(() =>
            new ScienceCatalog(1001, [Tech(1)], [null!]));
        Assert.Throws<InvalidDataException>(() =>
            new ScienceCatalog(1001, [new ScienceTechnology(1, 0, 1, 0, null!)], [Level(1, 1)]));
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"labBuildingId":1001,"technologies":[{"id":1,"index":0,"maxLevel":1,"switchCd":0,"name":"t"}],"levels":[{"id":1,"level":1,"requires":[["x",1]],"reqBuildingId":1001,"reqBuildingLevel":1,"resources":[],"timeSeconds":1}]}""")]
    [InlineData("""{"schemaVersion":1,"labBuildingId":1001,"technologies":[{"index":0},{"index":1}],"levels":[{"id":1,"level":1}]}""")]
    public void ScienceCatalog_LoadMalformedEntries_ThrowsInvalidData(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), "science-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        try
        {
            Assert.Throws<InvalidDataException>(() => ScienceCatalog.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CityGrowthPlanner_QueueUnknownAtMaxLevel_DoesNotWrapNextLevelToZero()
    {
        var catalog = new CityGrowthCatalog(
            1,
            [new CityBuildingLevelRule(1000, 1, 0, [], [], 2, "city_name1000")],
            new Dictionary<uint, string>());
        var snapshot = new CityInfoSnapshot
        {
            Buildings = [new CityBuildingInfo(1, 1000, uint.MaxValue, 0, 0)],
            Works = [],
            CityKnown = true,
            QueueKnown = false,
            ErrorCode = 0
        };

        var recommendation = CityGrowthPlanner.RecommendNext(
            snapshot, new CityResourceBalances(0, 0, 0, 0), catalog);

        Assert.NotNull(recommendation);
        Assert.Equal("queue_unknown", recommendation!.Status);
        // NextLevel must not wrap to 0: it saturates at the current level.
        Assert.Equal(uint.MaxValue, recommendation.NextLevel);
        Assert.Equal(uint.MaxValue, recommendation.TargetLevel);
    }

    [Fact]
    public void FVarint_MaxFieldNumber_RoundTripsThroughParse()
    {
        // Protobuf field numbers go up to 2^29-1; (num << 3) in int32 wraps
        // negative there and the tag becomes garbage the parser rejects.
        var fields = Protocol.Parse(Protocol.FVarint(536870911, 1));
        Assert.Equal(536870911, Assert.Single(fields).Number);
    }

    [Fact]
    public void ParseItemUseReply_NegativeErrorCode_SurfacesAsMinusOne()
    {
        // A protobuf int32 of -1 is the 10-byte sign-extended varint ulong.MaxValue.
        var reply = Protocol.ParseItemUseReply(Protocol.Concat(
            Protocol.FVarint(1, 5), Protocol.FVarint(2, 1), Protocol.FVarint(99, ulong.MaxValue)));
        Assert.Equal(-1, reply.ErrorCode);
    }

    [Fact]
    public void ParseGuildGiftClaimReply_ErrorCodeWrappingToZero_IsRejectedNotSuccess()
    {
        // ErrorCode 2^32 must not truncate to 0 (false success).
        Assert.Throws<ProtocolError>(() => Protocol.ParseGuildGiftClaimReply(
            Protocol.FVarint(99, 4294967296UL)));
    }

    [Fact]
    public void ParseAllItemNotice_ItemIdWrappingUint32_IsSkippedNotAliased()
    {
        var info = Protocol.Concat(Protocol.FVarint(1, 4294967301UL), Protocol.FVarint(2, 3));
        var items = Protocol.ParseAllItemNotice(Protocol.FMsg(1, info));
        Assert.Empty(items);
    }

    [Fact]
    public void ProtocolLayout_Load_NonObjectRoot_ReturnsFalseInsteadOfThrowing()
    {
#pragma warning disable CA1416 // test-only path, same pattern as other tests
        var path = Path.Combine(Path.GetTempPath(), "layout-" + Guid.NewGuid().ToString("N") + ".json");
#pragma warning restore CA1416
        File.WriteAllText(path, "// client-version: v1\n[]");
        try
        {
            Assert.False(ProtocolLayout.Load(path, "v1"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TransportNormalizeDigits_MapsPersianAndArabicDigits()
    {
        Assert.Equal("1234", TransportWindow.NormalizeDigits("۱۲۳۴"));
        Assert.Equal("567", TransportWindow.NormalizeDigits("٥٦٧"));
    }

    [Fact]
    public async Task GameClient_DisposeDuringBlockedRecv_SurfacesServerClosed()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(() =>
        {
            try { listener.AcceptTcpClient(); Thread.Sleep(5000); }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException) { }
        });

        GameClient? client = null;
        try
        {
            client = new GameClient("127.0.0.1", port, 2.0);
            client.Connect();
            Exception? recvFailure = null;
            var recvTask = Task.Run(() =>
            {
                try { client!.Recv(30.0); }
                catch (Exception exception) { recvFailure = exception; }
            });
            await Task.Delay(300);
            client.Dispose();
            var finished = await Task.WhenAny(recvTask, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.Same(recvTask, finished);
            Assert.IsAssignableFrom<IOException>(recvFailure);
        }
        finally
        {
            client?.Dispose();
            listener.Stop();
            await Task.WhenAny(server, Task.Delay(TimeSpan.FromSeconds(6)));
        }
    }

    [Fact]
    public void ProtocolLayoutRegistry_NewMallFetchTaskRewardReply_IncludesTaskId()
    {
        // The message is registered twice; the second registration used to
        // win and silently drop the validated TaskId field.
        var fields = ProtocolLayoutRegistry.FollowedFields["MsgGS2CLNewMallFetchTaskRewardReply"];
        Assert.Equal(2, fields["TaskId"]);
    }

    [Fact]
    public void OpcodeTable_FingerprintRuntimeDoesNotBeatVersionedCompiled()
    {
        var path = Path.Combine(Path.GetTempPath(), "opcodes-" + Guid.NewGuid().ToString("N") + ".json");
        var fingerprint = "fingerprint:" + new string('a', 64);
        File.WriteAllText(path,
            $"// client-version: {fingerprint}\n" +
            "{\"schemaVersion\":1,\"clientVersion\":\"" + fingerprint + "\",\"opcodes\":{\"1\":\"RuntimeName\"}}");
        try
        {
            var defaults = new Dictionary<int, string> { [1] = "CompiledName" };
            var result = OpcodeTable.Load(path, defaults, "9.9.9");
            Assert.False(result.LoadedRuntimeData);
            Assert.Equal("CompiledName", result.Names[1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OpcodeTable_FingerprintRuntimeBeatsUnversionedCompiled()
    {
        var path = Path.Combine(Path.GetTempPath(), "opcodes-" + Guid.NewGuid().ToString("N") + ".json");
        var fingerprint = "fingerprint:" + new string('b', 64);
        File.WriteAllText(path,
            $"// client-version: {fingerprint}\n" +
            "{\"schemaVersion\":1,\"clientVersion\":\"" + fingerprint + "\",\"opcodes\":{\"1\":\"Name\"}}");
        try
        {
            var defaults = new Dictionary<int, string> { [1] = "CompiledName" };
            var result = OpcodeTable.Load(path, defaults, "unknown");
            Assert.True(result.LoadedRuntimeData);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AutoFarmPlanStore_LookupIsCaseInsensitiveOnWindows()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var directory = Path.Combine(Path.GetTempPath(), "autofarm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var storePath = Path.Combine(directory, "autofarm.json");
            var store = new AutoFarmPlanStore(storePath);
            var settings = new AutoFarmSettings { Enabled = true };
            store.Save(AutoFarmPlanStore.KeyFor(Path.Combine(directory, "Account.JSON")), settings);

            var loaded = new AutoFarmSettings();
            Assert.True(store.LoadInto(AutoFarmPlanStore.KeyFor(Path.Combine(directory, "account.json")), loaded));
            Assert.True(loaded.Enabled);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AccountStore_TransientLockDoesNotPoisonLaterSaves()
    {
        var directory = Path.Combine(Path.GetTempPath(), "acctstore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var registryPath = Path.Combine(directory, "accounts.json");
        File.WriteAllText(registryPath, "{\"CaptureFiles\":[]}");
        try
        {
            var store = new AccountStore(registryPath);
            using (new FileStream(registryPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Empty(store.Load());
            }

            // The lock is gone: Save must re-read and proceed instead of
            // throwing for the rest of the process lifetime.
            store.Save([]);
            Assert.True(File.Exists(registryPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GameClientLocator_SelectedContentsFolderIsAccepted()
    {
        var root = Path.Combine(Path.GetTempPath(), "game-" + Guid.NewGuid().ToString("N"));
        var contents = Path.Combine(root, "Doomsday.app", "Contents");
        var metadataDir = Path.Combine(contents, "Data", "il2cpp_data", "Metadata");
        Directory.CreateDirectory(metadataDir);
        File.WriteAllText(Path.Combine(contents, "GameAssembly.dylib"), "x");
        File.WriteAllText(Path.Combine(contents, "GameAssembly.dll"), "x");
        File.WriteAllText(Path.Combine(metadataDir, "global-metadata.dat"), "x");
        try
        {
            var result = await new GameClientLocator().LocateAsync(contents);
            Assert.True(result.Succeeded, result.Error?.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void IsNumericAmount_RejectsNonAsciiDigits()
    {
        var method = typeof(CatalogExtractors).GetMethod(
            "IsNumericAmount", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        Assert.False((bool)method!.Invoke(null, ["۱۲۳"])!);
        Assert.True((bool)method.Invoke(null, ["1,250"])!);
    }

    // ---- BackendService step-reply correlation (reflection harness) ----

    private static readonly Type BackendAccountType =
        typeof(BackendService).GetNestedType("Account", BindingFlags.NonPublic)!;

    private static object NewBackendAccount()
    {
        var ctor = BackendAccountType.GetConstructors()
            .Single(c => c.GetParameters().Length == 3);
        Action<string, string?, System.Text.Json.Nodes.JsonObject?> emit = static (_, _, _) => { };
        return ctor.Invoke(["bugrepro-test-account.json", emit, null]);
    }

    private static void SetBackendField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(target, value);

    private static object? GetBackendField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(target);

    private static object? InvokeBackend(object target, string name, params object?[] args)
    {
        var method = target.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Single(m => m.Name == name && !m.IsGenericMethod && m.GetParameters().Length == args.Length);
        try
        {
            return method.Invoke(target, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }

    private static object MakeGiftReply(int errorCode, int claimed, uint activityId, uint subId, uint type, string kind)
    {
        var replyType = BackendAccountType.GetNestedType("GiftStepReply", BindingFlags.NonPublic)!;
        var kindType = BackendAccountType.GetNestedType("GiftStepKind", BindingFlags.NonPublic)!;
        var ctor = replyType.GetConstructors().Single();
        return ctor.Invoke([errorCode, claimed, activityId, subId, type, Enum.Parse(kindType, kind)]);
    }

    private static Delegate MakeGiftPredicate(uint expectedType)
    {
        var replyType = BackendAccountType.GetNestedType("GiftStepReply", BindingFlags.NonPublic)!;
        var kindType = BackendAccountType.GetNestedType("GiftStepKind", BindingFlags.NonPublic)!;
        var reply = System.Linq.Expressions.Expression.Parameter(replyType, "reply");
        var body = System.Linq.Expressions.Expression.AndAlso(
            System.Linq.Expressions.Expression.Equal(
                System.Linq.Expressions.Expression.Property(reply, "Kind"),
                System.Linq.Expressions.Expression.Constant(Enum.Parse(kindType, "GiftClaimAll"), kindType)),
            System.Linq.Expressions.Expression.Equal(
                System.Linq.Expressions.Expression.Property(reply, "Type"),
                System.Linq.Expressions.Expression.Constant(expectedType, typeof(uint))));
        return System.Linq.Expressions.Expression.Lambda(
            typeof(Func<,>).MakeGenericType(replyType, typeof(bool)), body, reply).Compile();
    }

    private static object MakeTcs(Type resultType) =>
        Activator.CreateInstance(typeof(TaskCompletionSource<>).MakeGenericType(resultType))!;

    private static bool TcsCompleted(object tcs) =>
        (bool)tcs.GetType().GetProperty("Task")!.GetValue(tcs)!.GetType().GetProperty("IsCompleted")!.GetValue(
            tcs.GetType().GetProperty("Task")!.GetValue(tcs))!;

    [Fact]
    public void GiftStep_LateReplyForPreviousStep_DoesNotCompleteCurrentAwait()
    {
        var account = NewBackendAccount();
        var tcs = MakeTcs(BackendAccountType.GetNestedType("GiftStepReply", BindingFlags.NonPublic)!);
        SetBackendField(account, "_giftStepPending", tcs);
        SetBackendField(account, "_giftStepMatches", MakeGiftPredicate(expectedType: 1));

        // Stale reply (different kind/type) must be dropped, await stays open.
        InvokeBackend(account, "CompleteGiftStep", MakeGiftReply(0, 99, 0, 0, 2, "GiftClaim"), false);
        Assert.False(TcsCompleted(tcs));

        // The matching reply completes it with its own payload.
        InvokeBackend(account, "CompleteGiftStep", MakeGiftReply(0, 7, 0, 0, 1, "GiftClaimAll"), false);
        Assert.True(TcsCompleted(tcs));
    }

    [Fact]
    public void AllianceTechStep_LateDonateReply_DoesNotCompleteInfoAwait()
    {
        var account = NewBackendAccount();
        var replyType = BackendAccountType.GetNestedType("AllianceTechStepReply", BindingFlags.NonPublic)!;
        var tcs = MakeTcs(replyType);
        SetBackendField(account, "_techStepPending", tcs);

        // Predicate: accept only info-shaped replies (Donate is null).
        var replyParam = System.Linq.Expressions.Expression.Parameter(replyType, "reply");
        var donateType = replyType.GetProperty("Donate")!.PropertyType;
        var body = System.Linq.Expressions.Expression.Equal(
            System.Linq.Expressions.Expression.Property(replyParam, "Donate"),
            System.Linq.Expressions.Expression.Constant(null, donateType));
        var predicate = System.Linq.Expressions.Expression.Lambda(
            typeof(Func<,>).MakeGenericType(replyType, typeof(bool)), body, replyParam).Compile();
        SetBackendField(account, "_techStepMatches", predicate);

        var ctor = replyType.GetConstructors().Single();
        var donate = new GuildTechDonateReplyResult(5, 0, null, null, null, 0, 1, 0);
        InvokeBackend(account, "CompleteAllianceTechStep", ctor.Invoke([0, donate, null]), false);
        Assert.False(TcsCompleted(tcs));

        InvokeBackend(account, "CompleteAllianceTechStep", ctor.Invoke([0, null, null]), false);
        Assert.True(TcsCompleted(tcs));
    }

    [Fact]
    public async Task EnqueueGiftCollect_WhilePassRunning_DoesNotOverwriteItsCompletion()
    {
        var account = NewBackendAccount();
        var outcomeType = BackendAccountType.GetNestedType("GiftCollectOutcome", BindingFlags.NonPublic | BindingFlags.Public)!;
        var running = MakeTcs(outcomeType);
        SetBackendField(account, "_giftCollectTcs", running);

        var call = Task.Run(() => InvokeBackend(account, "EnqueueGiftCollect", 0));
        var finished = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(call, finished);
        Assert.Null(await call);
        Assert.Same(running, GetBackendField(account, "_giftCollectTcs"));
    }

    private static CreateMarchResult March(ulong entityId) =>
        new() { ErrorCode = 0, MarchIndex = entityId, MarchEntityId = entityId };

    [Fact]
    public void FarmReplyGate_LateReplyAfterTimeout_IsDiscardedBeforeNextDispatchReply()
    {
        var gate = new FarmReplyGate();
        gate.ExpectStale();
        gate.Enqueue(March(111)); // late reply of the timed-out dispatch
        gate.Enqueue(March(222)); // genuine reply of the next dispatch

        var reply = gate.AwaitNext(TimeSpan.FromSeconds(5));
        Assert.Equal(222UL, reply?.MarchEntityId);
    }

    [Fact]
    public void FarmReplyGate_StaleReplyDrainedBeforeSend_DoesNotSkipGenuineReply()
    {
        var gate = new FarmReplyGate();
        gate.ExpectStale();
        gate.Enqueue(March(111));
        Assert.Equal(1, gate.DiscardStale());

        gate.Enqueue(March(222));
        var reply = gate.AwaitNext(TimeSpan.FromSeconds(5));
        Assert.Equal(222UL, reply?.MarchEntityId);
    }

    [Fact]
    public void ReadStreams_DecimalSequenceNumbers_ReassemblesContiguousRun()
    {
        string tshark;
        try
        {
            tshark = LiveCapture.FindTshark();
        }
        catch (FileNotFoundException)
        {
            return; // tshark not installed on this machine: nothing to verify
        }

        var path = Path.Combine(Path.GetTempPath(), "seq-" + Guid.NewGuid().ToString("N") + ".pcap");
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(0xa1b2c3d4u); // pcap magic (little-endian file)
                writer.Write((ushort)2);
                writer.Write((ushort)4);
                writer.Write(0);
                writer.Write(0);
                writer.Write(65535u);
                writer.Write(1u); // LINKTYPE_ETHERNET
                WriteSegment(writer, 1000000009u, "HELLO_"u8);
                WriteSegment(writer, 1000000015u, "WORLD!"u8);
            }

            var streams = LiveCapture.ReadStreams(tshark, path);
            var tcpStream = Assert.Single(streams.Values);
            var run = Assert.Single(tcpStream.RunsA);
            Assert.Equal("HELLO_WORLD!", System.Text.Encoding.ASCII.GetString(run));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static void WriteSegment(BinaryWriter writer, uint seq, ReadOnlySpan<byte> payload)
    {
        var packet = new byte[14 + 20 + 20 + payload.Length];
        // Ethernet: dst, src, ethertype IPv4
        packet[12] = 0x08;
        packet[13] = 0x00;
        // IPv4 header
        var ip = packet.AsSpan(14);
        ip[0] = 0x45;
        var totalLength = 20 + 20 + payload.Length;
        ip[2] = (byte)(totalLength >> 8);
        ip[3] = (byte)totalLength;
        ip[8] = 64;
        ip[9] = 6;
        ip[12] = 10; ip[13] = 0; ip[14] = 0; ip[15] = 1;
        ip[16] = 10; ip[17] = 0; ip[18] = 0; ip[19] = 2;
        // TCP header
        var tcp = packet.AsSpan(34);
        tcp[0] = 0x04; tcp[1] = 0xD2; // sport 1234
        tcp[2] = 0x16; tcp[3] = 0x2E; // dport 5678
        tcp[4] = (byte)(seq >> 24);
        tcp[5] = (byte)(seq >> 16);
        tcp[6] = (byte)(seq >> 8);
        tcp[7] = (byte)seq;
        tcp[12] = 0x50; // data offset 5*4
        tcp[13] = 0x18; // PSH+ACK
        tcp[14] = 0xFF; tcp[15] = 0xFF;
        payload.CopyTo(packet.AsSpan(54));
        writer.Write(0u);
        writer.Write(0u);
        writer.Write((uint)packet.Length);
        writer.Write((uint)packet.Length);
        writer.Write(packet);
    }

    [Fact]
    public void Localizer_PersianVersionTip_MentionsCurrentVersion()
    {
        var localizer = new Localizer();
        localizer.SetLanguage(true);

        Assert.Contains("4.1.0", localizer["VersionTip"]);
        Assert.Contains("4.1.0", localizer["Version"]);
    }
}
