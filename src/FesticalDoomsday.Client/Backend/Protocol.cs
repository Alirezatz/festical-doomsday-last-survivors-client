using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Backend;

/// <summary>Mirrors the Python <c>ProtocolError</c> exception.</summary>
public sealed class ProtocolError : Exception
{
    public ProtocolError(string message) : base(message)
    {
    }
}

public enum PbKind
{
    Varint,
    Bytes,
    Fixed64,
    Fixed32
}

/// <summary>One decoded protobuf field.</summary>
public sealed class PbField
{
    public PbField(int number, PbKind kind, ulong varint, byte[] data)
    {
        Number = number;
        Kind = kind;
        Varint = varint;
        Data = data;
    }

    public int Number { get; }
    public PbKind Kind { get; }
    public ulong Varint { get; }
    public byte[] Data { get; }

    public bool IsVarint => Kind == PbKind.Varint;
    public bool IsBytes => Kind == PbKind.Bytes;

    /// <summary>Decodes the field as text, replacing invalid sequences like Python's errors="replace".</summary>
    public string Text() => Data.Length == 0 ? string.Empty : Encoding.UTF8.GetString(Data);
}

/// <summary>An Alliance (guild) record as returned by the search / recommend list replies.</summary>
public sealed class GuildInfo
{
    public ulong Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string ShortName { get; init; } = string.Empty;
}

/// <summary>Decoded <c>MsgLS2CLLoginReply</c> (opcode 0x279E).</summary>
public sealed class LsLoginReply
{
    public ulong? PlayerId { get; init; }
    public string? NetIp { get; init; }
    public int? NetPort { get; init; }
    public string? LoginSession { get; init; }
    public string? ServerVersion { get; init; }
    public ulong? KingdomId { get; init; }
    public string? Country { get; init; }
    public ulong? ErrorCode { get; init; }
}

/// <summary>Decoded <c>MsgGS2CLLoginReply</c>: server build string and error code (field 99).</summary>
public sealed record GsLoginReply(string? ServerVersion, ulong ErrorCode);

/// <summary>Decoded <c>MsgCL2LSLoginRequest</c> (opcode 0x279D) field layout.</summary>
public sealed class LsLoginFields
{
    public ulong? Account { get; init; }
    public byte[]? WebSession { get; init; }
    public byte[]? Mac { get; init; }
    public ulong? Language { get; init; }
    public ulong? AreaId { get; init; }
    public byte[]? GameId { get; init; }
    public ulong? CampId { get; init; }
    public byte[]? Udid { get; init; }
    public ulong? BeManagedId { get; init; }
    public ulong? AiRobot { get; init; }
}

/// <summary>One active alliance assistance request from <c>MsgGS2CLGuildAssistListReply</c>.</summary>
public sealed class GuildAssistDetailRecord
{
    public ulong PlayerId { get; init; }
    public ulong AssistType { get; init; }
    public ulong ItemId { get; init; }
    public ulong ItemLevel { get; init; }
    public ulong ItemParam { get; init; }
    public ulong MaxTimes { get; init; }
    public ulong HelpedTimes { get; init; }
    public bool IsHelped { get; init; }
    public int CompletedHelpers { get; init; }
    public int WaitingHelpers { get; init; }

    /// <summary>
    /// The viewer has not helped this request yet and the request still needs
    /// help. The game keeps answered requests in the same list until they
    /// expire, so this is what decides whether a help request is worth sending.
    /// </summary>
    public bool NeedsHelp => PlayerId != 0 && !IsHelped && (MaxTimes == 0 || HelpedTimes < MaxTimes);

    public string Describe() =>
        $"player {PlayerId} type {AssistType} item {ItemId} level {ItemLevel} " +
        $"helped {HelpedTimes}/{MaxTimes} helpers {CompletedHelpers} waiting {WaitingHelpers} " +
        $"{(IsHelped ? "(already helped by us)" : NeedsHelp ? "(open)" : "(full)")}";
}

/// <summary>Result of <c>parse_guild_assist_list_reply</c>.</summary>
public sealed class GuildAssistListReply
{
    public int PendingCount { get; init; }
    public int DetailsCount { get; init; }
    public ulong ErrorCode { get; init; }
    public IReadOnlyList<GuildAssistDetailRecord> Details { get; init; } =
        Array.Empty<GuildAssistDetailRecord>();
}

/// <summary>Result of <c>parse_guild_assist_help_other_reply</c>.</summary>
public sealed class GuildAssistHelpReply
{
    public ulong AssistCount { get; init; }
    public ulong Contribution { get; init; }
    public ulong ErrorCode { get; init; }
}

/// <summary>GuildGiftType enum values of the alliance-gift messages, refreshed
/// by Update Client through the runtime layout (compiled values are fallbacks).</summary>
public static class GuildGiftTypes
{
    public static uint Guild => Protocol.LayoutEnumUInt("Protomsg.GuildGiftType", "KGuildGiftTypeGuild", 0);
    public static uint Normal => Protocol.LayoutEnumUInt("Protomsg.GuildGiftType", "KGuildGiftTypeNormal", 1);
    public static uint Rare => Protocol.LayoutEnumUInt("Protomsg.GuildGiftType", "KGuildGiftTypeRare", 2);
}

/// <summary>One pending alliance gift as pushed by the server (GuildGiftInfo).</summary>
public sealed record GuildGiftEntry(ulong UniqueId, uint GiftId, bool IsClaimed, long ExpiredTime);

/// <summary>Reply of a claim-all-by-type request: how many gifts it claimed, plus the server error code.</summary>
public sealed record GuildGiftClaimAllResult(uint Type, int ClaimedCount, int ErrorCode);

/// <summary>Reply of a single-gift claim request.</summary>
public sealed record GuildGiftClaimResult(uint Type, ulong UniqueId, int ErrorCode);

/// <summary>Alliance Fort resources returned by a player-resource claim.</summary>
public sealed record AllianceFortClaimResult(IReadOnlyList<ResourceGrant> Resources, int ErrorCode);

/// <summary>One activity task slot as pushed by the server (TaskStatus 2 = claimable).</summary>
public sealed record ActivityTaskEntry(uint TaskId, uint Status, ulong Value);

/// <summary>Reply of the batch activity-task claim: how many tasks it paid out, plus the server error code.</summary>
public sealed record ActivityAllTaskRewardResult(uint ActivityId, uint SubId, int ClaimedCount, int ErrorCode);

/// <summary>Reply of the per-activity NewMall fetch-all claim.</summary>
public sealed record NewMallFetchAllResult(uint ActivityId, int ErrorCode);

/// <summary>One alliance technology's progress: its level and the points donated toward the next one.</summary>
public sealed record GuildTechInfoData(uint Level, long Points);

/// <summary>One alliance skill technology's charge: accumulated energy and when its cooldown ends.</summary>
public sealed record GuildTechSkillData(long Energy, long CdEndTime);

/// <summary>
/// The account's own donation chances: normal chances still stored (more
/// regenerate with time, one per 20 minutes up to the cap), how many gem
/// (advanced) donations were used, and the timestamp the stored count
/// refers to.
/// </summary>
public sealed record GuildTechDonateInfoData(int AdvDonateCnt, int NorDonateLeftCnt, long NorDonateStartTime);

/// <summary>The full alliance technology state pushed by the server.</summary>
public sealed record GuildTechDataSnapshot(
    IReadOnlyDictionary<uint, GuildTechInfoData> Techs,
    IReadOnlyDictionary<uint, GuildTechSkillData> Skills,
    uint RecommendedTechId,
    bool RecommendedIsSkill,
    uint ResearchTechId,
    long ResearchCompleteTime,
    uint UsingSkillTechId,
    long SkillEndTime,
    long DailyValue);

/// <summary>Reply of a per-technology info query.</summary>
public sealed record GuildTechInfoReplyResult(uint TechId, GuildTechInfoData? Info, int ErrorCode);

/// <summary>Reply of a donation: points granted, the account's refreshed chances, the technology's new progress.</summary>
public sealed record GuildTechDonateReplyResult(
    uint TechId,
    long Rate,
    GuildTechDonateInfoData? DonateInfo,
    GuildTechInfoData? TechInfo,
    GuildTechSkillData? SkillInfo,
    long DailyValue,
    uint RealUseNorDonateCnt,
    int ErrorCode);

/// <summary>One technology change broadcast to the whole alliance.</summary>
public sealed record GuildTechInfoUpdateResult(
    uint TechId,
    GuildTechInfoData? TechInfo,
    GuildTechSkillData? SkillInfo,
    uint ResearchTechId,
    long CompleteTime,
    uint UsingSkillTechId,
    long SkillEndTime);

public sealed record CityBuildingInfo(
    ulong Id, uint Type, uint Level, uint Status, uint Index,
    int PositionX = 0, int PositionY = 0, bool HasPosition = false);

public sealed record CityBuildWorkResource(uint Type, uint Id, ulong Amount);

public sealed record CityBuildWorkInfo(
    ulong Id,
    ulong BuildingId,
    ulong StartTime,
    ulong EndTime,
    uint QueueIndex = 0,
    ulong ExpiredTime = 0,
    ulong WorkTime = 0,
    IReadOnlyList<CityBuildWorkResource>? Resources = null,
    uint BuyNum = 0);

public sealed class CityInfoSnapshot
{
    public IReadOnlyList<CityBuildingInfo> Buildings { get; init; } = Array.Empty<CityBuildingInfo>();
    public IReadOnlyList<CityBuildWorkInfo> Works { get; init; } = Array.Empty<CityBuildWorkInfo>();
    public IReadOnlyList<CityBuildWorkInfo> QueueSlots { get; init; } = Array.Empty<CityBuildWorkInfo>();
    public bool CityKnown { get; init; }
    public bool QueueKnown { get; init; }
    public bool SecondQueueOpen { get; init; }
    public int ErrorCode { get; init; }

    public bool IsQueueSlotUnlockKnown(CityBuildWorkInfo slot, ulong nowUnix) =>
        slot.Id != 2 || SecondQueueOpen || slot.ExpiredTime == 0 || slot.ExpiredTime > nowUnix;

    public bool IsQueueSlotUnlocked(CityBuildWorkInfo slot, ulong nowUnix) =>
        IsQueueSlotUnlockKnown(slot, nowUnix) &&
        (slot.ExpiredTime == 0 ||
         (slot.Id == 2 && SecondQueueOpen) ||
         slot.ExpiredTime > nowUnix);

    public bool WorkerCountKnown(ulong nowUnix) =>
        QueueSlots.All(slot => IsQueueSlotUnlockKnown(slot, nowUnix));

    public int WorkerCount(ulong nowUnix) =>
        QueueSlots.Count(slot => IsQueueSlotUnlocked(slot, nowUnix) || slot.BuildingId != 0);

    public int IdleWorkerCount(ulong nowUnix) =>
        QueueSlots.Count(slot => slot.BuildingId == 0 && IsQueueSlotUnlocked(slot, nowUnix));

    public uint? FirstFreeQueueIndex(ulong nowUnix) =>
        QueueSlots.FirstOrDefault(slot =>
            slot.BuildingId == 0 && IsQueueSlotUnlocked(slot, nowUnix))?.QueueIndex;
}

public sealed class CityBuildQueueSnapshot
{
    public IReadOnlyList<CityBuildWorkInfo> Works { get; init; } = Array.Empty<CityBuildWorkInfo>();
    public IReadOnlyList<CityBuildWorkInfo> QueueSlots { get; init; } = Array.Empty<CityBuildWorkInfo>();
    public bool Known { get; init; }
    public bool SecondQueueOpen { get; init; }
}

/// <summary>Reply to a city building upgrade request: building id and server error code (0 = accepted).</summary>
public sealed record CityUpgradeReply(uint BuildingId, int ErrorCode);

/// <summary>Reply to a city building create request: echo of the building type and the server error code (0 = accepted).</summary>
public sealed record CityCreateBuildingReply(uint BuildingType, int ErrorCode);

/// <summary>One personal researched technology level (MsgGS2CLAllTechNotice infos / deal reply).</summary>
public sealed record TechInfoData(uint TechId, uint Level, ulong LastSwitchTime);

/// <summary>The technology currently being researched in the lab, with its server end time.</summary>
public sealed record ResearchWorkInfo(uint TechId, ulong StartTime, ulong EndTime, ulong WorkTimeLength);

/// <summary>Personal research state pushed by the server after login and on every change.</summary>
public sealed record TechSnapshot(IReadOnlyList<TechInfoData> Infos, ResearchWorkInfo? Work);

/// <summary>Reply to a deal (collect finished research) request: the finalized tech info and the error code.</summary>
public sealed record DealResearchReply(int ErrorCode, TechInfoData? Info);

// ---- Refinery (TroopEquipFarm / Smelting Vat) -------------------------------

/// <summary>The Refinery city building type id (<c>gameconfig_city_building</c> 1074).</summary>
public static class RefineryBuilding
{
    public const uint TypeId = 1074;

    /// <summary>Seed ids of <c>gameconfig_troopequip_farm_seed</c>: 1 Common, 2 Rare, 3 Precious ore.</summary>
    public const uint CommonSeedId = 1;
    public const uint RareSeedId = 2;
    public const uint PreciousSeedId = 3;

    /// <summary>Bag item ids of the three ores the seeds refine, refreshed by
    /// Update Client from <c>gameconfig_troopequip_farm_seed</c> (compiled
    /// values are the no-catalog fallbacks).</summary>
    public static uint CommonOreItemId => (uint)FarmCatalog.RefineryOreItemId(CommonSeedId, 89000);
    public static uint RareOreItemId => (uint)FarmCatalog.RefineryOreItemId(RareSeedId, 89001);
    public static uint PreciousOreItemId => (uint)FarmCatalog.RefineryOreItemId(PreciousSeedId, 89002);
}

/// <summary>One seed stack of the Refinery (farm-seed config id, count, source kind).</summary>
public sealed record RefinerySeedInfo(uint SeedId, ulong SeedNum, uint Source);

/// <summary>What is currently refining on one vat: input seed, rolled output crop, ready time (unix seconds).</summary>
public sealed record RefineryCropInfo(uint SeedId, uint CropId, long HarvestTime);

/// <summary>One Smelting Vat (land) of the Refinery and what is refining on it, if anything.</summary>
public sealed record RefineryLandInfo(
    uint LandId,
    RefineryCropInfo? Crop,
    uint RewardId,
    long PrivilegeEndTime)
{
    public bool IsEmpty => Crop is null || Crop.SeedId == 0 || Crop.CropId == 0;

    public bool IsReady(long nowUnixSeconds) =>
        Crop is { } crop && crop.HarvestTime > 0 && crop.HarvestTime <= nowUnixSeconds;

    public bool IsGrowing(long nowUnixSeconds) =>
        Crop is { } crop && crop.HarvestTime > nowUnixSeconds;
}

/// <summary>One stored speedup effect (machine oil) of the Refinery bag.</summary>
public sealed record RefineryEffectInfo(uint Type, uint Num);

/// <summary>The Refinery auto settings the server keeps for the account.</summary>
public sealed record RefinerySettings(
    bool AutoHarvest,
    IReadOnlyList<uint> AutoSeeds,
    IReadOnlyList<uint> AutoManures,
    uint Step);

/// <summary>
/// The whole Refinery state of an account (<c>TroopEquipFarmInfo</c>): level
/// and experience, the daily seed allotment, every vat, the stored seeds,
/// the pending (uncollected) awards and the stored speedup effects.
/// </summary>
public sealed class RefineryInfo
{
    public ulong Exp { get; set; }
    public uint Level { get; set; }
    public long DailyResetTime { get; set; }
    public IReadOnlyList<RefinerySeedInfo> DailySeeds { get; set; } = Array.Empty<RefinerySeedInfo>();
    public IReadOnlyList<RefineryLandInfo> Lands { get; set; } = Array.Empty<RefineryLandInfo>();
    public RefinerySettings? Settings { get; set; }
    public IReadOnlyList<RefinerySeedInfo> Seeds { get; set; } = Array.Empty<RefinerySeedInfo>();
    public IReadOnlyList<ResourceGrant> Awards { get; set; } = Array.Empty<ResourceGrant>();
    public IReadOnlyList<RefineryEffectInfo> Effects { get; set; } = Array.Empty<RefineryEffectInfo>();

    /// <summary>Whether the server said the Refinery is open for this account (query replies only).</summary>
    public bool? Open { get; set; }

    public bool HasPendingAwards => Awards.Any(award => award.Value > 0);

    /// <summary>Stored seed count of one farm-seed id (0 when the stack is absent).</summary>
    public ulong SeedCount(uint seedId) =>
        Seeds.Where(seed => seed.SeedId == seedId).Aggregate(0UL, (sum, seed) =>
            sum > ulong.MaxValue - seed.SeedNum ? ulong.MaxValue : sum + seed.SeedNum);
}

/// <summary>One land the client asks to plant (start refining) in a Plant request.</summary>
public sealed record RefineryLandPlant(uint LandId, uint SeedId);

/// <summary>Reply of <c>MsgGS2CLTroopEquipFarmQueryReply</c>.</summary>
public sealed record RefineryQueryReply(RefineryInfo? Info, int ErrorCode);

/// <summary>Reply of <c>MsgGS2CLTroopEquipFarmPlantReply</c>.</summary>
public sealed record RefineryPlantReply(
    IReadOnlyList<RefineryLandPlant> Lands,
    bool IsAuto,
    RefineryInfo? Info,
    int ErrorCode);

/// <summary>Reply of <c>MsgGS2CLTroopEquipFarmHarvestReply</c>.</summary>
public sealed record RefineryHarvestReply(
    RefineryInfo? Info,
    IReadOnlyList<ResourceGrant> Awards,
    bool AutoHarvest,
    bool ToBag,
    int ErrorCode);

/// <summary>Reply of the empty-request Refinery calls (GetBagRes / Uplev), which echo the farm info and any awards.</summary>
public sealed record RefineryActionReply(
    RefineryInfo? Info,
    IReadOnlyList<ResourceGrant> Awards,
    int ErrorCode);

/// <summary>The kingdom-wide buff currently active, from MsgGS2CLKingdomBuffMainInfoReply (0 = none).</summary>
public sealed record KingdomBuffInfo(uint BuffId, ulong ExpireTimeSeconds, ulong CdTimeSeconds, int ErrorCode);

/// <summary>
/// Whether the player currently belongs to an Alliance, and which one.
/// A guildless player is a real state: the assist list then fails with
/// <see cref="Protocol.GuildNotJoinedError"/> until the player joins a guild.
/// </summary>
public sealed class GuildState
{
    public static GuildState Unknown { get; } = new();

    public bool Known { get; init; }
    public ulong? GuildId { get; init; }
    public string? Name { get; init; }
    public string? ShortName { get; init; }
    public ulong Position { get; init; }
    public int ErrorCode { get; init; }

    public bool InGuild => GuildId is > 0;

    public string DisplayName
    {
        get
        {
            if (!InGuild)
                return string.Empty;
            if (string.IsNullOrEmpty(ShortName))
                return Name ?? $"#{GuildId}";
            return string.IsNullOrEmpty(Name) ? $"[{ShortName}]" : $"[{ShortName}]{Name}";
        }
    }
}

/// <summary>One Battle Royale (Bounty) formation entry.</summary>
public sealed class EatChickenArmy
{
    public ulong HeroId { get; init; }
    public ulong HeroLevel { get; init; }
    public bool HeroAwakened { get; init; }
    public ulong TroopId { get; init; }
    public ulong TroopCount { get; init; }
}

/// <summary>Decoded <c>MsgGS2CLEatChickenPairingInfoReply</c> (0x30D6).</summary>
public sealed class EatChickenPairingInfo
{
    public ulong ErrorCode { get; init; }
    public ulong Status { get; init; }
    public EatChickenArmy? Army { get; init; }
}

/// <summary>Decoded <c>MsgGS2CLEatChickenPairingRegisterReply</c> (0x30D8).</summary>
public sealed class EatChickenRegisterReply
{
    public ulong ErrorCode { get; init; }
    public EatChickenArmy? Army { get; init; }
}

/// <summary>One owned hero, learned from the full roster and hero update notices.</summary>
public sealed class HeroRecord
{
    public ulong Id { get; init; }
    public ulong Level { get; init; }
    public bool Awakened { get; init; }
    /// <summary>Equipped hero skin id (HeroInfo field 22 in the 1.63 layout).</summary>
    public ulong SkinId { get; init; }
    /// <summary>Server-reported hero battle power (HeroInfo field 25 in the 1.63 layout).</summary>
    public ulong BattlePower { get; init; }
    /// <summary>Total experience the hero has accumulated (HeroInfo field 5).</summary>
    public ulong Exp { get; init; }
    /// <summary>Server-recorded acquisition timestamp (HeroInfo field 9).</summary>
    public ulong CreateTime { get; init; }
    /// <summary>Hero star level, which caps the reachable hero level (HeroInfo field 3).</summary>
    public ulong Star { get; init; }
}

/// <summary>One hero attribute change from <c>MsgGS2CLHeroAttrNotice</c> (0x281B).</summary>
public sealed record HeroAttributeUpdate(ulong HeroId, ulong Attribute, ulong Id, ulong Value);

/// <summary>One owned troop stack, learned from <c>MsgGS2CLAllArmyNotice</c> (0x2711).</summary>
public sealed class TroopRecord
{
    public ulong Id { get; init; }
    public ulong Count { get; init; }
}

/// <summary>
/// One owned special (Custom Hub) vehicle, learned from
/// <c>MsgGS2CLCarportVehicleBaseNotice</c> (0x3254). Special vehicles are
/// permanent: one config id (30000-30011) rides in every march it is picked
/// for, sent as the scalar VehicleId field of the create-march request —
/// never as a consumable troop stack.
/// </summary>
public sealed record SpecialVehicleRecord(uint VehicleId);

/// <summary>The Custom Hub building state from <c>MsgGS2CLCarportBaseNotice</c> (0x3256).</summary>
public sealed record CarportBaseInfo(uint Level, uint Exp, bool IsFuncOpen);

/// <summary>One stackable item, learned from <c>MsgGS2CLAllItemNotice</c> (0x2780).</summary>
public sealed class ItemRecord
{
    public uint Id { get; init; }
    public ulong Count { get; init; }
}

/// <summary>One resource paid out by the server, for example 1,000 Food.</summary>
public sealed class ResourceGrant
{
    public uint ResType { get; init; }
    public uint SubType { get; init; }
    public ulong Value { get; init; }
}

/// <summary>Decoded <c>MsgGS2CLItemUseReply</c> (0x2782).</summary>
public sealed class ItemUseResult
{
    public uint Id { get; init; }
    public uint Count { get; init; }
    public int ErrorCode { get; init; }
    public IReadOnlyList<ResourceGrant> Rewards { get; init; } = Array.Empty<ResourceGrant>();

    public bool Success => ErrorCode == 0;
}

/// <summary>One side (the sender or the target) of a Trading Post capacity reply.</summary>
public sealed class CarriageCapacityEntry
{
    public ulong PlayerId { get; init; }

    /// <summary>Resources this side already sent today (field 2 of the message).</summary>
    public ulong SentToday { get; init; }

    /// <summary>Resources this side already received today (field 3 of the message).</summary>
    public ulong ReceivedToday { get; init; }

    /// <summary>Trading Post level; 0 means the player has no Trading Post.</summary>
    public uint TradingPostLevel { get; init; }
}

/// <summary>Decoded <c>MsgGS2CLGetCarriageCapacityReply</c> (0x2A6F).</summary>
public sealed class CarriageCapacityReply
{
    public ulong RegionId { get; init; }
    public int ErrorCode { get; init; }
    public IReadOnlyList<CarriageCapacityEntry> Entries { get; init; } =
        Array.Empty<CarriageCapacityEntry>();
}

/// <summary>
/// One castle that <c>MsgGS2CLSyncEntitiesDataNotice</c> (0x298D) announced. Its
/// <see cref="EntityId"/> is the id a transport truck is addressed to.
/// </summary>
public sealed class WorldCastle
{
    public ulong EntityId { get; init; }
    public ulong PlayerId { get; init; }
    public string PlayerName { get; init; } = string.Empty;
    public string GuildShortName { get; init; } = string.Empty;
}

/// <summary>
/// One entity of the map view (<c>MsgGS2CLSyncEntitiesDataNotice</c>, 0x298D).
/// The game announces every kind of map object through this one message, a
/// castle, a resource node or a guild object, and every one of them carries its
/// world position in component kind 1.
/// </summary>
public sealed class WorldEntity
{
    /// <summary>The game's entity kind; 101 is a castle and 103 is a collect node.</summary>
    public uint Kind { get; init; }

    public ulong EntityId { get; init; }

    /// <summary>Player that owns a castle, from its profile component.</summary>
    public ulong PlayerId { get; init; }

    /// <summary>World X, from component 1: <c>{ 2: { 1: X, 2: Y } }</c>.</summary>
    public long X { get; init; }

    /// <summary>World Y, from component 1.</summary>
    public long Y { get; init; }

    public bool HasPosition { get; init; }

    /// <summary>Remaining stock from collect-info component 9, when the sync includes it.</summary>
    public ulong? RemainingResource { get; init; }

    /// <summary>
    /// When the cache layer last saw this entity in a sync. The parser leaves it
    /// at <see cref="DateTime.MinValue"/>; the farm cache sets it on insert/merge
    /// and evicts anything not refreshed for its TTL.
    /// </summary>
    public DateTime LastSeenUtc { get; set; }

    /// <summary>world_resource config id from resource-node component 15.</summary>
    public uint? ResourceConfigId { get; init; }

    /// <summary>Resource-node level from component 15.</summary>
    public uint? ResourceLevel { get; init; }

    /// <summary>True when the sync includes an active gathering assignment.</summary>
    public bool IsOccupied { get; init; }

    /// <summary>Whether this sync explicitly reports the node's occupancy state.</summary>
    public bool HasOccupancyState { get; init; }

    /// <summary>The node entity included profile component 2 in this sync.</summary>
    public bool HasProfileComponent { get; init; }

    /// <summary>Byte length of profile component 2; the component's content is not decoded for occupancy.</summary>
    public int ProfileComponentLength { get; init; }

    /// <summary>Occupancy hint from profile component 2 data.Length > 0.</summary>
    public bool ProfileIndicatesOccupied { get; init; }

    /// <summary>Explicit occupancy value from collect component 9 field 5, when present.</summary>
    public bool? CollectIndicatesOccupied { get; init; }

    /// <summary>Straight-line distance to a point, in the map's own units.</summary>
    public double DistanceTo(long x, long y)
    {
        if (!HasPosition)
            return double.MaxValue;
        var dx = (double)(X - x);
        var dy = (double)(Y - y);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>
    /// Merge one 0x298D delta into the cached snapshot of the same node.
    ///
    /// Single merge rule (keep this in sync with docs/auto-farm-lifecycle.md):
    /// <list type="number">
    /// <item>position / config id / level / remaining: an explicit value in the delta
    /// wins; an absent value never erases a known one;</item>
    /// <item>occupancy: an explicit occupancy signal (component 2 profile, or
    /// component 9 field 5) always wins, in either direction;</item>
    /// <item>when the delta carries no occupancy signal but reports remaining == 0,
    /// the node is treated as free: component 9 field 4 draining to zero is conclusive
    /// proof the node was depleted, and a depleted node is not occupied;</item>
    /// <item>otherwise the previous occupancy state is kept — a silent delta never
    /// flips occupancy. The refresh loop evicts nodes not seen for the cache TTL, so
    /// an occupied node that finished gathering becomes selectable again once it is
    /// evicted and re-discovered.</item>
    /// </list>
    /// </summary>
    public static WorldEntity MergeNodeUpdate(WorldEntity current, WorldEntity update)
    {
        if (current.Kind != Protocol.CollectEntityKind || update.Kind != Protocol.CollectEntityKind || current.EntityId != update.EntityId)
            throw new ArgumentException("Only updates for the same resource node can be merged.", nameof(update));

        bool isOccupied;
        if (update.HasOccupancyState)
            isOccupied = update.IsOccupied;
        else if (update.RemainingResource == 0)
            isOccupied = false;
        else
            isOccupied = current.IsOccupied;

        return new WorldEntity
        {
            Kind = update.Kind,
            EntityId = update.EntityId,
            PlayerId = update.PlayerId != 0 ? update.PlayerId : current.PlayerId,
            X = update.HasPosition ? update.X : current.X,
            Y = update.HasPosition ? update.Y : current.Y,
            HasPosition = update.HasPosition || current.HasPosition,
            RemainingResource = update.RemainingResource ?? current.RemainingResource,
            ResourceConfigId = update.ResourceConfigId ?? current.ResourceConfigId,
            ResourceLevel = update.ResourceLevel ?? current.ResourceLevel,
            IsOccupied = isOccupied,
            HasOccupancyState = update.HasOccupancyState || current.HasOccupancyState,
            LastSeenUtc = update.LastSeenUtc > current.LastSeenUtc ? update.LastSeenUtc : current.LastSeenUtc,
            HasProfileComponent = update.HasProfileComponent || current.HasProfileComponent,
            ProfileComponentLength = update.HasProfileComponent
                ? update.ProfileComponentLength
                : current.ProfileComponentLength,
            ProfileIndicatesOccupied = update.HasProfileComponent
                ? update.ProfileIndicatesOccupied
                : current.ProfileIndicatesOccupied,
            CollectIndicatesOccupied = update.CollectIndicatesOccupied ?? current.CollectIndicatesOccupied
        };
    }
}

public static class WorldNodeSelector
{
    // Preference order (keep in sync with docs/auto-farm-lifecycle.md):
    //   1. matching, free, known remaining > 0, nearest distance
    //   2. matching, free, unknown remaining (null), nearest distance
    //   3. known remaining == 0 is never eligible
    // An unknown-remaining candidate is only used when no known-positive candidate exists.
    public static WorldEntity? NearestFreeNode(IEnumerable<WorldEntity> entities, long x, long y,
        Func<WorldEntity, bool> matches, IReadOnlySet<ulong>? excludedEntityIds = null)
    {
        WorldEntity? bestKnown = null;
        WorldEntity? bestUnknown = null;
        var bestKnownDistance = double.MaxValue;
        var bestUnknownDistance = double.MaxValue;
        foreach (var entity in entities)
        {
            if (entity.Kind != Protocol.CollectEntityKind ||
                !entity.HasPosition ||
                entity.IsOccupied ||
                entity.RemainingResource == 0 ||
                (excludedEntityIds is not null && excludedEntityIds.Contains(entity.EntityId)) ||
                !matches(entity))
            {
                continue;
            }

            var distance = entity.DistanceTo(x, y);
            if (entity.RemainingResource is > 0)
            {
                if (distance < bestKnownDistance)
                {
                    bestKnownDistance = distance;
                    bestKnown = entity;
                }
            }
            else if (entity.RemainingResource is null && distance < bestUnknownDistance)
            {
                bestUnknownDistance = distance;
                bestUnknown = entity;
            }
        }

        return bestKnown ?? bestUnknown;
    }
}

/// <summary>Decoded <c>MsgGS2CLCreateCarriageReply</c> (0x2A6D).</summary>
public sealed class CarriageCreateResult
{
    public int ErrorCode { get; init; }
    public uint MarchIndex { get; init; }
    public ulong EntityId { get; init; }

    /// <summary>The tax the server charged for this transport.</summary>
    public uint Tax { get; init; }

    /// <summary>The resource amount the server accepted for the carriage.</summary>
    public ulong Value { get; init; }

    public bool Success => ErrorCode == 0;
}

/// <summary>Decoded <c>MsgGS2CLCreateMarchReply</c> (0x278F).</summary>
public sealed class CreateMarchResult
{
    public int ErrorCode { get; init; }

    /// <summary>
    /// The march slot the server assigned to this march (the reply's march-info
    /// field 1). The recall command addresses a march by this index; verified
    /// live: a reply with MarchIndex 5 answers the MoveBack sweep on index 5.
    /// </summary>
    public ulong MarchIndex { get; init; }

    /// <summary>
    /// The entity id of the marching army (the reply's march-info field 3).
    /// Its stop-move notices tell exactly when the march reaches the node and
    /// when it is back home. Verified live: the reply's id appears in the
    /// 0x2957 stop-move frames at the node's coordinates.
    /// </summary>
    public ulong MarchEntityId { get; init; }

    public bool Success => ErrorCode == 0;
}

/// <summary>
/// Decoded <c>MsgGS2CLViewMapReply</c> (0x2798). Field 99 carries the server's
/// error code; a non-zero value means the map refresh was rejected and the
/// client must keep the old view instead of dispatching on stale data.
/// </summary>
public sealed class ViewMapReply
{
    public int ErrorCode { get; init; }

    public bool Success => ErrorCode == 0;
}

/// <summary>
/// Decoded <c>MsgGS2CLPlayerBaseNotice</c> (0x2713): the account's own name, its
/// Might (the message calls it Power) and the four resources of its bag. The
/// server pushes it as part of the login burst. A record so the backend can
/// copy one with a single resource changed (<c>info with { Food = ... }</c>).
/// </summary>
public sealed record PlayerBaseInfo
{
    public ulong PlayerId { get; init; }
    public string Name { get; init; } = string.Empty;
    public ulong Level { get; init; }
    public ulong Might { get; init; }
    public ulong Food { get; init; }
    public ulong Wood { get; init; }
    public ulong Steel { get; init; }
    public ulong Oil { get; init; }
}

/// <summary>
/// One march's gather report, decoded from the <c>ReportCollectContent</c>
/// mail the server sends when a gathering march arrives home: where it
/// gathered and how much of each resource it brought back.
/// </summary>
public sealed record CollectReportInfo(
    ulong MailId,
    long X,
    long Y,
    uint EntityType,
    IReadOnlyList<ResourceGrant> Rewards);

/// <summary>Decoded <c>MsgGS2CLPlayerActivityChickenTurntableNotice</c> (0x30AA).</summary>
public sealed class BountyTurntableInfo
{
    public uint ActivityId { get; init; }
    public uint RefreshCount { get; init; }
}

/// <summary>One reward entry of the Bounty turntable reply.</summary>
public sealed class BountyTurntableReward
{
    public uint ResType { get; init; }
    public uint SubType { get; init; }
    public ulong Value { get; init; }

    public string Describe() => $"{ResType}:{SubType}x{Value}";
}

/// <summary>Decoded <c>MsgCL2GSActivityChickenTurntableReply</c> (0x30AC).</summary>
public sealed class BountyTurntableReply
{
    public uint ActivityId { get; init; }
    public uint Count { get; init; }
    public int ErrorCode { get; init; }
    public IReadOnlyList<BountyTurntableReward> Rewards { get; init; } =
        Array.Empty<BountyTurntableReward>();
    public IReadOnlyList<uint> RewardIds { get; init; } = Array.Empty<uint>();
}

/// <summary>
/// Protocol.cs - the wire format of the game's raw TCP channel, as reconstructed
/// from the captures.
///
///     [ length : u16 LE ][ opcode : u16 LE ][ protobuf body ]
///       length = size of the WHOLE frame (the 4-byte header is included)
///
/// Ported from proto.py; a tiny protobuf encoder/decoder is included, so no
/// third-party packages are required.
/// </summary>
public static class Protocol
{
    public const int Header = 4;

    // ---- opcodes seen in the captures -------------------------------------
    public const ushort Ping = 0x2716;
    public const ushort Pong = 0x2717;
    public const ushort CreateMarchRequest = 0x278E;
    public const ushort CreateMarchReply = 0x278F;
    /// <summary>Carport (Custom Hub) pushes: owned special vehicles, workshop equips and the building state.</summary>
    public const ushort CarportEquipInfoNotice = 0x3253;
    public const ushort CarportVehicleBaseNotice = 0x3254;
    public const ushort CarportVehicleAccessoriesNotice = 0x3255;
    public const ushort CarportBaseNotice = 0x3256;
    public const ushort Move = 0x2790;
    /// <summary><c>MsgGS2CLMarchRemoveNotice</c>: the server frees a march slot (field 1 = MarchIndex). Authoritative "this army is home" signal.</summary>
    public const ushort MarchRemoveNotice = 0x2794;
    /// <summary><c>MsgGS2CLStartMarchTimeDataNotice</c>: per-march start/end times (field 2 = MarchEntityId, 4 = EndTime).</summary>
    public const ushort StartMarchTimeDataNotice = 0x380B;
    public const ushort EntityStopMoveNotice = 0x2957;
    public const ushort MoveAck = 0x2791;
    public const ushort Login = 0x279F;
    public const ushort LoginAck = 0x27A0;
    public const ushort GuildAssistListRequest = 0x28DD;
    public const ushort GuildAssistListReply = 0x28DE;
    public const ushort GuildAssistUpdateNotice = 0x28DF;
    public const ushort GuildAssistHelpOtherRequest = 0x28E2;
    public const ushort GuildAssistHelpOtherReply = 0x28E3;

    /// <summary>Alliance gifts: the server pushes the pending list, the client claims per gift or per type.</summary>
    public const ushort GuildGiftDataNotice = 0x2981;
    public const ushort GuildGiftInfoUpdateNotice = 0x2983;
    public const ushort GuildGiftClaimRequest = 0x2984;
    public const ushort GuildGiftClaimReply = 0x2985;
    public const ushort GuildGiftClaimAllRequest = 0x2986;
    public const ushort GuildGiftClaimAllReply = 0x2987;
    /// <summary>Alliance Fort player-resource claim and its exact resource payout.</summary>
    public const ushort AllianceFortClaimRequest = 0x2993;
    public const ushort AllianceFortClaimReply = 0x2994;

    /// <summary>Alliance Technology (GuildTech): the server pushes the full tech state and the account's donate chances; donating spends chances (never gems here).</summary>
    public const ushort GuildTechDataNotice = 0x299C;
    public const ushort GuildTechInfoRequest = 0x299D;
    public const ushort GuildTechInfoReply = 0x299E;
    public const ushort GuildTechDonateRequest = 0x299F;
    public const ushort GuildTechDonateReply = 0x29A0;
    public const ushort GuildTechRecommendNotice = 0x29A6;
    public const ushort GuildTechDonateDataNotice = 0x29B4;
    public const ushort GuildTechDailyRefreshNotice = 0x29B5;
    public const ushort GuildTechInfoUpdateNotice = 0x29CB;

    /// <summary>Activity task rewards: listing is push-only, claiming enumerates claimable task ids.</summary>
    public const ushort PlayerAllActivityNotice = 0x2922;
    public const ushort PlayerActivityTaskUpdateNotice = 0x2926;
    public const ushort ActivityAllTaskRewardRequest = 0x370C;
    public const ushort ActivityAllTaskRewardReply = 0x370D;

    /// <summary>Shop (NewMall) task rewards: per-activity fetch-all, normal track is free.</summary>
    public const ushort NewMallAllActivityTaskDataNotify = 0x308F;
    public const ushort NewMallActivityTaskDataNotify = 0x3090;
    public const ushort NewMallFetchTaskRewardRequest = 0x3094;
    public const ushort NewMallFetchTaskRewardReply = 0x3095;
    public const ushort NewMallFetchAllTaskRewardRequest = 0x3741;
    public const ushort NewMallFetchAllTaskRewardReply = 0x3742;
    public const ushort PlayerBaseNotice = 0x2713;
    public const ushort MailNewNotice = 0x2787;
    public const ushort GuildJoinNotice = 0x2744;
    public const ushort GuildQuitNotice = 0x2745;
    public const ushort GuildJoinRequest = 0x2746;
    public const ushort GuildJoinReply = 0x2747;
    public const ushort GuildQuitRequest = 0x2748;
    public const ushort GuildQuitReply = 0x2749;
    public const ushort GuildBaseInfoRequest = 0x2740;
    public const ushort GuildBaseInfoReply = 0x2741;
    public const ushort AllArmyNotice = 0x2711;
    public const ushort AllHeroNotice = 0x277E;
    public const ushort UpdateHeroNotice = 0x277F;
    public const ushort HeroAttrNotice = 0x281B;
    public const ushort AllItemNotice = 0x2780;
    public const ushort ItemUseRequest = 0x2781;
    public const ushort ItemUseReply = 0x2782;
    public const ushort UpdateItemNotice = 0x2783;
    public const ushort GuildSearchRequest = 0x275F;
    public const ushort GuildSearchReply = 0x2760;
    public const ushort GuildRecommendListRequest = 0x2761;
    public const ushort GuildRecommendListReply = 0x2762;

    // ---- two-stage login opcodes (from the IL2CPP dump: MsgType enum) -----
    public const ushort LsLoginReq = 0x279D;
    public const ushort LsLoginReply = 0x279E;
    public const ushort GsLogin = Login;
    public const ushort GsLoginAck = LoginAck;

    // ---- Battle Royale / Bounty (solo EatChicken) -------------------------
    public const ushort EatChickenIntoInstanceRequest = 0x30B0;
    public const ushort EatChickenIntoInstanceReply = 0x30B1;
    public const ushort EatChickenGameWaitStartNotice = 0x30C5;
    public const ushort EatChickenGameDataNotice = 0x30C6;
    public const ushort EatChickenGameEndDataNotice = 0x30C7;
    public const ushort EatChickenPairingSucceedNotice = 0x30D4;
    public const ushort EatChickenPairingInfoRequest = 0x30D5;
    public const ushort EatChickenPairingInfoReply = 0x30D6;
    public const ushort EatChickenPairingRegisterRequest = 0x30D7;
    public const ushort EatChickenPairingRegisterReply = 0x30D8;
    public const ushort EatChickenDataNotice = 0x30D0;
    public const ushort EatChickenPlayerDeadNotice = 0x30E5;
    public const ushort EatChickenPairingFailedNotice = 0x30FB;
    public const ushort EatChickenLeaveRequest = 0x30F8;
    public const ushort EatChickenLeaveReply = 0x30F9;

    // ---- Bounty Ground turntable -----------------------------------------
    // MsgGS2CLPlayerActivityChickenTurntableNotice / MsgCL2GSActivityChickenTurntable*
    // The wheel spends Bounty Tickets: ChickenParam 17 is {100070, 100} (item,
    // cost per spin) and ChickenParam 18 is {1, 5} (1..5 spins per request).
    public const ushort ChickenTurntableNotice = 0x30AA;
    public const ushort ChickenTurntableRequest = 0x30AB;
    public const ushort ChickenTurntableReply = 0x30AC;

    // ---- Trading Post (resource transport) ----------------------------------
    public const ushort CarriageCreateRequest = 0x2A6C;
    public const ushort CarriageCreateReply = 0x2A6D;
    public const ushort CarriageCapacityRequest = 0x2A6E;
    public const ushort CarriageCapacityReply = 0x2A6F;
    public const ushort CarriageRemoveNotice = 0x2A70;

    /// <summary>The castle roster of the current view, pushed on every load.</summary>
    public const ushort SyncEntitiesNotice = 0x298D;

    /// <summary>The current world region sent during game-server login.</summary>
    public const ushort IntoRegionNotice = 0x2BBB;

    /// <summary>Asks the server to fill the map view around a point.</summary>
    public const ushort ViewMap = 0x2797;

    /// <summary>The server has finished processing a map-view request.</summary>
    public const ushort ViewMapReply = 0x2798;

    /// <summary>Searches the map for an entity/resource of a requested type and level.</summary>
    public const ushort MapSearchRequest = 0x28FE;

    /// <summary>Reply to <see cref="MapSearchRequest"/>.</summary>
    public const ushort MapSearchReplyOpcode = 0x28FF;

    /// <summary>Asks how many entities sit in one map cell.</summary>
    public const ushort ViewCellEntityCount = 0x315E;

    /// <summary>Asks what sits in one cell of the map grid.</summary>
    public const ushort GridEntityInfo = 0x3A8D;

    /// <summary>Asks the server for one entity's full record (type, position, owner).</summary>
    public const ushort GetEntityBaseData = 0x295D;

    /// <summary>Asks for everything a march to an entity needs (collect data, owner).</summary>
    public const ushort GetMarchTargetData = 0x2966;

    /// <summary>The account's own city, which carries its Trading Post level.</summary>
    public const ushort CityInfoRequest = 0x272B;
    public const ushort CityInfoReply = 0x272C;
    public const ushort CityBuildQueueNotice = 0x272D;

    /// <summary>Upgrade one existing city building (the game's own misspelling "Buidling" is kept).</summary>
    public const ushort CityUpgradeRequest = 0x2730;
    public const ushort CityUpgradeReply = 0x2731;
    public const ushort CityBuildingUpdateNotice = 0x2732;

    /// <summary>Place a new building on a free city tile (construction starts at level 1).</summary>
    public const ushort CityCreateBuildingRequest = 0x272E;
    public const ushort CityCreateBuildingReply = 0x272F;

    /// <summary>
    /// Personal Research Lab technologies: start one research (single work
    /// slot), collect it once finished, and the pushed full state.
    /// </summary>
    public const ushort ResearchRequest = 0x28B8;
    public const ushort ResearchReply = 0x28B9;
    public const ushort AllTechNotice = 0x28C0;
    public const ushort DealResearchRequest = 0x28C2;
    public const ushort DealResearchReply = 0x28C3;

    /// <summary>The kingdom-wide buff currently boosting every player in the kingdom.</summary>
    public const ushort KingdomBuffMainInfoRequest = 0x2B02;
    public const ushort KingdomBuffMainInfoReply = 0x2B03;

    /// <summary>
    /// The Refinery (building 1074, "Smelting Vat"): query/plant/harvest are
    /// the game's own <c>TroopEquipFarm</c> messages; planting starts a timed
    /// refine on a vat, harvesting collects the finished alloys.
    /// </summary>
    public const ushort RefineryNotice = 0x3902;
    public const ushort RefineryQueryRequest = 0x3903;
    public const ushort RefineryQueryReply = 0x3904;
    public const ushort RefineryPlantRequest = 0x3905;
    public const ushort RefineryPlantReply = 0x3906;
    public const ushort RefineryHarvestRequest = 0x3907;
    public const ushort RefineryHarvestReply = 0x3908;
    public const ushort RefineryUplevRequest = 0x3909;
    public const ushort RefineryUplevReply = 0x390A;
    public const ushort RefineryGetBagResRequest = 0x3911;
    public const ushort RefineryGetBagResReply = 0x3912;
    public const ushort RefineryEventNotice = 0x3962;

    /// <summary>MarchCommandTarget.CarriageSend: a transport truck, not a squad.
    /// Resolved through the runtime layout, falling back to the compiled 11.</summary>
    public static ulong CarriageSendTargetType =>
        LayoutEnumUInt("Protomsg.MarchCommandTarget", "KMarchCommandTargetCarriageSend", 11);

    /// <summary>Resource.ResType of the four city resources (food, wood, steel, oil).
    /// A category discriminator, not an extracted enum member; it stays compiled.</summary>
    public const uint BasicResourceType = 1;

    /// <summary>Resource.SubType values, straight from the game's BaseResType enum,
    /// refreshed by Update Client through the runtime layout.</summary>
    public static uint FoodSubType => LayoutEnumUInt("IGG.Game.Data.Cache.Bag.BaseResType", "Food", 3);
    public static uint WoodSubType => LayoutEnumUInt("IGG.Game.Data.Cache.Bag.BaseResType", "Wood", 4);
    public static uint SteelSubType => LayoutEnumUInt("IGG.Game.Data.Cache.Bag.BaseResType", "Steel", 5);
    public static uint OilSubType => LayoutEnumUInt("IGG.Game.Data.Cache.Bag.BaseResType", "Oil", 2);

    /// <summary>TaskStatus award/claimable marker, from the runtime layout.</summary>
    public static uint TaskStatusAward => LayoutEnumUInt("Protomsg.TaskStatus", "KTaskStatusAward", 2);

    /// <summary>EntityType castle kind, from the runtime layout.</summary>
    public static uint CastleEntityKind => LayoutEnumUInt("Protomsg.EntityType", "KEntityTypeCastle", 101);

    /// <summary>EntityType collect-node kind, from the runtime layout.</summary>
    public static uint CollectEntityKind => LayoutEnumUInt("Protomsg.EntityType", "KEntityTypeCollect", 103);

    // ---- error codes that the client reacts to ---------------------------
    /// <summary>
    /// Bounty Ticket (game icon <c>item_chicken_coin_turntable</c>), the reward
    /// currency of Bounty Ground, the Battle Royale (Bounty) mode. A match pays
    /// them by placement, so even the weakest finish pays exactly one.
    /// Item 100072 is Hunt Coin, the Bounty Ground *shop* currency, and is not
    /// what a match pays out.
    /// </summary>
    /// <remarks>Refreshed by Update Client from <c>gameconfig_chicken_param</c>;
    /// the compiled values in <see cref="BountyCatalog"/> are the fallbacks.</remarks>
    public static uint BountyTicketItemId => BountyCatalog.TicketItemId;

    /// <summary>Bounty Tickets one turntable spin costs (ChickenParam 17).</summary>
    public static ulong BountySpinCost => BountyCatalog.SpinCost;

    /// <summary>The fewest spins one turntable request may ask for (ChickenParam 18).</summary>
    public static uint BountyMinSpinsPerRequest => BountyCatalog.MinSpinsPerRequest;

    /// <summary>The most spins one turntable request may ask for (ChickenParam 18).</summary>
    public static uint BountyMaxSpinsPerRequest => BountyCatalog.MaxSpinsPerRequest;

    /// <summary>
    /// The Battle Royale turntable activity: gameconfig_activity id 104053, whose
    /// type is 42 (KActivityTypeChickenTurntable) and which repeats every 7 days.
    /// The server's own notice carries the id as well; this is the fallback.
    /// </summary>
    public static uint BountyTurntableActivityId => BountyCatalog.ActivityId;

    public const int GuildNotJoinedError = 1302;
    public const int EatChickenUnknownError = 14000;
    public const int EatChickenFormError = 14010;

    // ---- post-login sequence ---------------------------------------------
    public const ushort EnterGame = 0x27A1;
    public const ushort EnterGameReply = 0x27A2;
    public const ushort NoviceRecord = 0x2C96;
    public const ushort NoviceRecordAck = 0x2C97;
    public const ushort CompressPackage = 0x04B3;
    public const ushort GuildBldgList = 0x2870;
    public const ushort GuildCapture = 0x2EEF;

    // Aliases kept so the older reports/scripts keep running.
    public const ushort HsAck = EnterGame;
    public const ushort HsConfig = NoviceRecord;
    public const ushort HsConfigAck = NoviceRecordAck;
    public const ushort HsArmy = GuildBldgList;
    public const ushort ArmyAnnounce = GuildCapture;

    // --- 0x04B3 container layout -------------------------------------------
    public const int PkgHeader = 8;
    public const int PkgRaw = 0;
    public const int PkgZlib = 1;

    public const string DefaultGameId = "11201299071";

    // ---- runtime wire layout (refreshed by Update Client) -------------------
    // Field numbers and the connection opcodes below are resolved through
    // ProtocolLayout, which the update flow refreshes from the installed
    // game client. The literal at each call site is the compiled default for
    // the current client, used whenever no matching layout file exists.

    internal static int LayoutField(string message, string fieldName, int compiledDefault) =>
        ProtocolLayout.Field(message, fieldName, compiledDefault);

    /// <summary>Enum member value from the runtime layout as a uint, or the
    /// compiled default when the layout does not carry it (or it is negative).</summary>
    internal static uint LayoutEnumUInt(string qualifiedEnum, string member, uint compiledDefault)
    {
        var value = ProtocolLayout.Enum(qualifiedEnum, member, unchecked((int)compiledDefault));
        return value >= 0 ? (uint)value : compiledDefault;
    }

    /// <summary>Direct name-based opcode resolution for callers that need a
    /// wire value explicitly. Ordinary send/receive paths no longer need it:
    /// <see cref="Pack"/> translates compiled constants and
    /// <see cref="FrameReader"/> normalises inbound opcodes centrally.</summary>
    internal static ushort WireOpcode(string msgTypeName, ushort compiledDefault) =>
        ProtocolLayout.OpcodeValue(msgTypeName, compiledDefault);

    private static readonly Dictionary<int, string> Names = new()
    {
        [Ping] = "PING",
        [Pong] = "PONG",
        [Move] = "MOVE",
        [MoveAck] = "MOVE_ACK",
        [LsLoginReq] = "LS_LOGIN_REQ",
        [LsLoginReply] = "LS_LOGIN_REPLY"
    };

    // ----------------------------- protobuf basics --------------------------

    public static byte[] EncVarint(ulong n)
    {
        var output = new List<byte>(10);
        while (true)
        {
            var b = (byte)(n & 0x7F);
            n >>= 7;
            if (n != 0)
            {
                output.Add((byte)(b | 0x80));
            }
            else
            {
                output.Add(b);
                return output.ToArray();
            }
        }
    }

    public static (ulong Value, int Pos) DecVarint(byte[] buf, int pos)
    {
        var shift = 0;
        ulong result = 0;
        while (true)
        {
            if (pos >= buf.Length)
                throw new ProtocolError("truncated varint");
            var b = buf[pos];
            pos++;
            // A ulong varint fits in 10 bytes: shifts 0..63. Shifting by >= 64
            // would be silently masked by C#, corrupting the value, and the
            // 10th byte (shift 63) may only contribute its lowest bit.
            if (shift > 63)
                throw new ProtocolError("varint too long");
            if (shift == 63 && (b & 0x7F) > 1)
                throw new ProtocolError("varint overflows 64 bits");
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return (result, pos);
            shift += 7;
        }
    }

    public static byte[] FVarint(int num, ulong val) =>
        Concat(EncVarint((ulong)(uint)num << 3), EncVarint(val));

    public static byte[] FBytes(int num, byte[] data) =>
        Concat(EncVarint(((ulong)(uint)num << 3) | 2), EncVarint((ulong)data.Length), data);

    public static byte[] FBytes(int num, string data) => FBytes(num, Encoding.UTF8.GetBytes(data));

    public sealed record SyncEntityRemoveRecord(ulong KindCode, ulong EntityId, ulong RegionId);

    public static IReadOnlyList<SyncEntityRemoveRecord> ParseSyncEntitiesRemoveRecords(byte[] body)
    {
        var fields = Parse(body);
        var kindCode = GetVarint(fields, 1);
        var regionId = GetVarint(fields, 3);
        var result = new List<SyncEntityRemoveRecord>();
        foreach (var field in Parse(body).Where(field => field.IsBytes && field.Number == 2))
        {
            try
            {
                var decoded = DecVarint(field.Data, 0);
                if (decoded.Pos == field.Data.Length)
                    result.Add(new SyncEntityRemoveRecord(kindCode, decoded.Value, regionId));
            }
            catch (ProtocolError)
            {
                // The remove notice is observed; malformed optional blobs must not poison the frame receiver.
            }
        }
        return result;
    }

    public static byte[] FMsg(int num, params byte[][] parts)
    {
        var total = parts.Sum(part => part.Length);
        var joined = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            Array.Copy(part, 0, joined, offset, part.Length);
            offset += part.Length;
        }

        return FBytes(num, joined);
    }

    /// <summary>Decodes a protobuf message into its fields.</summary>
    public static List<PbField> Parse(byte[] buf)
    {
        var output = new List<PbField>();
        var pos = 0;
        while (pos < buf.Length)
        {
            var tag = DecVarint(buf, pos);
            pos = tag.Pos;
            var fieldNumber = tag.Value >> 3;
            var wt = (int)(tag.Value & 7);
            // Protobuf field numbers are 1..536870911 (2^29-1). Casting a
            // larger tag to int truncates it, so a crafted huge field
            // number would silently alias a real low field number.
            if (fieldNumber == 0)
                throw new ProtocolError("field number 0");
            if (fieldNumber > 536_870_911UL)
                throw new ProtocolError($"field number {fieldNumber} is out of range");
            var num = (int)fieldNumber;
            switch (wt)
            {
                case 0:
                {
                    var value = DecVarint(buf, pos);
                    pos = value.Pos;
                    output.Add(new PbField(num, PbKind.Varint, value.Value, Array.Empty<byte>()));
                    break;
                }
                case 2:
                {
                    var length = DecVarint(buf, pos);
                    pos = length.Pos;
                    // Compare in ulong space: a cast first can overflow, and
                    // pos + ln can wrap past int.MaxValue, defeating the check.
                    if (length.Value > (ulong)(buf.Length - pos))
                        throw new ProtocolError("length-delimited field overruns buffer");
                    var ln = (int)length.Value;
                    var data = new byte[ln];
                    Array.Copy(buf, pos, data, 0, ln);
                    pos += ln;
                    output.Add(new PbField(num, PbKind.Bytes, 0, data));
                    break;
                }
                case 1:
                {
                    if (pos + 8 > buf.Length)
                        throw new ProtocolError("length-delimited field overruns buffer");
                    var data = new byte[8];
                    Array.Copy(buf, pos, data, 0, 8);
                    pos += 8;
                    output.Add(new PbField(num, PbKind.Fixed64, 0, data));
                    break;
                }
                case 5:
                {
                    if (pos + 4 > buf.Length)
                        throw new ProtocolError("length-delimited field overruns buffer");
                    var data = new byte[4];
                    Array.Copy(buf, pos, data, 0, 4);
                    pos += 4;
                    output.Add(new PbField(num, PbKind.Fixed32, 0, data));
                    break;
                }
                default:
                    throw new ProtocolError($"unsupported wire type {wt}");
            }
        }

        return output;
    }

    public static PbField? Get(List<PbField> fields, int number)
    {
        foreach (var field in fields)
        {
            if (field.Number == number)
                return field;
        }

        return null;
    }

    public static ulong GetVarint(List<PbField> fields, int number, ulong fallback = 0)
    {
        var field = Get(fields, number);
        return field is { IsVarint: true } ? field.Varint : fallback;
    }

    public static byte[]? GetBytes(List<PbField> fields, int number)
    {
        var field = Get(fields, number);
        return field is { IsBytes: true } ? field.Data : null;
    }

    /// <summary>Human-readable protobuf dump; nested messages are detected heuristically.</summary>
    public static string Dump(byte[] buf, int indent = 0) => Dump(buf, indent, 0);

    private static string Dump(byte[] buf, int indent, int depth)
    {
        // A crafted message nested thousands deep (a few bytes per level)
        // would otherwise recurse until the stack overflows and kill the
        // process; past this depth the caller falls back to raw bytes,
        // exactly as it does for a field that does not parse at all.
        if (depth > 100)
            throw new ProtocolError("message is nested too deeply to dump");
        var pad = new string(' ', indent * 2);
        var lines = new List<string>();
        foreach (var field in Parse(buf))
        {
            switch (field.Kind)
            {
                case PbKind.Varint:
                    lines.Add($"{pad}f{field.Number} = {field.Varint}");
                    break;
                case PbKind.Bytes:
                {
                    var value = field.Data;
                    if (value.Length >= 4 && value.All(c => c >= 32 && c < 127))
                    {
                        lines.Add($"{pad}f{field.Number} = \"{Encoding.ASCII.GetString(value)}\"");
                        continue;
                    }

                    string? inner = null;
                    if (value.Length > 0)
                    {
                        try
                        {
                            inner = Dump(value, indent + 1, depth + 1);
                        }
                        catch (ProtocolError)
                        {
                            inner = null;
                        }
                    }

                    if (!string.IsNullOrEmpty(inner))
                        lines.Add($"{pad}f{field.Number} = {{\n{inner}\n{pad}}}");
                    else
                        lines.Add($"{pad}f{field.Number} = bytes({Convert.ToHexString(value).ToLowerInvariant()})");
                    break;
                }
                default:
                    lines.Add($"{pad}f{field.Number} = raw({Convert.ToHexString(field.Data).ToLowerInvariant()})");
                    break;
            }
        }

        return string.Join("\n", lines);
    }

    // ------------------------------- framing -------------------------------

    public static byte[] Pack(ushort opcode, byte[]? body = null)
    {
        body ??= Array.Empty<byte>();
        var total = Header + body.Length;
        if (total > 0xFFFF)
            throw new ProtocolError("frame too large");
        var frame = new byte[total];
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(0, 2), (ushort)total);
        // Compiled constants go out under the installed client's numbering:
        // every bound opcode is translated by MsgType name (see
        // ProtocolLayout.ResolveCompiledOpcode), unbound ones pass through.
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2, 2), ProtocolLayout.ResolveCompiledOpcode(opcode));
        Array.Copy(body, 0, frame, Header, body.Length);
        return frame;
    }

    /// <summary>Reassembles frames from an arbitrary TCP byte stream.</summary>
    public sealed class FrameReader
    {
        private byte[] _buffer = Array.Empty<byte>();
        private int _start;
        private int _end;
        private bool _faulted;
        private readonly List<(ushort Opcode, byte[] Body)> _pending = new();

        public List<(ushort Opcode, byte[] Body)> Feed(byte[] data) => Feed(data.AsSpan());

        public List<(ushort Opcode, byte[] Body)> Feed(ReadOnlySpan<byte> data)
        {
            // Once a bad length desynchronises the stream it can never be
            // trusted again; fail fast instead of re-reading the same bytes
            // (and growing the buffer) on every subsequent chunk.
            if (_faulted)
                throw new ProtocolError("frame reader is faulted after a bad frame length");
            Append(data);
            var frames = new List<(ushort, byte[])>();
            while (_end - _start >= Header)
            {
                var total = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.AsSpan(_start, 2));
                var opcode = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.AsSpan(_start + 2, 2));
                if (total < Header)
                {
                    // frames decoded before the desync are not lost: callers
                    // that care (capture decoding) can DrainPending() them.
                    _pending.AddRange(frames);
                    _faulted = true;
                    Compact();
                    throw new ProtocolError($"bad frame length {total}");
                }
                if (_end - _start < total)
                    break;
                var body = new byte[total - Header];
                Array.Copy(_buffer, _start + Header, body, 0, body.Length);
                // Normalise to the compiled constant space: downstream code
                // compares against compiled values, so a game renumbering is
                // absorbed here, once, instead of at every comparison site.
                frames.Add((ProtocolLayout.NormalizeIncomingOpcode(opcode), body));
                _start += total;
            }

            Compact();
            return frames;
        }

        /// <summary>Frames decoded in the chunk that faulted the reader, if any.</summary>
        public List<(ushort Opcode, byte[] Body)> DrainPending()
        {
            var drained = new List<(ushort Opcode, byte[] Body)>(_pending);
            _pending.Clear();
            return drained;
        }

        // Bytes buffered but not yet forming a complete frame.
        internal int BufferedBytes => _end - _start;
        /// <summary>Drop all buffered bytes and clear the faulted state (for a fresh connection).</summary>
        public void Reset()
        {
            _buffer = Array.Empty<byte>();
            _start = 0;
            _end = 0;
            _faulted = false;
            _pending.Clear();
        }

        private void Append(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0)
                return;
            if (_buffer.Length - _end < data.Length)
            {
                var used = _end - _start;
                var capacity = Math.Max(_buffer.Length * 2, used + data.Length);
                var grown = new byte[capacity];
                Array.Copy(_buffer, _start, grown, 0, used);
                _buffer = grown;
                _start = 0;
                _end = used;
            }

            data.CopyTo(_buffer.AsSpan(_end));
            _end += data.Length;
        }

        private void Compact()
        {
            if (_start == 0)
                return;
            var used = _end - _start;
            if (used == 0)
            {
                _start = 0;
                _end = 0;
                return;
            }

            Array.Copy(_buffer, _start, _buffer, 0, used);
            _start = 0;
            _end = used;
        }
    }

    /// <summary>Human name for an opcode (in compiled-constant space): a short
    /// local alias, else the game's own name from the runtime table.</summary>
    public static string Name(ushort opcode)
    {
        if (Names.TryGetValue(opcode, out var local) && !string.IsNullOrEmpty(local))
            return local;
        // Callers pass compiled-space opcodes (post-normalisation); the
        // runtime table is keyed by wire values, so translate for lookup.
        var wire = ProtocolLayout.ResolveCompiledOpcode(opcode);
        if (Opcodes.Names.TryGetValue(wire, out var gameName) && !string.IsNullOrEmpty(gameName))
            return gameName.StartsWith("KMsg", StringComparison.Ordinal)
                ? gameName[4..]
                : gameName;
        return $"0x{opcode:x4}";
    }

    // --------------------- the 0x04B3 container (compressPackage) ------------

    public static List<(ushort Opcode, byte[] Body)> UnpackPackage(byte[] body, out PackageMeta meta)
    {
        if (body.Length < PkgHeader)
            throw new ProtocolError("package shorter than its header");
        var payloadLen = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(0, 2));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2, 2));
        var flag = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4, 2));
        var rawLen = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6, 2));
        if (PkgHeader + payloadLen > body.Length)
            throw new ProtocolError("package payload is truncated");
        if (body.Length > PkgHeader + payloadLen)
            throw new ProtocolError("package body is longer than its declared payload");
        var payload = new byte[payloadLen];
        Array.Copy(body, PkgHeader, payload, 0, payloadLen);
        if (flag == PkgZlib)
        {
            try
            {
                payload = Inflate(payload, expectedLength: rawLen);
            }
            catch (InvalidDataException exception)
            {
                throw new ProtocolError($"package zlib stream is broken: {exception.Message}");
            }

            if (rawLen != 0 && payload.Length != rawLen)
                throw new ProtocolError($"inflated to {payload.Length}, header said {rawLen}");
        }
        else if (flag != PkgRaw)
        {
            throw new ProtocolError($"unknown package compression flag {flag}");
        }

        var reader = new FrameReader();
        var frames = reader.Feed(payload);
        if (reader.BufferedBytes > 0)
            throw new ProtocolError("package payload ends with an incomplete frame");
        if (frames.Count != count)
            throw new ProtocolError($"package held {frames.Count} frames, header said {count}");
        meta = new PackageMeta(payloadLen, count, flag, rawLen);
        return frames;
    }

    public static byte[] PackPackage(IReadOnlyList<byte[]> frames, bool compress = true)
    {
        var blob = Concat(frames.ToArray());
        var flag = PkgRaw;
        var payload = blob;
        var rawLen = 0;
        if (compress)
        {
            payload = Deflate(blob);
            flag = PkgZlib;
            rawLen = blob.Length;
        }

        if (payload.Length > 0xFFFF)
            throw new ProtocolError("package payload too large for a u16 length");
        if (frames.Count > 0xFFFF)
            throw new ProtocolError("package holds too many frames for a u16 count");
        if (compress && blob.Length > 0xFFFF)
            throw new ProtocolError("uncompressed package too large for a u16 raw length");
        var head = new byte[PkgHeader];
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(0, 2), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(2, 2), (ushort)frames.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(4, 2), (ushort)flag);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(6, 2), (ushort)rawLen);
        return Pack(CompressPackage, Concat(head, payload));
    }

    public sealed class PackageMeta
    {
        public PackageMeta(int payloadLen, int messageCount, int compressFlag, int uncompressedLen)
        {
            PayloadLen = payloadLen;
            MessageCount = messageCount;
            CompressFlag = compressFlag;
            UncompressedLen = uncompressedLen;
        }

        public int PayloadLen { get; }
        public int MessageCount { get; }
        public int CompressFlag { get; }
        public int UncompressedLen { get; }
    }

    private static byte[] Inflate(byte[] payload, int limit = 0xFFFF, int expectedLength = 0)
    {
        // The package header states the inflated size. When it is usable the
        // output is allocated once and filled in place, instead of growing a
        // stream through it and copying it out again - most of what this
        // path allocated per package, for every account of the fleet.
        if (expectedLength > 0 && expectedLength <= limit)
        {
            using var exactInput = new MemoryStream(payload, writable: false);
            using var exactZlib = new ZLibStream(exactInput, CompressionMode.Decompress);
            var exact = new byte[expectedLength];
            var filled = 0;
            while (filled < exact.Length)
            {
                var read = exactZlib.Read(exact, filled, exact.Length - filled);
                if (read == 0)
                    break;
                filled += read;
            }

            Span<byte> extra = stackalloc byte[1];
            if (filled == exact.Length && exactZlib.Read(extra) == 0)
                return exact;
            // Not what the header said: the general path below reports it.
        }

        using var input = new MemoryStream(payload);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var read = zlib.Read(buffer, 0, buffer.Length);
            if (read == 0)
                break;
            if (output.Length + read > limit)
                throw new ProtocolError("inflated package exceeds the protocol size limit");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static byte[] Deflate(byte[] payload)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, true))
        {
            zlib.Write(payload, 0, payload.Length);
        }

        return output.ToArray();
    }

    // --------------------------- message builders ---------------------------

    /// <summary>f3 as report15.md describes it: 128 random bits written as 32 hex characters.</summary>
    public static string NewSessionKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>
    /// The GameServer login. The client version (field 10) is optional: current
    /// 1.62 servers accept the login without it, so an old account JSON never
    /// has to be edited after a game update. When a version is supplied it is
    /// still sent for older server builds that expect the field.
    /// </summary>
    public static byte[] BuildLogin(ulong playerId, string sessionToken, string deviceId, string? version = null)
    {
        const string message = "MsgCL2GSLoginRequest";
        var body = Concat(
            FVarint(LayoutField(message, "PlayerId", 1), playerId),
            FVarint(LayoutField(message, "Account", 2), playerId),
            FBytes(LayoutField(message, "LoginSession", 3), sessionToken),
            FBytes(LayoutField(message, "Udid", 9), deviceId));
        if (!string.IsNullOrWhiteSpace(version))
            body = Concat(body, FBytes(LayoutField(message, "ClientVersion", 10), version));
        return Pack(Login, body);
    }

    public static byte[] BuildPing() => Pack(Ping);

    public static byte[] BuildPong() => Pack(Pong);

    /// <summary>KMsgCl2GsenterGameRequest - the empty 0x27A1 that starts the world load.</summary>
    public static byte[] BuildEnterGame() => Pack(EnterGame);

    /// <summary>KMsgCl2GsnoviceRecordRequest (0x2C96) {f1 = GuideId}.</summary>
    public static byte[] BuildNoviceRecord(ulong guideId = 10112001) =>
        Pack(NoviceRecord,
            FVarint(LayoutField("MsgCL2GSNoviceRecordRequest", "GuideId", 1), guideId));

    public static byte[] BuildGuildAssistListRequest() => Pack(GuildAssistListRequest);

    public static byte[] BuildGuildBaseInfoRequest() => Pack(GuildBaseInfoRequest);

    public static byte[] BuildEatChickenPairingInfoRequest() => Pack(EatChickenPairingInfoRequest);

    public static byte[] BuildEatChickenIntoInstanceRequest(ulong regionId) =>
        Pack(EatChickenIntoInstanceRequest, FVarint(LayoutField("MsgCL2GSIntoEatChickenInstanceRequest", "RegionId", 1), regionId));

    /// <summary>
    /// One Bounty turntable draw. MsgCL2GSActivityChickenTurntableRequest carries
    /// ActivityId(1) and Count(2), where Count is the number of spins (1..5).
    /// </summary>
    public static byte[] BuildChickenTurntableRequest(uint activityId, uint count)
    {
        if (activityId == 0)
            throw new ArgumentException("Bounty turntable needs its activity id.", nameof(activityId));
        if (count < BountyMinSpinsPerRequest || count > BountyMaxSpinsPerRequest)
            throw new ArgumentException(
                $"Bounty turntable takes {BountyMinSpinsPerRequest} to {BountyMaxSpinsPerRequest} spins per request.", nameof(count));
        const string message = "MsgCL2GSActivityChickenTurntableRequest";
        var body = Concat(
            FVarint(LayoutField(message, "ActivityId", 1), activityId),
            FVarint(LayoutField(message, "Count", 2), count));
        return Pack(ChickenTurntableRequest, body);
    }

    /// <summary>
    /// Register the one-troop Bounty formation the automated client uses.
    /// The game accepts a single hero and a single troop as long as the
    /// formation passes its power check; the two hero slots are not mandatory.
    /// </summary>
    public static byte[] BuildEatChickenPairingRegister(EatChickenArmy army)
    {
        if (army.HeroId == 0)
            throw new ArgumentException("Bounty formation needs a hero.", nameof(army));
        if (army.TroopId == 0 || army.TroopCount == 0)
            throw new ArgumentException("Bounty formation needs at least one troop.", nameof(army));

        var troops = FMsg(LayoutField("ArmyData", "InitTroops", 3), Concat(
            FVarint(LayoutField("TroopData", "TroopId", 1), army.TroopId),
            FVarint(LayoutField("TroopData", "TroopUints", 2), army.TroopCount)));
        var currentTroops = FMsg(LayoutField("ArmyData", "CurrentTroops", 8), Concat(
            FVarint(LayoutField("TroopData", "TroopId", 1), army.TroopId),
            FVarint(LayoutField("TroopData", "TroopUints", 2), army.TroopCount)));
        var armyData = Concat(
            FVarint(LayoutField("ArmyData", "Hero1", 1), army.HeroId),
            troops,
            FVarint(LayoutField("ArmyData", "Hero1Level", 4), army.HeroLevel),
            FVarint(LayoutField("ArmyData", "Hero1IsAwaken", 5), army.HeroAwakened ? 1UL : 0UL),
            currentTroops);
        return Pack(EatChickenPairingRegisterRequest,
            FMsg(LayoutField("MsgCL2GSEatChickenPairingRegisterRequest", "ArmyArray", 1), armyData));
    }

    /// <summary>Builds the normal, non-premium Guild Assist help request.</summary>
    public static byte[] BuildGuildAssistHelpOther() => Pack(GuildAssistHelpOtherRequest,
        FVarint(LayoutField("MsgCL2GSGuildAssistHelpOtherRequest", "IsAutoAssist", 1), 0));

    /// <summary>Claim one alliance gift by its unique id (field 2) within one gift type (field 1).</summary>
    public static byte[] BuildGuildGiftClaimRequest(uint type, ulong uniqueId)
    {
        if (uniqueId == 0)
            throw new ArgumentException("Gift unique id must not be zero.", nameof(uniqueId));
        return Pack(GuildGiftClaimRequest, Concat(
            FVarint(LayoutField("MsgCL2GSGuildGiftClaimRequest", "Type", 1), type),
            FVarint(LayoutField("MsgCL2GSGuildGiftClaimRequest", "UniqueId", 2), uniqueId)));
    }

    /// <summary>Claim every pending alliance gift of one type (field 1 only).</summary>
    public static byte[] BuildGuildGiftClaimAllRequest(uint type) =>
        Pack(GuildGiftClaimAllRequest,
            FVarint(LayoutField("MsgCL2GSGuildGiftClaimAllRequest", "Type", 1), type));

    /// <summary>Claim the account's accumulated Alliance Fort resources (empty request).</summary>
    public static byte[] BuildAllianceFortClaimRequest() =>
        Pack(AllianceFortClaimRequest, []);

    /// <summary>
    /// Claim a batch of finished activity tasks in one request: activity id
    /// (field 1), sub-activity id (field 2) and the explicit claimable task
    /// ids repeated at field 10, exactly like the game's own client sends it.
    /// </summary>
    public static byte[] BuildActivityAllTaskRewardRequest(uint activityId, uint subId, IReadOnlyList<uint> taskIds)
    {
        if (activityId == 0)
            throw new ArgumentException("Activity id must not be zero.", nameof(activityId));
        if (taskIds is null || taskIds.Count == 0)
            throw new ArgumentException("At least one task id is required.", nameof(taskIds));
        const string message = "MsgCL2GSActivityAllTaskRewardRequest";
        var parts = new List<byte[]>
        {
            FVarint(LayoutField(message, "ActivityId", 1), activityId),
            FVarint(LayoutField(message, "SubId", 2), subId)
        };
        foreach (var taskId in taskIds)
            parts.Add(FVarint(LayoutField(message, "TaskId", 10), taskId));
        return Pack(ActivityAllTaskRewardRequest, Concat(parts.ToArray()));
    }

    /// <summary>Claim every finished NewMall (shop) task reward of one activity (normal track; free).</summary>
    public static byte[] BuildNewMallFetchAllTaskRewardRequest(uint activityId)
    {
        if (activityId == 0)
            throw new ArgumentException("Activity id must not be zero.", nameof(activityId));
        return Pack(NewMallFetchAllTaskRewardRequest,
            FVarint(LayoutField("MsgCL2GSNewMallFetchAllTaskRewardRequest", "ActivityId", 1), activityId));
    }

    /// <summary>Claim one NewMall task reward (fallback for per-task claiming).</summary>
    public static byte[] BuildNewMallFetchTaskRewardRequest(uint activityId, uint taskId)
    {
        if (activityId == 0)
            throw new ArgumentException("Activity id must not be zero.", nameof(activityId));
        if (taskId == 0)
            throw new ArgumentException("Task id must not be zero.", nameof(taskId));
        return Pack(NewMallFetchTaskRewardRequest, Concat(
            FVarint(LayoutField("MsgCL2GSNewMallFetchTaskRewardRequest", "ActivityId", 1), activityId),
            FVarint(LayoutField("MsgCL2GSNewMallFetchTaskRewardRequest", "TaskId", 2), taskId)));
    }

    /// <summary>Ask the server for one alliance technology's level and points (field 1).</summary>
    public static byte[] BuildGuildTechInfoRequest(uint techId)
    {
        if (techId == 0)
            throw new ArgumentException("Technology id must not be zero.", nameof(techId));
        return Pack(GuildTechInfoRequest,
            FVarint(LayoutField("MsgCL2GSGuildTechInfoRequest", "TechId", 1), techId));
    }

    /// <summary>
    /// Donate normal chances to one alliance technology: TechId (1), the level
    /// being donated toward — the technology's current level + 1, exactly like
    /// the game client sends (2), IsSkill (4, only for skill technologies) and
    /// how many chances this one request spends (5). IsUseGem (3) is never set:
    /// normal chances only, never the account's gems.
    /// </summary>
    public static byte[] BuildGuildTechDonateRequest(uint techId, uint nextLevel, bool isSkill, uint useNorDonateCnt)
    {
        if (techId == 0)
            throw new ArgumentException("Technology id must not be zero.", nameof(techId));
        if (nextLevel == 0)
            throw new ArgumentException("The level being donated toward must not be zero.", nameof(nextLevel));
        if (useNorDonateCnt == 0)
            throw new ArgumentException("At least one donation chance is required.", nameof(useNorDonateCnt));

        const string message = "MsgCL2GSGuildTechDonateRequest";
        var parts = new List<byte[]>
        {
            FVarint(LayoutField(message, "TechId", 1), techId),
            FVarint(LayoutField(message, "Level", 2), nextLevel)
        };
        if (isSkill)
            parts.Add(FVarint(LayoutField(message, "IsSkill", 4), 1));
        parts.Add(FVarint(LayoutField(message, "UseNorDonateCnt", 5), useNorDonateCnt));
        return Pack(GuildTechDonateRequest,
            Concat(parts.ToArray()));
    }

    /// <summary>
    /// Use one stack from the bag. MsgCL2GSItemUseRequest carries Id(1),
    /// Count(2) and the optional target Params(3); a resource stack (food,
    /// wood, steel, oil) needs no target, the server simply moves the
    /// resources into the city.
    /// </summary>
    public static byte[] BuildItemUseRequest(uint itemId, uint count) =>
        BuildItemUseRequest(itemId, count, Array.Empty<ulong>());

    /// <summary>
    /// Use bag items with target parameters (field 3, repeated uint64).
    /// Hero EXP manuals (Battle Manual items) take the target hero id as the
    /// single parameter; plain resource stacks send none.
    /// </summary>
    public static byte[] BuildItemUseRequest(uint itemId, uint count, IReadOnlyList<ulong> parameters)
    {
        if (itemId == 0)
            throw new ArgumentException("Item id must be a positive number.", nameof(itemId));
        if (count == 0)
            throw new ArgumentException("Item count must be a positive number.", nameof(count));
        var parts = new List<byte[]>
        {
            FVarint(LayoutField("MsgCL2GSItemUseRequest", "Id", 1), itemId),
            FVarint(LayoutField("MsgCL2GSItemUseRequest", "Count", 2), count)
        };
        foreach (var parameter in parameters)
            parts.Add(FVarint(LayoutField("MsgCL2GSItemUseRequest", "Params", 3), parameter));
        return Pack(ItemUseRequest, Concat(parts.ToArray()));
    }

    public static byte[] BuildGuildJoinRequest(ulong guildId)
    {
        if (guildId == 0)
            throw new ArgumentException("Alliance ID must be a positive 64-bit integer.", nameof(guildId));
        return Pack(GuildJoinRequest,
            FVarint(LayoutField("MsgCL2GSGuildJoinRequest", "GuildId", 1), guildId));
    }

    public static byte[] BuildGuildQuitRequest() => Pack(GuildQuitRequest);

    public static byte[] BuildGuildRecommendListRequest() => Pack(GuildRecommendListRequest,
        FVarint(LayoutField("MsgCL2GSRecommendGuildListRequest", "SameLanguage", 2), 1));

    public static byte[] BuildGuildSearchRequest(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            throw new ArgumentException("Alliance TAG must not be empty.", nameof(tag));
        var criteria = Concat(
            FVarint(LayoutField("GuildSearchCondition", "RangeType", 1), 1),
            FBytes(LayoutField("GuildSearchCondition", "Name", 3), tag.Trim()));
        return Pack(GuildSearchRequest,
            FMsg(LayoutField("MsgCL2GSGuildSearchRequest", "SearchCondition", 1), criteria));
    }

    // ------------------------------- parsers --------------------------------

    /// <summary>One HeroInfo record (fields shared by the all-hero and update-hero notices).</summary>
    private static HeroRecord? ParseHeroRecord(List<PbField> fields)
    {
        var id = GetVarint(fields, LayoutField("HeroInfo", "HeroId", 1));
        if (id == 0)
            return null;
        return new HeroRecord
        {
            Id = id,
            Level = GetVarint(fields, LayoutField("HeroInfo", "HeroLv", 2)),
            Star = GetVarint(fields, LayoutField("HeroInfo", "Star", 3)),
            Exp = GetVarint(fields, LayoutField("HeroInfo", "Exp", 5)),
            CreateTime = GetVarint(fields, LayoutField("HeroInfo", "CreateTime", 9)),
            Awakened = GetVarint(fields, LayoutField("HeroInfo", "IsAwaken", 18)) != 0,
            SkinId = GetVarint(fields, LayoutField("HeroInfo", "HeroSkinId", 22)),
            BattlePower = GetVarint(fields, LayoutField("HeroInfo", "HeroBattlePower", 25))
        };
    }

    /// <summary>Decode <c>MsgGS2CLAllHeroNotice</c>; returns every owned hero.</summary>
    public static List<HeroRecord> ParseAllHeroNotice(byte[] body)
    {
        var heroes = new List<HeroRecord>();
        foreach (var outer in Parse(body))
        {
            if (outer.Number != LayoutField("MsgGS2CLAllHeroNotice", "Infos", 1) || !outer.IsBytes)
                continue;
            try
            {
                if (ParseHeroRecord(Parse(outer.Data)) is { } hero)
                    heroes.Add(hero);
            }
            catch (ProtocolError)
            {
            }
        }

        return heroes;
    }

    /// <summary>Decode <c>MsgGS2CLUpdateHeroNotice</c>: one changed hero (Info = 1).</summary>
    public static HeroRecord? ParseUpdateHeroNotice(byte[] body)
    {
        var fields = Parse(body);
        if (GetBytes(fields, LayoutField("MsgGS2CLUpdateHeroNotice", "Info", 1)) is not { } heroBytes)
            return null;
        try
        {
            return ParseHeroRecord(Parse(heroBytes));
        }
        catch (ProtocolError)
        {
            return null;
        }
    }

    /// <summary>Decode one hero attribute update; HeroAttributes.Exp is attribute 3.</summary>
    public static HeroAttributeUpdate? ParseHeroAttrNotice(byte[] body)
    {
        var fields = Parse(body);
        var heroId = GetVarint(fields, LayoutField("MsgGS2CLHeroAttrNotice", "HeroId", 1));
        var attribute = GetVarint(fields, LayoutField("MsgGS2CLHeroAttrNotice", "Attr", 2));
        if (heroId == 0 || attribute == 0)
            return null;

        return new HeroAttributeUpdate(
            heroId,
            attribute,
            GetVarint(fields, LayoutField("MsgGS2CLHeroAttrNotice", "Id", 3)),
            GetVarint(fields, LayoutField("MsgGS2CLHeroAttrNotice", "Value", 4)));
    }

    /// <summary>Decode <c>MsgGS2CLAllItemNotice</c>; returns every stackable item.</summary>
    public static List<ItemRecord> ParseAllItemNotice(byte[] body)
    {
        var items = new List<ItemRecord>();
        foreach (var outer in Parse(body))
        {
            if (outer.Number != LayoutField("MsgGS2CLAllItemNotice", "Infos", 1) || !outer.IsBytes)
                continue;
            try
            {
                var info = Parse(outer.Data);
                var id = CheckedUInt32(GetVarint(info, LayoutField("ItemInfo", "ItemId", 1)));
                if (id != 0)
                    items.Add(new ItemRecord { Id = id, Count = GetVarint(info, LayoutField("ItemInfo", "Count", 2)) });
            }
            catch (ProtocolError)
            {
            }
        }

        return items;
    }

    /// <summary>Decode <c>MsgGS2CLUpdateItemNotice</c>; one changed item stack.</summary>
    public static ItemRecord? ParseUpdateItemNotice(byte[] body)
    {
        if (GetBytes(Parse(body), LayoutField("MsgGS2CLUpdateItemNotice", "Info", 1)) is not { } info)
            return null;
        try
        {
            var fields = Parse(info);
            var id = CheckedUInt32(GetVarint(fields, LayoutField("ItemInfo", "ItemId", 1)));
            return id == 0 ? null : new ItemRecord { Id = id, Count = GetVarint(fields, LayoutField("ItemInfo", "Count", 2)) };
        }
        catch (ProtocolError)
        {
            return null;
        }
    }

    /// <summary>
    /// Decode <c>MsgGS2CLItemUseReply</c>: the stack that was used, the server
    /// error code (0 on success) and the resources it paid out.
    /// </summary>
    public static ItemUseResult ParseItemUseReply(byte[] body)
    {
        var fields = Parse(body);
        var rewards = new List<ResourceGrant>();
        if (GetBytes(fields, LayoutField("MsgGS2CLItemUseReply", "Reward", 4)) is { } rewardSet)
        {
            try
            {
                foreach (var field in Parse(rewardSet))
                {
                    if (field.Number != LayoutField("ResourceSet", "Res", 1) || !field.IsBytes)
                        continue;
                    try
                    {
                        var resource = Parse(field.Data);
                        rewards.Add(new ResourceGrant
                        {
                            ResType = CheckedUInt32(GetVarint(resource, LayoutField("Resource", "ResType", 1))),
                            SubType = CheckedUInt32(GetVarint(resource, LayoutField("Resource", "SubType", 2))),
                            Value = GetVarint(resource, LayoutField("Resource", "Value", 3))
                        });
                    }
                    catch (ProtocolError)
                    {
                        // One malformed reward must not hide the result.
                    }
                }
            }
            catch (ProtocolError)
            {
            }
        }

        return new ItemUseResult
        {
            Id = CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLItemUseReply", "Id", 1))),
            Count = CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLItemUseReply", "Count", 2))),
            ErrorCode = CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLItemUseReply", "ErrorCode", 99))),
            Rewards = rewards
        };
    }

    /// <summary>Decode <c>MsgGS2CLAllArmyNotice</c>; returns every owned troop stack.</summary>
    public static List<TroopRecord> ParseAllArmyNotice(byte[] body)
    {
        var troops = new Dictionary<ulong, ulong>();
        foreach (var outer in Parse(body))
        {
            if (outer.Number != LayoutField("MsgGS2CLAllArmyNotice", "Infos", 1) || !outer.IsBytes)
                continue;
            List<PbField> group;
            try
            {
                group = Parse(outer.Data);
            }
            catch (ProtocolError)
            {
                continue;
            }

            foreach (var entry in group)
            {
                if (entry.Number != LayoutField("ArmyDataClientInitTroops", "InitTroops", 1) || !entry.IsBytes)
                    continue;
                try
                {
                    var info = Parse(entry.Data);
                    var id = GetVarint(info, LayoutField("TroopData", "TroopId", 1));
                    var count = GetVarint(info, LayoutField("TroopData", "TroopUints", 2));
                    if (id != 0 && count != 0)
                        troops[id] = Math.Max(troops.GetValueOrDefault(id), count);
                }
                catch (ProtocolError)
                {
                }
            }
        }

        return troops.Select(pair => new TroopRecord { Id = pair.Key, Count = pair.Value }).ToList();
    }

    /// <summary>
    /// Decode <c>MsgGS2CLCarportVehicleBaseNotice</c> (0x3254): the owned
    /// special-vehicle list. The server pushes it after login (there is no
    /// query request for it); an empty list means the Custom Hub grant is
    /// empty or closed for this account.
    /// </summary>
    public static List<SpecialVehicleRecord> ParseCarportVehicleBaseNotice(byte[] body)
    {
        var vehicles = new List<SpecialVehicleRecord>();
        var seen = new HashSet<uint>();
        var outer = Parse(body);
        if (GetBytes(outer, LayoutField("MsgGS2CLCarportVehicleBaseNotice", "VehicleInfo", 1)) is not { } dataBytes)
            return vehicles;

        var data = Parse(dataBytes);
        var entriesField = LayoutField("CarportVehicleData", "VehicleInfo", 10);
        foreach (var entry in data)
        {
            if (entry.Number != entriesField || !entry.IsBytes)
                continue;
            try
            {
                var info = Parse(entry.Data);
                var vehicleId = CheckedUInt32(GetVarint(info, LayoutField("CarportVehicleEntryData", "VehicleId", 1)));
                if (vehicleId != 0 && seen.Add(vehicleId))
                    vehicles.Add(new SpecialVehicleRecord(vehicleId));
            }
            catch (ProtocolError)
            {
                // One malformed entry must not hide the rest of the list.
            }
        }

        return vehicles;
    }

    /// <summary>Decode <c>MsgGS2CLCarportBaseNotice</c> (0x3256): Custom Hub level/exp and whether the function is open.</summary>
    public static CarportBaseInfo? ParseCarportBaseNotice(byte[] body)
    {
        var outer = Parse(body);
        if (GetBytes(outer, LayoutField("MsgGS2CLCarportBaseNotice", "CarportData", 1)) is not { } dataBytes)
            return null;
        var data = Parse(dataBytes);
        return new CarportBaseInfo(
            CheckedUInt32(GetVarint(data, LayoutField("CarportData", "CarportLvl", 1))),
            CheckedUInt32(GetVarint(data, LayoutField("CarportData", "CarportExp", 2))),
            GetVarint(data, LayoutField("CarportData", "IsFuncOpen", 5)) != 0);
    }

    public static GuildState ParseGuildBaseInfoReply(byte[] body)
    {
        var fields = Parse(body);
        var errorCode = Get(fields, LayoutField("MsgGS2CLGuildBaseInfoReply", "ErrorCode", 99)) is { IsVarint: true } error ? (int)error.Varint : 0;
        var info = GetBytes(fields, LayoutField("MsgGS2CLGuildBaseInfoReply", "Info", 1));
        if (info is null)
        {
            return new GuildState
            {
                Known = true,
                ErrorCode = errorCode
            };
        }

        return ParsePlayerGuildInfo(info, errorCode);
    }

    public static GuildState ParsePlayerGuildInfo(byte[] info, int errorCode = 0)
    {
        var fields = Parse(info);
        var guildId = GetVarint(fields, LayoutField("PlayerGuildInfo", "GuildId", 2));
        return new GuildState
        {
            Known = true,
            GuildId = guildId > 0 ? guildId : null,
            Position = GetVarint(fields, LayoutField("PlayerGuildInfo", "Position", 3)),
            Name = DecodeText(GetBytes(fields, LayoutField("PlayerGuildInfo", "GuildName", 4)), 128),
            ShortName = DecodeText(GetBytes(fields, LayoutField("PlayerGuildInfo", "GuildShortName", 5)), 32),
            ErrorCode = errorCode
        };
    }

    public static GuildState ParseGuildJoinNoticeState(byte[] body)
    {
        var fields = Parse(body);
        var info = GetBytes(fields, LayoutField("MsgGS2CLGuildJoinNotice", "Info", 1));
        if (info is null)
            throw new ProtocolError("guildJoinNotice is missing its member record.");
        return ParsePlayerGuildInfo(info);
    }

    public static (ulong GuildId, ulong ErrorCode) ParseGuildJoinReplyDetails(byte[] body)
    {
        var fields = Parse(body);
        var guildId = Get(fields, LayoutField("MsgGS2CLGuildJoinReply", "GuildId", 1)) is { IsVarint: true } guild ? guild.Varint : 0;
        var errorCode = Get(fields, LayoutField("MsgGS2CLGuildJoinReply", "ErrorCode", 99)) is { IsVarint: true } error ? error.Varint : 0;
        return (guildId, errorCode);
    }

    public static ulong ParseGuildQuitReplyError(byte[] body)
    {
        var fields = Parse(body);
        return Get(fields, LayoutField("MsgGS2CLGuildQuitReply", "ErrorCode", 99)) is { IsVarint: true } error ? error.Varint : 0;
    }

    public static EatChickenPairingInfo ParseEatChickenPairingInfoReply(byte[] body)
    {
        var fields = Parse(body);
        return new EatChickenPairingInfo
        {
            ErrorCode = GetVarint(fields, LayoutField("MsgGS2CLEatChickenPairingInfoReply", "ErrorCode", 1)),
            Status = GetVarint(fields, LayoutField("MsgGS2CLEatChickenPairingInfoReply", "PairingStatus", 2)),
            Army = GetBytes(fields, LayoutField("MsgGS2CLEatChickenPairingInfoReply", "ArmyArray", 3)) is { } army ? ParseEatChickenArmy(army) : null
        };
    }

    public static EatChickenRegisterReply ParseEatChickenPairingRegisterReply(byte[] body)
    {
        var fields = Parse(body);
        return new EatChickenRegisterReply
        {
            ErrorCode = GetVarint(fields, LayoutField("MsgGS2CLEatChickenPairingRegisterReply", "ErrorCode", 1)),
            Army = GetBytes(fields, LayoutField("MsgGS2CLEatChickenPairingRegisterReply", "ArmyArray", 2)) is { } army ? ParseEatChickenArmy(army) : null
        };
    }

    public static EatChickenArmy ParseEatChickenArmy(byte[] body)
    {
        var fields = Parse(body);
        var troops = GetBytes(fields, LayoutField("ArmyData", "InitTroops", 3))
            ?? GetBytes(fields, LayoutField("ArmyData", "CurrentTroops", 8));
        var troopId = 0UL;
        var troopCount = 0UL;
        if (troops is not null)
        {
            try
            {
                var troopFields = Parse(troops);
                troopId = GetVarint(troopFields, LayoutField("TroopData", "TroopId", 1));
                troopCount = GetVarint(troopFields, LayoutField("TroopData", "TroopUints", 2));
            }
            catch (ProtocolError)
            {
            }
        }

        return new EatChickenArmy
        {
            HeroId = GetVarint(fields, LayoutField("ArmyData", "Hero1", 1)),
            HeroLevel = GetVarint(fields, LayoutField("ArmyData", "Hero1Level", 4)),
            HeroAwakened = GetVarint(fields, LayoutField("ArmyData", "Hero1IsAwaken", 5)) != 0,
            TroopId = troopId,
            TroopCount = troopCount
        };
    }

    public static ulong ParseEatChickenRegionId(byte[] body, string message) =>
        GetVarint(Parse(body), LayoutField(message, "RegionId", 1));

    /// <summary>Decode the account's own name, Might and bag resources.</summary>
    public static PlayerBaseInfo ParsePlayerBaseNotice(byte[] body)
    {
        var fields = Parse(body);
        const string message = "MsgGS2CLPlayerBaseNotice";
        return new PlayerBaseInfo
        {
            PlayerId = GetVarint(fields, LayoutField(message, "PlayerId", 1)),
            Name = DecodeText(GetBytes(fields, LayoutField(message, "Name", 2)), 128) ?? string.Empty,
            Level = GetVarint(fields, LayoutField(message, "Level", 3)),
            Oil = GetVarint(fields, LayoutField(message, "Oil", 8)),
            Food = GetVarint(fields, LayoutField(message, "Food", 14)),
            Wood = GetVarint(fields, LayoutField(message, "Wood", 15)),
            Steel = GetVarint(fields, LayoutField(message, "Steel", 16)),
            Might = GetVarint(fields, LayoutField(message, "Power", 19))
        };
    }

    /// <summary>
    /// Decode a <c>MsgGS2CLMailNewNotice</c> (0x2787) whose content is a
    /// <c>ReportCollectContent</c>: the gather report the server mails when a
    /// gathering march arrives home. Returns null for any other mail. The
    /// amounts come from the mail's attached resource set
    /// (<c>MailInfo.Ress</c>), the position from the report content.
    /// </summary>
    public static CollectReportInfo? ParseCollectReportMail(byte[] body)
    {
        var outer = Parse(body);
        var mailBytes = GetBytes(outer, LayoutField("MsgGS2CLMailNewNotice", "Mail", 1));
        if (mailBytes is null)
            return null;

        var mail = Parse(mailBytes);
        var anyBytes = GetBytes(mail, LayoutField("MailInfo", "Content", 7));
        if (anyBytes is null)
            return null;

        var any = Parse(anyBytes);
        // google.protobuf.Any wire fields (1 = type_url, 2 = value) are fixed
        // by the protobuf specification itself, so they stay literal numbers.
        var typeUrl = DecodeText(GetBytes(any, 1));
        if (typeUrl is null || !typeUrl.EndsWith("ReportCollectContent", StringComparison.Ordinal))
            return null;

        var contentBytes = GetBytes(any, 2);
        if (contentBytes is null)
            return null;

        var content = Parse(contentBytes);
        long x = 0;
        long y = 0;
        if (GetBytes(content, LayoutField("ReportCollectContent", "Pos", 2)) is { } posBytes)
        {
            var pos = Parse(posBytes);
            x = unchecked((long)GetVarint(pos, LayoutField("vector2d", "X", 1)));
            y = unchecked((long)GetVarint(pos, LayoutField("vector2d", "Y", 2)));
        }

        var rewards = new List<ResourceGrant>();
        if (GetBytes(mail, LayoutField("MailInfo", "Ress", 8)) is { } mailResBytes)
        {
            var mailRes = Parse(mailResBytes);
            if (GetBytes(mailRes, LayoutField("MailRes", "Ress", 2)) is { } setBytes)
            {
                var set = Parse(setBytes);
                var resField = LayoutField("ResourceSet", "Res", 1);
                foreach (var entry in set)
                {
                    if (entry.Number != resField || !entry.IsBytes)
                        continue;
                    var resource = Parse(entry.Data);
                    rewards.Add(new ResourceGrant
                    {
                        ResType = CheckedUInt32(GetVarint(resource, LayoutField("Resource", "ResType", 1))),
                        SubType = CheckedUInt32(GetVarint(resource, LayoutField("Resource", "SubType", 2))),
                        Value = GetVarint(resource, LayoutField("Resource", "Value", 3))
                    });
                }
            }
        }

        return new CollectReportInfo(
            GetVarint(mail, LayoutField("MailInfo", "Id", 1)),
            x,
            y,
            CheckedUInt32(GetVarint(content, LayoutField("ReportCollectContent", "EntityType", 3))),
            rewards);
    }

    /// <summary>Decode the turntable state notice; it tells us the live activity id.</summary>
    public static BountyTurntableInfo ParseChickenTurntableNotice(byte[] body)
    {
        var fields = Parse(body);
        var info = GetBytes(fields, LayoutField("MsgGS2CLPlayerActivityChickenTurntableNotice", "Info", 1));
        if (info is null)
            return new BountyTurntableInfo();
        var inner = Parse(info);
        return new BountyTurntableInfo
        {
            ActivityId = CheckedUInt32(GetVarint(inner, LayoutField("PlayerActivityChickenTurntableInfo", "ActivityId", 1))),
            RefreshCount = CheckedUInt32(GetVarint(inner, LayoutField("PlayerActivityChickenTurntableInfo", "RefreshCount", 3)))
        };
    }

    /// <summary>Decode the result of one turntable draw, including its error code.</summary>
    public static BountyTurntableReply ParseChickenTurntableReply(byte[] body)
    {
        var fields = Parse(body);
        var rewards = new List<BountyTurntableReward>();
        foreach (var field in fields)
        {
            if (field.Number != LayoutField("MsgCL2GSActivityChickenTurntableReply", "Rewards", 3) || !field.IsBytes)
                continue;
            try
            {
                var inner = Parse(field.Data);
                rewards.Add(new BountyTurntableReward
                {
                    ResType = CheckedUInt32(GetVarint(inner, LayoutField("Resource", "ResType", 1))),
                    SubType = CheckedUInt32(GetVarint(inner, LayoutField("Resource", "SubType", 2))),
                    Value = GetVarint(inner, LayoutField("Resource", "Value", 3))
                });
            }
            catch (ProtocolError)
            {
                // One malformed reward must not hide the rest of the reply.
            }
        }

        var rewardIds = new List<uint>();
        foreach (var field in fields)
        {
            if (field.Number != LayoutField("MsgCL2GSActivityChickenTurntableReply", "RewardIds", 4))
                continue;
            if (field.IsVarint)
            {
                rewardIds.Add((uint)field.Varint);
                continue;
            }

            if (!field.IsBytes)
                continue;
            var pos = 0;
            while (pos < field.Data.Length)
            {
                var value = DecVarint(field.Data, pos);
                pos = value.Pos;
                rewardIds.Add((uint)value.Value);
            }
        }

        return new BountyTurntableReply
        {
            ActivityId = CheckedUInt32(GetVarint(fields, LayoutField("MsgCL2GSActivityChickenTurntableReply", "ActivityId", 1))),
            Count = CheckedUInt32(GetVarint(fields, LayoutField("MsgCL2GSActivityChickenTurntableReply", "Count", 2))),
            ErrorCode = CheckedInt32(GetVarint(fields, LayoutField("MsgCL2GSActivityChickenTurntableReply", "ErrorCode", 99))),
            Rewards = rewards,
            RewardIds = rewardIds
        };
    }

    public static List<GuildInfo> ParseGuildRecommendListReply(byte[] body)
    {
        var guilds = new Dictionary<ulong, GuildInfo>();
        // Recommend-list reply carries guilds at TopGuilds(1)/RandomGuilds(2)/
        // LanuageGuilds(3); the search reply shares this parser with Guilds(1).
        var guildFields = new[]
        {
            LayoutField("MsgGS2CLRecommendGuildListReply", "TopGuilds", 1),
            LayoutField("MsgGS2CLRecommendGuildListReply", "RandomGuilds", 2),
            LayoutField("MsgGS2CLRecommendGuildListReply", "LanuageGuilds", 3)
        };
        foreach (var outer in Parse(body))
        {
            if (!guildFields.Contains(outer.Number) || !outer.IsBytes)
                continue;
            List<PbField> fields;
            try
            {
                fields = Parse(outer.Data);
            }
            catch (ProtocolError)
            {
                continue;
            }

            var guildField = Get(fields, LayoutField("GuildBriefData", "GuildId", 1));
            if (guildField is not { IsVarint: true } || guildField.Varint == 0)
                continue;
            var name = GetBytes(fields, LayoutField("GuildBriefData", "Name", 2));
            var shortName = GetBytes(fields, LayoutField("GuildBriefData", "ShortName", 3)) ?? Array.Empty<byte>();
            if (name is null)
                continue;
            string decodedName;
            string decodedShortName;
            try
            {
                var strict = new UTF8Encoding(false, true);
                decodedName = strict.GetString(name);
                decodedShortName = strict.GetString(shortName);
            }
            catch (DecoderFallbackException)
            {
                continue;
            }

            guilds[guildField.Varint] = new GuildInfo
            {
                Id = guildField.Varint,
                Name = decodedName,
                ShortName = decodedShortName
            };
        }

        return guilds.Values.ToList();
    }

    public static List<GuildInfo> ParseGuildSearchReply(byte[] body) => ParseGuildRecommendListReply(body);

    public static ulong ParseGuildJoinReply(byte[] body)
    {
        var fields = Parse(body);
        var guild = Get(fields, LayoutField("MsgGS2CLGuildJoinReply", "GuildId", 1));
        if (guild is not { IsVarint: true } || guild.Varint == 0)
            throw new ProtocolError("guildJoinReply is missing its Alliance ID.");
        return guild.Varint;
    }

    public static ulong ParseGuildJoinNotice(byte[] body)
    {
        var fields = Parse(body);
        var member = GetBytes(fields, LayoutField("MsgGS2CLGuildJoinNotice", "Info", 1));
        if (member is null)
            throw new ProtocolError("guildJoinNotice is missing its member record.");
        var inner = Parse(member);
        var guild = Get(inner, LayoutField("PlayerGuildInfo", "GuildId", 2));
        if (guild is not { IsVarint: true } || guild.Varint == 0)
            throw new ProtocolError("guildJoinNotice member has no valid Alliance ID.");
        return guild.Varint;
    }

    /// <summary>
    /// Decode the active assist request records. Field 1 holds one
    /// <c>GuildAssistDetail</c> per requester; field 3 is the already-helped
    /// history and must not be treated as pending work.
    /// </summary>
    public static GuildAssistListReply ParseGuildAssistListReply(byte[] body)
    {
        var fields = Parse(body);
        var details = new List<GuildAssistDetailRecord>();
        foreach (var field in fields)
        {
            if (field.Number != LayoutField("MsgGS2CLGuildAssistListReply", "Details", 1) || !field.IsBytes)
                continue;
            try
            {
                details.Add(ParseGuildAssistDetail(field.Data));
            }
            catch (ProtocolError)
            {
                // One malformed record must not hide the remaining requests.
            }
        }

        var errorCode = Get(fields, LayoutField("MsgGS2CLGuildAssistListReply", "ErrorCode", 99));
        if (errorCode is null)
            errorCode = Get(fields, 4); // legacy builds carried the code at field 4
        return new GuildAssistListReply
        {
            PendingCount = details.Count(detail => detail.NeedsHelp),
            DetailsCount = details.Count,
            Details = details,
            ErrorCode = errorCode is { IsVarint: true } ? errorCode.Varint : 0
        };
    }

    public static GuildAssistDetailRecord ParseGuildAssistDetail(byte[] body)
    {
        var fields = Parse(body);
        var type = 0UL;
        var itemId = 0UL;
        var itemLevel = 0UL;
        var itemParam = 0UL;
        if (GetBytes(fields, LayoutField("GuildAssistDetail", "Item", 2)) is { } item)
        {
            var itemFields = Parse(item);
            type = GetVarint(itemFields, LayoutField("GuildAssistItem", "Type", 1));
            itemId = GetVarint(itemFields, LayoutField("GuildAssistItem", "Id", 2));
            itemLevel = GetVarint(itemFields, LayoutField("GuildAssistItem", "Level", 3));
            itemParam = GetVarint(itemFields, LayoutField("GuildAssistItem", "Param", 4));
        }

        return new GuildAssistDetailRecord
        {
            PlayerId = GetVarint(fields, LayoutField("GuildAssistDetail", "PlayerId", 1)),
            AssistType = type,
            ItemId = itemId,
            ItemLevel = itemLevel,
            ItemParam = itemParam,
            MaxTimes = GetVarint(fields, LayoutField("GuildAssistDetail", "MaxTimes", 5)),
            HelpedTimes = GetVarint(fields, LayoutField("GuildAssistDetail", "HelpedTimes", 10)),
            IsHelped = GetVarint(fields, LayoutField("GuildAssistDetail", "IsHelped", 11)) != 0,
            CompletedHelpers = CountVarints(fields, LayoutField("GuildAssistDetail", "CompleteAssists", 3)),
            WaitingHelpers = CountVarints(fields, LayoutField("GuildAssistDetail", "WaitAssists", 4))
        };
    }

    /// <summary>Count a repeated varint field, accepting both packed and unpacked encodings.</summary>
    private static int CountVarints(List<PbField> fields, int number)
    {
        var count = 0;
        foreach (var field in fields)
        {
            if (field.Number != number)
                continue;
            if (field.IsVarint)
            {
                count++;
                continue;
            }

            if (!field.IsBytes)
                continue;
            var pos = 0;
            while (pos < field.Data.Length)
            {
                var value = DecVarint(field.Data, pos);
                pos = value.Pos;
                count++;
            }
        }

        return count;
    }

    /// <summary>Decode the help result; recent game builds use ErrorCode field 99.</summary>
    public static GuildAssistHelpReply ParseGuildAssistHelpOtherReply(byte[] body)
    {
        var fields = Parse(body);
        var errorCode = Get(fields, LayoutField("MsgGS2CLGuildAssistHelpOtherReply", "ErrorCode", 99));
        if (errorCode is null)
            errorCode = Get(fields, 3); // legacy builds carried the code at field 3
        return new GuildAssistHelpReply
        {
            AssistCount = GetVarint(fields, LayoutField("MsgGS2CLGuildAssistHelpOtherReply", "AssistCount", 1)),
            Contribution = GetVarint(fields, LayoutField("MsgGS2CLGuildAssistHelpOtherReply", "Contribution", 2)),
            ErrorCode = errorCode is { IsVarint: true } ? errorCode.Varint : 0
        };
    }

    // --------------------- alliance gifts & reward collection ------------------

    private static GuildGiftEntry? ParseGuildGiftInfo(byte[] data)
    {
        try
        {
            var fields = Parse(data);
            var uniqueId = GetVarint(fields, LayoutField("GuildGiftInfo", "UniqueId", 1));
            if (uniqueId == 0)
                return null;
            return new GuildGiftEntry(
                uniqueId,
                CheckedUInt32(GetVarint(fields, LayoutField("GuildGiftInfo", "GiftId", 2))),
                GetVarint(fields, LayoutField("GuildGiftInfo", "IsClaimed", 3)) != 0,
                unchecked((long)GetVarint(fields, LayoutField("GuildGiftInfo", "ExpiredTime", 4))));
        }
        catch (ProtocolError)
        {
            return null;
        }
    }

    private static void CollectGuildGifts(
        IReadOnlyList<PbField> fields, int number, uint type,
        List<(uint Type, GuildGiftEntry Entry)> destination)
    {
        foreach (var field in fields)
        {
            if (field.Number != number || !field.IsBytes)
                continue;
            if (ParseGuildGiftInfo(field.Data) is { } entry)
                destination.Add((type, entry));
        }
    }

    /// <summary>
    /// Decode the full alliance-gift list push: field 1 carries the data
    /// message whose repeated fields 2/3/4 are the Guild/Normal/Rare lists.
    /// </summary>
    public static IReadOnlyList<(uint Type, GuildGiftEntry Entry)> ParseGuildGiftDataNotice(byte[] body)
    {
        var result = new List<(uint, GuildGiftEntry)>();
        if (GetBytes(Parse(body), LayoutField("MsgGS2CLGuildGiftDataNotice", "Data", 1)) is not { } data)
            return result;
        var fields = Parse(data);
        CollectGuildGifts(fields, LayoutField("GuildGiftData", "GuildGiftInfos", 2), GuildGiftTypes.Guild, result);
        CollectGuildGifts(fields, LayoutField("GuildGiftData", "NormalGiftInfos", 3), GuildGiftTypes.Normal, result);
        CollectGuildGifts(fields, LayoutField("GuildGiftData", "RareGiftInfos", 4), GuildGiftTypes.Rare, result);
        return result;
    }

    /// <summary>Decode an incremental alliance-gift update (fields 1/2/3 = Guild/Normal/Rare lists).</summary>
    public static IReadOnlyList<(uint Type, GuildGiftEntry Entry)> ParseGuildGiftInfoUpdateNotice(byte[] body)
    {
        var result = new List<(uint, GuildGiftEntry)>();
        var fields = Parse(body);
        CollectGuildGifts(fields, LayoutField("MsgGS2CLGuildGiftInfoUpdateNotice", "GuildGiftInfos", 1), GuildGiftTypes.Guild, result);
        CollectGuildGifts(fields, LayoutField("MsgGS2CLGuildGiftInfoUpdateNotice", "NormalGiftInfos", 2), GuildGiftTypes.Normal, result);
        CollectGuildGifts(fields, LayoutField("MsgGS2CLGuildGiftInfoUpdateNotice", "RareGiftInfos", 3), GuildGiftTypes.Rare, result);
        return result;
    }

    /// <summary>Decode a claim-all reply: field 1 repeats the claimed gifts, field 2 the type, 99 the error code.</summary>
    public static GuildGiftClaimAllResult ParseGuildGiftClaimAllReply(byte[] body)
    {
        var fields = Parse(body);
        var claimed = 0;
        foreach (var field in fields)
        {
            if (field.Number == LayoutField("MsgGS2CLGuildGiftClaimAllReply", "UpdateGiftInfos", 1) && field.IsBytes)
                claimed++;
        }
        return new GuildGiftClaimAllResult(
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLGuildGiftClaimAllReply", "Type", 2))),
            claimed,
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLGuildGiftClaimAllReply", "ErrorCode", 99))));
    }

    /// <summary>Decode a single-gift claim reply: field 1 unique id, 2 type, 99 error code.</summary>
    public static GuildGiftClaimResult ParseGuildGiftClaimReply(byte[] body)
    {
        var fields = Parse(body);
        return new GuildGiftClaimResult(
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLGuildGiftClaimReply", "Type", 2))),
            GetVarint(fields, LayoutField("MsgGS2CLGuildGiftClaimReply", "UniqueId", 1)),
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLGuildGiftClaimReply", "ErrorCode", 99))));
    }

    /// <summary>Decode the Alliance Fort claim payout and server error code.</summary>
    public static AllianceFortClaimResult ParseAllianceFortClaimReply(byte[] body)
    {
        const string message = "MsgGS2CLGuildCollectPlayerGuildResourceReply";
        var fields = Parse(body);
        var resources = new List<ResourceGrant>();
        foreach (var resourceBytes in RepeatedMessages(fields, LayoutField(message, "Resources", 1)))
        {
            var resource = Parse(resourceBytes);
            resources.Add(new ResourceGrant
            {
                ResType = CheckedUInt32(GetVarint(resource, LayoutField("Resource", "ResType", 1))),
                SubType = CheckedUInt32(GetVarint(resource, LayoutField("Resource", "SubType", 2))),
                Value = GetVarint(resource, LayoutField("Resource", "Value", 3))
            });
        }

        return new AllianceFortClaimResult(
            resources,
            CheckedInt32(GetVarint(fields, LayoutField(message, "ErrorCode", 99))));
    }

    private static GuildTechInfoData ParseGuildTechInfoData(byte[] bytes)
    {
        var fields = Parse(bytes);
        return new GuildTechInfoData(
            CheckedUInt32(GetVarint(fields, LayoutField("GuildTechInfo", "Level", 1))),
            unchecked((long)GetVarint(fields, LayoutField("GuildTechInfo", "Points", 2))));
    }

    private static GuildTechSkillData ParseGuildTechSkillData(byte[] bytes)
    {
        var fields = Parse(bytes);
        return new GuildTechSkillData(
            unchecked((long)GetVarint(fields, LayoutField("GuildTechSkillInfo", "Energy", 1))),
            unchecked((long)GetVarint(fields, LayoutField("GuildTechSkillInfo", "CdEndTime", 2))));
    }

    private static GuildTechDonateInfoData ParseGuildTechDonateInfoFields(List<PbField> fields) =>
        new(
            CheckedInt32(GetVarint(fields, LayoutField("GuildTechDonateInfo", "AdvDonateCnt", 1))),
            CheckedInt32(GetVarint(fields, LayoutField("GuildTechDonateInfo", "NorDonateLeftCnt", 2))),
            unchecked((long)GetVarint(fields, LayoutField("GuildTechDonateInfo", "NorDonateStartTime", 3))));

    /// <summary>
    /// Decode the full alliance technology state push: field 1 carries the
    /// data message with the per-technology progress map (1), the
    /// recommended ("marked") technology (2) and whether it is a skill
    /// technology (7), the technology being researched (4/5), the per-skill
    /// energy map (6) and the active skill (8/9).
    /// </summary>
    public static GuildTechDataSnapshot? ParseGuildTechDataNotice(byte[] body)
    {
        if (GetBytes(Parse(body), LayoutField("MsgGS2CLGuildTechDataNotice", "Data", 1)) is not { } dataBytes)
            return null;
        var data = Parse(dataBytes);

        var techs = new Dictionary<uint, GuildTechInfoData>();
        foreach (var entryBytes in RepeatedMessages(data, LayoutField("GuildTechData", "TechInfos", 1)))
        {
            var entry = Parse(entryBytes);
            var techId = CheckedUInt32(GetVarint(entry, LayoutField("MsgGS2CLGuildTechInfoReply", "TechId", 1)));
            if (techId != 0 && GetBytes(entry, LayoutField("MsgGS2CLGuildTechInfoReply", "Info", 2)) is { } infoBytes)
                techs[techId] = ParseGuildTechInfoData(infoBytes);
        }

        var skills = new Dictionary<uint, GuildTechSkillData>();
        foreach (var entryBytes in RepeatedMessages(data, LayoutField("GuildTechData", "TechSkillInfos", 6)))
        {
            var entry = Parse(entryBytes);
            var techId = CheckedUInt32(GetVarint(entry, LayoutField("MsgGS2CLGuildTechInfoReply", "TechId", 1)));
            if (techId != 0 && GetBytes(entry, LayoutField("MsgGS2CLGuildTechInfoReply", "Info", 2)) is { } skillBytes)
                skills[techId] = ParseGuildTechSkillData(skillBytes);
        }

        return new GuildTechDataSnapshot(
            techs,
            skills,
            CheckedUInt32(GetVarint(data, LayoutField("GuildTechData", "RecommandTechId", 2))),
            GetVarint(data, LayoutField("GuildTechData", "RecommandRecharge", 7)) != 0,
            CheckedUInt32(GetVarint(data, LayoutField("GuildTechData", "ResearchTechId", 4))),
            unchecked((long)GetVarint(data, LayoutField("GuildTechData", "ResearchCompleteTime", 5))),
            CheckedUInt32(GetVarint(data, LayoutField("GuildTechData", "UsingSkillTechId", 8))),
            unchecked((long)GetVarint(data, LayoutField("GuildTechData", "SkillEndTime", 9))),
            unchecked((long)GetVarint(data, LayoutField("GuildTechData", "DailyVal", 3))));
    }

    /// <summary>Decode the account's own donation chances push (field 1).</summary>
    public static GuildTechDonateInfoData? ParseGuildTechDonateDataNotice(byte[] body) =>
        GetBytes(Parse(body), LayoutField("MsgGS2CLGuildTechDonateDataNotice", "Data", 1)) is { } dataBytes
            ? ParseGuildTechDonateInfoFields(Parse(dataBytes))
            : null;

    /// <summary>Decode the daily donation refresh: chances (1) and the daily donated value (2).</summary>
    public static (GuildTechDonateInfoData? Info, long DailyValue) ParseGuildTechDailyRefreshNotice(byte[] body)
    {
        var fields = Parse(body);
        var info = GetBytes(fields, LayoutField("MsgGS2CLGuildTechDailyRefreshNotice", "Data", 1)) is { } dataBytes
            ? ParseGuildTechDonateInfoFields(Parse(dataBytes))
            : null;
        return (info, unchecked((long)GetVarint(fields, LayoutField("MsgGS2CLGuildTechDailyRefreshNotice", "DailyValue", 2))));
    }

    /// <summary>Decode a recommended-technology change: the marked technology (1) and whether it is a skill (2).</summary>
    public static (uint TechId, bool IsSkill) ParseGuildTechRecommendNotice(byte[] body)
    {
        var fields = Parse(body);
        return (CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLGuildTechRecommendNotice", "TechId", 1))),
            GetVarint(fields, LayoutField("MsgGS2CLGuildTechRecommendNotice", "IsSkill", 2)) != 0);
    }

    /// <summary>Decode a per-technology info reply: tech id (1), its progress (2), error code (99).</summary>
    public static GuildTechInfoReplyResult ParseGuildTechInfoReply(byte[] body)
    {
        var fields = Parse(body);
        return new GuildTechInfoReplyResult(
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLGuildTechInfoReply", "TechId", 1))),
            GetBytes(fields, LayoutField("MsgGS2CLGuildTechInfoReply", "Info", 2)) is { } infoBytes
                ? ParseGuildTechInfoData(infoBytes)
                : null,
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLGuildTechInfoReply", "ErrorCode", 99))));
    }

    /// <summary>
    /// Decode a donation reply: tech id (1), granted rate (2), the account's
    /// refreshed chances (3), the technology's new progress (4 or skill
    /// energy 5), the daily value (6), how many chances were really spent
    /// (7) and the error code (99; 0 = accepted, 1362 = technology full,
    /// 1361 = level max, 1357 = no chances left, 1360 = wrong level).
    /// </summary>
    public static GuildTechDonateReplyResult ParseGuildTechDonateReply(byte[] body)
    {
        var fields = Parse(body);
        const string message = "MsgGS2CLGuildTechDonateReply";
        return new GuildTechDonateReplyResult(
            CheckedUInt32(GetVarint(fields, LayoutField(message, "TechId", 1))),
            unchecked((long)GetVarint(fields, LayoutField(message, "Rate", 2))),
            GetBytes(fields, LayoutField(message, "DonateInfo", 3)) is { } donateBytes
                ? ParseGuildTechDonateInfoFields(Parse(donateBytes))
                : null,
            GetBytes(fields, LayoutField(message, "TechInfo", 4)) is { } techBytes
                ? ParseGuildTechInfoData(techBytes)
                : null,
            GetBytes(fields, LayoutField(message, "SkillInfo", 5)) is { } skillBytes
                ? ParseGuildTechSkillData(skillBytes)
                : null,
            unchecked((long)GetVarint(fields, LayoutField(message, "DailyValue", 6))),
            CheckedUInt32(GetVarint(fields, LayoutField(message, "RealUseNorDonateCnt", 7))),
            CheckedInt32(GetVarint(fields, LayoutField(message, "ErrorCode", 99))));
    }

    /// <summary>Decode a technology change broadcast: tech id (1), its new progress (2/3), researched/active-skill state (4-7).</summary>
    public static GuildTechInfoUpdateResult ParseGuildTechInfoUpdateNotice(byte[] body)
    {
        var fields = Parse(body);
        const string message = "MsgGS2CLGuildTechInfoUpdateNotice";
        return new GuildTechInfoUpdateResult(
            CheckedUInt32(GetVarint(fields, LayoutField(message, "TechId", 1))),
            GetBytes(fields, LayoutField(message, "TechInfo", 2)) is { } techBytes
                ? ParseGuildTechInfoData(techBytes)
                : null,
            GetBytes(fields, LayoutField(message, "SkillInfo", 3)) is { } skillBytes
                ? ParseGuildTechSkillData(skillBytes)
                : null,
            CheckedUInt32(GetVarint(fields, LayoutField(message, "CurResearchTechId", 4))),
            unchecked((long)GetVarint(fields, LayoutField(message, "CompleteTime", 5))),
            CheckedUInt32(GetVarint(fields, LayoutField(message, "CurActiveSkill", 6))),
            unchecked((long)GetVarint(fields, LayoutField(message, "SkillEndTime", 7))));
    }

    private static ActivityTaskEntry? ParseTaskData(byte[] data)
    {
        try
        {
            var fields = Parse(data);
            var taskId = CheckedUInt32(GetVarint(fields, LayoutField("TaskData", "TaskId", 1)));
            if (taskId == 0)
                return null;
            return new ActivityTaskEntry(
                taskId,
                CheckedUInt32(GetVarint(fields, LayoutField("TaskData", "Status", 2))),
                GetVarint(fields, LayoutField("TaskData", "Value", 3)));
        }
        catch (ProtocolError)
        {
            return null;
        }
    }

    private static void CollectActivityTasks(
        byte[]? baseInfoBytes,
        List<(uint ActivityId, uint SubId, ActivityTaskEntry Task)> destination)
    {
        if (baseInfoBytes is null)
            return;
        var fields = Parse(baseInfoBytes);
        var activityId = CheckedUInt32(GetVarint(fields, LayoutField("PlayerActivityBaseInfo", "ActivityId", 1)));
        var subId = CheckedUInt32(GetVarint(fields, LayoutField("PlayerActivityBaseInfo", "SubId", 2)));
        if (activityId == 0)
            return;
        foreach (var field in fields)
        {
            if (field.Number != LayoutField("PlayerActivityBaseInfo", "Tasks", 3) || !field.IsBytes)
                continue;
            if (ParseTaskData(field.Data) is { } task)
                destination.Add((activityId, subId, task));
        }
    }

    /// <summary>
    /// Decode the full activity listing push: field 1 repeats the per-activity
    /// infos, each carrying its master task list (field 1) and sub-activity
    /// task lists (field 2 repeated).
    /// </summary>
    public static IReadOnlyList<(uint ActivityId, uint SubId, ActivityTaskEntry Task)>
        ParsePlayerAllActivityNotice(byte[] body)
    {
        var result = new List<(uint, uint, ActivityTaskEntry)>();
        foreach (var infoField in Parse(body))
        {
            if (infoField.Number != LayoutField("MsgGS2CLPlayerAllActivityNotice", "Infos", 1) || !infoField.IsBytes)
                continue;
            var info = Parse(infoField.Data);
            CollectActivityTasks(GetBytes(info, LayoutField("PlayerActivityInfo", "Master", 1)), result);
            foreach (var subField in info)
            {
                if (subField.Number == LayoutField("PlayerActivityInfo", "Sub", 2) && subField.IsBytes)
                    CollectActivityTasks(subField.Data, result);
            }
        }
        return result;
    }

    /// <summary>Decode a single-task activity update: field 1 the task, 2 the activity id, 3 the sub id.</summary>
    public static (uint ActivityId, uint SubId, ActivityTaskEntry? Task) ParsePlayerActivityTaskUpdateNotice(byte[] body)
    {
        var fields = Parse(body);
        ActivityTaskEntry? task = null;
        if (GetBytes(fields, LayoutField("MsgGS2CLPlayerActivityTaskUpdateNotice", "MainTask", 1)) is { } taskBytes)
            task = ParseTaskData(taskBytes);
        return (CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLPlayerActivityTaskUpdateNotice", "ActivityId", 2))),
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLPlayerActivityTaskUpdateNotice", "SubId", 3))),
            task);
    }

    /// <summary>Decode the batch activity claim reply: field 10 repeats the paid task ids, 99 the error code.</summary>
    public static ActivityAllTaskRewardResult ParseActivityAllTaskRewardReply(byte[] body)
    {
        var fields = Parse(body);
        return new ActivityAllTaskRewardResult(
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLActivityAllTaskRewardReply", "ActivityId", 1))),
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLActivityAllTaskRewardReply", "SubId", 2))),
            CountVarints(fields, LayoutField("MsgGS2CLActivityAllTaskRewardReply", "TaskId", 10)),
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLActivityAllTaskRewardReply", "ErrorCode", 99))));
    }

    private static (uint ActivityId, IReadOnlyList<ActivityTaskEntry> Tasks)? ParseMallTaskData(byte[] data)
    {
        try
        {
            var fields = Parse(data);
            var activityId = CheckedUInt32(GetVarint(fields, LayoutField("MallActivityTaskData", "ActivityId", 1)));
            if (activityId == 0)
                return null;
            var tasks = new List<ActivityTaskEntry>();
            foreach (var field in fields)
            {
                if (field.Number != LayoutField("MallActivityTaskData", "TaskData", 10) || !field.IsBytes)
                    continue;
                if (ParseTaskData(field.Data) is { } task)
                    tasks.Add(task);
            }
            return (activityId, tasks);
        }
        catch (ProtocolError)
        {
            return null;
        }
    }

    /// <summary>Decode the full NewMall task listing: field 1 repeats the per-activity task data.</summary>
    public static IReadOnlyList<(uint ActivityId, IReadOnlyList<ActivityTaskEntry> Tasks)>
        ParseNewMallAllActivityTaskDataNotify(byte[] body)
    {
        var result = new List<(uint, IReadOnlyList<ActivityTaskEntry>)>();
        foreach (var field in Parse(body))
        {
            if (field.Number != LayoutField("MsgGS2CLNewMallAllActivityTaskDataNotify", "Data", 1) || !field.IsBytes)
                continue;
            if (ParseMallTaskData(field.Data) is { } parsed)
                result.Add(parsed);
        }
        return result;
    }

    /// <summary>Decode a single-activity NewMall task update (field 1 = the activity's task data).</summary>
    public static (uint ActivityId, IReadOnlyList<ActivityTaskEntry> Tasks)? ParseNewMallActivityTaskDataNotify(byte[] body)
    {
        if (GetBytes(Parse(body), LayoutField("MsgGS2CLNewMallActivityTaskDataNotify", "Data", 1)) is not { } data)
            return null;
        return ParseMallTaskData(data);
    }

    /// <summary>Decode a NewMall fetch-all reply: field 1 the activity id, 99 the error code.</summary>
    public static NewMallFetchAllResult ParseNewMallFetchAllTaskRewardReply(byte[] body)
    {
        var fields = Parse(body);
        return new NewMallFetchAllResult(
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLNewMallFetchAllTaskRewardReply", "ActivityId", 1))),
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLNewMallFetchAllTaskRewardReply", "ErrorCode", 99))));
    }

    /// <summary>Decode a single NewMall task-reward reply (same shape: activity id at 1, error at 99).</summary>
    public static NewMallFetchAllResult ParseNewMallFetchTaskRewardReply(byte[] body) =>
        ParseNewMallFetchAllTaskRewardReply(body);

    // --------------------- two-stage login (IL2CPP MsgType) ------------------

    public static byte[] LsLogin(ulong account, string webSession, string udid,
        ulong campId = 0, ulong areaId = 0, string gameId = DefaultGameId,
        ulong language = 1, string mac = "", ulong beManagedId = 0, bool aiRobot = false)
    {
        const string message = "MsgCL2LSLoginRequest";
        var body = Array.Empty<byte>();
        if (account != 0)
            body = Concat(body, FVarint(LayoutField(message, "Account", 3), account));
        if (!string.IsNullOrEmpty(webSession))
            body = Concat(body, FBytes(LayoutField(message, "WebSession", 4), webSession));
        if (!string.IsNullOrEmpty(mac))
            body = Concat(body, FBytes(LayoutField(message, "StrMacAddress", 5), mac));
        if (language != 0)
            body = Concat(body, FVarint(LayoutField(message, "Language", 6), language));
        if (areaId != 0)
            body = Concat(body, FVarint(LayoutField(message, "AreaId", 7), areaId));
        if (!string.IsNullOrEmpty(gameId))
            body = Concat(body, FBytes(LayoutField(message, "GameId", 8), gameId));
        if (campId != 0)
            body = Concat(body, FVarint(LayoutField(message, "CampId", 9), campId));
        if (!string.IsNullOrEmpty(udid))
            body = Concat(body, FBytes(LayoutField(message, "Udid", 10), udid));
        if (beManagedId != 0)
            body = Concat(body, FVarint(LayoutField(message, "BeManagedId", 11), beManagedId));
        if (aiRobot)
            body = Concat(body, FVarint(LayoutField(message, "AiRobot", 12), 1));
        return Pack(LsLoginReq, body);
    }

    public static LsLoginFields LsLoginFieldsOf(List<PbField> fields)
    {
        const string m = "MsgCL2LSLoginRequest";
        return new LsLoginFields
        {
            Account = Get(fields, LayoutField(m, "Account", 3)) is { IsVarint: true } account ? account.Varint : null,
            WebSession = GetBytes(fields, LayoutField(m, "WebSession", 4)),
            Mac = GetBytes(fields, LayoutField(m, "StrMacAddress", 5)),
            Language = Get(fields, LayoutField(m, "Language", 6)) is { IsVarint: true } language ? language.Varint : null,
            AreaId = Get(fields, LayoutField(m, "AreaId", 7)) is { IsVarint: true } area ? area.Varint : null,
            GameId = GetBytes(fields, LayoutField(m, "GameId", 8)),
            CampId = Get(fields, LayoutField(m, "CampId", 9)) is { IsVarint: true } camp ? camp.Varint : null,
            Udid = GetBytes(fields, LayoutField(m, "Udid", 10)),
            BeManagedId = Get(fields, LayoutField(m, "BeManagedId", 11)) is { IsVarint: true } managed ? managed.Varint : null,
            AiRobot = Get(fields, LayoutField(m, "AiRobot", 12)) is { IsVarint: true } robot ? robot.Varint : null
        };
    }

    /// <summary>A real 0x279D carries Account(3), a long WebSession(4) and a Udid(10).</summary>
    public static bool LooksLikeLsRequest(List<PbField> fields)
    {
        const string m = "MsgCL2LSLoginRequest";
        var account = Get(fields, LayoutField(m, "Account", 3));
        if (account is not { IsVarint: true } || account.Varint == 0)
            return false;
        var webSession = GetBytes(fields, LayoutField(m, "WebSession", 4));
        return webSession is not null && webSession.Length >= 32;
    }

    /// <summary>Decode MsgLS2CLLoginReply (opcode 0x279E) into its named fields.</summary>
    public static LsLoginReply ParseLsLoginReply(byte[] body)
    {
        const string m = "MsgLS2CLLoginReply";
        var fields = Parse(body);
        var netRaw = GetBytes(fields, LayoutField(m, "NetAddress", 2));
        var net = new List<PbField>();
        if (netRaw is not null)
        {
            try
            {
                net = Parse(netRaw);
            }
            catch (ProtocolError)
            {
                net = new List<PbField>();
            }
        }

        var playerId = Get(fields, LayoutField(m, "PlayerId", 1));
        var kingdomId = Get(fields, LayoutField(m, "KingdomId", 5));
        // ErrorCode is field 99 in MsgLS2CLLoginReply (verified in the game
        // client's Protomsg layout); reading any other field silently
        // reported every login as accepted.
        var errorCode = Get(fields, LayoutField(m, "ErrorCode", 99));
        var netPort = Get(net, LayoutField("NetAddress", "Port", 1));
        return new LsLoginReply
        {
            PlayerId = playerId is { IsVarint: true } value ? value.Varint : null,
            NetIp = DecodeTextStrict(GetBytes(net, LayoutField("NetAddress", "Ip", 2)), 64),
            NetPort = netPort is { IsVarint: true } port && port.Varint > 0 && ushort.MaxValue >= port.Varint
                ? (int)port.Varint
                : null,
            LoginSession = DecodeTextStrict(GetBytes(fields, LayoutField(m, "LoginSession", 3)), 128),
            ServerVersion = DecodeText(GetBytes(fields, LayoutField(m, "ServerVersion", 4)), 128),
            KingdomId = kingdomId is { IsVarint: true } kingdom ? kingdom.Varint : null,
            Country = DecodeText(GetBytes(fields, LayoutField(m, "Country", 7)), 64),
            ErrorCode = errorCode is { IsVarint: true } error ? error.Varint : null
        };
    }

    /// <summary>
    /// Decode MsgGS2CLLoginReply: ServerVersion(3) and ErrorCode(99). A
    /// non-zero ErrorCode means the GameServer refused the login.
    /// </summary>
    public static GsLoginReply ParseGsLoginReply(byte[] body)
    {
        const string m = "MsgGS2CLLoginReply";
        var fields = Parse(body);
        return new GsLoginReply(
            DecodeText(GetBytes(fields, LayoutField(m, "ServerVersion", 3))) ?? string.Empty,
            GetVarint(fields, LayoutField(m, "ErrorCode", 99)));
    }

    /// <summary>A real 0x279E carries PlayerId(1) and a short LoginSession string(3).</summary>
    public static bool LooksLikeLsReply(List<PbField> fields)
    {
        const string m = "MsgLS2CLLoginReply";
        var player = Get(fields, LayoutField(m, "PlayerId", 1));
        if (player is not { IsVarint: true })
            return false;
        var session = GetBytes(fields, LayoutField(m, "LoginSession", 3));
        return session is not null && session.Length is >= 4 and <= 128;
    }

    /// <summary>A real 0x279F carries PlayerId(1), Account(2) and LoginSession(3).</summary>
    public static bool LooksLikeGsLogin(List<PbField> fields)
    {
        const string m = "MsgCL2GSLoginRequest";
        var player = Get(fields, LayoutField(m, "PlayerId", 1));
        if (player is not { IsVarint: true } || player.Varint == 0)
            return false;
        var session = GetBytes(fields, LayoutField(m, "LoginSession", 3));
        return session is not null && session.Length is >= 4 and <= 128;
    }

    /// <summary>
    /// Decode a field to text, but only if it really is bytes of sane length.
    /// Frames found by scanning arbitrary captured traffic can be false positives,
    /// so every field is type-checked instead of assumed.
    /// </summary>
    public static string? DecodeText(byte[]? value, int limit = 0)
    {
        if (value is null)
            return null;
        if (limit != 0 && value.Length > limit)
            return null;
        var text = Encoding.UTF8.GetString(value);
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Like <see cref="DecodeText"/> but rejects invalid UTF-8 instead of
    /// silently inserting replacement characters. For credential/IP fields a
    /// corrupted value must fail loudly (null) rather than being re-encoded
    /// into a different string downstream.
    /// </summary>
    public static string? DecodeTextStrict(byte[]? value, int limit = 0)
    {
        if (value is null)
            return null;
        if (limit != 0 && value.Length > limit)
            return null;
        try
        {
            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            var text = strict.GetString(value);
            return text.Length == 0 ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    // --------------------------- startup burst ------------------------------

    /// <summary>
    /// The startup request burst the real client sends after the world arrives.
    /// These are ~45 ordinary client requests (guild/mail/pet/arena info lists)
    /// that the real client fires while its UI built itself - not a required
    /// handshake.
    /// </summary>
    public static byte[] StartupBurst(ulong? armyId = null, ulong? guildId = null,
        ulong? playerId = null, string? publicIp = null, string? sessionUuid = null)
    {
        var output = new List<byte[]>();
        void Add(ushort op, byte[]? body = null) => output.Add(Pack(op, body));

        if (armyId is > 0)
            Add(HsArmy, FVarint(LayoutField("MsgCL2GSGuildBuildingListRequest", "RegionId", 1), armyId.Value));
        Add(0x3810);
        Add(0x35F2);
        Add(0x3559, Concat(
            FVarint(LayoutField("MsgCL2GSMergeFruitRequest", "ActivityId", 1), 130413),
            FVarint(LayoutField("MsgCL2GSMergeFruitRequest", "Op", 2), 12)));
        Add(0x3753);
        if (guildId is > 0)
            Add(0x34BA, FVarint(LayoutField("MsgCL2GSRichManGuildLockPlayerDataRequest", "GuildId", 2), guildId.Value));
        Add(0x3570);
        Add(0x3595);
        Add(0x2949);
        Add(0x3D26);
        Add(0x382E, FBytes(LayoutField("MsgCL2GSHeroIllustratedListRequest", "HandbookId", 1), new byte[] { 0 }));
        Add(0x39F9);
        if (guildId is > 0)
            Add(0x2752, FVarint(LayoutField("MsgCL2GSGuildQueryRequest", "GuildId", 1), guildId.Value));
        Add(0x274A);
        Add(0x2991);
        Add(0x2C7F);
        Add(0x2C7B);
        Add(0x2E90);
        Add(0x32D2);
        Add(0x3D8E);
        Add(0x3AF8, FVarint(LayoutField("MsgCL2GSVirtualContactGetMomentsRequest", "FetchCount", 2), 4));
        if (!string.IsNullOrEmpty(sessionUuid))
            Add(0x2CB8, FBytes(LayoutField("MsgCL2GSActivityConfigRequest", "Md5", 1), sessionUuid));
        Add(0x31D0);
        Add(0x31DF);
        Add(0x2F66);
        Add(0x3D0A);
        Add(0x2B0D);
        Add(0x32F9);
        Add(0x3337);
        Add(0x2CCF);
        Add(0x2C1F);
        Add(0x359F);
        Add(0x28EF);
        Add(0x311E, FVarint(LayoutField("MsgCL2GSMiscNewMarchingQueueDataRequest", "Type", 1), 14));
        Add(0x2CE3);
        Add(0x33FC);
        Add(0x379D);
        Add(0x32F4, Concat(
            FVarint(LayoutField("MsgCL2GSFreeArenaLiteTopRankRequest", "TargetGrade", 1), 1001),
            FVarint(LayoutField("MsgCL2GSFreeArenaLiteTopRankRequest", "TargetZone", 2), 124)));
        if (!string.IsNullOrEmpty(publicIp))
            Add(0x3A42, FBytes(LayoutField("MsgCL2GSPlayerQueryNationByIpRequest", "Ip", 1), publicIp));
        Add(0x311E, FVarint(LayoutField("MsgCL2GSMiscNewMarchingQueueDataRequest", "Type", 1), 10));
        Add(0x2AE9);
        if (playerId is > 0)
        {
            Add(0x280B, FVarint(LayoutField("MsgCL2GSKillRequest", "PlayerId", 1), playerId.Value));
            Add(0x280F, FVarint(LayoutField("MsgCL2GSBattleStatisticsRequest", "PlayerId", 1), playerId.Value));
        }

        Add(0x36B5);
        Add(0x36F4, Concat(
            FVarint(LayoutField("MsgCL2GSSocialLikeVisitLogRequest", "RequestId", 1), 1985),
            FVarint(LayoutField("MsgCL2GSSocialLikeVisitLogRequest", "Count", 3), 3)));
        Add(0x2D9D);
        Add(0x2CDE);
        Add(0x3224, FVarint(LayoutField("MsgCL2GSTeamBargainActivityDataRequest", "ActivityId", 1), 100355));
        Add(0x3224, FVarint(LayoutField("MsgCL2GSTeamBargainActivityDataRequest", "ActivityId", 1), 100355));
        return Concat(output.ToArray());
    }

    // ------------------------------- movement --------------------------------

    private static byte[] Coord(long x, long y) => FMsg(
        LayoutField("MarchCommand", "Position", 2),
        FVarint(LayoutField("vector2d", "X", 1), (ulong)x),
        FVarint(LayoutField("vector2d", "Y", 2), (ulong)y));

    public static byte[] MoveSimple(long x, long y, ulong armyId, ulong marchType = 4) =>
        Pack(Move, Concat(
            FVarint(LayoutField("MsgCL2GSMarchCommandRequest", "MarchIndex", 1), marchType),
            FMsg(LayoutField("MsgCL2GSMarchCommandRequest", "Command", 2),
                Coord(x, y),
                FVarint(LayoutField("MarchCommand", "TargetType", 3), 1),
                FVarint(LayoutField("MarchCommand", "IsQuarter", 5), 1)),
            FVarint(LayoutField("MsgCL2GSMarchCommandRequest", "RegionId", 3), armyId)));

    public static byte[] MoveToTarget(long x, long y, ulong targetId, ulong armyId, ulong marchType = 4) =>
        Pack(Move, Concat(
            FVarint(LayoutField("MsgCL2GSMarchCommandRequest", "MarchIndex", 1), marchType),
            FMsg(LayoutField("MsgCL2GSMarchCommandRequest", "Command", 2),
                Coord(x, y),
                FVarint(LayoutField("MarchCommand", "TargetType", 3), 2),
                FVarint(LayoutField("MarchCommand", "TargetId", 4), targetId),
                FVarint(LayoutField("MarchCommand", "IsQuarter", 5), 1)),
            FVarint(LayoutField("MsgCL2GSMarchCommandRequest", "RegionId", 3), armyId)));

    /// <summary>
    /// <c>MarchCommandTarget.KMarchCommandTargetCollect</c>: the command that
    /// sends a march to a resource node. The game builds it with
    /// <c>CreateBaseCommandRequestData(type, Collect, nodeEntityId)</c>.
    /// </summary>
    public static ulong MarchTargetCollect =>
        LayoutEnumUInt("Protomsg.MarchCommandTarget", "KMarchCommandTargetCollect", 5);

    /// <summary>
    /// Build the game's create-march request used by successful gathering
    /// captures. Unlike <see cref="MoveToCollect"/>, it carries the selected
    /// hero and troop formation and does not contain a march-index field.
    /// </summary>
    public static byte[] BuildCreateMarchRequest(long x, long y, ulong nodeId, ulong regionId,
        ulong hero1, ulong hero1Level, bool hero1Awakened, ulong hero2, ulong hero2Level,
        bool hero2Awakened, IReadOnlyList<(uint TroopId, ulong Count)> troops, uint specialVehicleId = 0,
        ulong hero1SkinId = 0, ulong hero1Power = 0, ulong hero2SkinId = 0, ulong hero2Power = 0)
    {
        if (nodeId == 0)
            throw new ArgumentException("Target entity id must not be zero.", nameof(nodeId));
        if (regionId == 0)
            throw new ArgumentException("Region id must not be zero.", nameof(regionId));
        if (hero1 == 0)
            throw new ArgumentException("A main hero is required.", nameof(hero1));
        if (hero1Level == 0)
            throw new ArgumentOutOfRangeException(nameof(hero1Level), "The main hero level must be known.");
        if (hero2 == 0 && (hero2Level != 0 || hero2Awakened))
            throw new ArgumentException("Second-hero data requires a second hero.", nameof(hero2));
        if (hero2 != 0 && hero2Level == 0)
            throw new ArgumentOutOfRangeException(nameof(hero2Level), "The second hero level must be known.");
        if (troops is null || troops.Count == 0)
            throw new ArgumentException("At least one troop stack is required.", nameof(troops));

        // ArmyData layout (game client 1.63, ProtocolLayoutRegistry): the
        // awakened markers are fields 5 (Hero1IsAwaken) and 7 (Hero2IsAwaken).
        // The previous capture-copied mapping wrote them to fields 3 and 5,
        // i.e. hero1's marker landed on InitTroops and hero2's on hero1's own
        // awaken flag. Skin ids (23/24) and init battle powers (25/26) ride
        // the same army the official client sends; zero values are omitted
        // (proto3 defaults), so single-hero marches stay byte-identical apart
        // from the corrected awaken fields.
        var army = new List<byte>();
        army.AddRange(FVarint(LayoutField("ArmyData", "Hero1", 1), hero1));
        if (hero2 != 0)
            army.AddRange(FVarint(LayoutField("ArmyData", "Hero2", 2), hero2));
        army.AddRange(FVarint(LayoutField("ArmyData", "Hero1Level", 4), hero1Level));
        if (hero1Awakened)
            army.AddRange(FVarint(LayoutField("ArmyData", "Hero1IsAwaken", 5), 1));
        if (hero2 != 0)
            army.AddRange(FVarint(LayoutField("ArmyData", "Hero2Level", 6), hero2Level));
        if (hero2Awakened)
            army.AddRange(FVarint(LayoutField("ArmyData", "Hero2IsAwaken", 7), 1));

        foreach (var (troopId, count) in troops)
        {
            if (troopId == 0 || count == 0 || count > uint.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(troops),
                    "Each troop stack must have a valid id and a positive 32-bit count.");
            army.AddRange(FMsg(LayoutField("ArmyData", "CurrentTroops", 8),
                FVarint(LayoutField("TroopData", "TroopId", 1), troopId),
                FVarint(LayoutField("TroopData", "TroopUints", 2), count)));
        }

        if (hero1SkinId != 0)
            army.AddRange(FVarint(LayoutField("ArmyData", "Hero1SkinId", 23), hero1SkinId));
        if (hero2 != 0 && hero2SkinId != 0)
            army.AddRange(FVarint(LayoutField("ArmyData", "Hero2SkinId", 24), hero2SkinId));
        if (hero1Power != 0)
            army.AddRange(FVarint(LayoutField("ArmyData", "Hero1InitBattlePower", 25), hero1Power));
        if (hero2 != 0 && hero2Power != 0)
            army.AddRange(FVarint(LayoutField("ArmyData", "Hero2InitBattlePower", 26), hero2Power));

        var command = Concat(
            FMsg(LayoutField("MarchCommand", "Position", 2),
                FVarint(LayoutField("vector2d", "X", 1), (ulong)x),
                FVarint(LayoutField("vector2d", "Y", 2), (ulong)y)),
            FVarint(LayoutField("MarchCommand", "TargetType", 3), MarchTargetCollect),
            FVarint(LayoutField("MarchCommand", "TargetId", 4), nodeId),
            FVarint(LayoutField("MarchCommand", "IsQuarter", 5), 1));
        var parts = new List<byte[]>
        {
            FMsg(LayoutField("MsgCL2GSCreateMarchRequest", "Command", 1), command),
            FMsg(LayoutField("MsgCL2GSCreateMarchRequest", "Army", 2), Concat(army.ToArray())),
            FVarint(LayoutField("MsgCL2GSCreateMarchRequest", "RegionId", 3), regionId)
        };
        // Field 6 is the special (Carport/Custom Hub) vehicle id — a scalar
        // outside the army, reusable in every march. It must only be sent
        // when the account actually owns that vehicle: the old captures this
        // builder was copied from all carried vehicle 30000 (Beetle), and
        // hardcoding it made the server reject every march of an account
        // without the Beetle with error 16605 (vehicle equip error).
        if (specialVehicleId != 0)
            parts.Add(FVarint(LayoutField("MsgCL2GSCreateMarchRequest", "VehicleId", 6), specialVehicleId));
        return Pack(CreateMarchRequest, Concat(parts.ToArray()));
    }

    /// <summary>
    /// Send a gather march to a resource node. <paramref name="marchIndex"/> is
    /// the saved formation slot the game numbers from 1.
    /// </summary>
    public static byte[] MoveToCollect(long x, long y, ulong nodeId, ulong armyId, ulong marchIndex = 4) =>
        Pack(Move, Concat(
            FVarint(LayoutField("MsgCL2GSMarchCommandRequest", "MarchIndex", 1), marchIndex),
            FMsg(LayoutField("MsgCL2GSMarchCommandRequest", "Command", 2),
                Coord(x, y),
                FVarint(LayoutField("MarchCommand", "TargetType", 3), MarchTargetCollect),
                FVarint(LayoutField("MarchCommand", "TargetId", 4), nodeId),
                FVarint(LayoutField("MarchCommand", "IsQuarter", 5), 1)),
            FVarint(LayoutField("MsgCL2GSMarchCommandRequest", "RegionId", 3), armyId)));

    public static byte[] ReturnToShelter(ulong armyId, ulong marchType = 4) =>
        Pack(Move, Concat(
            FVarint(LayoutField("MsgCL2GSMarchCommandRequest", "MarchIndex", 1), marchType),
            FMsg(LayoutField("MsgCL2GSMarchCommandRequest", "Command", 2),
                FVarint(LayoutField("MarchCommand", "TargetType", 3), 3),
                FVarint(LayoutField("MarchCommand", "IsQuarter", 5), 1)),
            FVarint(LayoutField("MsgCL2GSMarchCommandRequest", "RegionId", 3), armyId)));

    // ----------------------------- Trading Post ------------------------------

    /// <summary>
    /// Ask what the sender and the target already moved today and which Trading
    /// Post level each of them has. A region of 0 means "the region this
    /// session is in", which is exactly what the real client relies on.
    /// </summary>
    public static byte[] BuildCarriageCapacityRequest(ulong targetPlayerId, ulong regionId = 0)
    {
        if (targetPlayerId == 0)
            throw new ArgumentException("Target player id must not be zero.", nameof(targetPlayerId));
        var body = FVarint(LayoutField("MsgCL2GSGetCarriageCapacityRequest", "TargetPlayerId", 1), targetPlayerId);
        if (regionId != 0)
            body = Concat(body, FVarint(LayoutField("MsgCL2GSGetCarriageCapacityRequest", "RegionId", 3), regionId));
        return Pack(CarriageCapacityRequest, body);
    }

    /// <summary>Ask the server for the account's city, including its buildings.</summary>
    public static byte[] BuildCityInfoRequest() => Pack(CityInfoRequest);

    /// <summary>
    /// Start upgrading one existing city building. The game's own
    /// MsgCL2GSCityUpgradeBuidlingRequest sender sets only field 1: the
    /// building instance id from BuildingInfo.Id (not its shared config type).
    /// Queue selection is validated locally; the official request leaves
    /// QueueIndex and Fast at their protobuf defaults.
    /// </summary>
    public static byte[] BuildCityUpgradeRequest(ulong buildingInstanceId)
    {
        if (buildingInstanceId == 0 || buildingInstanceId > uint.MaxValue)
            throw new ArgumentOutOfRangeException(
                nameof(buildingInstanceId), "Building instance id must be a non-zero uint.");
        const string message = "MsgCL2GSCityUpgradeBuidlingRequest";
        var body = FVarint(LayoutField(message, "BuildingId", 1), buildingInstanceId);
        return Pack(CityUpgradeRequest, body);
    }

    /// <summary>
    /// Place a brand-new building on a free city tile.
    /// MsgCL2GSCityCreateBuildingRequest: 1 = construction (building) type id,
    /// 2 = the tile coordinate (CityCoord message: X=1, Y=2, signed), 3 = the
    /// zero-based slot index from BuildQueueInfo.Works.
    /// </summary>
    public static byte[] BuildCityCreateBuildingRequest(uint buildingType, int x, int y, uint queueIndex)
    {
        if (buildingType == 0)
            throw new ArgumentException("Building type must not be zero.", nameof(buildingType));
        const string message = "MsgCL2GSCityCreateBuildingRequest";
        var coord = Concat(
            FVarint(LayoutField("CityCoord", "X", 1), unchecked((ulong)(long)x)),
            FVarint(LayoutField("CityCoord", "Y", 2), unchecked((ulong)(long)y)));
        var body = Concat(
            FVarint(LayoutField(message, "ConstructionType", 1), buildingType),
            FBytes(LayoutField(message, "Coord", 2), coord),
            FVarint(LayoutField(message, "QueueIndex", 3), queueIndex));
        return Pack(CityCreateBuildingRequest, body);
    }

    /// <summary>Start researching one technology level in the Research Lab (TechId = 1).</summary>
    public static byte[] BuildResearchRequest(uint techId)
    {
        if (techId == 0)
            throw new ArgumentException("Technology id must not be zero.", nameof(techId));
        return Pack(ResearchRequest,
            FVarint(LayoutField("MsgCL2GSResearchRequest", "TechId", 1), techId));
    }

    /// <summary>Collect one finished research in the Research Lab (empty body).</summary>
    public static byte[] BuildDealResearchRequest() => Pack(DealResearchRequest);

    /// <summary>Ask which kingdom buff currently boosts the whole kingdom (empty body).</summary>
    public static byte[] BuildKingdomBuffMainInfoRequest() => Pack(KingdomBuffMainInfoRequest);

    /// <summary>
    /// Ask for a Refinery state. The real client sends it with both ids zero
    /// for the own Refinery (session identity), or with a target player's id
    /// and kingdom to inspect (or raid) theirs; zero fields are omitted.
    /// </summary>
    public static byte[] BuildRefineryQueryRequest(ulong targetPlayerId = 0, uint targetKingdomId = 0)
    {
        var body = Array.Empty<byte>();
        if (targetPlayerId != 0)
            body = Concat(body, FVarint(LayoutField("MsgCL2GSTroopEquipFarmQueryRequest", "TargetPlayerId", 1), targetPlayerId));
        if (targetKingdomId != 0)
            body = Concat(body, FVarint(LayoutField("MsgCL2GSTroopEquipFarmQueryRequest", "TargetKingdomId", 2), targetKingdomId));
        return Pack(RefineryQueryRequest, body);
    }

    /// <summary>
    /// Start refining on the given vats: one <c>TroopEquipFarmLandPlant</c>
    /// {LandId, SeedId} per vat. This is the "Refine All" request: the real
    /// client lists every empty vat with the chosen seed id in a single call.
    /// </summary>
    public static byte[] BuildRefineryPlantRequest(IReadOnlyList<RefineryLandPlant> lands, bool isAuto = false)
    {
        if (lands is null || lands.Count == 0)
            throw new ArgumentException("At least one land is required to start refining.", nameof(lands));
        var parts = new List<byte[]>();
        var landsField = LayoutField("MsgCL2GSTroopEquipFarmPlantRequest", "Lands", 1);
        var landIdField = LayoutField("TroopEquipFarmLandPlant", "LandId", 1);
        var seedIdField = LayoutField("TroopEquipFarmLandPlant", "SeedId", 2);
        foreach (var land in lands)
        {
            if (land.LandId == 0)
                throw new ArgumentException("A refine land id must not be zero.", nameof(lands));
            if (land.SeedId == 0)
                throw new ArgumentException("A refine seed id must not be zero.", nameof(lands));
            parts.Add(FMsg(landsField, FVarint(landIdField, land.LandId), FVarint(seedIdField, land.SeedId)));
        }

        if (isAuto)
            parts.Add(FVarint(LayoutField("MsgCL2GSTroopEquipFarmPlantRequest", "IsAuto", 2), 1));
        return Pack(RefineryPlantRequest, Concat(parts.ToArray()));
    }

    /// <summary>
    /// Harvest every finished vat. With <paramref name="toBag"/> the alloys
    /// land straight in the bag; without it they wait as pending Refinery
    /// awards until <see cref="BuildRefineryGetBagResRequest"/> collects them.
    /// </summary>
    public static byte[] BuildRefineryHarvestRequest(bool autoHarvest = false, bool toBag = false)
    {
        var body = Array.Empty<byte>();
        if (autoHarvest)
            body = Concat(body, FVarint(LayoutField("MsgCL2GSTroopEquipFarmHarvestRequest", "AutoHarvest", 1), 1));
        if (toBag)
            body = Concat(body, FVarint(LayoutField("MsgCL2GSTroopEquipFarmHarvestRequest", "ToBag", 2), 1));
        return Pack(RefineryHarvestRequest, body);
    }

    /// <summary>Move the pending Refinery awards into the bag (empty body).</summary>
    public static byte[] BuildRefineryGetBagResRequest() => Pack(RefineryGetBagResRequest);

    /// <summary>Raise the Refinery level when enough refinement experience is banked (empty body).</summary>
    public static byte[] BuildRefineryUplevRequest() => Pack(RefineryUplevRequest);

    /// <summary>
    /// Dispatch a transport truck (MarchCommandTarget 11) that carries one
    /// resource stack to the castle entity standing on (x, y).
    /// </summary>
    public static byte[] BuildCreateCarriageRequest(long x, long y, ulong targetEntityId,
        uint subType, ulong value, ulong regionId = 0)
    {
        if (targetEntityId == 0)
            throw new ArgumentException("Target entity id must not be zero.", nameof(targetEntityId));
        if (value == 0)
            throw new ArgumentOutOfRangeException(nameof(value), "A transport must carry at least one resource.");
        if (regionId != 0)
            throw new NotSupportedException("Captured carriage-create requests carry no region field; refusing to silently drop the region.");
        var command = Concat(
            FMsg(LayoutField("MarchCommand", "Position", 2),
                FVarint(LayoutField("vector2d", "X", 1), (ulong)x),
                FVarint(LayoutField("vector2d", "Y", 2), (ulong)y)),
            FVarint(LayoutField("MarchCommand", "TargetType", 3), CarriageSendTargetType),
            FVarint(LayoutField("MarchCommand", "TargetId", 4), targetEntityId));
        var resource = FMsg(LayoutField("ResourceSet", "Res", 1),
            FVarint(LayoutField("Resource", "ResType", 1), BasicResourceType),
            FVarint(LayoutField("Resource", "SubType", 2), subType),
            FVarint(LayoutField("Resource", "Value", 3), value));
        return Pack(CarriageCreateRequest, Concat(
            FMsg(LayoutField("MsgCL2GSCreateCarriageRequest", "Command", 1), command),
            FMsg(LayoutField("MsgCL2GSCreateCarriageRequest", "Resources", 2), resource)));
    }

    /// <summary>Decode <c>MsgGS2CLGetCarriageCapacityReply</c>.</summary>
    public static CarriageCapacityReply ParseCarriageCapacityReply(byte[] body)
    {
        var fields = Parse(body);
        var entries = new List<CarriageCapacityEntry>();
        if (GetBytes(fields, LayoutField("MsgGS2CLGetCarriageCapacityReply", "Info", 1)) is { } info)
        {
            foreach (var field in Parse(info))
            {
                if (field.Number != LayoutField("CarriageCapacityInfo", "Datas", 1) || !field.IsBytes)
                    continue;
                try
                {
                    var entry = Parse(field.Data);
                    entries.Add(new CarriageCapacityEntry
                    {
                        PlayerId = GetVarint(entry, LayoutField("CarriageCapacityData", "PlayerId", 4)),
                        SentToday = GetVarint(entry, LayoutField("CarriageCapacityData", "CarriageSendCount", 2)),
                        ReceivedToday = GetVarint(entry, LayoutField("CarriageCapacityData", "CarriageReceiveCount", 3)),
                        TradingPostLevel = CheckedUInt32(GetVarint(entry, LayoutField("CarriageCapacityData", "TradingPostLevel", 5)))
                    });
                }
                catch (ProtocolError)
                {
                    // One malformed side must not hide the other one.
                }
            }
        }

        return new CarriageCapacityReply
        {
            RegionId = GetVarint(fields, LayoutField("MsgGS2CLGetCarriageCapacityReply", "RegionId", 2)),
            ErrorCode = CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLGetCarriageCapacityReply", "ErrorCode", 99))),
            Entries = entries
        };
    }

    /// <summary>
    /// Decode <c>MsgGS2CLSyncEntitiesDataNotice</c> (0x298D) and keep the castles
    /// among the announced entities.
    /// <para>
    /// Field 2 is an entity blob: a fixed four-byte entity count, then per entity a
    /// uint32 kind, a uint64 entity id, a uint32 (unknown, always 1) and a
    /// uint32 component count, followed by {uint32 component kind, uint32 length,
    /// bytes} components. Component kind 2 holds the player profile
    /// (<c>PlayerShowInfo</c>: 1 id, 2 name, 6 guild short name), which only a
    /// castle has. Field 4 says the blob is zlib-compressed.
    /// </para>
    /// </summary>
    public static IReadOnlyList<WorldCastle> ParseSyncEntitiesNotice(byte[] body)
    {
        var fields = Parse(body);
        if (GetBytes(fields, LayoutField("MsgGS2CLSyncEntitiesDataNotice", "SyncData", 2)) is not { } blob)
            return Array.Empty<WorldCastle>();

        var compressed = GetVarint(fields, LayoutField("MsgGS2CLSyncEntitiesDataNotice", "IsCompress", 4)) != 0;
        if (compressed)
        {
            try
            {
                // Entity blobs legitimately exceed the 64 KiB package cap
                // (thousands of entities); keep a generous bomb-safe limit.
                blob = Inflate(blob, 8 * 1024 * 1024);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException)
            {
                throw new ProtocolError("The entity blob could not be decompressed: " + exception.Message);
            }
        }

        var reader = new SpanReader(blob);
        var count = reader.UInt32();
        if (count > 4096)
            throw new ProtocolError($"The entity blob claims {count} entities, which is too many.");

        var castles = new List<WorldCastle>();
        for (var i = 0u; i < count; i++)
        {
            var entityKind = reader.UInt32();   // entity kind: 101 castle, 103 resource node, ...
            var entityId = reader.UInt64();
            reader.UInt32();   // unknown, always 1
            var components = reader.UInt32();
            ulong playerId = 0;
            string name = string.Empty;
            string guild = string.Empty;
            for (var c = 0u; c < components; c++)
            {
                var kind = reader.UInt32();
                var length = reader.UInt32Length();
                var data = reader.Bytes(length);
                if (kind != 2)
                    continue;
                try
                {
                    var show = Parse(data);
                    playerId = GetVarint(show, LayoutField("PlayerShowInfo", "PlayerId", 1));
                    name = DecodeText(GetBytes(show, LayoutField("PlayerShowInfo", "PlayerName", 2)), 128) ?? string.Empty;
                    guild = DecodeText(GetBytes(show, LayoutField("PlayerShowInfo", "GuildShortName", 6)), 32) ?? string.Empty;
                }
                catch (ProtocolError)
                {
                    // A profile this build cannot read still tells us the castle exists.
                }
            }

            // Only kind-101 entities are castles. A component-2 profile on a
            // kind-103 node (or an army) means "occupied by this player", not
            // a castle of theirs — admitting it would key the roster by the
            // occupying player and hand transport the node's entity id.
            if (entityKind == CastleEntityKind && playerId != 0 && entityId != 0)
                castles.Add(new WorldCastle
                {
                    EntityId = entityId,
                    PlayerId = playerId,
                    PlayerName = name,
                    GuildShortName = guild
                });
        }

        return castles;
    }

    /// <summary>
    /// The view flag captured from the game client when it streams world
    /// entities, including resource nodes.
    /// </summary>
    public const ulong ViewFlagWorld = 511;

    /// <summary>
    /// Build <c>MsgCL2GSViewMapRequest</c> (0x2797) using the field numbers
    /// observed in the game's live request:
    /// 1 RegionId, 2 KingdomId, 4 Position, 5 ViewLod, 6 ViewFlag, 7 WeakFlag.
    /// The position is the raw world coordinate of the entity blob, not a cell.
    /// </summary>
    public static byte[] BuildViewMapRequest(ulong regionId, uint kingdomId, long x, long y,
        ulong viewLod = 1, ulong viewFlag = ViewFlagWorld, ulong weakFlag = 0) =>
        Pack(ViewMap, Concat(
            FVarint(LayoutField("MsgCL2GSViewMapRequest", "RegionId", 1), regionId),
            FVarint(LayoutField("MsgCL2GSViewMapRequest", "KingdomId", 2), kingdomId),
            FMsg(LayoutField("MsgCL2GSViewMapRequest", "Position", 4),
                FVarint(LayoutField("vector2d", "X", 1), (ulong)x),
                FVarint(LayoutField("vector2d", "Y", 2), (ulong)y)),
            FVarint(LayoutField("MsgCL2GSViewMapRequest", "ViewLod", 5), viewLod),
            FVarint(LayoutField("MsgCL2GSViewMapRequest", "ViewFlag", 6), viewFlag),
            weakFlag == 0 ? Array.Empty<byte>() : FVarint(LayoutField("MsgCL2GSViewMapRequest", "WeakFlag", 7), weakFlag)));

    /// <summary>
    /// Decode every entity of <c>MsgGS2CLSyncEntitiesDataNotice</c> (0x298D) with
    /// the position it carries in component kind 1.
    /// </summary>
    public static IReadOnlyList<WorldEntity> ParseWorldEntities(byte[] body)
    {
        var fields = Parse(body);
        if (GetBytes(fields, LayoutField("MsgGS2CLSyncEntitiesDataNotice", "SyncData", 2)) is not { } blob)
            return Array.Empty<WorldEntity>();

        if (GetVarint(fields, LayoutField("MsgGS2CLSyncEntitiesDataNotice", "IsCompress", 4)) != 0)
        {
            try
            {
                // Entity blobs legitimately exceed the 64 KiB package cap
                // (thousands of entities); keep a generous bomb-safe limit.
                blob = Inflate(blob, 8 * 1024 * 1024);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException)
            {
                throw new ProtocolError("The entity blob could not be decompressed: " + exception.Message);
            }
        }

        var reader = new SpanReader(blob);
        var count = reader.UInt32();
        if (count > 20000)
            throw new ProtocolError($"The entity blob claims {count} entities, which is too many.");

        var entities = new List<WorldEntity>((int)Math.Min(count, 4096));
        for (var index = 0u; index < count; index++)
        {
            var kind = reader.UInt32();
            var entityId = reader.UInt64();
            reader.UInt32();   // unknown, always 1
            var components = reader.UInt32();
            long x = 0, y = 0;
            ulong playerId = 0;
            var hasPosition = false;
            ulong? remainingResource = null;
            uint? resourceConfigId = null;
            uint? resourceLevel = null;
            var isOccupied = false;
            var hasProfileComponent = false;
            var profileComponentLength = 0;
            var profileIndicatesOccupied = false;
            bool? collectIndicatesOccupied = null;
            for (var component = 0u; component < components; component++)
            {
                var componentKind = reader.UInt32();
                var length = reader.UInt32Length();
                var data = reader.Bytes(length);
                try
                {
                    // Entity-blob components are custom-framed payloads, not
                    // Protomsg messages: their kind ids and inner field
                    // numbers (position at 2 in kind 1, collect state at 4/5
                    // in kind 9, config/level at 1/2 in kind 15) cannot be
                    // refreshed from dump.cs and stay literal here. The
                    // payloads that *are* Protomsg (PlayerShowInfo profile,
                    // vector2d coordinates) go through the runtime layout.
                    if (componentKind == 1 && !hasPosition &&
                        GetBytes(Parse(data), 2) is { } position)
                    {
                        var coordinates = Parse(position);
                        x = (long)GetVarint(coordinates, LayoutField("vector2d", "X", 1));
                        y = (long)GetVarint(coordinates, LayoutField("vector2d", "Y", 2));
                        hasPosition = true;
                    }
                    else if (componentKind == 2)
                    {
                        var profile = Parse(data);
                        if (playerId == 0)
                            playerId = GetVarint(profile, LayoutField("PlayerShowInfo", "PlayerId", 1));
                        if (kind == CollectEntityKind)
                        {
                            hasProfileComponent = true;
                            profileComponentLength = data.Length;
                            profileIndicatesOccupied = data.Length > 0;
                        }
                    }
                    else if (componentKind == 9)
                    {
                        var collectFields = Parse(data);
                        if (Get(collectFields, 4) is { IsVarint: true } remaining)
                            remainingResource = remaining.Varint;
                        if (kind == CollectEntityKind && Get(collectFields, 5) is { IsVarint: true } occupied)
                            collectIndicatesOccupied = occupied.Varint != 0;
                    }
                    else if (componentKind == 15 && kind == CollectEntityKind)
                    {
                        var resource = Parse(data);
                        var configId = GetVarint(resource, 1);
                        var level = GetVarint(resource, 2);
                        if (configId is > 0 and <= uint.MaxValue)
                            resourceConfigId = (uint)configId;
                        if (level is > 0 and <= uint.MaxValue)
                            resourceLevel = (uint)level;
                    }
                }
                catch (ProtocolError)
                {
                    // A component this build cannot read leaves its extra data unknown.
                }
            }

            var hasOccupancyState = kind == CollectEntityKind &&
                                    (hasProfileComponent || collectIndicatesOccupied.HasValue);
            if (hasOccupancyState)
                isOccupied = profileIndicatesOccupied || collectIndicatesOccupied == true;

            entities.Add(new WorldEntity
            {
                Kind = kind,
                EntityId = entityId,
                PlayerId = playerId,
                X = x,
                Y = y,
                HasPosition = hasPosition,
                RemainingResource = remainingResource,
                ResourceConfigId = resourceConfigId,
                ResourceLevel = resourceLevel,
                IsOccupied = isOccupied,
                HasOccupancyState = hasOccupancyState,
                HasProfileComponent = hasProfileComponent,
                ProfileComponentLength = profileComponentLength,
                ProfileIndicatesOccupied = profileIndicatesOccupied,
                CollectIndicatesOccupied = collectIndicatesOccupied
            });
        }

        return entities;
    }

    /// <summary>
    /// The level of the account's own Trading Post as <c>MsgGS2CLCityInfoReply</c>
    /// (0x272C) reports it: CityInfo(1) → BuildingInfo(1) → Type(2) 1031 → Level(3).
    /// Returns null when the city has no Trading Post yet.
    /// </summary>
    public static uint? ParseTradingPostLevel(byte[] body)
    {
        if (GetBytes(Parse(body), LayoutField("MsgGS2CLCityInfoReply", "Map", 1)) is not { } city)
            return null;

        uint? level = null;
        foreach (var field in Parse(city))
        {
            if (field.Number != LayoutField("CityInfo", "Buildings", 1) || !field.IsBytes)
                continue;
            try
            {
                var building = Parse(field.Data);
                if (GetVarint(building, LayoutField("BuildingInfo", "Type", 2)) != TradingPostBuildingType)
                    continue;
                var value = CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Level", 3)));
                if (value != 0 && (level is null || value > level))
                    level = value;
            }
            catch (ProtocolError)
            {
                // Skip a building record this build cannot read.
            }
        }

        return level;
    }

    /// <summary>Decodes the account's city buildings and construction queue.</summary>
    public static CityInfoSnapshot ParseCityInfoSnapshot(byte[] body)
    {
        var reply = Parse(body);
        var snapshot = new CityInfoSnapshot
        {
            ErrorCode = CheckedInt32(GetVarint(reply, LayoutField("MsgGS2CLCityInfoReply", "ErrorCode", 99)))
        };
        if (GetBytes(reply, LayoutField("MsgGS2CLCityInfoReply", "Map", 1)) is not { } cityBytes)
            return snapshot;

        var buildings = new List<CityBuildingInfo>();
        foreach (var field in Parse(cityBytes))
        {
            if (field.Number != LayoutField("CityInfo", "Buildings", 1) || !field.IsBytes)
                continue;

            try
            {
                var building = Parse(field.Data);
                var id = GetVarint(building, LayoutField("BuildingInfo", "Id", 1));
                var type = CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Type", 2)));
                var level = CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Level", 3)));
                if (id == 0 || type == 0 || level == 0)
                    continue;

                var (positionX, positionY, hasPosition) = ParseCityCoord(
                    GetBytes(building, LayoutField("BuildingInfo", "Position", 4)));
                buildings.Add(new CityBuildingInfo(
                    id,
                    type,
                    level,
                    CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Status", 5))),
                    CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Index", 8))),
                    positionX, positionY, hasPosition));
            }
            catch (ProtocolError)
            {
                // Skip an individual building record that this game build cannot decode.
            }
        }

        if (GetBytes(reply, LayoutField("MsgGS2CLCityInfoReply", "Queue", 2)) is not { } queueBytes)
        {
            return new CityInfoSnapshot
            {
                Buildings = buildings,
                CityKnown = true,
                ErrorCode = snapshot.ErrorCode
            };
        }

        var queueSnapshot = ParseCityBuildQueue(queueBytes);

        return new CityInfoSnapshot
        {
            Buildings = buildings,
            Works = queueSnapshot.Works,
            QueueSlots = queueSnapshot.QueueSlots,
            CityKnown = true,
            QueueKnown = queueSnapshot.Known,
            SecondQueueOpen = queueSnapshot.SecondQueueOpen,
            ErrorCode = snapshot.ErrorCode
        };
    }

    /// <summary>Decodes the construction queue update notice sent by the game server.</summary>
    public static CityBuildQueueSnapshot ParseCityBuildQueueNotice(byte[] body)
    {
        var fields = Parse(body);
        if (GetBytes(fields, LayoutField("MsgGS2CLCityBuildQueueNotice", "Queue", 1)) is not { } queueBytes)
            throw new ProtocolError("city build queue notice has no queue payload");
        return ParseCityBuildQueue(queueBytes);
    }

    /// <summary>
    /// Decodes MsgGS2CLCityUpgradeBuidlingReply: field 1 is the building id,
    /// field 99 is the server error code (0 = upgrade accepted).
    /// </summary>
    public static CityUpgradeReply ParseCityUpgradeReply(byte[] body)
    {
        var fields = Parse(body);
        return new CityUpgradeReply(
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLCityUpgradeBuidlingReply", "BuildingId", 1))),
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLCityUpgradeBuidlingReply", "ErrorCode", 99))));
    }

    /// <summary>
    /// Decodes MsgGS2CLCityCreateBuildingReply: field 1 echoes the construction
    /// (building) type id, field 2 the created building type, field 99 the
    /// server error code (0 = accepted).
    /// </summary>
    public static CityCreateBuildingReply ParseCityCreateBuildingReply(byte[] body)
    {
        var fields = Parse(body);
        return new CityCreateBuildingReply(
            CheckedUInt32(GetVarint(fields, LayoutField("MsgGS2CLCityCreateBuildingReply", "ConstructionType", 1))),
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLCityCreateBuildingReply", "ErrorCode", 99))));
    }

    /// <summary>Decodes MsgGS2CLResearchnReply: only the server error code (field 99).</summary>
    public static int ParseResearchReply(byte[] body)
    {
        var fields = Parse(body);
        return CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLResearchnReply", "ErrorCode", 99)));
    }

    private static TechInfoData? ParseTechInfoData(List<PbField> fields)
    {
        var techId = CheckedUInt32(GetVarint(fields, LayoutField("TechInfoData", "TechId", 1)));
        if (techId == 0)
            return null;
        return new TechInfoData(
            techId,
            CheckedUInt32(GetVarint(fields, LayoutField("TechInfoData", "Level", 3))),
            GetVarint(fields, LayoutField("TechInfoData", "LastSwitchTime", 4)));
    }

    /// <summary>
    /// Decodes MsgGS2CLDealResearchReply: field 1 is the finalized technology
    /// info, field 99 the server error code (0 = collected).
    /// </summary>
    public static DealResearchReply ParseDealResearchReply(byte[] body)
    {
        var fields = Parse(body);
        TechInfoData? info = null;
        if (GetBytes(fields, LayoutField("MsgGS2CLDealResearchReply", "Info", 1)) is { } infoBytes)
        {
            try
            {
                info = ParseTechInfoData(Parse(infoBytes));
            }
            catch (ProtocolError)
            {
            }
        }

        return new DealResearchReply(
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLDealResearchReply", "ErrorCode", 99))),
            info);
    }

    /// <summary>
    /// Decodes MsgGS2CLAllTechNotice: field 1 = every technology level, field 2
    /// = the current research work (absent when the lab is idle).
    /// </summary>
    public static TechSnapshot ParseAllTechNotice(byte[] body)
    {
        var fields = Parse(body);
        var infos = new List<TechInfoData>();
        foreach (var field in fields)
        {
            if (field.Number != LayoutField("MsgGS2CLAllTechNotice", "Infos", 1) || !field.IsBytes)
                continue;
            try
            {
                if (ParseTechInfoData(Parse(field.Data)) is { } info)
                    infos.Add(info);
            }
            catch (ProtocolError)
            {
            }
        }

        ResearchWorkInfo? work = null;
        if (GetBytes(fields, LayoutField("MsgGS2CLAllTechNotice", "Work", 2)) is { } workBytes)
        {
            try
            {
                var workFields = Parse(workBytes);
                var techId = CheckedUInt32(GetVarint(workFields, LayoutField("ReserchWorkInfo", "TechId", 1)));
                if (techId != 0)
                {
                    work = new ResearchWorkInfo(
                        techId,
                        GetVarint(workFields, LayoutField("ReserchWorkInfo", "StartTime", 3)),
                        GetVarint(workFields, LayoutField("ReserchWorkInfo", "EndTime", 4)),
                        GetVarint(workFields, LayoutField("ReserchWorkInfo", "WorkTimeLength", 5)));
                }
            }
            catch (ProtocolError)
            {
            }
        }

        return new TechSnapshot(infos, work);
    }

    /// <summary>
    /// Decodes MsgGS2CLKingdomBuffMainInfoReply: field 1 error code,
    /// 2 = currently active kingdom buff id (0 = none), 3 = its expiry
    /// (unix seconds), 4 = cooldown end (unix seconds).
    /// </summary>
    public static KingdomBuffInfo ParseKingdomBuffMainInfoReply(byte[] body)
    {
        var fields = Parse(body);
        const string message = "MsgGS2CLKingdomBuffMainInfoReply";
        return new KingdomBuffInfo(
            CheckedUInt32(GetVarint(fields, LayoutField(message, "CurBuffId", 2))),
            GetVarint(fields, LayoutField(message, "ExpireTime", 3)),
            GetVarint(fields, LayoutField(message, "CdTime", 4)),
            CheckedInt32(GetVarint(fields, LayoutField(message, "ErrorCode", 1))));
    }

    // ---- Refinery (TroopEquipFarm) replies -----------------------------------

    /// <summary>Decode <c>MsgGS2CLTroopEquipFarmQueryReply</c>: the target's whole Refinery state.</summary>
    public static RefineryQueryReply ParseRefineryQueryReply(byte[] body)
    {
        var fields = Parse(body);
        RefineryInfo? info = null;
        if (GetBytes(fields, LayoutField("MsgGS2CLTroopEquipFarmQueryReply", "OnlineInfo", 1)) is { } onlineBytes)
            info = ParseRefineryOnlineInfo(onlineBytes);
        return new RefineryQueryReply(info, CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLTroopEquipFarmQueryReply", "ErrorCode", 99))));
    }

    /// <summary>Decode <c>MsgGS2CLTroopEquipFarmPlantReply</c>: the lands planted and the fresh farm info.</summary>
    public static RefineryPlantReply ParseRefineryPlantReply(byte[] body)
    {
        var fields = Parse(body);
        var lands = new List<RefineryLandPlant>();
        var landsField = LayoutField("MsgGS2CLTroopEquipFarmPlantReply", "Lands", 1);
        foreach (var data in RepeatedMessages(fields, landsField))
        {
            try
            {
                var land = Parse(data);
                var landId = CheckedUInt32(GetVarint(land, LayoutField("TroopEquipFarmLandPlant", "LandId", 1)));
                var seedId = CheckedUInt32(GetVarint(land, LayoutField("TroopEquipFarmLandPlant", "SeedId", 2)));
                if (landId != 0 && seedId != 0)
                    lands.Add(new RefineryLandPlant(landId, seedId));
            }
            catch (ProtocolError)
            {
                // One malformed land must not hide the rest of the reply.
            }
        }

        return new RefineryPlantReply(
            lands,
            GetVarint(fields, LayoutField("MsgGS2CLTroopEquipFarmPlantReply", "IsAuto", 2)) != 0,
            ParseRefineryInfo(GetBytes(fields, LayoutField("MsgGS2CLTroopEquipFarmPlantReply", "FarmInfo", 3))),
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLTroopEquipFarmPlantReply", "ErrorCode", 99))));
    }

    /// <summary>Decode <c>MsgGS2CLTroopEquipFarmHarvestReply</c>: fresh farm info plus what the harvest paid out.</summary>
    public static RefineryHarvestReply ParseRefineryHarvestReply(byte[] body)
    {
        var fields = Parse(body);
        return new RefineryHarvestReply(
            ParseRefineryInfo(GetBytes(fields, LayoutField("MsgGS2CLTroopEquipFarmHarvestReply", "FarmInfo", 1))),
            ParseRefineryResourceSet(GetBytes(fields, LayoutField("MsgGS2CLTroopEquipFarmHarvestReply", "Awards", 2))),
            GetVarint(fields, LayoutField("MsgGS2CLTroopEquipFarmHarvestReply", "AutoHarvest", 4)) != 0,
            GetVarint(fields, LayoutField("MsgGS2CLTroopEquipFarmHarvestReply", "ToBag", 5)) != 0,
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLTroopEquipFarmHarvestReply", "ErrorCode", 99))));
    }

    /// <summary>Decode the GetBagRes and Uplev replies: fresh farm info, any awards, field 99 error code.</summary>
    public static RefineryActionReply ParseRefineryActionReply(byte[] body)
    {
        var fields = Parse(body);
        return new RefineryActionReply(
            ParseRefineryInfo(GetBytes(fields, LayoutField("MsgGS2CLTroopEquipFarmGetBagResReply", "FarmInfo", 1))),
            ParseRefineryResourceSet(GetBytes(fields, LayoutField("MsgGS2CLTroopEquipFarmGetBagResReply", "Awards", 2))),
            CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLTroopEquipFarmGetBagResReply", "ErrorCode", 99))));
    }

    /// <summary>
    /// Decode <c>MsgS2CLTroopEquipFarmNotice</c>: a server push carrying the
    /// farm info (directly or wrapped in the online info). Returns null when
    /// the push holds only session data this client does not track.
    /// </summary>
    public static RefineryInfo? ParseRefineryNotice(byte[] body)
    {
        var fields = Parse(body);
        var propBytes = GetBytes(fields, LayoutField("MsgS2CLTroopEquipFarmNotice", "Prop", 1));
        if (propBytes is null)
            return null;
        var prop = Parse(propBytes);
        if (GetBytes(prop, LayoutField("TroopEquipFarmProp", "OnlineInfo", 1)) is { } onlineBytes)
            return ParseRefineryOnlineInfo(onlineBytes);
        return ParseRefineryInfo(GetBytes(prop, LayoutField("TroopEquipFarmProp", "FarmInfo", 2)));
    }

    private static RefineryInfo? ParseRefineryOnlineInfo(byte[] data)
    {
        var fields = Parse(data);
        var info = ParseRefineryInfo(GetBytes(fields, LayoutField("TroopEquipFarmOlineInfo", "FarmInfo", 1)));
        if (info is null)
            return null;
        if (GetBytes(fields, LayoutField("TroopEquipFarmOlineInfo", "PlayerData", 2)) is { } playerBytes)
        {
            var player = Parse(playerBytes);
            info.Open = GetVarint(player, LayoutField("TroopEquipFarmGsPlayerData", "Open", 1)) != 0;
        }

        return info;
    }

    /// <summary>Decode one <c>TroopEquipFarmInfo</c> (base + bag); null when the payload is absent.</summary>
    public static RefineryInfo? ParseRefineryInfo(byte[]? data)
    {
        if (data is null)
            return null;

        var fields = Parse(data);
        var info = new RefineryInfo();

        if (GetBytes(fields, LayoutField("TroopEquipFarmInfo", "FarmBase", 1)) is { } baseBytes)
        {
            var baseFields = Parse(baseBytes);
            info.Exp = GetVarint(baseFields, LayoutField("TroopEquipFarmBase", "Exp", 1));
            info.Level = CheckedUInt32(GetVarint(baseFields, LayoutField("TroopEquipFarmBase", "Level", 2)));
            info.DailyResetTime = unchecked((long)GetVarint(baseFields, LayoutField("TroopEquipFarmBase", "DailyResetTime", 4)));
            info.DailySeeds = ParseRefinerySeeds(baseFields, LayoutField("TroopEquipFarmBase", "DailySeeds", 3));
            if (GetBytes(baseFields, LayoutField("TroopEquipFarmBase", "LandInfo", 5)) is { } landInfoBytes)
            {
                var landInfo = Parse(landInfoBytes);
                var lands = new List<RefineryLandInfo>();
                foreach (var landBytes in RepeatedMessages(landInfo, LayoutField("TroopEquipFarmCropLandInfo", "CropLands", 1)))
                {
                    if (ParseRefineryLand(landBytes) is { } land)
                        lands.Add(land);
                }

                info.Lands = lands;
            }

            if (GetBytes(baseFields, LayoutField("TroopEquipFarmBase", "SettingInfo", 6)) is { } settingBytes)
                info.Settings = ParseRefinerySettings(settingBytes);
        }

        if (GetBytes(fields, LayoutField("TroopEquipFarmInfo", "FarmBag", 2)) is { } bagBytes)
        {
            var bag = Parse(bagBytes);
            info.Seeds = ParseRefinerySeeds(bag, LayoutField("TroopEquipFarmBag", "Seeds", 1));
            info.Awards = ParseRefineryResourceSet(GetBytes(bag, LayoutField("TroopEquipFarmBag", "Awards", 2)));
            var effects = new List<RefineryEffectInfo>();
            foreach (var effectBytes in RepeatedMessages(bag, LayoutField("TroopEquipFarmBag", "Effects", 3)))
            {
                try
                {
                    var effect = Parse(effectBytes);
                    effects.Add(new RefineryEffectInfo(
                        CheckedUInt32(GetVarint(effect, LayoutField("TroopEquipFarmEffect", "Type", 1))),
                        CheckedUInt32(GetVarint(effect, LayoutField("TroopEquipFarmEffect", "Num", 2)))));
                }
                catch (ProtocolError)
                {
                    // One malformed effect must not hide the rest of the bag.
                }
            }

            info.Effects = effects;
        }

        return info;
    }

    private static List<RefinerySeedInfo> ParseRefinerySeeds(List<PbField> fields, int number)
    {
        var seeds = new List<RefinerySeedInfo>();
        foreach (var data in RepeatedMessages(fields, number))
        {
            try
            {
                var seed = Parse(data);
                var seedId = CheckedUInt32(GetVarint(seed, LayoutField("TroopEquipFarmSeed", "SeedId", 1)));
                if (seedId == 0)
                    continue;
                seeds.Add(new RefinerySeedInfo(
                    seedId,
                    GetVarint(seed, LayoutField("TroopEquipFarmSeed", "SeedNum", 2)),
                    CheckedUInt32(GetVarint(seed, LayoutField("TroopEquipFarmSeed", "Source", 3)))));
            }
            catch (ProtocolError)
            {
                // One malformed seed stack must not hide the rest of the list.
            }
        }

        return seeds;
    }

    private static RefineryLandInfo? ParseRefineryLand(byte[] data)
    {
        try
        {
            var fields = Parse(data);
            RefineryCropInfo? crop = null;
            if (GetBytes(fields, LayoutField("TroopEquipFarmCropLand", "Crop", 2)) is { } cropBytes)
            {
                var cropFields = Parse(cropBytes);
                crop = new RefineryCropInfo(
                    CheckedUInt32(GetVarint(cropFields, LayoutField("TroopEquipFarmCrop", "SeedId", 1))),
                    CheckedUInt32(GetVarint(cropFields, LayoutField("TroopEquipFarmCrop", "CropId", 2))),
                    unchecked((long)GetVarint(cropFields, LayoutField("TroopEquipFarmCrop", "HarvestTime", 4))));
            }

            return new RefineryLandInfo(
                CheckedUInt32(GetVarint(fields, LayoutField("TroopEquipFarmCropLand", "LandId", 1))),
                crop,
                CheckedUInt32(GetVarint(fields, LayoutField("TroopEquipFarmCropLand", "RewardId", 7))),
                unchecked((long)GetVarint(fields, LayoutField("TroopEquipFarmCropLand", "PrivilegeEndTime", 6))));
        }
        catch (ProtocolError)
        {
            return null;
        }
    }

    private static RefinerySettings ParseRefinerySettings(byte[] data)
    {
        var fields = Parse(data);
        return new RefinerySettings(
            GetVarint(fields, LayoutField("TroopEquipFarmSettingInfo", "AutoHarvest", 1)) != 0,
            RepeatedUInt32s(fields, LayoutField("TroopEquipFarmSettingInfo", "AutoSeeds", 2)),
            RepeatedUInt32s(fields, LayoutField("TroopEquipFarmSettingInfo", "AutoManures", 3)),
            CheckedUInt32(GetVarint(fields, LayoutField("TroopEquipFarmSettingInfo", "Step", 4))));
    }

    /// <summary>Decode a <c>ResourceSet</c> payload into its resource grants (empty when absent).</summary>
    public static IReadOnlyList<ResourceGrant> ParseRefineryResourceSet(byte[]? data)
    {
        if (data is null)
            return Array.Empty<ResourceGrant>();
        var rewards = new List<ResourceGrant>();
        var set = Parse(data);
        foreach (var entryBytes in RepeatedMessages(set, LayoutField("ResourceSet", "Res", 1)))
        {
            try
            {
                var resource = Parse(entryBytes);
                rewards.Add(new ResourceGrant
                {
                    ResType = CheckedUInt32(GetVarint(resource, LayoutField("Resource", "ResType", 1))),
                    SubType = CheckedUInt32(GetVarint(resource, LayoutField("Resource", "SubType", 2))),
                    Value = GetVarint(resource, LayoutField("Resource", "Value", 3))
                });
            }
            catch (ProtocolError)
            {
                // One malformed resource must not hide the rest of the set.
            }
        }

        return rewards;
    }

    private static List<byte[]> RepeatedMessages(List<PbField> fields, int number)
    {
        var result = new List<byte[]>();
        foreach (var field in fields)
        {
            if (field.Number == number && field.IsBytes)
                result.Add(field.Data);
        }

        return result;
    }

    /// <summary>Read a repeated uint32 field, accepting both packed and unpacked encodings.</summary>
    private static List<uint> RepeatedUInt32s(List<PbField> fields, int number)
    {
        var result = new List<uint>();
        foreach (var field in fields)
        {
            if (field.Number != number)
                continue;
            if (field.IsVarint)
            {
                result.Add(CheckedUInt32(field.Varint));
                continue;
            }

            if (!field.IsBytes)
                continue;
            var pos = 0;
            while (pos < field.Data.Length)
            {
                var value = DecVarint(field.Data, pos);
                pos = value.Pos;
                result.Add(CheckedUInt32(value.Value));
            }
        }

        return result;
    }

    /// <summary>
    /// Decodes MsgGS2CLCityBuildingUpdateNotice: field 1 carries the changed
    /// building record (same layout as the building records inside the city
    /// info reply). Returns null when the record cannot be decoded.
    /// </summary>
    public static CityBuildingInfo? ParseCityBuildingUpdateNotice(byte[] body)
    {
        var fields = Parse(body);
        if (GetBytes(fields, LayoutField("MsgGS2CLCityBuildingUpdateNotice", "Data", 1)) is not { } buildingBytes)
            return null;
        return ParseBuildingRecord(buildingBytes);
    }

    /// <summary>Decode a CityCoord payload (X = 1, Y = 2, signed); absent payload = unknown position.</summary>
    private static (int X, int Y, bool Known) ParseCityCoord(byte[]? data)
    {
        if (data is null)
            return (0, 0, false);
        try
        {
            var coord = Parse(data);
            return (CheckedInt32(GetVarint(coord, LayoutField("CityCoord", "X", 1))),
                    CheckedInt32(GetVarint(coord, LayoutField("CityCoord", "Y", 2))),
                    true);
        }
        catch (ProtocolError)
        {
            return (0, 0, false);
        }
    }

    private static CityBuildingInfo? ParseBuildingRecord(byte[] data)
    {
        try
        {
            var building = Parse(data);
            var id = GetVarint(building, LayoutField("BuildingInfo", "Id", 1));
            var type = CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Type", 2)));
            var level = CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Level", 3)));
            if (id == 0 || type == 0 || level == 0)
                return null;
            var (positionX, positionY, hasPosition) = ParseCityCoord(
                GetBytes(building, LayoutField("BuildingInfo", "Position", 4)));
            return new CityBuildingInfo(
                id,
                type,
                level,
                CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Status", 5))),
                CheckedUInt32(GetVarint(building, LayoutField("BuildingInfo", "Index", 8))),
                positionX, positionY, hasPosition);
        }
        catch (ProtocolError)
        {
            return null;
        }
    }

    private static CityBuildQueueSnapshot ParseCityBuildQueue(byte[] queueBytes)
    {
        var queue = Parse(queueBytes);
        var queueSlots = new List<CityBuildWorkInfo>();
        var works = new List<CityBuildWorkInfo>();
        var known = true;
        uint queueIndex = 0;
        foreach (var field in queue)
        {
            if (field.Number != LayoutField("BuildQueueInfo", "Works", 1) || !field.IsBytes)
                continue;

            try
            {
                var work = Parse(field.Data);
                var id = GetVarint(work, LayoutField("BuildWorkInfo", "Id", 1));
                var buildingId = GetVarint(work, LayoutField("BuildWorkInfo", "BuildingId", 2));
                if (id == 0)
                {
                    known = false;
                    queueIndex++;
                    continue;
                }

                var slot = new CityBuildWorkInfo(id, buildingId,
                    GetVarint(work, LayoutField("BuildWorkInfo", "StartTime", 3)),
                    GetVarint(work, LayoutField("BuildWorkInfo", "EndTime", 4)),
                    queueIndex,
                    GetVarint(work, LayoutField("BuildWorkInfo", "ExpiredTime", 5)),
                    GetVarint(work, LayoutField("BuildWorkInfo", "WorkTime", 6)),
                    ParseCityBuildWorkResources(
                        GetBytes(work, LayoutField("BuildWorkInfo", "Ress", 7))),
                    CheckedUInt32(GetVarint(work, LayoutField("BuildWorkInfo", "BuyNum", 8))));
                queueSlots.Add(slot);
                if (buildingId != 0)
                    works.Add(slot);
                queueIndex++;
            }
            catch (ProtocolError)
            {
                known = false;
                queueIndex++;
            }
        }

        if (queueSlots.Count == 0)
            known = false;

        return new CityBuildQueueSnapshot
        {
            Works = works,
            QueueSlots = queueSlots,
            Known = known,
            SecondQueueOpen = GetVarint(queue, LayoutField("BuildQueueInfo", "OnceOpenSecond", 2)) > 0
        };
    }

    private static IReadOnlyList<CityBuildWorkResource> ParseCityBuildWorkResources(byte[]? resourceSetBytes)
    {
        if (resourceSetBytes is null)
            return Array.Empty<CityBuildWorkResource>();

        var resources = new List<CityBuildWorkResource>();
        foreach (var field in Parse(resourceSetBytes))
        {
            if (field.Number != LayoutField("ResourceSet", "Res", 1) || !field.IsBytes)
                continue;

            var resource = Parse(field.Data);
            resources.Add(new CityBuildWorkResource(
                CheckedUInt32(GetVarint(resource, LayoutField("Resource", "ResType", 1))),
                CheckedUInt32(GetVarint(resource, LayoutField("Resource", "SubType", 2))),
                GetVarint(resource, LayoutField("Resource", "Value", 3))));
        }

        return resources.Count == 0 ? Array.Empty<CityBuildWorkResource>() : resources;
    }

    private static uint CheckedUInt32(ulong value) =>
        value <= uint.MaxValue ? (uint)value : throw new ProtocolError("uint32 field is out of range");

    // A protobuf int32 is sign-extended on the wire: -1 arrives as ulong.MaxValue,
    // so the accepted range is [0, int.MaxValue] plus the sign-extended negatives
    // [0xFFFFFFFF80000000, ulong.MaxValue]. Anything between (e.g. 2^32, which
    // would truncate to a false-success 0) is a protocol error.
    private static int CheckedInt32(ulong value) =>
        value <= int.MaxValue || value >= 0xFFFFFFFF80000000UL
            ? unchecked((int)value)
            : throw new ProtocolError("int32 field is out of range");

    /// <summary>The game's <c>BuildType</c> of the Trading Post.</summary>
    public const uint TradingPostBuildingType = 1031;

    /// <summary>Decode <c>MsgGS2CLCreateCarriageReply</c>.</summary>
    public static CarriageCreateResult ParseCreateCarriageReply(byte[] body)
    {
        var fields = Parse(body);
        var result = new CarriageCreateResult
        {
            ErrorCode = CheckedInt32(GetVarint(fields, LayoutField("MsgGS2CLCreateCarriageReply", "ErrorCode", 99)))
        };
        if (GetBytes(fields, LayoutField("MsgGS2CLCreateCarriageReply", "Data", 1)) is not { } data)
            return result;
        try
        {
            var carriage = Parse(data);
            var value = 0UL;
            if (GetBytes(carriage, LayoutField("CarriageDetailedData", "Resource", 6)) is { } resources)
            {
                foreach (var field in Parse(resources))
                {
                    if (field.Number != LayoutField("ResourceSet", "Res", 1) || !field.IsBytes)
                        continue;
                    try
                    {
                        value += GetVarint(Parse(field.Data), LayoutField("Resource", "Value", 3));
                    }
                    catch (ProtocolError)
                    {
                    }
                }

            }

            return new CarriageCreateResult
            {
                ErrorCode = result.ErrorCode,
                MarchIndex = CheckedUInt32(GetVarint(carriage, LayoutField("CarriageDetailedData", "MarchIndex", 1))),
                EntityId = GetVarint(carriage, LayoutField("CarriageDetailedData", "EntityId", 3)),
                Tax = CheckedUInt32(GetVarint(carriage, LayoutField("CarriageDetailedData", "Tax", 5))),
                Value = value
            };
        }
        catch (ProtocolError)
        {
            return result;
        }
    }

    /// <summary>
    /// Decode <c>MsgGS2CLViewMapReply</c> (0x2798). Field 99 is the server's error
    /// code; absent means 0 (success). Anything non-zero must be treated as a
    /// failed refresh.
    /// </summary>
    public sealed class MapSearchResult
    {
        public ulong SearchType { get; init; }
        public ulong SearchLevel { get; init; }
        public ulong EntityId { get; init; }
        public long X { get; init; }
        public long Y { get; init; }
        public ulong ErrorCode { get; init; }
    }

    public sealed class MapSearchRequestData
    {
        public ulong SearchType { get; init; }
        public ulong SearchLevel { get; init; }
        public long X { get; init; }
        public long Y { get; init; }
    }

    public static MapSearchRequestData ParseMapSearchRequest(byte[] body)
    {
        var fields = Parse(body);
        long x = 0;
        long y = 0;
        if (GetBytes(fields, LayoutField("MsgCL2GSMapSearchRequest", "CreatePosition", 3)) is { } position)
        {
            var positionFields = Parse(position);
            x = unchecked((long)GetVarint(positionFields, LayoutField("vector2d", "X", 1)));
            y = unchecked((long)GetVarint(positionFields, LayoutField("vector2d", "Y", 2)));
        }

        return new MapSearchRequestData
        {
            SearchType = GetVarint(fields, LayoutField("MsgCL2GSMapSearchRequest", "SearchType", 1)),
            SearchLevel = GetVarint(fields, LayoutField("MsgCL2GSMapSearchRequest", "SearchLevel", 2)),
            X = x,
            Y = y
        };
    }

    public static byte[] BuildMapSearchRequest(ulong searchType, ulong searchLevel, long x, long y) =>
        Pack(MapSearchRequest, Concat(
            FVarint(LayoutField("MsgCL2GSMapSearchRequest", "SearchType", 1), searchType),
            FVarint(LayoutField("MsgCL2GSMapSearchRequest", "SearchLevel", 2), searchLevel),
            FMsg(LayoutField("MsgCL2GSMapSearchRequest", "CreatePosition", 3),
                FVarint(LayoutField("vector2d", "X", 1), (ulong)x),
                FVarint(LayoutField("vector2d", "Y", 2), (ulong)y))));

    public static MapSearchResult ParseMapSearchReply(byte[] body)
    {
        var fields = Parse(body);
        long x = 0;
        long y = 0;
        if (GetBytes(fields, LayoutField("MsgGS2CLMapSearchReply", "Position", 4)) is { } position)
        {
            var positionFields = Parse(position);
            x = unchecked((long)GetVarint(positionFields, LayoutField("vector2d", "X", 1)));
            y = unchecked((long)GetVarint(positionFields, LayoutField("vector2d", "Y", 2)));
        }

        return new MapSearchResult
        {
            SearchType = GetVarint(fields, LayoutField("MsgGS2CLMapSearchReply", "SearchType", 1)),
            SearchLevel = GetVarint(fields, LayoutField("MsgGS2CLMapSearchReply", "SearchLevel", 2)),
            EntityId = GetVarint(fields, LayoutField("MsgGS2CLMapSearchReply", "EntityId", 3)),
            X = x,
            Y = y,
            ErrorCode = GetVarint(fields, LayoutField("MsgGS2CLMapSearchReply", "ErrorCode", 99))
        };
    }

    public static ViewMapReply ParseViewMapReply(byte[] body)
    {
        var errorCode = GetVarint(Parse(body), LayoutField("MsgGS2CLViewMapReply", "ErrorCode", 99));
        if (errorCode > int.MaxValue)
            throw new ProtocolError($"View-map reply error code {errorCode} is out of range.");

        return new ViewMapReply { ErrorCode = (int)errorCode };
    }

    public static CreateMarchResult ParseCreateMarchReply(byte[] body)
    {
        var fields = Parse(body);
        var errorCode = GetVarint(fields, LayoutField("MsgGS2CLCreateMarchReply", "ErrorCode", 99));
        if (errorCode > int.MaxValue)
            throw new ProtocolError($"Create-march reply error code {errorCode} is out of range.");

        ulong marchIndex = 0;
        ulong marchEntityId = 0;
        if (GetBytes(fields, LayoutField("MsgGS2CLCreateMarchReply", "March", 1)) is { } marchInfo)
        {
            var marchFields = Parse(marchInfo);
            marchIndex = GetVarint(marchFields, LayoutField("MarchData", "MarchIndex", 1));
            marchEntityId = GetVarint(marchFields, LayoutField("MarchData", "EntityId", 3));
        }

        return new CreateMarchResult
        {
            ErrorCode = (int)errorCode,
            MarchIndex = marchIndex,
            MarchEntityId = marchEntityId
        };
    }

    /// <summary>
    /// Decoded <c>MsgGS2CLEntityStopMoveNotice</c> (0x2957): an army finished
    /// moving and stands at the position. The Auto Farm matches the entity id
    /// against its dispatched marches to know exactly when a march reaches its
    /// node and when it is back home.
    /// </summary>
    public sealed class EntityStopMove
    {
        public ulong EntityId { get; init; }
        public long X { get; init; }
        public long Y { get; init; }
    }

    public static EntityStopMove ParseEntityStopMove(byte[] body)
    {
        var fields = Parse(body);
        var x = 0L;
        var y = 0L;
        if (GetBytes(fields, LayoutField("MsgGS2CLEntityStopMoveNotice", "Pos", 2)) is { } position)
        {
            var positionFields = Parse(position);
            x = (long)GetVarint(positionFields, LayoutField("vector2d", "X", 1));
            y = (long)GetVarint(positionFields, LayoutField("vector2d", "Y", 2));
        }

        return new EntityStopMove
        {
            EntityId = GetVarint(fields, LayoutField("MsgGS2CLEntityStopMoveNotice", "EntityId", 1)),
            X = x,
            Y = y
        };
    }

    /// <summary>
    /// The march slot freed by <c>MsgGS2CLMarchRemoveNotice</c> (0x2794):
    /// the server's own "this army is home, the slot is reusable" signal,
    /// matching the MarchIndex carried by the create-march reply.
    /// </summary>
    public static ulong ParseMarchRemoveNotice(byte[] body) =>
        GetVarint(Parse(body), LayoutField("MsgGS2CLMarchRemoveNotice", "MarchIndex", 1));

    /// <summary>
    /// Decoded <c>MsgGS2CLStartMarchTimeDataNotice</c> (0x380B): the server's
    /// own start/end timestamps for one march entity — the authoritative
    /// busy-until bound the farm otherwise has to estimate.
    /// </summary>
    public sealed class StartMarchTimeData
    {
        public ulong MarchEntityId { get; init; }
        public ulong StartTime { get; init; }
        public ulong EndTime { get; init; }
    }

    public static StartMarchTimeData ParseStartMarchTimeDataNotice(byte[] body)
    {
        var fields = Parse(body);
        return new StartMarchTimeData
        {
            MarchEntityId = GetVarint(fields, LayoutField("MsgGS2CLStartMarchTimeDataNotice", "MarchEntityId", 2)),
            StartTime = GetVarint(fields, LayoutField("MsgGS2CLStartMarchTimeDataNotice", "StartTime", 3)),
            EndTime = GetVarint(fields, LayoutField("MsgGS2CLStartMarchTimeDataNotice", "EndTime", 4))
        };
    }

    /// <summary>The region id carried by <c>MsgG2CLIntoRegionNotice</c>.</summary>
    public static ulong ParseRegionId(byte[] body) =>
        GetVarint(Parse(body), LayoutField("MsgG2CLIntoRegionNotice", "RegionId", 1));

    // --------------------------------- helpers -------------------------------

    internal static byte[] Concat(params byte[][] parts)
    {
        var total = parts.Sum(part => part.Length);
        var joined = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            Array.Copy(part, 0, joined, offset, part.Length);
            offset += part.Length;
        }

        return joined;
    }

    /// <summary>Little-endian cursor over the binary entity blob of 0x298D.</summary>
    private struct SpanReader
    {
        private readonly byte[] _data;
        private int _offset;

        public SpanReader(byte[] data)
        {
            _data = data;
            _offset = 0;
        }

        public uint UInt32()
        {
            Take(4);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_offset, 4));
            _offset += 4;
            return value;
        }

        public ulong UInt64()
        {
            Take(8);
            var value = BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(_offset, 8));
            _offset += 8;
            return value;
        }

        /// <summary>Read a uint32 length prefix, rejecting values that overrun the blob as a ProtocolError (not OverflowException).</summary>
        public int UInt32Length()
        {
            var value = UInt32();
            if (value > (uint)(_data.Length - _offset))
                throw new ProtocolError("The entity blob has a field length that overruns the blob.");
            return (int)value;
        }

        public byte[] Bytes(int length)
        {
            if (length < 0)
                throw new ProtocolError("The entity blob has a negative field length.");
            Take(length);
            var slice = _data.AsSpan(_offset, length).ToArray();
            _offset += length;
            return slice;
        }

        private void Take(int count)
        {
            if (count > _data.Length - _offset)
                throw new ProtocolError("The entity blob ended in the middle of a record.");
        }
    }
}
