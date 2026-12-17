namespace FesticalDoomsday.Client.Updates;

/// <summary>
/// The parts of the game's wire structure this client depends on, as the
/// compiled defaults taken from the current game client. The Update Client
/// flow compares a fresh dump against this registry: every registered field
/// and enum member is consumed through the runtime layout, so renumbering is
/// followed automatically and only the names must survive — a renamed or
/// removed structure fails the update loudly instead of letting the client
/// desynchronise silently after a game update.
/// </summary>
public static class ProtocolLayoutRegistry
{
    /// <summary>Messages that make up the account connection (LoginServer + GameServer).</summary>
    public static readonly IReadOnlyList<string> ConnectionMessages =
    [
        "MsgCL2LSLoginRequest",
        "MsgLS2CLLoginReply",
        "MsgCL2GSLoginRequest",
        "MsgGS2CLLoginReply",
        "MsgCL2GSEnterGameRequest",
        "MsgCL2GSNoviceRecordRequest",
        "MsgGS2CLNoviceRecordReply",
        "NetAddress"
    ];

    /// <summary>
    /// Connection fields (message -> field name -> compiled default number).
    /// Consumed at runtime via the layout file, so a renumbering is adapted
    /// automatically; a renamed/removed field still fails the update.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> ConnectionFields =
        new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
        {
            ["MsgCL2LSLoginRequest"] = new Dictionary<string, int>
            {
                ["Account"] = 3, ["WebSession"] = 4, ["StrMacAddress"] = 5, ["Language"] = 6,
                ["AreaId"] = 7, ["GameId"] = 8, ["CampId"] = 9, ["Udid"] = 10,
                ["BeManagedId"] = 11, ["AiRobot"] = 12
            },
            ["MsgLS2CLLoginReply"] = new Dictionary<string, int>
            {
                ["PlayerId"] = 1, ["NetAddress"] = 2, ["LoginSession"] = 3, ["ServerVersion"] = 4,
                ["KingdomId"] = 5, ["Country"] = 7, ["ErrorCode"] = 99
            },
            ["MsgCL2GSLoginRequest"] = new Dictionary<string, int>
            {
                ["PlayerId"] = 1, ["Account"] = 2, ["LoginSession"] = 3, ["Udid"] = 9,
                ["ClientVersion"] = 10
            },
            ["MsgGS2CLLoginReply"] = new Dictionary<string, int>
            {
                ["ServerVersion"] = 3, ["ErrorCode"] = 99
            },
            ["MsgCL2GSEnterGameRequest"] = new Dictionary<string, int>
            {
                ["Mac"] = 1
            },
            ["MsgCL2GSNoviceRecordRequest"] = new Dictionary<string, int>
            {
                ["GuideId"] = 1
            },
            ["MsgGS2CLNoviceRecordReply"] = new Dictionary<string, int>
            {
                ["GuideId"] = 1, ["ErrorCode"] = 99
            },
            ["NetAddress"] = new Dictionary<string, int>
            {
                ["Port"] = 1, ["Ip"] = 2
            }
        };

    /// <summary>
    /// Load-bearing fields outside the connection path (message -> field ->
    /// compiled default). Every one of these is consumed through the runtime
    /// layout (`LayoutField`), so a renumbering is followed automatically and
    /// only existence is validated — a renamed/removed field fails the update
    /// loudly instead of letting the client desynchronise silently. This is
    /// the complete set of (message, field) pairs the builders/parsers read
    /// through the layout; keep it in sync when adding a new `LayoutField`
    /// call site.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> FollowedFields =
        new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
        {
            ["MsgGS2CLPlayerBaseNotice"] = new Dictionary<string, int>
            {
                ["PlayerId"] = 1, ["Name"] = 2, ["Level"] = 3, ["Oil"] = 8,
                ["Food"] = 14, ["Wood"] = 15, ["Steel"] = 16, ["Power"] = 19
            },
            ["MsgCL2GSCityUpgradeBuidlingRequest"] = new Dictionary<string, int>
            {
                ["BuildingId"] = 1, ["QueueIndex"] = 2, ["Fast"] = 3
            },
            ["MsgGS2CLCityUpgradeBuidlingReply"] = new Dictionary<string, int>
            {
                ["BuildingId"] = 1, ["ErrorCode"] = 99
            },
            ["MsgGS2CLKingdomBuffMainInfoReply"] = new Dictionary<string, int>
            {
                ["ErrorCode"] = 1, ["CurBuffId"] = 2, ["ExpireTime"] = 3, ["CdTime"] = 4
            },
            ["GuildGiftInfo"] = new Dictionary<string, int>
            {
                ["UniqueId"] = 1, ["GiftId"] = 2, ["IsClaimed"] = 3, ["ExpiredTime"] = 4
            },
            ["MsgCL2GSGuildGiftClaimRequest"] = new Dictionary<string, int>
            {
                ["Type"] = 1, ["UniqueId"] = 2
            },
            ["MsgGS2CLGuildGiftClaimReply"] = new Dictionary<string, int>
            {
                ["UniqueId"] = 1, ["Type"] = 2, ["ErrorCode"] = 99
            },
            ["MsgCL2GSGuildGiftClaimAllRequest"] = new Dictionary<string, int>
            {
                ["Type"] = 1
            },
            ["MsgGS2CLGuildGiftClaimAllReply"] = new Dictionary<string, int>
            {
                ["UpdateGiftInfos"] = 1, ["Type"] = 2, ["ErrorCode"] = 99
            },
            ["MsgCL2GSGuildCollectPlayerGuildResourceRequest"] = new Dictionary<string, int>(),
            ["MsgGS2CLGuildCollectPlayerGuildResourceReply"] = new Dictionary<string, int>
            {
                ["Resources"] = 1, ["ErrorCode"] = 99
            },
            ["MsgCL2GSActivityAllTaskRewardRequest"] = new Dictionary<string, int>
            {
                ["ActivityId"] = 1, ["SubId"] = 2, ["TaskId"] = 10
            },
            ["MsgGS2CLActivityAllTaskRewardReply"] = new Dictionary<string, int>
            {
                ["ActivityId"] = 1, ["SubId"] = 2, ["TaskId"] = 10, ["ErrorCode"] = 99
            },
            ["MsgCL2GSNewMallFetchAllTaskRewardRequest"] = new Dictionary<string, int>
            {
                ["ActivityId"] = 1
            },
            ["MsgGS2CLNewMallFetchAllTaskRewardReply"] = new Dictionary<string, int>
            {
                ["ActivityId"] = 1, ["ErrorCode"] = 99
            },
            ["MsgCL2GSNewMallFetchTaskRewardRequest"] = new Dictionary<string, int>
            {
                ["ActivityId"] = 1, ["TaskId"] = 2
            },
            ["MsgGS2CLNewMallFetchTaskRewardReply"] = new Dictionary<string, int>
            {
                ["ActivityId"] = 1, ["TaskId"] = 2, ["ErrorCode"] = 99
            },
            ["MsgCL2GSGuildTechInfoRequest"] = new Dictionary<string, int>
            {
                ["TechId"] = 1
            },
            ["MsgGS2CLGuildTechInfoReply"] = new Dictionary<string, int>
            {
                ["TechId"] = 1, ["Info"] = 2, ["ErrorCode"] = 99
            },
            ["MsgCL2GSGuildTechDonateRequest"] = new Dictionary<string, int>
            {
                ["TechId"] = 1, ["Level"] = 2, ["IsUseGem"] = 3, ["IsSkill"] = 4, ["UseNorDonateCnt"] = 5
            },
            ["MsgGS2CLGuildTechDonateReply"] = new Dictionary<string, int>
            {
                ["TechId"] = 1, ["Rate"] = 2, ["DonateInfo"] = 3, ["TechInfo"] = 4, ["SkillInfo"] = 5,
                ["DailyValue"] = 6, ["RealUseNorDonateCnt"] = 7, ["ErrorCode"] = 99
            },
            ["MsgGS2CLGuildTechDataNotice"] = new Dictionary<string, int>
            {
                ["Data"] = 1
            },
            ["GuildTechData"] = new Dictionary<string, int>
            {
                ["TechInfos"] = 1, ["RecommandTechId"] = 2, ["DailyVal"] = 3, ["ResearchTechId"] = 4,
                ["ResearchCompleteTime"] = 5, ["TechSkillInfos"] = 6, ["RecommandRecharge"] = 7,
                ["UsingSkillTechId"] = 8, ["SkillEndTime"] = 9
            },
            ["GuildTechInfo"] = new Dictionary<string, int>
            {
                ["Level"] = 1, ["Points"] = 2
            },
            ["GuildTechSkillInfo"] = new Dictionary<string, int>
            {
                ["Energy"] = 1, ["CdEndTime"] = 2
            },
            ["MsgGS2CLGuildTechDonateDataNotice"] = new Dictionary<string, int>
            {
                ["Data"] = 1
            },
            ["MsgGS2CLGuildTechDailyRefreshNotice"] = new Dictionary<string, int>
            {
                ["Data"] = 1, ["DailyValue"] = 2
            },
            ["GuildTechDonateInfo"] = new Dictionary<string, int>
            {
                ["AdvDonateCnt"] = 1, ["NorDonateLeftCnt"] = 2, ["NorDonateStartTime"] = 3
            },
            ["MsgGS2CLGuildTechRecommendNotice"] = new Dictionary<string, int>
            {
                ["TechId"] = 1, ["IsSkill"] = 2
            },
            ["MsgGS2CLGuildTechInfoUpdateNotice"] = new Dictionary<string, int>
            {
                ["TechId"] = 1, ["TechInfo"] = 2, ["SkillInfo"] = 3, ["CurResearchTechId"] = 4,
                ["CompleteTime"] = 5, ["CurActiveSkill"] = 6, ["SkillEndTime"] = 7
            },
            ["MsgGS2CLCreateMarchReply"] = new Dictionary<string, int>
            {
                ["March"] = 1, ["RegionId"] = 2, ["ErrorCode"] = 99
            },
            ["MarchData"] = new Dictionary<string, int>
            {
                ["MarchIndex"] = 1, ["EntityId"] = 3
            },
            ["MsgGS2CLMarchRemoveNotice"] = new Dictionary<string, int>
            {
                ["MarchIndex"] = 1, ["RegionId"] = 2
            },
            ["MsgGS2CLStartMarchTimeDataNotice"] = new Dictionary<string, int>
            {
                ["RegionId"] = 1, ["MarchEntityId"] = 2, ["StartTime"] = 3, ["EndTime"] = 4
            },
            ["MsgCL2GSCreateMarchRequest"] = new Dictionary<string, int>
            {
                ["Command"] = 1, ["Army"] = 2, ["RegionId"] = 3, ["VehicleId"] = 6
            },
            ["MsgGS2CLCarportVehicleBaseNotice"] = new Dictionary<string, int>
            {
                ["VehicleInfo"] = 1
            },
            ["CarportVehicleData"] = new Dictionary<string, int>
            {
                ["ShowVehicleId"] = 1, ["VehicleInfo"] = 10
            },
            ["CarportVehicleEntryData"] = new Dictionary<string, int>
            {
                ["VehicleId"] = 1, ["VehicleEquip"] = 2
            },
            ["MsgGS2CLCarportBaseNotice"] = new Dictionary<string, int>
            {
                ["CarportData"] = 1
            },
            ["CarportData"] = new Dictionary<string, int>
            {
                ["CarportLvl"] = 1, ["CarportExp"] = 2, ["IsFuncOpen"] = 5
            },
            ["MsgGS2CLCityInfoReply"] = new Dictionary<string, int>
            {
                ["Map"] = 1, ["Queue"] = 2, ["ErrorCode"] = 99
            },
            ["TaskData"] = new Dictionary<string, int>
            {
                ["TaskId"] = 1, ["Status"] = 2, ["Value"] = 3
            },
            ["BuildingInfo"] = new Dictionary<string, int>
            {
                ["Id"] = 1, ["Type"] = 2, ["Level"] = 3, ["Position"] = 4, ["Status"] = 5, ["Index"] = 8
            },
            ["MsgCL2GSCityCreateBuildingRequest"] = new Dictionary<string, int>
            {
                ["ConstructionType"] = 1, ["Coord"] = 2, ["QueueIndex"] = 3
            },
            ["MsgGS2CLCityCreateBuildingReply"] = new Dictionary<string, int>
            {
                ["ConstructionType"] = 1, ["BuildingId"] = 2, ["ErrorCode"] = 99
            },
            ["CityCoord"] = new Dictionary<string, int>
            {
                ["X"] = 1, ["Y"] = 2
            },
            ["MsgCL2GSResearchRequest"] = new Dictionary<string, int>
            {
                ["TechId"] = 1
            },
            ["MsgGS2CLResearchnReply"] = new Dictionary<string, int>
            {
                ["ErrorCode"] = 99
            },
            ["MsgCL2GSDealResearchRequest"] = new Dictionary<string, int>(),
            ["MsgGS2CLDealResearchReply"] = new Dictionary<string, int>
            {
                ["Info"] = 1, ["ErrorCode"] = 99
            },
            ["MsgGS2CLAllTechNotice"] = new Dictionary<string, int>
            {
                ["Infos"] = 1, ["Work"] = 2
            },
            ["MsgGS2CLUpdateHeroNotice"] = new Dictionary<string, int>
            {
                ["Info"] = 1
            },
            ["MsgGS2CLHeroAttrNotice"] = new Dictionary<string, int>
            {
                ["HeroId"] = 1, ["Attr"] = 2, ["Id"] = 3, ["Value"] = 4
            },
            ["MsgGS2CLMailNewNotice"] = new Dictionary<string, int>
            {
                ["Mail"] = 1
            },
            ["MailInfo"] = new Dictionary<string, int>
            {
                ["Id"] = 1, ["Content"] = 7, ["Ress"] = 8
            },
            ["ReportCollectContent"] = new Dictionary<string, int>
            {
                ["Pos"] = 2, ["EntityType"] = 3, ["UnionRes"] = 6
            },
            ["MailRes"] = new Dictionary<string, int>
            {
                ["Ress"] = 2
            },
            ["ResourceSet"] = new Dictionary<string, int>
            {
                ["Res"] = 1
            },
            ["Resource"] = new Dictionary<string, int>
            {
                ["ResType"] = 1, ["SubType"] = 2, ["Value"] = 3
            },
            ["MsgCL2GSTroopEquipFarmQueryRequest"] = new Dictionary<string, int>
            {
                ["TargetPlayerId"] = 1, ["TargetKingdomId"] = 2
            },
            ["MsgGS2CLTroopEquipFarmQueryReply"] = new Dictionary<string, int>
            {
                ["OnlineInfo"] = 1, ["ErrorCode"] = 99
            },
            ["TroopEquipFarmOlineInfo"] = new Dictionary<string, int>
            {
                ["FarmInfo"] = 1, ["PlayerData"] = 2
            },
            ["TroopEquipFarmGsPlayerData"] = new Dictionary<string, int>
            {
                ["Open"] = 1
            },
            ["MsgCL2GSTroopEquipFarmPlantRequest"] = new Dictionary<string, int>
            {
                ["Lands"] = 1, ["IsAuto"] = 2
            },
            ["MsgGS2CLTroopEquipFarmPlantReply"] = new Dictionary<string, int>
            {
                ["Lands"] = 1, ["IsAuto"] = 2, ["FarmInfo"] = 3, ["ErrorCode"] = 99
            },
            ["TroopEquipFarmLandPlant"] = new Dictionary<string, int>
            {
                ["LandId"] = 1, ["SeedId"] = 2
            },
            ["MsgCL2GSTroopEquipFarmHarvestRequest"] = new Dictionary<string, int>
            {
                ["AutoHarvest"] = 1, ["ToBag"] = 2
            },
            ["MsgGS2CLTroopEquipFarmHarvestReply"] = new Dictionary<string, int>
            {
                ["FarmInfo"] = 1, ["Awards"] = 2, ["AutoHarvest"] = 4, ["ToBag"] = 5, ["ErrorCode"] = 99
            },
            ["MsgGS2CLTroopEquipFarmGetBagResReply"] = new Dictionary<string, int>
            {
                ["FarmInfo"] = 1, ["Awards"] = 2, ["ErrorCode"] = 99
            },
            ["MsgGS2CLTroopEquipFarmUplevReply"] = new Dictionary<string, int>
            {
                ["FarmInfo"] = 1, ["ErrorCode"] = 99
            },
            ["TroopEquipFarmInfo"] = new Dictionary<string, int>
            {
                ["FarmBase"] = 1, ["FarmBag"] = 2
            },
            ["TroopEquipFarmBase"] = new Dictionary<string, int>
            {
                ["Exp"] = 1, ["Level"] = 2, ["DailySeeds"] = 3, ["DailyResetTime"] = 4,
                ["LandInfo"] = 5, ["SettingInfo"] = 6
            },
            ["TroopEquipFarmCropLandInfo"] = new Dictionary<string, int>
            {
                ["CropLands"] = 1
            },
            ["TroopEquipFarmCropLand"] = new Dictionary<string, int>
            {
                ["LandId"] = 1, ["Crop"] = 2, ["PrivilegeEndTime"] = 6, ["RewardId"] = 7
            },
            ["TroopEquipFarmCrop"] = new Dictionary<string, int>
            {
                ["SeedId"] = 1, ["CropId"] = 2, ["HarvestTime"] = 4
            },
            ["TroopEquipFarmSeed"] = new Dictionary<string, int>
            {
                ["SeedId"] = 1, ["SeedNum"] = 2, ["Source"] = 3
            },
            ["TroopEquipFarmBag"] = new Dictionary<string, int>
            {
                ["Seeds"] = 1, ["Awards"] = 2, ["Effects"] = 3
            },
            ["TroopEquipFarmEffect"] = new Dictionary<string, int>
            {
                ["Type"] = 1, ["Num"] = 2
            },
            ["TroopEquipFarmSettingInfo"] = new Dictionary<string, int>
            {
                ["AutoHarvest"] = 1, ["AutoSeeds"] = 2, ["AutoManures"] = 3, ["Step"] = 4
            },
            ["MsgS2CLTroopEquipFarmNotice"] = new Dictionary<string, int>
            {
                ["Prop"] = 1
            },
            ["TroopEquipFarmProp"] = new Dictionary<string, int>
            {
                ["OnlineInfo"] = 1, ["FarmInfo"] = 2, ["GsData"] = 3
            },
            ["ArmyData"] = new Dictionary<string, int> { ["Hero1"] = 1, ["Hero2"] = 2, ["InitTroops"] = 3, ["Hero1Level"] = 4, ["Hero1IsAwaken"] = 5, ["Hero2Level"] = 6, ["Hero2IsAwaken"] = 7, ["CurrentTroops"] = 8, ["Hero1SkinId"] = 23, ["Hero2SkinId"] = 24, ["Hero1InitBattlePower"] = 25, ["Hero2InitBattlePower"] = 26 },
            ["ArmyDataClientInitTroops"] = new Dictionary<string, int> { ["InitTroops"] = 1 },
            ["BuildQueueInfo"] = new Dictionary<string, int> { ["Works"] = 1, ["OnceOpenSecond"] = 2 },
            ["BuildWorkInfo"] = new Dictionary<string, int>
            {
                ["Id"] = 1, ["BuildingId"] = 2, ["StartTime"] = 3, ["EndTime"] = 4,
                ["ExpiredTime"] = 5, ["WorkTime"] = 6, ["Ress"] = 7, ["BuyNum"] = 8
            },
            ["CarriageCapacityData"] = new Dictionary<string, int> { ["CarriageSendCount"] = 2, ["CarriageReceiveCount"] = 3, ["PlayerId"] = 4, ["TradingPostLevel"] = 5 },
            ["CarriageCapacityInfo"] = new Dictionary<string, int> { ["Datas"] = 1 },
            ["CarriageDetailedData"] = new Dictionary<string, int> { ["MarchIndex"] = 1, ["EntityId"] = 3, ["Tax"] = 5, ["Resource"] = 6 },
            ["CityInfo"] = new Dictionary<string, int> { ["Buildings"] = 1 },
            ["GuildAssistDetail"] = new Dictionary<string, int> { ["PlayerId"] = 1, ["Item"] = 2, ["CompleteAssists"] = 3, ["WaitAssists"] = 4, ["MaxTimes"] = 5, ["HelpedTimes"] = 10, ["IsHelped"] = 11 },
            ["GuildAssistItem"] = new Dictionary<string, int> { ["Type"] = 1, ["Id"] = 2, ["Level"] = 3, ["Param"] = 4 },
            ["GuildBriefData"] = new Dictionary<string, int> { ["GuildId"] = 1, ["Name"] = 2, ["ShortName"] = 3 },
            ["GuildGiftData"] = new Dictionary<string, int> { ["GuildGiftInfos"] = 2, ["NormalGiftInfos"] = 3, ["RareGiftInfos"] = 4 },
            ["GuildSearchCondition"] = new Dictionary<string, int> { ["RangeType"] = 1, ["Name"] = 3 },
            ["HeroInfo"] = new Dictionary<string, int> { ["HeroId"] = 1, ["HeroLv"] = 2, ["Star"] = 3, ["Exp"] = 5, ["CreateTime"] = 9, ["IsAwaken"] = 18, ["HeroSkinId"] = 22, ["HeroBattlePower"] = 25 },
            ["TechInfoData"] = new Dictionary<string, int> { ["TechId"] = 1, ["Level"] = 3, ["LastSwitchTime"] = 4 },
            ["ReserchWorkInfo"] = new Dictionary<string, int> { ["TechId"] = 1, ["StartTime"] = 3, ["EndTime"] = 4, ["WorkTimeLength"] = 5, ["Ress"] = 6 },
            ["ItemInfo"] = new Dictionary<string, int> { ["ItemId"] = 1, ["Count"] = 2 },
            ["MallActivityTaskData"] = new Dictionary<string, int> { ["ActivityId"] = 1, ["TaskData"] = 10 },
            ["MarchCommand"] = new Dictionary<string, int> { ["Position"] = 2, ["TargetType"] = 3, ["TargetId"] = 4, ["IsQuarter"] = 5 },
            ["MsgCL2GSActivityChickenTurntableReply"] = new Dictionary<string, int> { ["ActivityId"] = 1, ["Count"] = 2, ["Rewards"] = 3, ["RewardIds"] = 4, ["ErrorCode"] = 99 },
            ["MsgCL2GSActivityChickenTurntableRequest"] = new Dictionary<string, int> { ["ActivityId"] = 1, ["Count"] = 2 },
            ["MsgCL2GSActivityConfigRequest"] = new Dictionary<string, int> { ["Md5"] = 1 },
            ["MsgCL2GSBattleStatisticsRequest"] = new Dictionary<string, int> { ["PlayerId"] = 1 },
            ["MsgCL2GSCreateCarriageRequest"] = new Dictionary<string, int> { ["Command"] = 1, ["Resources"] = 2 },
            ["MsgCL2GSEatChickenPairingRegisterRequest"] = new Dictionary<string, int> { ["ArmyArray"] = 1 },
            ["MsgCL2GSFreeArenaLiteTopRankRequest"] = new Dictionary<string, int> { ["TargetGrade"] = 1, ["TargetZone"] = 2 },
            ["MsgCL2GSGetCarriageCapacityRequest"] = new Dictionary<string, int> { ["TargetPlayerId"] = 1, ["RegionId"] = 3 },
            ["MsgCL2GSGuildAssistHelpOtherRequest"] = new Dictionary<string, int> { ["IsAutoAssist"] = 1 },
            ["MsgCL2GSGuildBuildingListRequest"] = new Dictionary<string, int> { ["RegionId"] = 1 },
            ["MsgCL2GSGuildJoinRequest"] = new Dictionary<string, int> { ["GuildId"] = 1 },
            ["MsgCL2GSGuildQueryRequest"] = new Dictionary<string, int> { ["GuildId"] = 1 },
            ["MsgCL2GSGuildSearchRequest"] = new Dictionary<string, int> { ["SearchCondition"] = 1 },
            ["MsgCL2GSHeroIllustratedListRequest"] = new Dictionary<string, int> { ["HandbookId"] = 1 },
            ["MsgCL2GSIntoEatChickenInstanceRequest"] = new Dictionary<string, int> { ["RegionId"] = 1 },
            ["MsgCL2GSItemUseRequest"] = new Dictionary<string, int> { ["Id"] = 1, ["Count"] = 2, ["Params"] = 3 },
            ["MsgCL2GSKillRequest"] = new Dictionary<string, int> { ["PlayerId"] = 1 },
            ["MsgCL2GSMarchCommandRequest"] = new Dictionary<string, int> { ["MarchIndex"] = 1, ["Command"] = 2, ["RegionId"] = 3 },
            ["MsgCL2GSMergeFruitRequest"] = new Dictionary<string, int> { ["ActivityId"] = 1, ["Op"] = 2 },
            ["MsgCL2GSMiscNewMarchingQueueDataRequest"] = new Dictionary<string, int> { ["Type"] = 1 },
            ["MsgCL2GSPlayerQueryNationByIpRequest"] = new Dictionary<string, int> { ["Ip"] = 1 },
            ["MsgCL2GSRecommendGuildListRequest"] = new Dictionary<string, int> { ["SameLanguage"] = 2 },
            ["MsgCL2GSRichManGuildLockPlayerDataRequest"] = new Dictionary<string, int> { ["GuildId"] = 2 },
            ["MsgCL2GSSocialLikeVisitLogRequest"] = new Dictionary<string, int> { ["RequestId"] = 1, ["Count"] = 3 },
            ["MsgCL2GSTeamBargainActivityDataRequest"] = new Dictionary<string, int> { ["ActivityId"] = 1 },
            ["MsgCL2GSViewMapRequest"] = new Dictionary<string, int> { ["RegionId"] = 1, ["KingdomId"] = 2, ["Position"] = 4, ["ViewLod"] = 5, ["ViewFlag"] = 6, ["WeakFlag"] = 7 },
            ["MsgCL2GSVirtualContactGetMomentsRequest"] = new Dictionary<string, int> { ["FetchCount"] = 2 },
            ["MsgG2CLIntoRegionNotice"] = new Dictionary<string, int> { ["RegionId"] = 1 },
            ["MsgGS2CLAllArmyNotice"] = new Dictionary<string, int> { ["Infos"] = 1 },
            ["MsgGS2CLAllHeroNotice"] = new Dictionary<string, int> { ["Infos"] = 1 },
            ["MsgGS2CLAllItemNotice"] = new Dictionary<string, int> { ["Infos"] = 1 },
            ["MsgGS2CLCityBuildQueueNotice"] = new Dictionary<string, int> { ["Queue"] = 1 },
            ["MsgGS2CLCityBuildingUpdateNotice"] = new Dictionary<string, int> { ["Data"] = 1 },
            ["MsgGS2CLCreateCarriageReply"] = new Dictionary<string, int> { ["Data"] = 1, ["ErrorCode"] = 99 },
            ["MsgGS2CLEatChickenGameEndDataNotice"] = new Dictionary<string, int> { ["RegionId"] = 1 },
            ["MsgGS2CLEatChickenPairingInfoReply"] = new Dictionary<string, int> { ["ErrorCode"] = 1, ["PairingStatus"] = 2, ["ArmyArray"] = 3 },
            ["MsgGS2CLEatChickenPairingRegisterReply"] = new Dictionary<string, int> { ["ErrorCode"] = 1, ["ArmyArray"] = 2 },
            ["MsgGS2CLEatChickenPairingSucceedNotice"] = new Dictionary<string, int> { ["RegionId"] = 1 },
            ["MsgGS2CLNewMallFetchTaskRewardReply"] = new Dictionary<string, int> { ["ActivityId"] = 1, ["TaskId"] = 2, ["ErrorCode"] = 99 },
            ["MsgGS2CLEntityStopMoveNotice"] = new Dictionary<string, int> { ["EntityId"] = 1, ["Pos"] = 2 },
            ["MsgGS2CLGetCarriageCapacityReply"] = new Dictionary<string, int> { ["Info"] = 1, ["RegionId"] = 2, ["ErrorCode"] = 99 },
            ["MsgGS2CLGuildAssistHelpOtherReply"] = new Dictionary<string, int> { ["AssistCount"] = 1, ["Contribution"] = 2, ["ErrorCode"] = 99 },
            ["MsgGS2CLGuildAssistListReply"] = new Dictionary<string, int> { ["Details"] = 1, ["ErrorCode"] = 99 },
            ["MsgGS2CLGuildBaseInfoReply"] = new Dictionary<string, int> { ["Info"] = 1, ["ErrorCode"] = 99 },
            ["MsgGS2CLGuildGiftDataNotice"] = new Dictionary<string, int> { ["Data"] = 1 },
            ["MsgGS2CLGuildGiftInfoUpdateNotice"] = new Dictionary<string, int> { ["GuildGiftInfos"] = 1, ["NormalGiftInfos"] = 2, ["RareGiftInfos"] = 3 },
            ["MsgGS2CLGuildJoinNotice"] = new Dictionary<string, int> { ["Info"] = 1 },
            ["MsgGS2CLGuildJoinReply"] = new Dictionary<string, int> { ["GuildId"] = 1, ["ErrorCode"] = 99 },
            ["MsgGS2CLGuildQuitReply"] = new Dictionary<string, int> { ["ErrorCode"] = 99 },
            ["MsgCL2GSMapSearchRequest"] = new Dictionary<string, int> { ["SearchType"] = 1, ["SearchLevel"] = 2, ["CreatePosition"] = 3 },
            ["MsgGS2CLMapSearchReply"] = new Dictionary<string, int> { ["SearchType"] = 1, ["SearchLevel"] = 2, ["EntityId"] = 3, ["Position"] = 4, ["ErrorCode"] = 99 },
            ["MsgGS2CLItemUseReply"] = new Dictionary<string, int> { ["Id"] = 1, ["Count"] = 2, ["Reward"] = 4, ["ErrorCode"] = 99 },
            ["MsgGS2CLNewMallActivityTaskDataNotify"] = new Dictionary<string, int> { ["Data"] = 1 },
            ["MsgGS2CLNewMallAllActivityTaskDataNotify"] = new Dictionary<string, int> { ["Data"] = 1 },
            ["MsgGS2CLPlayerActivityChickenTurntableNotice"] = new Dictionary<string, int> { ["Info"] = 1 },
            ["MsgGS2CLPlayerActivityTaskUpdateNotice"] = new Dictionary<string, int> { ["MainTask"] = 1, ["ActivityId"] = 2, ["SubId"] = 3 },
            ["MsgGS2CLPlayerAllActivityNotice"] = new Dictionary<string, int> { ["Infos"] = 1 },
            ["MsgGS2CLRecommendGuildListReply"] = new Dictionary<string, int> { ["TopGuilds"] = 1, ["RandomGuilds"] = 2, ["LanuageGuilds"] = 3 },
            ["MsgGS2CLSyncEntitiesDataNotice"] = new Dictionary<string, int> { ["SyncData"] = 2, ["IsCompress"] = 4 },
            ["MsgGS2CLUpdateItemNotice"] = new Dictionary<string, int> { ["Info"] = 1 },
            ["MsgGS2CLViewMapReply"] = new Dictionary<string, int> { ["ErrorCode"] = 99 },
            ["PlayerActivityBaseInfo"] = new Dictionary<string, int> { ["ActivityId"] = 1, ["SubId"] = 2, ["Tasks"] = 3 },
            ["PlayerActivityChickenTurntableInfo"] = new Dictionary<string, int> { ["ActivityId"] = 1, ["RefreshCount"] = 3 },
            ["PlayerActivityInfo"] = new Dictionary<string, int> { ["Master"] = 1, ["Sub"] = 2 },
            ["PlayerGuildInfo"] = new Dictionary<string, int> { ["GuildId"] = 2, ["Position"] = 3, ["GuildName"] = 4, ["GuildShortName"] = 5 },
            ["PlayerShowInfo"] = new Dictionary<string, int> { ["PlayerId"] = 1, ["PlayerName"] = 2, ["GuildShortName"] = 6 },
            ["TroopData"] = new Dictionary<string, int> { ["TroopId"] = 1, ["TroopUints"] = 2 },
            ["vector2d"] = new Dictionary<string, int> { ["X"] = 1, ["Y"] = 2 }
        };

    /// <summary>Enum members this client resolves through the runtime layout
    /// (qualified enum -> member -> compiled default). Only existence is
    /// validated: a renumbering is followed automatically at runtime, a
    /// renamed/removed member still fails the update.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> FollowedEnums =
        new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal)
        {
            ["Protomsg.GuildGiftType"] = new Dictionary<string, int>
            {
                ["KGuildGiftTypeGuild"] = 0, ["KGuildGiftTypeNormal"] = 1, ["KGuildGiftTypeRare"] = 2
            },
            ["Protomsg.TaskStatus"] = new Dictionary<string, int>
            {
                ["KTaskStatusAward"] = 2, ["KTaskStatusComplete"] = 3
            },
            ["Protomsg.EntityType"] = new Dictionary<string, int>
            {
                ["KEntityTypeCastle"] = 101, ["KEntityTypeCollect"] = 103
            },
            ["Protomsg.MarchCommandTarget"] = new Dictionary<string, int>
            {
                ["KMarchCommandTargetCarriageSend"] = 11, ["KMarchCommandTargetCollect"] = 5
            },
            ["IGG.Game.Data.Cache.Bag.BaseResType"] = new Dictionary<string, int>
            {
                ["Oil"] = 2, ["Food"] = 3, ["Wood"] = 4, ["Steel"] = 5
            },
            ["Protomsg.ItemType"] = new Dictionary<string, int>
            {
                ["KItemTypeHeroLevelExp"] = 21
            },
            ["Protomsg.PlayerAttributeType"] = new Dictionary<string, int>
            {
                ["KPlayerAttrHeroExp"] = 4
            }
        };

    /// <summary>
    /// Validate one extracted layout against the registry. Returns one
    /// human-readable problem per missing registration.
    /// </summary>
    public static List<string> Validate(ProtocolLayoutSnapshot layout)
    {
        var problems = new List<string>();

        foreach (var (message, fields) in ConnectionFields)
        {
            if (!layout.Messages.TryGetValue(message, out var actual))
            {
                problems.Add($"Connection message {message} is missing from the new dump.");
                continue;
            }

            foreach (var field in fields.Keys)
            {
                if (!actual.ContainsKey(field))
                    problems.Add($"Connection field {message}.{field} is missing from the new dump.");
            }
        }

        problems.AddRange(ValidateExistence(layout.Messages, FollowedFields, "field"));
        problems.AddRange(ValidateExistence(layout.Enums, FollowedEnums, "enum member"));

        return problems;
    }

    /// <summary>
    /// Validate the extracted MsgType table against <see cref="ProtocolBindings"/>.
    /// Only existence of the MsgType *names* is required: renumbering is
    /// followed automatically because <c>Protocol.Pack</c> translates compiled
    /// constants to wire values by name and <c>Protocol.FrameReader</c>
    /// translates wire values back — a renamed/removed message still fails
    /// the update loudly instead of desynchronising the connection.
    /// </summary>
    public static List<string> ValidateBindings(IReadOnlyDictionary<int, string> extracted)
    {
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in extracted)
            byName.TryAdd(pair.Value, pair.Key);

        var problems = new List<string>();
        foreach (var binding in ProtocolBindings.All)
        {
            if (!byName.ContainsKey(binding.MsgTypeName))
            {
                problems.Add($"{binding.SymbolicName} ({binding.MsgTypeName}) is missing from the new MsgType table.");
            }
        }

        return problems;
    }

    /// <summary>Existence-only validation for structures consumed through the
    /// runtime layout: a renumbering is followed automatically, so only a
    /// missing owner/member is a problem.</summary>
    private static List<string> ValidateExistence(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> actual,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> expected,
        string kind)
    {
        var problems = new List<string>();
        foreach (var (owner, members) in expected)
        {
            if (!actual.TryGetValue(owner, out var actualMembers))
            {
                problems.Add($"Message {owner} is missing from the new dump.");
                continue;
            }

            foreach (var member in members.Keys)
            {
                if (!actualMembers.ContainsKey(member))
                    problems.Add($"{kind} {owner}.{member} is missing from the new dump.");
            }
        }

        return problems;
    }

}
