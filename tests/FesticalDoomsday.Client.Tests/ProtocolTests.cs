using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Updates;
using System.IO.Compression;
using System.IO;

namespace FesticalDoomsday.Client.Tests;

public class ProtocolTests
{
    [Fact]
    public void FrameReader_ReassemblesSplitFrames()
    {
        var frame = Protocol.Pack(0x1234, [1, 2, 3, 4]);
        var reader = new Protocol.FrameReader();

        Assert.Empty(reader.Feed(frame[..3]));
        var frames = reader.Feed(frame[3..]);

        Assert.Single(frames);
        Assert.Equal((ushort)0x1234, frames[0].Opcode);
        Assert.Equal([1, 2, 3, 4], frames[0].Body);
    }

    [Fact]
    public void Parse_DecodesVarintAndBytesFields()
    {
        var body = Protocol.Concat(
            Protocol.FVarint(1, 300),
            Protocol.FBytes(2, "hello"));

        var fields = Protocol.Parse(body);

        Assert.Equal(300UL, Assert.Single(fields, field => field.Number == 1).Varint);
        Assert.Equal("hello", Assert.Single(fields, field => field.Number == 2).Text());
    }

    [Fact]
    public void PackPackage_RoundTripsRawAndCompressedFrames()
    {
        byte[][] frames =
        [
            Protocol.Pack(0x1001, [1, 2, 3]),
            Protocol.Pack(0x1002, [4, 5, 6])
        ];

        foreach (var compress in new[] { false, true })
        {
            var package = Protocol.PackPackage(frames, compress);
            var reader = new Protocol.FrameReader();
            var outerFrame = Assert.Single(reader.Feed(package));
            Assert.Equal(Protocol.CompressPackage, outerFrame.Opcode);
            var unpacked = Protocol.UnpackPackage(outerFrame.Body, out var meta);

            Assert.Equal(2, meta.MessageCount);
            Assert.Equal(2, unpacked.Count);
            Assert.Equal((ushort)0x1001, unpacked[0].Opcode);
            Assert.Equal((ushort)0x1002, unpacked[1].Opcode);
        }
    }

    [Fact]
    public void UnpackPackage_RejectsInflatedPayloadOverProtocolLimit()
    {
        var raw = new byte[ushort.MaxValue + 1];
        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(raw);
            compressed = output.ToArray();
        }

        var head = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(0, 2), (ushort)compressed.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(2, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(4, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(6, 2), ushort.MaxValue);

        var body = Protocol.Concat(head, compressed);
        Assert.Throws<ProtocolError>(() => Protocol.UnpackPackage(body, out _));
    }

    [Fact]
    public void FrameReader_RejectsInvalidFrameLength()
    {
        var reader = new Protocol.FrameReader();
        var badFrame = new byte[] { 3, 0, 0x34, 0x12 };

        Assert.Throws<ProtocolError>(() => reader.Feed(badFrame));
    }

    [Fact]
    public void ParseCityInfoSnapshot_ReadsBuildingsAndBuildQueue()
    {
        var castle = Protocol.Concat(
            Protocol.FVarint(1, 100),
            Protocol.FVarint(2, CityGrowthPlanner.CastleBuildingType),
            Protocol.FVarint(3, 10),
            Protocol.FVarint(5, 1),
            Protocol.FVarint(8, 2));
        var tradingPost = Protocol.Concat(
            Protocol.FVarint(1, 101),
            Protocol.FVarint(2, Protocol.TradingPostBuildingType),
            Protocol.FVarint(3, 4));
        var city = Protocol.Concat(Protocol.FMsg(1, castle), Protocol.FMsg(1, tradingPost));
        var work = Protocol.Concat(
            Protocol.FVarint(1, 12),
            Protocol.FVarint(2, 100),
            Protocol.FVarint(3, 1_700_000_000),
            Protocol.FVarint(4, 1_700_003_600));
        var queue = Protocol.Concat(Protocol.FMsg(1, work), Protocol.FVarint(2, 1));
        var body = Protocol.Concat(Protocol.FBytes(1, city), Protocol.FBytes(2, queue));

        var snapshot = Protocol.ParseCityInfoSnapshot(body);

        Assert.Equal(2, snapshot.Buildings.Count);
        Assert.Equal(new CityBuildingInfo(100, CityGrowthPlanner.CastleBuildingType, 10, 1, 2),
            snapshot.Buildings[0]);
        Assert.Equal(new CityBuildingInfo(101, Protocol.TradingPostBuildingType, 4, 0, 0),
            snapshot.Buildings[1]);
        Assert.True(snapshot.QueueKnown);
        Assert.True(snapshot.SecondQueueOpen);
        Assert.Equal(new CityBuildWorkInfo(
                12, 100, 1_700_000_000, 1_700_003_600,
                Resources: Array.Empty<CityBuildWorkResource>()),
            Assert.Single(snapshot.Works));
        Assert.Equal((uint)0, Assert.Single(snapshot.QueueSlots).QueueIndex);

        var queueNotice = Protocol.ParseCityBuildQueueNotice(Protocol.FBytes(1, queue));
        Assert.True(queueNotice.Known);
        Assert.Equal(snapshot.Works, queueNotice.Works);
    }

    [Fact]
    public void ParseCityBuildQueue_PreservesIdleSlotsAndServerResources()
    {
        var resource = Protocol.Concat(
            Protocol.FVarint(1, 1),
            Protocol.FVarint(2, 3),
            Protocol.FVarint(3, 1200));
        var resourceSet = Protocol.FMsg(1, resource);
        var active = Protocol.Concat(
            Protocol.FVarint(1, 1),
            Protocol.FVarint(2, 100),
            Protocol.FVarint(3, 1_700_000_000),
            Protocol.FVarint(4, 1_700_003_600),
            Protocol.FVarint(6, 3600),
            Protocol.FMsg(7, resourceSet));
        var idle = Protocol.Concat(
            Protocol.FVarint(1, 2),
            Protocol.FVarint(5, 1_700_000_500));
        var queue = Protocol.Concat(
            Protocol.FMsg(1, active),
            Protocol.FMsg(1, idle),
            Protocol.FVarint(2, 1));

        var snapshot = Protocol.ParseCityBuildQueueNotice(Protocol.FBytes(1, queue));

        Assert.True(snapshot.Known);
        Assert.True(snapshot.SecondQueueOpen);
        Assert.Collection(snapshot.QueueSlots, _ => { }, _ => { });
        Assert.Single(snapshot.Works);
        Assert.Equal(0UL, snapshot.QueueSlots[1].BuildingId);
        Assert.Equal((uint)1, snapshot.QueueSlots[1].QueueIndex);
        Assert.Equal(1_700_000_500UL, snapshot.QueueSlots[1].ExpiredTime);
        Assert.Equal(new CityBuildWorkResource(1, 3, 1200),
            Assert.Single(snapshot.Works[0].Resources!));
        Assert.Equal((uint)0, snapshot.Works[0].QueueIndex);
    }

    [Fact]
    public void CityQueue_UsesFirstFreeUnlockedSlotIndex()
    {
        var snapshot = new CityInfoSnapshot
        {
            QueueKnown = true,
            QueueSlots =
            [
                new CityBuildWorkInfo(1, 100, 900, 1200, 0),
                new CityBuildWorkInfo(2, 0, 0, 0, 1, 900),
                new CityBuildWorkInfo(3, 0, 0, 0, 2, 1100)
            ]
        };

        Assert.Equal(2, snapshot.WorkerCount(1000));
        Assert.Equal(1, snapshot.IdleWorkerCount(1000));
        Assert.Equal((uint)2, snapshot.FirstFreeQueueIndex(1000));
        Assert.False(snapshot.WorkerCountKnown(1000));

        var secondQueueOpen = new CityInfoSnapshot
        {
            QueueSlots = snapshot.QueueSlots,
            SecondQueueOpen = true
        };
        Assert.Equal((uint)1, secondQueueOpen.FirstFreeQueueIndex(1000));
        Assert.True(secondQueueOpen.WorkerCountKnown(1000));
    }

    [Fact]
    public void ParseCityInfoSnapshot_DoesNotAssumeMissingQueueIsEmpty()
    {
        var building = Protocol.Concat(
            Protocol.FVarint(1, 100),
            Protocol.FVarint(2, CityGrowthPlanner.CastleBuildingType),
            Protocol.FVarint(3, 10));
        var city = Protocol.FMsg(1, building);

        var snapshot = Protocol.ParseCityInfoSnapshot(Protocol.FBytes(1, city));

        Assert.True(snapshot.CityKnown);
        Assert.False(snapshot.QueueKnown);
        Assert.Empty(snapshot.Works);

        var emptyQueue = Protocol.ParseCityInfoSnapshot(
            Protocol.Concat(Protocol.FBytes(1, city), Protocol.FBytes(2, [])));
        Assert.False(emptyQueue.QueueKnown);
    }

    [Fact]
    public void CityGrowthPlanner_RecommendsPrerequisiteBeforeCastle()
    {
        var city = new CityInfoSnapshot
        {
            CityKnown = true,
            QueueKnown = true,
            Buildings =
            [
                new CityBuildingInfo(1, 1002, 8, 0, 0),
                new CityBuildingInfo(2, 1001, 8, 0, 0),
                new CityBuildingInfo(3, CityGrowthPlanner.CastleBuildingType, 9, 0, 0)
            ]
        };
        var catalog = new CityGrowthCatalog(1,
        [
            new CityBuildingLevelRule(1000, 10, 0, [], [
                new CityBuildingRequirement(1002, 9),
                new CityBuildingRequirement(1001, 9)
            ], 86_400, "city_name1000"),
            new CityBuildingLevelRule(1002, 9, 0, [
                new CityResourceRequirement(1, 3, 100)
            ], [], 300, "city_name1002"),
            new CityBuildingLevelRule(1001, 9, 0, [
                new CityResourceRequirement(1, 4, 100)
            ], [], 300, "city_name1001")
        ], new Dictionary<uint, string>
        {
            [3] = "food",
            [4] = "wood"
        });

        var recommendation = CityGrowthPlanner.RecommendNext(
            city, new CityResourceBalances(1_000, 1_000, 0, 0), catalog);

        Assert.NotNull(recommendation);
        Assert.Equal("ready", recommendation.Status);
        Assert.Equal((uint)1002, recommendation.BuildingId);
        Assert.Equal((uint)9, recommendation.NextLevel);
        Assert.Equal((uint)1000, recommendation.TargetBuildingId);
        Assert.Equal((uint)10, recommendation.TargetLevel);
    }

    [Fact]
    public void CityGrowthPlanner_ReportsResourceDeficitWithoutSendingAnything()
    {
        var city = new CityInfoSnapshot
        {
            CityKnown = true,
            QueueKnown = true,
            Buildings = [new CityBuildingInfo(1, 1000, 1, 0, 0)]
        };
        var catalog = new CityGrowthCatalog(1,
        [
            new CityBuildingLevelRule(1000, 2, 0, [
                new CityResourceRequirement(1, 3, 500)
            ], [], 600, "city_name1000")
        ], new Dictionary<uint, string> { [3] = "food" });

        var recommendation = CityGrowthPlanner.RecommendNext(
            city, new CityResourceBalances(200, 0, 0, 0), catalog);

        Assert.NotNull(recommendation);
        Assert.Equal("resources", recommendation.Status);
        Assert.Equal(new CityResourceDeficit(1, 3, 500, 200),
            Assert.Single(recommendation.ResourceDeficits));
    }

    [Fact]
    public void CityGrowthCatalog_RejectsDuplicateRules()
    {
        var duplicate = new CityBuildingLevelRule(1000, 2, 0, [], [], 1, "city_name1000");

        Assert.Throws<InvalidDataException>(() => new CityGrowthCatalog(1,
            [duplicate, duplicate], new Dictionary<uint, string>()));
    }

    [Fact]
    public void CityGrowthCatalog_RefusesAmbiguousAbVariantsUnlessSelected()
    {
        var catalog = new CityGrowthCatalog(1,
        [
            new CityBuildingLevelRule(1000, 2, 0,
                [new CityResourceRequirement(1, 3, 500)], [], 600, "city_name1000"),
            new CityBuildingLevelRule(1000, 2, 2,
                [new CityResourceRequirement(1, 3, 800)], [], 600, "city_name1000")
        ], new Dictionary<uint, string> { [3] = "food" });

        Assert.True(catalog.HasAmbiguousVariants(1000, 2));
        Assert.Null(catalog.Find(1000, 2));
        Assert.Equal(500UL, Assert.Single(catalog.Find(1000, 2, 0)!.Resources).Amount);
        Assert.Equal(800UL, Assert.Single(catalog.Find(1000, 2, 2)!.Resources).Amount);

        var recommendation = CityGrowthPlanner.RecommendNext(
            new CityInfoSnapshot
            {
                CityKnown = true,
                QueueKnown = true,
                Buildings = [new CityBuildingInfo(1, 1000, 1, 0, 0)]
            },
            new CityResourceBalances(1_000, 1_000, 1_000, 1_000),
            catalog);

        Assert.Equal("ambiguous_rule", recommendation?.Status);
    }

    [Fact]
    public void CityGrowthCatalog_LoadsRulesAndAbVariantsFromJson()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path,
                """
                {
                  "schemaVersion": 1,
                  "rules": [
                    {
                      "buildingId": 1000,
                      "level": 2,
                      "abNumber": 2,
                      "resources": [],
                      "buildings": [],
                      "timeSeconds": 600,
                      "nameKey": "city_name1000"
                    }
                  ],
                  "resourceNames": { "3": "food" }
                }
                """);

            var catalog = CityGrowthCatalog.Load(path);

            Assert.Equal((uint)2, catalog.Find(1000, 2)?.AbNumber);
            Assert.Equal("food", catalog.ResourceName(1, 3));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DecVarint_RejectsOverlongAndOverflowingVarints()
    {
        // 11 continuation bytes: shift would reach 70 and be masked by C#.
        var overlong = new byte[11];
        Array.Fill(overlong, (byte)0x80);
        overlong[^1] = 0x01;
        Assert.Throws<ProtocolError>(() => Protocol.DecVarint(overlong, 0));

        // 10th byte (shift 63) may only contribute one bit.
        var overflowing = new byte[10];
        Array.Fill(overflowing, (byte)0xFF);
        overflowing[^1] = 0x7F;
        Assert.Throws<ProtocolError>(() => Protocol.DecVarint(overflowing, 0));

        // A canonical 10-byte ulong.MaxValue still decodes.
        var max = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 };
        Assert.Equal(ulong.MaxValue, Protocol.DecVarint(max, 0).Value);
    }

    [Fact]
    public void Parse_RejectsLengthDelimitedFieldOverrunningBufferAsProtocolError()
    {
        // Field 1, wire type 2, length 5, but only 1 byte follows.
        var body = Protocol.Concat(Protocol.EncVarint((1 << 3) | 2), Protocol.EncVarint(5), new byte[] { 1 });
        Assert.Throws<ProtocolError>(() => Protocol.Parse(body));

        // Astronomical length must be a ProtocolError, not OverflowException/OOM.
        var huge = Protocol.Concat(Protocol.EncVarint((1 << 3) | 2), Protocol.EncVarint(ulong.MaxValue), new byte[] { 1 });
        Assert.Throws<ProtocolError>(() => Protocol.Parse(huge));
    }

    [Fact]
    public void FrameReader_StaysFaultedAfterBadFrameLength()
    {
        var reader = new Protocol.FrameReader();
        Assert.Throws<ProtocolError>(() => reader.Feed(new byte[] { 3, 0, 0x34, 0x12 }));
        // A faulted reader must not silently keep consuming the same bad bytes.
        Assert.Throws<ProtocolError>(() => reader.Feed(Protocol.Pack(0x1234, [1])));
        reader.Reset();
        Assert.Single(reader.Feed(Protocol.Pack(0x1234, [1])));
    }

    [Fact]
    public void PackPackage_RejectsRawBlobTooLargeForHeaderWhenCompressing()
    {
        var frames = new[] { new byte[ushort.MaxValue + 1] };
        Assert.Throws<ProtocolError>(() => Protocol.PackPackage(frames, compress: true));
    }

    [Fact]
    public void DecodeTextStrict_RejectsInvalidUtf8()
    {
        Assert.Null(Protocol.DecodeTextStrict([0xFF, 0xFE]));
        Assert.Equal("abc", Protocol.DecodeTextStrict(System.Text.Encoding.UTF8.GetBytes("abc")));
    }

    private static byte[] EntityBlob(params (uint Kind, ulong EntityId, ulong PlayerId)[] entities)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((uint)entities.Length);
        foreach (var (kind, entityId, playerId) in entities)
        {
            writer.Write(kind);
            writer.Write(entityId);
            writer.Write(1u);
            writer.Write(1u); // one component
            var profile = Protocol.Concat(
                Protocol.FVarint(1, playerId),
                Protocol.FBytes(2, "Somebody"),
                Protocol.FBytes(6, "TAG"));
            writer.Write(2u); // component kind 2 (profile)
            writer.Write((uint)profile.Length);
            writer.Write(profile);
        }
        writer.Flush();
        return stream.ToArray();
    }

    [Fact]
    public void ParseSyncEntitiesNotice_OnlyKind101EntitiesAreCastles()
    {
        var blob = EntityBlob((101, 111, 9001), (103, 222, 9001), (102, 333, 9002));
        var body = Protocol.Concat(Protocol.FBytes(2, blob), Protocol.FVarint(4, 0));

        var castles = Protocol.ParseSyncEntitiesNotice(body);

        var castle = Assert.Single(castles);
        Assert.Equal(111UL, castle.EntityId);
        Assert.Equal(9001UL, castle.PlayerId);
    }

    [Fact]
    public void ParseSyncEntitiesRemoveIds_DecodesObservedField2Blob()
    {
        const ulong entityId = 28991922601285374UL;
        var body = Protocol.Concat(
            Protocol.FVarint(1, 1),
            Protocol.FBytes(2, Protocol.EncVarint(entityId)),
            Protocol.FVarint(3, 282634617946112UL));

        var records = Protocol.ParseSyncEntitiesRemoveRecords(body);

        var record = Assert.Single(records);
        Assert.Equal(1UL, record.KindCode);
        Assert.Equal(entityId, record.EntityId);
        Assert.Equal(282634617946112UL, record.RegionId);
    }

    [Fact]
    public void ParseSyncEntitiesNotice_InflatesBlobsOver64KiB()
    {
        // 4000 component-less entities = 80,004 bytes inflated: above the old
        // 64 KiB cap, below the entity limit. Must not throw.
        var parameters = Enumerable.Range(0, 4000).Select(_ => (102u, 1UL, 0UL)).ToArray();
        var blob = EntityBlob(parameters);
        Assert.True(blob.Length > ushort.MaxValue);
        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(blob);
            compressed = output.ToArray();
        }
        var body = Protocol.Concat(Protocol.FBytes(2, compressed), Protocol.FVarint(4, 1));

        Assert.Empty(Protocol.ParseSyncEntitiesNotice(body));
    }

    [Fact]
    public void CityGrowthPlanner_UnknownQueueNeverRecommendsReady()
    {
        var catalog = new CityGrowthCatalog(1,
        [
            new CityBuildingLevelRule(1000, 2, 0, [], [], 600, "city_name1000")
        ], new Dictionary<uint, string>());

        var recommendation = CityGrowthPlanner.RecommendNext(
            new CityInfoSnapshot
            {
                CityKnown = true,
                QueueKnown = false,
                Buildings = [new CityBuildingInfo(1, 1000, 1, 0, 0)]
            },
            new CityResourceBalances(1_000, 1_000, 0, 0), catalog);

        Assert.Equal("queue_unknown", recommendation?.Status);
    }

    [Fact]
    public void CityGrowthPlanner_AggregatesDuplicateResourceRequirements()
    {
        var catalog = new CityGrowthCatalog(1,
        [
            new CityBuildingLevelRule(1000, 2, 0,
            [
                new CityResourceRequirement(1, 3, 60),
                new CityResourceRequirement(1, 3, 60)
            ], [], 600, "city_name1000")
        ], new Dictionary<uint, string> { [3] = "food" });

        var recommendation = CityGrowthPlanner.RecommendNext(
            new CityInfoSnapshot
            {
                CityKnown = true,
                QueueKnown = true,
                Buildings = [new CityBuildingInfo(1, 1000, 1, 0, 0)]
            },
            new CityResourceBalances(100, 0, 0, 0), catalog);

        Assert.Equal("resources", recommendation?.Status);
        Assert.Equal(120UL, Assert.Single(recommendation!.ResourceDeficits).Required);
    }

    [Fact]
    public void CityResourceBalances_DoNotTreatItemsAsBaseResources()
    {
        var balances = new CityResourceBalances(100, 200, 300, 400);

        Assert.Equal(100UL, balances.Get(CityResourceBalances.BaseResourceType, 3));
        Assert.Equal(0UL, balances.Get(2, 3));
    }

    [Fact]
    public void BuildCityUpgradeRequest_EncodesOnlyBuildingInstanceLikeGameClient()
    {
        var frame = Protocol.BuildCityUpgradeRequest(5);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));

        Assert.Equal(Protocol.CityUpgradeRequest, decoded.Opcode);
        var fields = Protocol.Parse(decoded.Body);
        Assert.Equal(5UL, Assert.Single(fields, field => field.Number == 1).Varint);
        Assert.DoesNotContain(fields, field => field.Number is 2 or 3);
    }

    [Fact]
    public void BuildCityUpgradeRequest_RejectsInvalidArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Protocol.BuildCityUpgradeRequest(0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Protocol.BuildCityUpgradeRequest((ulong)uint.MaxValue + 1));
    }

    [Fact]
    public void CityBuildUpgrade_LeavesQueueIndexDefaultButCreateUsesSelectedSlot()
    {
        var upgrade = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildCityUpgradeRequest(5)));
        Assert.Equal(Protocol.CityUpgradeRequest, upgrade.Opcode);
        var upgradeFields = Protocol.Parse(upgrade.Body);
        Assert.DoesNotContain(upgradeFields, field => field.Number == 2);
        Assert.DoesNotContain(upgradeFields, field => field.Number == 3);

        var create = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildCityCreateBuildingRequest(1004, 1, 2, 2)));
        Assert.Equal(Protocol.CityCreateBuildingRequest, create.Opcode);
        Assert.Equal(2UL, Assert.Single(
            Protocol.Parse(create.Body), field => field.Number == 3).Varint);
    }

    [Fact]
    public void ParseCityUpgradeReply_ReadsBuildingIdAndErrorCode()
    {
        var accepted = Protocol.ParseCityUpgradeReply(Protocol.Concat(
            Protocol.FVarint(1, 5),
            Protocol.FVarint(99, 0)));
        Assert.Equal(new CityUpgradeReply(5, 0), accepted);

        var refused = Protocol.ParseCityUpgradeReply(Protocol.Concat(
            Protocol.FVarint(1, 5),
            Protocol.FVarint(99, 123)));
        Assert.Equal(new CityUpgradeReply(5, 123), refused);
    }

    [Fact]
    public void ParseCityBuildingUpdateNotice_ReadsChangedBuilding()
    {
        var building = Protocol.Concat(
            Protocol.FVarint(1, 100),
            Protocol.FVarint(2, CityGrowthPlanner.CastleBuildingType),
            Protocol.FVarint(3, 11),
            Protocol.FVarint(5, 1),
            Protocol.FVarint(8, 2));
        var body = Protocol.FMsg(1, building);

        Assert.Equal(
            new CityBuildingInfo(100, CityGrowthPlanner.CastleBuildingType, 11, 1, 2),
            Protocol.ParseCityBuildingUpdateNotice(body));
        Assert.Null(Protocol.ParseCityBuildingUpdateNotice(Protocol.Concat(Protocol.FVarint(9, 1))));
    }

    [Fact]
    public void KingdomBuffMainInfo_RoundTripsRequestAndReply()
    {
        var frame = Protocol.BuildKingdomBuffMainInfoRequest();
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.KingdomBuffMainInfoRequest, decoded.Opcode);
        Assert.Empty(decoded.Body);

        var reply = Protocol.ParseKingdomBuffMainInfoReply(Protocol.Concat(
            Protocol.FVarint(1, 0),
            Protocol.FVarint(2, 77),
            Protocol.FVarint(3, 1_800_000_000),
            Protocol.FVarint(4, 1_700_000_000)));
        Assert.Equal(new KingdomBuffInfo(77, 1_800_000_000, 1_700_000_000, 0), reply);
    }

    private static byte[] GiftInfo(ulong uniqueId, uint giftId, ulong claimed, ulong expiry) =>
        Protocol.Concat(
            Protocol.FVarint(1, uniqueId),
            Protocol.FVarint(2, giftId),
            Protocol.FVarint(3, claimed),
            Protocol.FVarint(4, expiry));

    private static byte[] TaskData(uint taskId, uint status, ulong value = 0) =>
        Protocol.Concat(
            Protocol.FVarint(1, taskId),
            Protocol.FVarint(2, status),
            Protocol.FVarint(3, value));

    [Fact]
    public void GuildGiftClaimAll_EncodesTypeOnlyAndCountsClaimedGifts()
    {
        var frame = Protocol.BuildGuildGiftClaimAllRequest(GuildGiftTypes.Rare);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.GuildGiftClaimAllRequest, decoded.Opcode);
        Assert.Equal(2UL, Assert.Single(Protocol.Parse(decoded.Body), field => field.Number == 1).Varint);

        var reply = Protocol.ParseGuildGiftClaimAllReply(Protocol.Concat(
            Protocol.FMsg(1, GiftInfo(11, 201, 1, 0)),
            Protocol.FMsg(1, GiftInfo(12, 202, 1, 0)),
            Protocol.FVarint(2, GuildGiftTypes.Rare),
            Protocol.FVarint(99, 0)));
        Assert.Equal(new GuildGiftClaimAllResult(GuildGiftTypes.Rare, 2, 0), reply);
    }

    [Fact]
    public void AllianceFortClaim_UsesEmptyRequestAndParsesExactResourcePayout()
    {
        var frame = Protocol.BuildAllianceFortClaimRequest();
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.AllianceFortClaimRequest, decoded.Opcode);
        Assert.Empty(decoded.Body);

        var food = Protocol.Concat(
            Protocol.FVarint(1, Protocol.BasicResourceType),
            Protocol.FVarint(2, Protocol.FoodSubType),
            Protocol.FVarint(3, 125_000));
        var steel = Protocol.Concat(
            Protocol.FVarint(1, Protocol.BasicResourceType),
            Protocol.FVarint(2, Protocol.SteelSubType),
            Protocol.FVarint(3, 3_500));
        var reply = Protocol.ParseAllianceFortClaimReply(Protocol.Concat(
            Protocol.FMsg(1, food),
            Protocol.FMsg(1, steel),
            Protocol.FVarint(99, 0)));

        Assert.Equal(0, reply.ErrorCode);
        Assert.Collection(reply.Resources,
            resource =>
            {
                Assert.Equal(Protocol.BasicResourceType, resource.ResType);
                Assert.Equal(Protocol.FoodSubType, resource.SubType);
                Assert.Equal(125_000UL, resource.Value);
            },
            resource =>
            {
                Assert.Equal(Protocol.BasicResourceType, resource.ResType);
                Assert.Equal(Protocol.SteelSubType, resource.SubType);
                Assert.Equal(3_500UL, resource.Value);
            });
    }

    [Fact]
    public void GuildGiftClaim_EncodesTypeAndUniqueId()
    {
        var frame = Protocol.BuildGuildGiftClaimRequest(GuildGiftTypes.Normal, 987654321UL);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.GuildGiftClaimRequest, decoded.Opcode);
        var fields = Protocol.Parse(decoded.Body);
        Assert.Equal(1UL, Assert.Single(fields, field => field.Number == 1).Varint);
        Assert.Equal(987654321UL, Assert.Single(fields, field => field.Number == 2).Varint);

        var reply = Protocol.ParseGuildGiftClaimReply(Protocol.Concat(
            Protocol.FVarint(1, 987654321UL),
            Protocol.FVarint(2, GuildGiftTypes.Normal),
            Protocol.FVarint(99, 7)));
        Assert.Equal(new GuildGiftClaimResult(GuildGiftTypes.Normal, 987654321UL, 7), reply);
    }

    [Fact]
    public void GuildTechDonate_EncodesNextLevelSkillFlagAndChanceCount()
    {
        var frame = Protocol.BuildGuildTechDonateRequest(21001, 3, isSkill: false, useNorDonateCnt: 5);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.GuildTechDonateRequest, decoded.Opcode);
        var fields = Protocol.Parse(decoded.Body);
        Assert.Equal(21001UL, Assert.Single(fields, field => field.Number == 1).Varint);
        Assert.Equal(3UL, Assert.Single(fields, field => field.Number == 2).Varint);
        Assert.DoesNotContain(fields, field => field.Number == 3); // IsUseGem stays off: never gems
        Assert.DoesNotContain(fields, field => field.Number == 4); // regular technology
        Assert.Equal(5UL, Assert.Single(fields, field => field.Number == 5).Varint);

        var skillFrame = Protocol.BuildGuildTechDonateRequest(24001, 2, isSkill: true, useNorDonateCnt: 1);
        var skillFields = Protocol.Parse(Assert.Single(new Protocol.FrameReader().Feed(skillFrame)).Body);
        Assert.Equal(1UL, Assert.Single(skillFields, field => field.Number == 4).Varint);

        Assert.Throws<ArgumentException>(() => Protocol.BuildGuildTechDonateRequest(0, 1, false, 1));
        Assert.Throws<ArgumentException>(() => Protocol.BuildGuildTechDonateRequest(21001, 0, false, 1));
        Assert.Throws<ArgumentException>(() => Protocol.BuildGuildTechDonateRequest(21001, 1, false, 0));
    }

    [Fact]
    public void GuildTechInfoRequest_EncodesTechId()
    {
        var frame = Protocol.BuildGuildTechInfoRequest(21001);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.GuildTechInfoRequest, decoded.Opcode);
        Assert.Equal(21001UL, Assert.Single(Protocol.Parse(decoded.Body), field => field.Number == 1).Varint);
    }

    [Fact]
    public void ParseGuildTechDonateReply_ReadsChancesProgressAndError99()
    {
        var donateInfo = Protocol.Concat(
            Protocol.FVarint(2, 25),
            Protocol.FVarint(3, 1_800_000_000));
        var techInfo = Protocol.Concat(
            Protocol.FVarint(1, 3),
            Protocol.FVarint(2, 999));
        var reply = Protocol.ParseGuildTechDonateReply(Protocol.Concat(
            Protocol.FVarint(1, 21001),
            Protocol.FVarint(2, 12345),
            Protocol.FMsg(3, donateInfo),
            Protocol.FMsg(4, techInfo),
            Protocol.FVarint(6, 777),
            Protocol.FVarint(7, 5),
            Protocol.FVarint(99, 0)));

        Assert.Equal(21001u, reply.TechId);
        Assert.Equal(12345L, reply.Rate);
        Assert.Equal(new GuildTechDonateInfoData(0, 25, 1_800_000_000), reply.DonateInfo);
        Assert.Equal(new GuildTechInfoData(3, 999), reply.TechInfo);
        Assert.Null(reply.SkillInfo);
        Assert.Equal(777L, reply.DailyValue);
        Assert.Equal(5u, reply.RealUseNorDonateCnt);
        Assert.Equal(0, reply.ErrorCode);

        var refused = Protocol.ParseGuildTechDonateReply(Protocol.Concat(
            Protocol.FVarint(1, 21001),
            Protocol.FVarint(99, 1362)));
        Assert.Equal(1362, refused.ErrorCode);
    }

    [Fact]
    public void ParseGuildTechDataNotice_ReadsMapsRecommendedAndResearch()
    {
        static byte[] Entry(uint techId, byte[] value) =>
            Protocol.Concat(Protocol.FVarint(1, techId), Protocol.FMsg(2, value));
        var info = Protocol.Concat(Protocol.FVarint(1, 2), Protocol.FVarint(2, 400000));
        var skill = Protocol.Concat(Protocol.FVarint(1, 500), Protocol.FVarint(2, 1_800_001_000));
        var data = Protocol.Concat(
            Protocol.FMsg(1, Entry(21001, info)),
            Protocol.FMsg(1, Entry(24001, Protocol.Concat(Protocol.FVarint(1, 1)))),
            Protocol.FVarint(2, 21001),
            Protocol.FVarint(4, 21002),
            Protocol.FVarint(5, 1_800_003_600),
            Protocol.FMsg(6, Entry(24001, skill)));

        var snapshot = Protocol.ParseGuildTechDataNotice(Protocol.FBytes(1, data));

        Assert.NotNull(snapshot);
        Assert.Equal(new GuildTechInfoData(2, 400000), snapshot!.Techs[21001]);
        Assert.Equal(new GuildTechInfoData(1, 0), snapshot.Techs[24001]);
        Assert.Equal(new GuildTechSkillData(500, 1_800_001_000), snapshot.Skills[24001]);
        Assert.Equal(21001u, snapshot.RecommendedTechId);
        Assert.False(snapshot.RecommendedIsSkill);
        Assert.Equal(21002u, snapshot.ResearchTechId);
        Assert.Equal(1_800_003_600L, snapshot.ResearchCompleteTime);
    }

    [Fact]
    public void ParseGuildTechDonateNotices_ReadChancesAndDailyValue()
    {
        var info = Protocol.Concat(
            Protocol.FVarint(2, 17),
            Protocol.FVarint(3, 1_800_000_000));

        var chances = Protocol.ParseGuildTechDonateDataNotice(Protocol.FBytes(1, info));
        Assert.Equal(new GuildTechDonateInfoData(0, 17, 1_800_000_000), chances);

        var refresh = Protocol.ParseGuildTechDailyRefreshNotice(Protocol.Concat(
            Protocol.FBytes(1, info),
            Protocol.FVarint(2, 42)));
        Assert.Equal(new GuildTechDonateInfoData(0, 17, 1_800_000_000), refresh.Info);
        Assert.Equal(42L, refresh.DailyValue);
    }

    [Fact]
    public void AllianceTechCatalog_AvailableChancesRefillAndClamp()
    {
        var info = new GuildTechDonateInfoData(0, 28, 1_000_000);
        Assert.Equal(28, AllianceTechCatalog.AvailableChances(info, 1_001_199));
        Assert.Equal(29, AllianceTechCatalog.AvailableChances(info, 1_001_200));
        Assert.Equal(AllianceTechCatalog.MaxChances,
            AllianceTechCatalog.AvailableChances(info, 1_000_000 + 10 * 1200));

        var empty = new GuildTechDonateInfoData(0, 0, 1_000_000);
        Assert.Equal(3, AllianceTechCatalog.AvailableChances(empty, 1_003_600));

        var elits = AllianceTechCatalog.Find(21001);
        Assert.NotNull(elits);
        Assert.Equal(5u, elits!.MaxLv);
        Assert.False(elits.IsSkill);
        Assert.Equal(3u, elits.Level(1)!.ResourceId);
        Assert.Equal(500UL, elits.Level(1)!.ResourceAmount);
        Assert.True(AllianceTechCatalog.Find(24006)!.IsSkill);
        Assert.Equal("Sustained Battle",
            AllianceTechCatalog.NameOf(AllianceTechCatalog.SustainedBattleTechnologyId));
    }

    [Fact]
    public void ParseGuildGiftDataNotice_ReadsTypedLists()
    {
        var data = Protocol.Concat(
            Protocol.FMsg(3, GiftInfo(11, 201, 0, 1_800_000_000)),
            Protocol.FMsg(4, GiftInfo(21, 301, 0, 0)),
            Protocol.FMsg(4, GiftInfo(22, 302, 1, 0)));
        var gifts = Protocol.ParseGuildGiftDataNotice(Protocol.FBytes(1, data));

        Assert.Equal(3, gifts.Count);
        Assert.Contains(gifts, gift => gift.Type == GuildGiftTypes.Normal &&
                                        gift.Entry == new GuildGiftEntry(11, 201, false, 1_800_000_000));
        Assert.Contains(gifts, gift => gift.Type == GuildGiftTypes.Rare &&
                                        gift.Entry.UniqueId == 21 && !gift.Entry.IsClaimed);
        Assert.Contains(gifts, gift => gift.Type == GuildGiftTypes.Rare &&
                                        gift.Entry.UniqueId == 22 && gift.Entry.IsClaimed);
    }

    [Fact]
    public void ActivityAllTaskReward_EncodesExplicitTaskListAtField10()
    {
        var frame = Protocol.BuildActivityAllTaskRewardRequest(190011, 2, [101, 102, 103]);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.ActivityAllTaskRewardRequest, decoded.Opcode);
        var fields = Protocol.Parse(decoded.Body);
        Assert.Equal(190011UL, Assert.Single(fields, field => field.Number == 1).Varint);
        Assert.Equal(2UL, Assert.Single(fields, field => field.Number == 2).Varint);
        Assert.Equal([101UL, 102UL, 103UL],
            fields.Where(field => field.Number == 10).Select(field => field.Varint).ToArray());

        var reply = Protocol.ParseActivityAllTaskRewardReply(Protocol.Concat(
            Protocol.FVarint(1, 190011),
            Protocol.FVarint(2, 2),
            Protocol.FVarint(10, 101),
            Protocol.FVarint(10, 102),
            Protocol.FVarint(99, 0)));
        Assert.Equal(new ActivityAllTaskRewardResult(190011, 2, 2, 0), reply);
    }

    [Fact]
    public void ParsePlayerAllActivityNotice_ReadsMasterAndSubTasks()
    {
        var master = Protocol.Concat(
            Protocol.FVarint(1, 190011),
            Protocol.FVarint(2, 1),
            Protocol.FMsg(3, TaskData(5001, 2)),
            Protocol.FMsg(3, TaskData(5002, 1)));
        var sub = Protocol.Concat(
            Protocol.FVarint(1, 190011),
            Protocol.FVarint(2, 2),
            Protocol.FMsg(3, TaskData(6001, 2)));
        var info = Protocol.Concat(Protocol.FMsg(1, master), Protocol.FMsg(2, sub));
        var tasks = Protocol.ParsePlayerAllActivityNotice(Protocol.FMsg(1, info));

        Assert.Equal(3, tasks.Count);
        Assert.Contains(tasks, task => task.ActivityId == 190011 && task.SubId == 1 &&
                                        task.Task == new ActivityTaskEntry(5001, 2, 0));
        Assert.Contains(tasks, task => task.SubId == 2 && task.Task.TaskId == 6001);
    }

    [Fact]
    public void ParsePlayerActivityTaskUpdateNotice_ReadsSingleTask()
    {
        var body = Protocol.Concat(
            Protocol.FMsg(1, TaskData(7001, 2, 42)),
            Protocol.FVarint(2, 190011),
            Protocol.FVarint(3, 3));
        var (activityId, subId, task) = Protocol.ParsePlayerActivityTaskUpdateNotice(body);

        Assert.Equal(190011u, activityId);
        Assert.Equal(3u, subId);
        Assert.Equal(new ActivityTaskEntry(7001, 2, 42), task);
    }

    [Fact]
    public void NewMallFetchAll_EncodesActivityOnlyAndParsesListing()
    {
        var frame = Protocol.BuildNewMallFetchAllTaskRewardRequest(555);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.NewMallFetchAllTaskRewardRequest, decoded.Opcode);
        Assert.Equal(555UL, Assert.Single(Protocol.Parse(decoded.Body), field => field.Number == 1).Varint);

        var mallData = Protocol.Concat(
            Protocol.FVarint(1, 555),
            Protocol.FVarint(2, 1200),
            Protocol.FMsg(10, TaskData(8001, 2)),
            Protocol.FMsg(10, TaskData(8002, 3)));
        var listing = Protocol.ParseNewMallAllActivityTaskDataNotify(Protocol.FMsg(1, mallData));
        var only = Assert.Single(listing);
        Assert.Equal(555u, only.ActivityId);
        Assert.Equal([new ActivityTaskEntry(8001, 2, 0), new ActivityTaskEntry(8002, 3, 0)], only.Tasks);

        var reply = Protocol.ParseNewMallFetchAllTaskRewardReply(Protocol.Concat(
            Protocol.FVarint(1, 555),
            Protocol.FVarint(99, 3)));
        Assert.Equal(new NewMallFetchAllResult(555, 3), reply);
    }

    [Fact]
    public void ParseLsLoginReply_ReadsErrorCodeFromField99NotField8()
    {
        // MsgLS2CLLoginReply.ErrorCode is field 99 in the game's layout;
        // field 8 does not exist in that message.
        var net = Protocol.Concat(Protocol.FVarint(1, 11000), Protocol.FBytes(2, "10.0.0.9"));
        var body = Protocol.Concat(
            Protocol.FVarint(1, 4242),
            Protocol.FMsg(2, net),
            Protocol.FBytes(3, "session-token"),
            Protocol.FVarint(5, 77),
            Protocol.FVarint(8, 12345),
            Protocol.FVarint(99, 7));
        var reply = Protocol.ParseLsLoginReply(body);

        Assert.Equal(4242UL, reply.PlayerId);
        Assert.Equal("10.0.0.9", reply.NetIp);
        Assert.Equal(11000, reply.NetPort);
        Assert.Equal("session-token", reply.LoginSession);
        Assert.Equal(77UL, reply.KingdomId);
        Assert.Equal(7UL, reply.ErrorCode);
    }

    [Fact]
    public void ParseGsLoginReply_ReadsServerVersionAndError99()
    {
        var ok = Protocol.ParseGsLoginReply(Protocol.Concat(
            Protocol.FBytes(3, "1.63.0"), Protocol.FVarint(99, 0)));
        Assert.Equal(new GsLoginReply("1.63.0", 0), ok);

        var refused = Protocol.ParseGsLoginReply(Protocol.Concat(
            Protocol.FBytes(3, "1.63.0"), Protocol.FVarint(1, 55), Protocol.FVarint(99, 42)));
        Assert.Equal(42UL, refused.ErrorCode);
    }

    [Fact]
    public void ConnectionBuilders_FollowInstalledLayoutFieldNumbers()
    {
        // Simulate a refreshed layout where the LS request's Account moved
        // from field 3 to field 31: builders and parsers must follow it.
        var layout = new ProtocolLayoutSnapshot(
            new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                ["MsgCL2LSLoginRequest"] = new Dictionary<string, int> { ["Account"] = 31, ["WebSession"] = 32 }
            },
            new Dictionary<string, IReadOnlyDictionary<string, int>>());
        ProtocolLayout.InstallForTests(layout);
        try
        {
            var frame = Protocol.LsLogin(123UL, new string('s', 40), "udid-1");
            var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
            var fields = Protocol.Parse(decoded.Body);
            Assert.Equal(123UL, Assert.Single(fields, field => field.Number == 31).Varint);
            Assert.Contains(fields, field => field.Number == 32 && field.IsBytes);
            Assert.DoesNotContain(fields, field => field.Number == 3);
        }
        finally
        {
            ProtocolLayout.ResetForTests();
        }
    }

    private static byte[] CollectMailBody(string contentTypeUrl, ulong foodAmount)
    {
        var pos = Protocol.Concat(Protocol.FVarint(1, 3963000), Protocol.FVarint(2, 4437000));
        var content = Protocol.Concat(
            Protocol.FVarint(1, 26),
            Protocol.FMsg(2, pos),
            Protocol.FVarint(3, 103),
            Protocol.FMsg(6, Protocol.Concat(Protocol.FVarint(1, 1), Protocol.FVarint(2, 3))));
        var any = Protocol.Concat(
            Protocol.FBytes(1, contentTypeUrl),
            Protocol.FBytes(2, content));
        var resource = Protocol.Concat(
            Protocol.FVarint(1, 1),
            Protocol.FVarint(2, Protocol.FoodSubType),
            Protocol.FVarint(3, foodAmount));
        var mailRes = Protocol.Concat(
            Protocol.FVarint(1, 0),
            Protocol.FMsg(2, Protocol.FMsg(1, resource)));
        var mail = Protocol.Concat(
            Protocol.FVarint(1, 258394028620675477UL),
            Protocol.FVarint(2, 3001),
            Protocol.FBytes(7, any),
            Protocol.FMsg(8, mailRes));
        return Protocol.FMsg(1, mail);
    }

    [Fact]
    public void ParseCollectReportMail_ReadsPositionAndRewards()
    {
        var report = Protocol.ParseCollectReportMail(
            CollectMailBody("type.googleapis.com/protomsg.ReportCollectContent", 15202));

        Assert.NotNull(report);
        var info = report!;
        Assert.Equal(258394028620675477UL, info.MailId);
        Assert.Equal(3963000, info.X);
        Assert.Equal(4437000, info.Y);
        Assert.Equal(103u, info.EntityType);
        var reward = Assert.Single(info.Rewards);
        Assert.Equal(Protocol.BasicResourceType, reward.ResType);
        Assert.Equal(Protocol.FoodSubType, reward.SubType);
        Assert.Equal(15202UL, reward.Value);
    }

    [Fact]
    public void ParseCollectReportMail_IgnoresOtherMailTypes()
    {
        var report = Protocol.ParseCollectReportMail(
            CollectMailBody("type.googleapis.com/protomsg.ReportBattleContent", 15202));

        Assert.Null(report);
    }

    // ---- Refinery (TroopEquipFarm) -------------------------------------------

    private static byte[] RefinerySeed(uint seedId, ulong count) =>
        Protocol.Concat(
            Protocol.FVarint(1, seedId),
            Protocol.FVarint(2, count),
            Protocol.FVarint(3, 0));

    private static byte[] RefineryFarmInfoBody()
    {
        var crop = Protocol.Concat(
            Protocol.FVarint(1, 1),
            Protocol.FVarint(2, 89010),
            Protocol.FVarint(4, 1796693780UL));
        var land1 = Protocol.Concat(
            Protocol.FVarint(1, 1),
            Protocol.FMsg(2, crop),
            Protocol.FVarint(7, 197155));
        var land2 = Protocol.Concat(Protocol.FVarint(1, 2));
        var landInfo = Protocol.Concat(
            Protocol.FMsg(1, land1),
            Protocol.FMsg(1, land2));
        var settings = Protocol.Concat(
            Protocol.FVarint(2, 1),
            Protocol.FVarint(2, 2));
        var farmBase = Protocol.Concat(
            Protocol.FVarint(1, 96500),
            Protocol.FVarint(2, 6),
            Protocol.FMsg(3, RefinerySeed(1, 13)),
            Protocol.FVarint(4, 1796625371UL),
            Protocol.FMsg(5, landInfo),
            Protocol.FMsg(6, settings));
        var resource = Protocol.Concat(
            Protocol.FVarint(1, 2),
            Protocol.FVarint(2, 89100),
            Protocol.FVarint(3, 448));
        var farmBag = Protocol.Concat(
            Protocol.FMsg(1, RefinerySeed(2, 14)),
            Protocol.FMsg(2, Protocol.FMsg(1, resource)),
            Protocol.FMsg(3, Protocol.Concat(Protocol.FVarint(1, 1), Protocol.FVarint(2, 2))));
        return Protocol.Concat(
            Protocol.FMsg(1, farmBase),
            Protocol.FMsg(2, farmBag));
    }

    [Fact]
    public void RefineryBuilders_EncodeQueryPlantAndEmptyCalls()
    {
        var emptyQuery = Assert.Single(new Protocol.FrameReader().Feed(Protocol.BuildRefineryQueryRequest()));
        Assert.Equal(Protocol.RefineryQueryRequest, emptyQuery.Opcode);
        Assert.Empty(emptyQuery.Body);

        var targeted = Assert.Single(new Protocol.FrameReader().Feed(Protocol.BuildRefineryQueryRequest(123, 7)));
        var queryFields = Protocol.Parse(targeted.Body);
        Assert.Equal(123UL, Assert.Single(queryFields, field => field.Number == 1).Varint);
        Assert.Equal(7UL, Assert.Single(queryFields, field => field.Number == 2).Varint);

        var plant = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildRefineryPlantRequest([new RefineryLandPlant(1, 1), new RefineryLandPlant(2, 3)])));
        Assert.Equal(Protocol.RefineryPlantRequest, plant.Opcode);
        var plantFields = Protocol.Parse(plant.Body);
        Assert.Equal(2, plantFields.Count(field => field.Number == 1 && field.IsBytes));
        var firstLand = Protocol.Parse(plantFields.First(field => field.Number == 1).Data);
        Assert.Equal(1UL, Protocol.GetVarint(firstLand, 1));
        Assert.Equal(1UL, Protocol.GetVarint(firstLand, 2));

        var getBagRes = Assert.Single(new Protocol.FrameReader().Feed(Protocol.BuildRefineryGetBagResRequest()));
        Assert.Equal(Protocol.RefineryGetBagResRequest, getBagRes.Opcode);
        Assert.Empty(getBagRes.Body);
    }

    [Fact]
    public void ParseRefineryQueryReply_ReadsFarmState()
    {
        var playerData = Protocol.FVarint(1, 1);
        var onlineInfo = Protocol.Concat(
            Protocol.FMsg(1, RefineryFarmInfoBody()),
            Protocol.FMsg(2, playerData));
        var body = Protocol.Concat(
            Protocol.FMsg(1, onlineInfo),
            Protocol.FVarint(99, 0));

        var reply = Protocol.ParseRefineryQueryReply(body);

        Assert.Equal(0, reply.ErrorCode);
        Assert.NotNull(reply.Info);
        var info = reply.Info!;
        Assert.True(info.Open);
        Assert.Equal(6u, info.Level);
        Assert.Equal(96500UL, info.Exp);
        Assert.Equal(1796625371L, info.DailyResetTime);
        Assert.Equal(13UL, Assert.Single(info.DailySeeds).SeedNum);
        Assert.Equal(14UL, info.SeedCount(RefineryBuilding.RareSeedId));
        Assert.Equal(2, info.Lands.Count);
        Assert.False(info.Lands[0].IsEmpty);
        Assert.Equal(89010u, info.Lands[0].Crop!.CropId);
        Assert.Equal(1796693780L, info.Lands[0].Crop!.HarvestTime);
        Assert.True(info.Lands[1].IsEmpty);
        var award = Assert.Single(info.Awards);
        Assert.Equal(2u, award.ResType);
        Assert.Equal(89100u, award.SubType);
        Assert.Equal(448UL, award.Value);
        Assert.Equal(new RefineryEffectInfo(1, 2), Assert.Single(info.Effects));
        Assert.NotNull(info.Settings);
        Assert.Equal([1u, 2u], info.Settings!.AutoSeeds);
    }

    [Fact]
    public void ParseRefineryPlantAndHarvestReplies_ReadLandsAndAwards()
    {
        var landPlant = Protocol.Concat(Protocol.FVarint(1, 1), Protocol.FVarint(2, 1));
        var plantBody = Protocol.Concat(
            Protocol.FMsg(1, landPlant),
            Protocol.FMsg(3, RefineryFarmInfoBody()),
            Protocol.FVarint(99, 0));
        var plant = Protocol.ParseRefineryPlantReply(plantBody);
        Assert.Equal(0, plant.ErrorCode);
        Assert.Equal(new RefineryLandPlant(1, 1), Assert.Single(plant.Lands));
        Assert.Equal(6u, plant.Info!.Level);

        var resource = Protocol.Concat(
            Protocol.FVarint(1, 2),
            Protocol.FVarint(2, 89102),
            Protocol.FVarint(3, 90));
        var harvestBody = Protocol.Concat(
            Protocol.FMsg(1, RefineryFarmInfoBody()),
            Protocol.FMsg(2, Protocol.FMsg(1, resource)),
            Protocol.FVarint(5, 1),
            Protocol.FVarint(99, 0));
        var harvest = Protocol.ParseRefineryHarvestReply(harvestBody);
        Assert.Equal(0, harvest.ErrorCode);
        Assert.True(harvest.ToBag);
        var award = Assert.Single(harvest.Awards);
        Assert.Equal(89102u, award.SubType);
        Assert.Equal(90UL, award.Value);
    }

    [Fact]
    public void CreateMarchRequest_AwakenedMarkersUseFields5And7Not3()
    {
        var troops = new List<(uint TroopId, ulong Count)> { (111, 100) };

        // Both heroes awakened: ArmyData must carry Hero1IsAwaken (5) and
        // Hero2IsAwaken (7) — never field 3 (InitTroops), which the old
        // capture-copied builder used for hero1 and field 5 for hero2.
        var frame = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildCreateMarchRequest(1000, 2000, 555, 77, 1001, 10, true, 1002, 9, true, troops)));
        var armyField = Assert.Single(Protocol.Parse(frame.Body), field => field.Number == 2);
        var army = Protocol.Parse(armyField.Data);
        Assert.Contains(army, field => field.Number == 5 && field.Varint == 1);
        Assert.Contains(army, field => field.Number == 7 && field.Varint == 1);
        Assert.DoesNotContain(army, field => field.Number == 3);

        // Only hero2 awakened: field 5 (hero1's flag) must stay unset.
        var hero2Only = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildCreateMarchRequest(1000, 2000, 555, 77, 1001, 10, false, 1002, 9, true, troops)));
        var army2Field = Assert.Single(Protocol.Parse(hero2Only.Body), field => field.Number == 2);
        var army2 = Protocol.Parse(army2Field.Data);
        Assert.Contains(army2, field => field.Number == 7 && field.Varint == 1);
        Assert.DoesNotContain(army2, field => field.Number == 5);
    }

    [Fact]
    public void CreateMarchRequest_SkinAndPowerFieldsOnlyWhenPresent()
    {
        var troops = new List<(uint TroopId, ulong Count)> { (111, 100) };

        var plain = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildCreateMarchRequest(1000, 2000, 555, 77, 1001, 10, false, 1002, 9, false, troops)));
        var plainArmy = Protocol.Parse(Assert.Single(Protocol.Parse(plain.Body), field => field.Number == 2).Data);
        Assert.DoesNotContain(plainArmy, field => field.Number is 23 or 24 or 25 or 26);

        var dressed = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildCreateMarchRequest(1000, 2000, 555, 77, 1001, 10, false, 1002, 9, false, troops,
                specialVehicleId: 0, hero1SkinId: 7001, hero1Power: 123456, hero2SkinId: 7002, hero2Power: 654321)));
        var dressedArmy = Protocol.Parse(Assert.Single(Protocol.Parse(dressed.Body), field => field.Number == 2).Data);
        Assert.Equal(7001UL, Assert.Single(dressedArmy, field => field.Number == 23).Varint);
        Assert.Equal(7002UL, Assert.Single(dressedArmy, field => field.Number == 24).Varint);
        Assert.Equal(123456UL, Assert.Single(dressedArmy, field => field.Number == 25).Varint);
        Assert.Equal(654321UL, Assert.Single(dressedArmy, field => field.Number == 26).Varint);
    }

    [Fact]
    public void ParseMarchLifecycleNotices_DecodeSlotAndTimes()
    {
        var removeBody = Protocol.Concat(
            Protocol.FVarint(1, 4),
            Protocol.FVarint(2, 77));
        Assert.Equal(4UL, Protocol.ParseMarchRemoveNotice(removeBody));

        var startBody = Protocol.Concat(
            Protocol.FVarint(1, 77),
            Protocol.FVarint(2, 909090),
            Protocol.FVarint(3, 1_700_000_100),
            Protocol.FVarint(4, 1_700_000_460));
        var parsed = Protocol.ParseStartMarchTimeDataNotice(startBody);
        Assert.Equal(909090UL, parsed.MarchEntityId);
        Assert.Equal(1_700_000_100UL, parsed.StartTime);
        Assert.Equal(1_700_000_460UL, parsed.EndTime);
    }

    [Fact]
    public void FarmCatalog_CarriesNodeScienceGatesAndTroopSpeeds()
    {
        // world_resource.RequestScience: steel needs tech 5001, oil 5002,
        // food/wood are always available (game client 1.63 tables).
        Assert.All(FarmCatalog.NodesOf(FarmCatalog.FoodType), node => Assert.Equal(0u, node.RequestScience));
        Assert.All(FarmCatalog.NodesOf(FarmCatalog.WoodType), node => Assert.Equal(0u, node.RequestScience));
        Assert.All(FarmCatalog.NodesOf(FarmCatalog.SteelType), node => Assert.Equal(5001u, node.RequestScience));
        Assert.All(FarmCatalog.NodesOf(FarmCatalog.OilType), node => Assert.Equal(5002u, node.RequestScience));

        // Troop 111 (the common rank-4 infantry) marches at Speed 760 in the
        // game table; the speed prior scales the safe default by Speed/805.
        Assert.Equal(760u, FarmCatalog.Troop(111)?.Speed);
        var prior = FarmCatalog.CatalogInitialSpeed(111);
        Assert.InRange(prior, 600.0, 1600.0);
        Assert.True(prior < 1000.0, "a below-median stack must start from a slower prior than the default");
        Assert.Equal(0.0, FarmCatalog.CatalogInitialSpeed(999999));
    }

    [Fact]
    public void CreateMarchRequest_SpecialVehicleIsScalarField6OnlyWhenOwned()
    {
        var troops = new List<(uint TroopId, ulong Count)> { (111, 100) };

        var without = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildCreateMarchRequest(1000, 2000, 555, 77, 1001, 10, false, 0, 0, false, troops)));
        Assert.Equal(Protocol.CreateMarchRequest, without.Opcode);
        Assert.DoesNotContain(Protocol.Parse(without.Body), field => field.Number == 6);

        var withVehicle = Assert.Single(new Protocol.FrameReader().Feed(
            Protocol.BuildCreateMarchRequest(1000, 2000, 555, 77, 1001, 10, false, 0, 0, false, troops, 30001)));
        var fields = Protocol.Parse(withVehicle.Body);
        Assert.Equal(30001UL, Assert.Single(fields, field => field.Number == 6).Varint);
    }

    [Fact]
    public void ParseCarportNotices_ReadOwnedVehiclesAndHubState()
    {
        var entry1 = Protocol.FVarint(1, 30000);
        var entry2 = Protocol.FVarint(1, 30001);
        var data = Protocol.Concat(
            Protocol.FVarint(1, 30000),
            Protocol.FMsg(10, entry1),
            Protocol.FMsg(10, entry2),
            Protocol.FMsg(10, entry1));
        var body = Protocol.FMsg(1, data);

        var vehicles = Protocol.ParseCarportVehicleBaseNotice(body);
        Assert.Equal([30000u, 30001u], vehicles.Select(vehicle => vehicle.VehicleId).ToArray());

        var baseData = Protocol.Concat(
            Protocol.FVarint(1, 2),
            Protocol.FVarint(2, 4500),
            Protocol.FVarint(5, 1));
        var hub = Protocol.ParseCarportBaseNotice(Protocol.FMsg(1, baseData));
        Assert.Equal(new CarportBaseInfo(2, 4500, true), hub);
    }
}
