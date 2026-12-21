namespace FesticalDoomsday.Client.Updates;

/// <summary>
/// Every wire opcode this client sends or waits for, bound to the game's own
/// <c>Msgtype.MsgType</c> constant name. The Update Client flow resolves each
/// name against a fresh IL2CPP dump: a renumbering is followed automatically
/// (Pack/FrameReader translate by name), while a removed/renamed message
/// fails the update loudly here instead of installing an opcode table that
/// would silently desynchronise the connection.
/// Generated from the Protocol.cs constants and the compiled MsgType name
/// table; regenerate when a new Protocol opcode constant is added.
/// </summary>
public static class ProtocolBindings
{
    public sealed record Binding(string SymbolicName, string MsgTypeName, ushort CompiledValue);

    public static readonly IReadOnlyList<Binding> All = new Binding[]
    {
        new("Ping", "KMsgCl2GskeepLiveRequest", 0x2716),
        new("Pong", "KMsgGs2ClkeepLiveReply", 0x2717),
        new("CreateMarchRequest", "KMsgCl2GscreateMarchRequest", 0x278E),
        new("CreateMarchReply", "KMsgGs2ClcreateMarchReply", 0x278F),
        new("CarportEquipInfoNotice", "KMsgGs2ClcarportEquipInfoNotice", 0x3253),
        new("CarportVehicleBaseNotice", "KMsgGs2ClcarportVehicleBaseNotice", 0x3254),
        new("CarportVehicleAccessoriesNotice", "KMsgGs2ClcarportVehicleAccessoriesNotice", 0x3255),
        new("CarportBaseNotice", "KMsgGs2ClcarportBaseNotice", 0x3256),
        new("Move", "KMsgCl2GsmarchCommandRequest", 0x2790),
        new("EntityStopMoveNotice", "KMsgGs2ClentityStopMoveNotice", 0x2957),
        new("MoveAck", "KMsgGs2ClmarchCommandReply", 0x2791),
        new("Login", "KMsgCl2GsloginRequest", 0x279F),
        new("LoginAck", "KMsgGs2ClloginReply", 0x27A0),
        new("GuildAssistListRequest", "KMsgCl2GsguildAssistListRequest", 0x28DD),
        new("GuildAssistListReply", "KMsgGs2ClguildAssistListReply", 0x28DE),
        new("GuildAssistUpdateNotice", "KMsgGs2ClguildAssistUpdateNotice", 0x28DF),
        new("GuildAssistHelpOtherRequest", "KMsgCl2GsguildAssistHelpOtherRequest", 0x28E2),
        new("GuildAssistHelpOtherReply", "KMsgGs2ClguildAssistHelpOtherReply", 0x28E3),
        new("GuildGiftDataNotice", "KMsgGs2ClguildGiftDataNotice", 0x2981),
        new("GuildGiftInfoUpdateNotice", "KMsgGs2ClguildGiftInfoUpdateNotice", 0x2983),
        new("GuildGiftClaimRequest", "KMsgCl2GsguildGiftClaimRequest", 0x2984),
        new("GuildGiftClaimReply", "KMsgGs2ClguildGiftClaimReply", 0x2985),
        new("GuildGiftClaimAllRequest", "KMsgCl2GsguildGiftClaimAllRequest", 0x2986),
        new("GuildGiftClaimAllReply", "KMsgGs2ClguildGiftClaimAllReply", 0x2987),
        new("AllianceFortClaimRequest", "KMsgCl2GsguildCollectPlayerGuildResourceRequest", 0x2993),
        new("AllianceFortClaimReply", "KMsgGs2ClguildCollectPlayerGuildResourceReply", 0x2994),
        new("GuildTechDataNotice", "KMsgGs2ClguildTechDataNotice", 0x299C),
        new("GuildTechInfoRequest", "KMsgCl2GsguildTechInfoRequest", 0x299D),
        new("GuildTechInfoReply", "KMsgGs2ClguildTechInfoReply", 0x299E),
        new("GuildTechDonateRequest", "KMsgCl2GsguildTechDonateRequest", 0x299F),
        new("GuildTechDonateReply", "KMsgGs2ClguildTechDonateReply", 0x29A0),
        new("GuildTechRecommendNotice", "KMsgGs2ClguildTechRecommendNotice", 0x29A6),
        new("GuildTechDonateDataNotice", "KMsgGs2ClguildTechDonateDataNotice", 0x29B4),
        new("GuildTechDailyRefreshNotice", "KMsgGs2ClguildTechDailyRefreshNotice", 0x29B5),
        new("GuildTechInfoUpdateNotice", "KMsgGs2ClguildTechInfoUpdateNotice", 0x29CB),
        new("PlayerAllActivityNotice", "KMsgGs2ClplayerAllActivityNotice", 0x2922),
        new("PlayerActivityTaskUpdateNotice", "KMsgGs2ClplayerActivityTaskUpdateNotice", 0x2926),
        new("ActivityAllTaskRewardRequest", "KMsgCl2GsactivityAllTaskRewardRequest", 0x370C),
        new("ActivityAllTaskRewardReply", "KMsgGs2ClactivityAllTaskRewardReply", 0x370D),
        new("NewMallAllActivityTaskDataNotify", "KMsgGs2ClnewMallAllActivityTaskDataNotify", 0x308F),
        new("NewMallActivityTaskDataNotify", "KMsgGs2ClnewMallActivityTaskDataNotify", 0x3090),
        new("NewMallFetchTaskRewardRequest", "KMsgCl2GsnewMallFetchTaskRewardRequest", 0x3094),
        new("NewMallFetchTaskRewardReply", "KMsgGs2ClnewMallFetchTaskRewardReply", 0x3095),
        new("NewMallFetchAllTaskRewardRequest", "KMsgCl2GsnewMallFetchAllTaskRewardRequest", 0x3741),
        new("NewMallFetchAllTaskRewardReply", "KMsgGs2ClnewMallFetchAllTaskRewardReply", 0x3742),
        new("PlayerBaseNotice", "KMsgGs2ClplayerBaseNotice", 0x2713),
        new("MailNewNotice", "KMsgGs2ClmailNewNotice", 0x2787),
        new("GuildJoinNotice", "KMsgGs2ClguildJoinNotice", 0x2744),
        new("GuildQuitNotice", "KMsgGs2ClguildQuitNotice", 0x2745),
        new("GuildJoinRequest", "KMsgCl2GsguildJoinRequest", 0x2746),
        new("GuildJoinReply", "KMsgGs2ClguildJoinReply", 0x2747),
        new("GuildQuitRequest", "KMsgCl2GsguildQuitRequest", 0x2748),
        new("GuildQuitReply", "KMsgGs2ClguildQuitReply", 0x2749),
        new("GuildBaseInfoRequest", "KMsgCl2GsguildBaseInfoRequest", 0x2740),
        new("GuildBaseInfoReply", "KMsgGs2ClguildBaseInfoReply", 0x2741),
        new("AllArmyNotice", "KMsgGs2ClallArmyNotice", 0x2711),
        new("AllHeroNotice", "KMsgGs2ClallHeroNotice", 0x277E),
        new("UpdateHeroNotice", "KMsgGs2ClupdateHeroNotice", 0x277F),
        new("HeroAttrNotice", "KMsgGs2ClheroAttrNotice", 0x281B),
        new("AllItemNotice", "KMsgGs2ClallItemNotice", 0x2780),
        new("ItemUseRequest", "KMsgCl2GsitemUseRequest", 0x2781),
        new("ItemUseReply", "KMsgGs2ClitemUseReply", 0x2782),
        new("UpdateItemNotice", "KMsgGs2ClupdateItemNotice", 0x2783),
        new("GuildSearchRequest", "KMsgCl2GsguildSearchRequest", 0x275F),
        new("GuildSearchReply", "KMsgGs2ClguildSearchReply", 0x2760),
        new("GuildRecommendListRequest", "KMsgCl2GsrecommendGuildListRequest", 0x2761),
        new("GuildRecommendListReply", "KMsgGs2ClrecommendGuildListReply", 0x2762),
        new("LsLoginReq", "KMsgCl2LsloginRequest", 0x279D),
        new("LsLoginReply", "KMsgLs2ClloginReply", 0x279E),
        new("EatChickenIntoInstanceRequest", "KMsgCl2GsintoEatChickenInstanceRequest", 0x30B0),
        new("EatChickenIntoInstanceReply", "KMsgGs2ClintoEatChickenInstanceReply", 0x30B1),
        new("EatChickenGameWaitStartNotice", "KMsgGs2CleatChickenGameWaitStartNotice", 0x30C5),
        new("EatChickenGameDataNotice", "KMsgGs2CleatChickenGameDataNotice", 0x30C6),
        new("EatChickenGameEndDataNotice", "KMsgGs2CleatChickenGameEndDataNotice", 0x30C7),
        new("EatChickenPairingSucceedNotice", "KMsgGs2CleatChickenPairingSucceedNotice", 0x30D4),
        new("EatChickenPairingInfoRequest", "KMsgCl2GseatChickenPairingInfoRequest", 0x30D5),
        new("EatChickenPairingInfoReply", "KMsgGs2CleatChickenPairingInfoReply", 0x30D6),
        new("EatChickenPairingRegisterRequest", "KMsgCl2GseatChickenPairingRegisterRequest", 0x30D7),
        new("EatChickenPairingRegisterReply", "KMsgGs2CleatChickenPairingRegisterReply", 0x30D8),
        new("EatChickenDataNotice", "KMsgGs2CleatChickenDataNotice", 0x30D0),
        new("EatChickenPlayerDeadNotice", "KMsgGs2CleatChickenPlayerDeadNotice", 0x30E5),
        new("EatChickenPairingFailedNotice", "KMsgGs2CleatChickenPairingFailedNotice", 0x30FB),
        new("EatChickenLeaveRequest", "KMsgCl2GseatChickenLeaveRequest", 0x30F8),
        new("EatChickenLeaveReply", "KMsgGs2CleatChickenLeaveReply", 0x30F9),
        new("ChickenTurntableNotice", "KMsgGs2ClplayerActivityChickenTurntableNotice", 0x30AA),
        new("ChickenTurntableRequest", "KMsgCl2GsactivityChickenTurntableRequest", 0x30AB),
        new("ChickenTurntableReply", "KMsgCl2GsactivityChickenTurntableReply", 0x30AC),
        new("CarriageCreateRequest", "KMsgCl2GscreateCarriageRequest", 0x2A6C),
        new("CarriageCreateReply", "KMsgGs2ClcreateCarriageReply", 0x2A6D),
        new("CarriageCapacityRequest", "KMsgCl2GsgetCarriageCapacityRequest", 0x2A6E),
        new("CarriageCapacityReply", "KMsgGs2ClgetCarriageCapacityReply", 0x2A6F),
        new("CarriageRemoveNotice", "KMsgGs2ClcarriageRemoveNotice", 0x2A70),
        new("SyncEntitiesNotice", "KMsgGs2ClsyncEntitiesDataNotice", 0x298D),
        new("SyncEntitiesRemoveNotice", "KMsgGs2ClsyncEntitiesDataRemoveNotice", 0x298E),
        new("IntoRegionNotice", "KMsgG2ClintoRegionNotice", 0x2BBB),
        new("ViewMap", "KMsgCl2GsviewMapRequest", 0x2797),
        new("ViewMapReply", "KMsgGs2ClviewMapReply", 0x2798),
        new("MapSearchRequest", "KMsgCl2GsmapSearchRequest", 0x28FE),
        new("MapSearchReply", "KMsgGs2ClmapSearchReply", 0x28FF),
        new("ViewCellEntityCount", "KMsgCl2GsviewCellEntityCountRequest", 0x315E),
        new("GridEntityInfo", "KMsgCl2GsgetGridEntityInfoRequest", 0x3A8D),
        new("GetEntityBaseData", "KMsgCl2GsgetEntityBaseDataRequest", 0x295D),
        new("GetMarchTargetData", "KMsgCl2GsgetMarchTargetDataRequest", 0x2966),
        new("CityInfoRequest", "KMsgCl2GscityInfoRequest", 0x272B),
        new("CityInfoReply", "KMsgGs2ClcityInfoReply", 0x272C),
        new("CityBuildQueueNotice", "KMsgGs2ClcityBuildQueueNotice", 0x272D),
        new("CityUpgradeRequest", "KMsgCl2GscityUpgradeBuidlingRequest", 0x2730),
        new("CityUpgradeReply", "KMsgGs2ClcityUpgradeBuidlingReply", 0x2731),
        new("CityBuildingUpdateNotice", "KMsgGs2ClcityBuildingUpdateNotice", 0x2732),
        new("CityCreateBuildingRequest", "KMsgCl2GscityCreateBuildingRequest", 0x272E),
        new("CityCreateBuildingReply", "KMsgGs2ClcityCreateBuildingReply", 0x272F),
        new("ResearchRequest", "KMsgCl2GsresearchRequest", 0x28B8),
        new("ResearchReply", "KMsgGs2ClresearchnReply", 0x28B9),
        new("AllTechNotice", "KMsgGs2ClallTechNotice", 0x28C0),
        new("DealResearchRequest", "KMsgCl2GsdealResearchRequest", 0x28C2),
        new("DealResearchReply", "KMsgGs2CldealResearchReply", 0x28C3),
        new("KingdomBuffMainInfoRequest", "KMsgCl2GskingdomBuffMainInfoRequest", 0x2B02),
        new("KingdomBuffMainInfoReply", "KMsgGs2ClkingdomBuffMainInfoReply", 0x2B03),
        new("RefineryNotice", "KMsgS2CltroopEquipFarmNotice", 0x3902),
        new("RefineryQueryRequest", "KMsgCl2GstroopEquipFarmQueryRequest", 0x3903),
        new("RefineryQueryReply", "KMsgGs2CltroopEquipFarmQueryReply", 0x3904),
        new("RefineryPlantRequest", "KMsgCl2GstroopEquipFarmPlantRequest", 0x3905),
        new("RefineryPlantReply", "KMsgGs2CltroopEquipFarmPlantReply", 0x3906),
        new("RefineryHarvestRequest", "KMsgCl2GstroopEquipFarmHarvestRequest", 0x3907),
        new("RefineryHarvestReply", "KMsgGs2CltroopEquipFarmHarvestReply", 0x3908),
        new("RefineryUplevRequest", "KMsgCl2GstroopEquipFarmUplevRequest", 0x3909),
        new("RefineryUplevReply", "KMsgGs2CltroopEquipFarmUplevReply", 0x390A),
        new("RefineryGetBagResRequest", "KMsgCl2GstroopEquipFarmGetBagResRequest", 0x3911),
        new("RefineryGetBagResReply", "KMsgGs2CltroopEquipFarmGetBagResReply", 0x3912),
        new("RefineryEventNotice", "KMsgS2CltroopEquipFarmEventNotice", 0x3962),
        new("EnterGame", "KMsgCl2GsenterGameRequest", 0x27A1),
        new("EnterGameReply", "KMsgGs2ClenterGameReply", 0x27A2),
        new("NoviceRecord", "KMsgCl2GsnoviceRecordRequest", 0x2C96),
        new("NoviceRecordAck", "KMsgGs2ClnoviceRecordReply", 0x2C97),
        new("CompressPackage", "KMsgGs2ClcompressPackage", 0x04B3),
        new("GuildBldgList", "KMsgCl2GsguildBuildingListRequest", 0x2870),
        new("GuildCapture", "KMsgGs2ClguildCaptrueActiveBuildingNotice", 0x2EEF),
    };

    /// <summary>
    /// The raw opcodes <c>Protocol.StartupBurst</c> fires after login: ordinary
    /// client requests (guild/mail/pet/arena info lists) the real client sends
    /// while its UI builds. They are not <see cref="All"/> — the burst is
    /// decorative, so a missing name must not fail an update — but they take
    /// part in the same compiled↔runtime opcode translation as every other
    /// binding, so a renumbering cannot silently point the burst at different
    /// messages. Values/names are the compiled MsgType table at the time of
    /// writing (three came from a newer client than the compiled table).
    /// </summary>
    public static readonly IReadOnlyList<Binding> BurstBindings = new Binding[]
    {
        new("Burst3810", "KMsgCl2GsguildAnnListRequest", 0x3810),
        new("Burst35F2", "KMsgCl2GsnewbieUpgradeNoraGetProfileRequest", 0x35F2),
        new("Burst3559", "KMsgCl2GsmergeFruitRequest", 0x3559),
        new("Burst3753", "KMsgCl2GsnewbieChessBoardQueryChestClaimRequest", 0x3753),
        new("Burst34BA", "KMsgCl2GsrichManGuildLockPlayerDataRequest", 0x34BA),
        new("Burst3570", "KMsgCl2GspetTrainInfoRequest", 0x3570),
        new("Burst3595", "KMsgCl2GspetHuntHuntInfoRequest", 0x3595),
        new("Burst2949", "KMsgCl2GsmileStoneInfoRequest", 0x2949),
        new("Burst3D26", "KMsgCl2Gsks11BattleStageInfoRequest", 0x3D26),
        new("Burst382E", "KMsgCl2GsheroIllustratedListRequest", 0x382E),
        new("Burst39F9", "KMsgCl2GsheroRecycleInfoRequest", 0x39F9),
        new("Burst2752", "KMsgCl2GsguildQueryRequest", 0x2752),
        new("Burst274A", "KMsgCl2GsguildListApplicantRequest", 0x274A),
        new("Burst2991", "KMsgCl2GsguildQueryPlayerGuildResourceRequest", 0x2991),
        new("Burst2C7F", "KMsgCl2GsguildTrapInfoRequest", 0x2C7F),
        new("Burst2C7B", "KMsgCl2GsguildTrapPlayerInfoRequest", 0x2C7B),
        new("Burst2E90", "KMsgCl2GsguildBuildingExtendDataRequest", 0x2E90),
        new("Burst32D2", "KMsgCl2GsguildAssistanceResInfoRequest", 0x32D2),
        new("Burst3D8E", "KMsgCl2GsguildAutoBuildDataRequest", 0x3D8E),
        new("Burst3AF8", "KMsgCl2GsvirtualContactGetMomentsRequest", 0x3AF8),
        new("Burst2CB8", "KMsgCl2GsactivityConfigRequest", 0x2CB8),
        new("Burst31D0", "KMsgCl2GsguildDerbyLockGuildDataRequest", 0x31D0),
        new("Burst31DF", "KMsgCl2GspopulationBuildProductionMaterialInfoRequest", 0x31DF),
        new("Burst2F66", "KMsgCl2GslocalArenaLiteTopRankRequest", 0x2F66),
        new("Burst3D0A", "KMsgCl2GswarThemeQueryInfoRequest", 0x3D0A),
        new("Burst2B0D", "KMsgCl2GskingdomListInfoRequest", 0x2B0D),
        new("Burst32F9", "KMsgCl2GsfreeArenaMainUiRequest", 0x32F9),
        new("Burst3337", "KMsgCl2GsfreeArenaGradeOnceRewardInfoRequest", 0x3337),
        new("Burst2CCF", "KMsgCl2GssoloArcadeChapterInfoRequest", 0x2CCF),
        new("Burst2C1F", "KMsgCl2GssoloArcadeLevelListRequest", 0x2C1F),
        new("Burst359F", "KMsgCl2GspetRaidGameplayInfoRequest", 0x359F),
        new("Burst28EF", "KMsgCl2GscollectInfoRequest", 0x28EF),
        new("Burst311E", "KMsgCl2GsmiscNewMarchingQueueDataRequest", 0x311E),
        new("Burst2CE3", "KMsgCl2GsguildMileStoneInfoRequest", 0x2CE3),
        new("Burst33FC", "KMsgCl2GscitySurvivorInfoListRequest", 0x33FC),
        new("Burst379D", "KMsgCl2GsmallGiveSendLogDataRequest", 0x379D),
        new("Burst32F4", "KMsgCl2GsfreeArenaLiteTopRankRequest", 0x32F4),
        new("Burst3A42", "KMsgCl2GsplayerQueryNationByIpRequest", 0x3A42),
        new("Burst2AE9", "KMsgCl2GskingManagerInfoRequest", 0x2AE9),
        new("Burst280B", "KMsgCl2GskillRequest", 0x280B),
        new("Burst280F", "KMsgCl2GsbattleStatisticsRequest", 0x280F),
        new("Burst36B5", "KMsgCl2GssocialLikeMyProfileRequest", 0x36B5),
        new("Burst36F4", "KMsgCl2GssocialLikeVisitLogRequest", 0x36F4),
        new("Burst2D9D", "KMsgCl2GsindividualTitleMainRequest", 0x2D9D),
        new("Burst2CDE", "KMsgCl2GstdserverVersionRequest", 0x2CDE),
        new("Burst3224", "KMsgCl2GsteamBargainActivityDataRequest", 0x3224),
    };

    /// <summary>
    /// Compare the extracted MsgType table (opcode -> name) with the compiled
    /// bindings. Returns a human-readable problem per drifted binding.
    /// </summary>
    public static List<string> Validate(IReadOnlyDictionary<int, string> extracted)
    {
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in extracted)
            byName.TryAdd(pair.Value, pair.Key);

        var problems = new List<string>();
        foreach (var binding in All)
        {
            if (!byName.TryGetValue(binding.MsgTypeName, out var value))
                problems.Add($"{binding.SymbolicName} ({binding.MsgTypeName}) is missing from the new MsgType table.");
            else if (value != binding.CompiledValue)
                problems.Add($"{binding.SymbolicName} ({binding.MsgTypeName}) changed from 0x{binding.CompiledValue:X4} to 0x{value:X4}.");
        }

        return problems;
    }
}
