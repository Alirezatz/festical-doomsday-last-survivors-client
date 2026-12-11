using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// GrowUP extension coverage: building placement (create messages + tile
/// search), the Research Lab queue (science planner + wire shapes), hero EXP
/// feeding (item-use params + hero notices), and the shipped catalogs.
/// </summary>
public class GrowUpTests
{
    [Fact]
    public void BuildCityCreateBuildingRequest_EncodesTypeCoordAndQueue()
    {
        var frame = Protocol.BuildCityCreateBuildingRequest(1002, 3, -2, 1);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));

        Assert.Equal(Protocol.CityCreateBuildingRequest, decoded.Opcode);
        var fields = Protocol.Parse(decoded.Body);
        Assert.Equal(1002UL, Assert.Single(fields, field => field.Number == 1).Varint);
        Assert.Equal(1UL, Assert.Single(fields, field => field.Number == 3).Varint);

        var coord = Protocol.Parse(Assert.Single(fields, field => field.Number == 2).Data);
        Assert.Equal(3UL, Assert.Single(coord, field => field.Number == 1).Varint);
        Assert.Equal(unchecked((ulong)(long)-2), Assert.Single(coord, field => field.Number == 2).Varint);
    }

    [Fact]
    public void ParseCityCreateBuildingReply_ReadsTypeAndErrorCode()
    {
        var reply = Protocol.ParseCityCreateBuildingReply(Protocol.Concat(
            Protocol.FVarint(1, 1002),
            Protocol.FVarint(2, 1002),
            Protocol.FVarint(99, 7)));
        Assert.Equal(new CityCreateBuildingReply(1002, 7), reply);
    }

    [Fact]
    public void ParseCityBuildingUpdateNotice_ReadsPosition()
    {
        var coord = Protocol.Concat(
            Protocol.FVarint(1, unchecked((ulong)(long)-4)),
            Protocol.FVarint(2, 9));
        var building = Protocol.Concat(
            Protocol.FVarint(1, 55),
            Protocol.FVarint(2, 1001),
            Protocol.FVarint(3, 3),
            Protocol.FBytes(4, coord),
            Protocol.FVarint(5, 0),
            Protocol.FVarint(8, 1));

        var info = Protocol.ParseCityBuildingUpdateNotice(Protocol.FMsg(1, building));
        Assert.NotNull(info);
        Assert.True(info!.HasPosition);
        Assert.Equal(-4, info.PositionX);
        Assert.Equal(9, info.PositionY);
    }

    [Fact]
    public void ResearchMessages_RoundTrip()
    {
        var frame = Protocol.BuildResearchRequest(5001);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));
        Assert.Equal(Protocol.ResearchRequest, decoded.Opcode);
        Assert.Equal(5001UL, Assert.Single(Protocol.Parse(decoded.Body), field => field.Number == 1).Varint);

        Assert.Equal(0, Protocol.ParseResearchReply(Protocol.FVarint(99, 0)));
        Assert.Equal(42, Protocol.ParseResearchReply(Protocol.FVarint(99, 42)));

        var dealFrame = Protocol.BuildDealResearchRequest();
        var dealDecoded = Assert.Single(new Protocol.FrameReader().Feed(dealFrame));
        Assert.Equal(Protocol.DealResearchRequest, dealDecoded.Opcode);
        Assert.Empty(dealDecoded.Body);
    }

    [Fact]
    public void ParseDealResearchReply_ReadsTechInfo()
    {
        var info = Protocol.Concat(
            Protocol.FVarint(1, 5001),
            Protocol.FVarint(3, 1),
            Protocol.FVarint(4, 1_800_000_000));
        var reply = Protocol.ParseDealResearchReply(Protocol.Concat(
            Protocol.FMsg(1, info),
            Protocol.FVarint(99, 0)));

        Assert.Equal(0, reply.ErrorCode);
        Assert.Equal(new TechInfoData(5001, 1, 1_800_000_000), reply.Info);
    }

    [Fact]
    public void ParseAllTechNotice_ReadsLevelsAndWork()
    {
        static byte[] TechInfo(uint id, uint level) => Protocol.Concat(
            Protocol.FVarint(1, id),
            Protocol.FVarint(3, level));
        var work = Protocol.Concat(
            Protocol.FVarint(1, 1051),
            Protocol.FVarint(3, 1_700_000_000),
            Protocol.FVarint(4, 1_700_000_300),
            Protocol.FVarint(5, 300));
        var body = Protocol.Concat(
            Protocol.FMsg(1, TechInfo(5001, 1)),
            Protocol.FMsg(1, TechInfo(1051, 2)),
            Protocol.FMsg(2, work));

        var snapshot = Protocol.ParseAllTechNotice(body);
        Assert.Equal(2, snapshot.Infos.Count);
        Assert.Equal(new TechInfoData(1051, 2, 0), snapshot.Infos[1]);
        Assert.Equal(new ResearchWorkInfo(1051, 1_700_000_000, 1_700_000_300, 300), snapshot.Work);

        var idle = Protocol.ParseAllTechNotice(Protocol.FMsg(1, TechInfo(5001, 1)));
        Assert.Null(idle.Work);
    }

    [Fact]
    public void ParseUpdateHeroNotice_ReadsLevelStarAndExp()
    {
        var heroInfo = Protocol.Concat(
            Protocol.FVarint(1, 1094),
            Protocol.FVarint(2, 21),
            Protocol.FVarint(3, 4),
            Protocol.FVarint(5, 123_456),
            Protocol.FVarint(9, 1_700_000_000),
            Protocol.FVarint(18, 0));

        var hero = Protocol.ParseUpdateHeroNotice(Protocol.FMsg(1, heroInfo));
        Assert.NotNull(hero);
        Assert.Equal(1094UL, hero!.Id);
        Assert.Equal(21UL, hero.Level);
        Assert.Equal(4UL, hero.Star);
        Assert.Equal(123_456UL, hero.Exp);
        Assert.Equal(1_700_000_000UL, hero.CreateTime);
    }

    [Fact]
    public void ParseHeroAttrNotice_ReadsHeroExperienceUpdate()
    {
        var update = Protocol.ParseHeroAttrNotice(Protocol.Concat(
            Protocol.FVarint(1, 1094),
            Protocol.FVarint(2, 3),
            Protocol.FVarint(3, 0),
            Protocol.FVarint(4, 123_456)));

        Assert.Equal(new HeroAttributeUpdate(1094, 3, 0, 123_456), update);
        Assert.Equal((ushort)0x281B, Protocol.HeroAttrNotice);
    }

    [Fact]
    public void BuildItemUseRequest_WithParams_EncodesTargetHero()
    {
        var frame = Protocol.BuildItemUseRequest(53000, 2, [1094]);
        var decoded = Assert.Single(new Protocol.FrameReader().Feed(frame));

        Assert.Equal(Protocol.ItemUseRequest, decoded.Opcode);
        var fields = Protocol.Parse(decoded.Body);
        Assert.Equal(53000UL, Assert.Single(fields, field => field.Number == 1).Varint);
        Assert.Equal(2UL, Assert.Single(fields, field => field.Number == 2).Varint);
        Assert.Equal(1094UL, Assert.Single(fields, field => field.Number == 3).Varint);
    }

    [Fact]
    public void GrowUpHeroPlanner_UsesGenericManualsBeforeHeroSpecificManuals()
    {
        var heroes = new[]
        {
            new HeroRecord { Id = 1094, Level = 10, Exp = 500 }
        };
        var manuals = new[]
        {
            new ItemDefinition { Id = 53011, HeroExp = 1_000, TargetHero = 1094 },
            new ItemDefinition { Id = 53002, HeroExp = 1_000 }
        };
        var bag = new Dictionary<uint, ulong> { [53011] = 1, [53002] = 1 };

        var selected = GrowUpHeroPlanner.SelectNext(heroes, manuals, bag);

        Assert.NotNull(selected);
        Assert.Equal(53002u, selected!.Manual.Id);
        Assert.Equal(1094UL, selected.Hero.Id);
    }

    [Fact]
    public void GrowUpHeroPlanner_RespectsHeroSpecificTargetsAndEmptyStacks()
    {
        var heroes = new[]
        {
            new HeroRecord { Id = 1094, Level = 1, Exp = 0 },
            new HeroRecord { Id = 1011, Level = 5, Exp = 0 }
        };
        var manuals = new[]
        {
            new ItemDefinition { Id = 53012, HeroExp = 1_000, TargetHero = 1011 }
        };
        var bag = new Dictionary<uint, ulong> { [53012] = 1 };

        var selected = GrowUpHeroPlanner.SelectNext(heroes, manuals, bag);
        Assert.NotNull(selected);
        Assert.Equal(1011UL, selected!.Hero.Id);
        Assert.Null(GrowUpHeroPlanner.SelectNext(heroes, manuals,
            new Dictionary<uint, ulong> { [53012] = 0 }));
    }

    [Fact]
    public void GrowUpHeroPlanner_SkipsHeroesRejectedAsNotOwnedByServer()
    {
        var heroes = new[]
        {
            new HeroRecord { Id = 1016, Level = 1, Exp = 0 },
            new HeroRecord { Id = 1021, Level = 3, Exp = 100 }
        };
        var manuals = new[] { new ItemDefinition { Id = 53001, HeroExp = 500 } };
        var bag = new Dictionary<uint, ulong> { [53001] = 29 };

        var selected = GrowUpHeroPlanner.SelectNext(
            heroes, manuals, bag, new HashSet<ulong> { 1016 });

        Assert.NotNull(selected);
        Assert.Equal(1021UL, selected!.Hero.Id);
    }

    [Fact]
    public void GrowUpHeroPlanner_UsesSmallestCompatibleManualFirst()
    {
        var heroes = new[] { new HeroRecord { Id = 1094, Level = 10, Exp = 500 } };
        var manuals = new[]
        {
            new ItemDefinition { Id = 53007, HeroExp = 100_000 },
            new ItemDefinition { Id = 53011, HeroExp = 1_000, TargetHero = 1094 }
        };
        var bag = new Dictionary<uint, ulong> { [53007] = 1, [53011] = 1 };

        var selected = GrowUpHeroPlanner.SelectNext(heroes, manuals, bag);

        Assert.NotNull(selected);
        Assert.Equal(53011u, selected!.Manual.Id);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void GrowUpHeroPlanner_RequiresBothServerReplyAndHeroUpdate(
        bool useAcknowledged,
        bool heroUpdateConfirmed,
        bool expected)
    {
        Assert.Equal(expected, GrowUpHeroPlanner.IsConfirmed(useAcknowledged, heroUpdateConfirmed));
    }

    [Fact]
    public void GrowUpHeroPlanner_ReconcilesBagCountOnlyWhenNoNewerNoticeArrived()
    {
        Assert.Equal(0UL, GrowUpHeroPlanner.ReconcileBagCount(1, 1, 1));
        Assert.Null(GrowUpHeroPlanner.ReconcileBagCount(0, 1, 1));
    }

    [Fact]
    public void GrowUpResourcePlanner_UsesOnlyEnoughBagItemsAndRequiresFullCoverage()
    {
        var catalog = new[]
        {
            new ItemDefinition { Id = 10000, Resource = "food", Amount = 1_000 },
            new ItemDefinition { Id = 10010, Resource = "food", Amount = 10_000 },
            new ItemDefinition { Id = 11000, Resource = "wood", Amount = 1_000 }
        };
        var bag = new Dictionary<uint, ulong>
        {
            [10000] = 3,
            [10010] = 2,
            [11000] = 100
        };
        var plan = GrowUpResourcePlanner.Plan(
            [new CityResourceDeficit(1, 3, 11_000, 0)],
            bag,
            catalog);

        Assert.Equal(
            [new GrowUpResourceItemUse(10000, 1), new GrowUpResourceItemUse(10010, 1)],
            plan);
        Assert.Equal(23_000UL, GrowUpResourcePlanner.AvailableAmount("food", bag, catalog));
        Assert.Null(GrowUpResourcePlanner.Plan(
            [
                new CityResourceDeficit(1, 3, 11_000, 0),
                new CityResourceDeficit(1, 4, 101_000, 0)
            ],
            bag,
            catalog));
    }

    [Fact]
    public void BackendCommand_ParsesGrowUpBagResourceSettingsAndDecision()
    {
        var start = BackendCommand.Parse(
            """{"action":"growup_start","use_bag_resources":true}""");
        Assert.True(start?.UseBagResources);

        var decision = BackendCommand.Parse(
            """{"action":"growup_resource_decision","request_id":"abc123","approved":true}""");
        Assert.Equal("abc123", decision?.RequestId);
        Assert.True(decision?.Approved);
    }

    [Fact]
    public void CityPlacement_FindsFreeTileAndSkipsRejected()
    {
        var buildings = new[]
        {
            new CityBuildingInfo(1, 1000, 25, 0, 0, PositionX: 0, PositionY: 0, HasPosition: true),
            new CityBuildingInfo(2, 1013, 3, 0, 1, PositionX: 10, PositionY: 0, HasPosition: true)
        };
        uint SizeOf(uint type) => type == 1000 ? 10u : type == 1013 ? 5u : 3u;

        var first = CityPlacement.FindFreeCoord(buildings, 1002, 3, SizeOf, new HashSet<(uint, int, int)>());
        Assert.NotNull(first);
        // Not overlapping the castle (0..9, 0..9) or the tower (10..14, 0..4).
        Assert.False(first!.Value.X < 10 && first.Value.X + 2 >= 0 && first.Value.Y < 10 && first.Value.Y + 2 >= 0);

        var rejected = new HashSet<(uint, int, int)> { (1002, first.Value.X, first.Value.Y) };
        var second = CityPlacement.FindFreeCoord(buildings, 1002, 3, SizeOf, rejected);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
    }

    private static ScienceCatalog SampleScienceCatalog() => new(
        1001,
        [
            new ScienceTechnology(5001, 1, 1, 0, "Steel Cutting Tech"),
            new ScienceTechnology(1051, 1, 5, 0, "Productivity Improvement")
        ],
        [
            new ScienceLevelRule(5001, 1, [], 1001, 2,
                [new CityResourceRequirement(1, 3, 1000)], 30),
            new ScienceLevelRule(1051, 1, [(5001, 1)], 1001, 2,
                [new CityResourceRequirement(1, 3, 4000)], 300),
            new ScienceLevelRule(1051, 2, [(5001, 1)], 1001, 5,
                [new CityResourceRequirement(1, 3, 4000)], 300)
        ]);

    [Fact]
    public void SciencePlanner_WalksPrerequisitesLabAndResources()
    {
        var catalog = SampleScienceCatalog();
        var rich = new CityResourceBalances(Food: 100_000, Wood: 0, Steel: 0, Oil: 0);
        var poor = new CityResourceBalances(Food: 10, Wood: 0, Steel: 0, Oil: 0);
        var buildings = new Dictionary<uint, uint> { [1001] = 2 };

        // Nothing researched, lab at 2: the first tech is ready.
        var ready = SciencePlanner.RecommendNext(catalog, new Dictionary<uint, uint>(), buildings, rich);
        Assert.Equal("ready", ready.Status);
        Assert.Equal(5001u, ready.TechId);

        // Same state but broke: resources block with the deficit spelled out.
        var blocked = SciencePlanner.RecommendNext(catalog, new Dictionary<uint, uint>(), buildings, poor);
        Assert.Equal("resources", blocked.Status);
        Assert.Equal(5001u, blocked.TechId);
        Assert.Single(blocked.ResourceDeficits);

        // 5001 done, lab still 2: 1051 L1 ready; L2 would need lab 5.
        var next = SciencePlanner.RecommendNext(
            catalog, new Dictionary<uint, uint> { [5001] = 1 }, buildings, rich);
        Assert.Equal("ready", next.Status);
        Assert.Equal(1051u, next.TechId);
        Assert.Equal(1u, next.NextLevel);

        var labBlocked = SciencePlanner.RecommendNext(
            catalog, new Dictionary<uint, uint> { [5001] = 1, [1051] = 1 }, buildings, rich);
        Assert.Equal("building_level", labBlocked.Status);
        Assert.Equal((1001u, 5u, 2u), labBlocked.MissingBuildingLevel);

        // Prerequisite missing entirely: 1051 cannot start before 5001.
        var prereq = SciencePlanner.RecommendNext(
            catalog, new Dictionary<uint, uint>(), new Dictionary<uint, uint> { [1001] = 9 }, rich);
        Assert.Equal("ready", prereq.Status); // 5001 itself is ready first (tree order)

        // Everything maxed: done.
        var done = SciencePlanner.RecommendNext(
            catalog, new Dictionary<uint, uint> { [5001] = 1, [1051] = 5 }, buildings, rich);
        Assert.Equal("done", done.Status);
    }

    [Fact]
    public void CityGrowthPlanner_MaxedBuildingIsSkippedNotBlocking()
    {
        var catalog = new CityGrowthCatalog(
            1,
            [
                new CityBuildingLevelRule(1000, 1, 0, [], [], 2, "city_name1000"),
                new CityBuildingLevelRule(1000, 2, 0,
                    [new CityResourceRequirement(1, 3, 100)], [], 2, "city_name1000")
            ],
            new Dictionary<uint, string> { [3] = "food" });
        var snapshot = new CityInfoSnapshot
        {
            Buildings = [new CityBuildingInfo(1, 1000, 2, 0, 0)],
            Works = [],
            CityKnown = true,
            QueueKnown = true,
            SecondQueueOpen = false,
            ErrorCode = 0
        };

        var recommendation = CityGrowthPlanner.RecommendNext(
            snapshot, new CityResourceBalances(1_000_000, 0, 0, 0), catalog);

        Assert.Null(recommendation);
    }

    [Fact]
    public void CityGrowthPlanner_PreservesSelectedInstanceForRepeatedBuildingTypes()
    {
        var catalog = new CityGrowthCatalog(
            1,
            [
                new CityBuildingLevelRule(1004, 9, 0,
                    [new CityResourceRequirement(1, 4, 100)], [], 2, "city_name1004")
            ],
            new Dictionary<uint, string> { [4] = "wood" });
        var snapshot = new CityInfoSnapshot
        {
            Buildings =
            [
                new CityBuildingInfo(5, 1004, 8, 0, 0),
                new CityBuildingInfo(6, 1004, 7, 0, 1)
            ],
            Works = [],
            CityKnown = true,
            QueueKnown = true,
            ErrorCode = 0
        };

        var recommendation = CityGrowthPlanner.RecommendNext(
            snapshot, new CityResourceBalances(0, 1_000, 0, 0), catalog);

        Assert.NotNull(recommendation);
        Assert.Equal(5UL, recommendation.BuildingInstanceId);
        Assert.Equal(1004u, recommendation.BuildingId);
        Assert.Equal("ready", recommendation.Status);
    }

    [Fact]
    public void CityGrowthPlanner_ReportsCompleteOnlyWhenKnownBuildingsAreMaxedAndIdle()
    {
        var catalog = new CityGrowthCatalog(
            1,
            [
                new CityBuildingLevelRule(1000, 1, 0, [], [], 2, "city_name1000"),
                new CityBuildingLevelRule(1000, 2, 0, [], [], 2, "city_name1000")
            ],
            new Dictionary<uint, string>());
        CityInfoSnapshot Snapshot(
            IReadOnlyList<CityBuildingInfo> buildings,
            IReadOnlyList<CityBuildWorkInfo>? works = null) => new()
        {
            Buildings = buildings,
            Works = works ?? [],
            CityKnown = true,
            QueueKnown = true,
            ErrorCode = 0
        };

        Assert.True(CityGrowthPlanner.IsComplete(
            Snapshot([new CityBuildingInfo(1, 1000, 2, 0, 0)]), catalog));
        Assert.False(CityGrowthPlanner.IsComplete(
            Snapshot([new CityBuildingInfo(1, 1000, 1, 0, 0)]), catalog));
        Assert.False(CityGrowthPlanner.IsComplete(
            Snapshot([new CityBuildingInfo(1, 1000, 2, 0, 0)],
                [new CityBuildWorkInfo(1, 1, 1, 2)]), catalog));
        Assert.False(CityGrowthPlanner.IsComplete(
            Snapshot([new CityBuildingInfo(1, 9999, 99, 0, 0)]), catalog));
    }

    [Fact]
    public void ShippedCatalogs_LoadEmbeddedCopies()
    {
        var buildings = CityBuildingCatalog.LoadDefault();
        Assert.Equal("Research Lab", buildings.NameOf(1001));
        Assert.Equal("Headquarters", buildings.NameOf(1000));
        Assert.Equal(10u, buildings.SizeOf(1000));
        Assert.Equal("#999999", buildings.NameOf(999999));

        var science = ScienceCatalog.LoadDefault();
        Assert.Equal(1001u, science.LabBuildingId);
        Assert.NotEmpty(science.Technologies);
        Assert.Contains(science.Technologies, technology => technology.Id == 5001);
        Assert.NotNull(science.FindLevel(5001, 1));
        // ItemCatalog prefers the machine's runtime catalog when present, so
        // its hero-exp entries are covered by the extractor integration test
        // (real bundles) instead of depending on the local runtime folder.
    }
}
