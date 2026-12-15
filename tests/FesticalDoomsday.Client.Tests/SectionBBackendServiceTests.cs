using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// Section B repro tests that must drive the private per-account worker
/// (BackendService.Account) through reflection: its lifecycle decisions are
/// not reachable from the public surface without a live game connection.
/// </summary>
public class SectionBBackendServiceTests
{
    private static readonly Type AccountType =
        typeof(BackendService).GetNestedType("Account", BindingFlags.NonPublic)!;

    private static object NewAccount(
        Action<string, string?, JsonObject?>? emit = null,
        string accountId = "sectionb-test-account.json")
    {
        emit ??= static (_, _, _) => { };
        var ctor = AccountType.GetConstructors()
            .Single(c => c.GetParameters().Length == 3);
        return ctor.Invoke([accountId, emit, null]);
    }

    private static object? GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(target);

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(target, value);

    private static MethodInfo Method(object target, string name) =>
        target.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Single(m => m.Name == name && !m.IsGenericMethod);

    private static object? Invoke(object target, string name, params object?[] args)
    {
        try
        {
            return Method(target, name).Invoke(target, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }

    private static void Shutdown(object account)
    {
        try
        {
            Invoke(account, "Shutdown");
        }
        catch (Exception)
        {
            // Best-effort thread cleanup between tests.
        }
    }

    private static AutoFarmPlanPayload EnabledPlan() => new()
    {
        Enabled = true,
        SlotLimit = 5,
        Slots =
        [
            new AutoFarmSlotPayload
            {
                Index = 0, Enabled = true, Resource = 1, NodeLevel = 1,
                Hero1 = 42, TroopId = 7, TroopCount = 10, TargetPercent = 100
            }
        ]
    };

    [Theory]
    [InlineData(0UL, 23UL, 0UL, 0UL, 100UL, 0UL)]
    [InlineData(100UL, 0UL, 0UL, 0UL, 100UL, 0UL)]
    [InlineData(101UL, 23UL, 0UL, 0UL, 1000UL, 5UL)]
    [InlineData(1000UL, 23UL, 100UL, 0UL, 100UL, 44UL)]
    [InlineData(10UL, 23UL, 20UL, 0UL, 100UL, 1UL)]
    [InlineData(1000UL, 23UL, 0UL, 92UL, 100UL, 4UL)]
    public void AutoFarm_TroopCountRoundsUpToClearRemainingStock(
        ulong remainingResource,
        ulong troopLoad,
        ulong vehicleLoad,
        ulong marchCapacity,
        ulong configuredTroopCount,
        ulong expected)
    {
        var method = AccountType.GetMethod(
            "CalculateTroopCountForRemainingStock",
            BindingFlags.NonPublic | BindingFlags.Static)!;

        var result = (ulong)method.Invoke(null,
            [remainingResource, troopLoad, vehicleLoad, marchCapacity, configuredTroopCount])!;

        Assert.Equal(expected, result);
    }

    private static HashSet<int> Recalled(object account) =>
        (HashSet<int>)GetField(account, "_farmRecalledSlots")!;

    private static (uint TechId, bool IsSkill, uint NextLevel) PickGuildTechTarget(
        Dictionary<uint, GuildTechInfoData> techs,
        uint recommendedId,
        Dictionary<uint, GuildTechSkillData>? skills = null)
    {
        var snapshotType = AccountType.GetNestedType("GuildTechSnapshot", BindingFlags.NonPublic)!;
        var constructor = snapshotType.GetConstructors(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(candidate => candidate.GetParameters().Length == 8);
        var snapshot = constructor.Invoke([
            techs,
            skills ?? new Dictionary<uint, GuildTechSkillData>(),
            recommendedId,
            false,
            0u,
            0u,
            0L,
            new GuildTechDonateInfoData(0, 1, 1_000_000)
        ]);
        var method = AccountType.GetMethod(
            "PickGuildTechTarget", BindingFlags.NonPublic | BindingFlags.Static)!;
        object?[] arguments =
        [
            snapshot,
            1_800_000_000L,
            new HashSet<uint>(),
            new Dictionary<uint, bool>(),
            false,
            0u
        ];

        var selected = (uint)method.Invoke(null, arguments)!;
        return (selected, (bool)arguments[4]!, (uint)arguments[5]!);
    }

    private static JsonElement PlanElement(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Fact]
    public void RecalledSlots_SurvivePlanEditWhileRunning()
    {
        var account = NewAccount();
        try
        {
            SetField(account, "_farmPlan", EnabledPlan());
            Recalled(account).Add(0);

            // FarmRecallPolicy: only a fresh Start re-arms recalled slots.
            // The panel re-sends the whole plan on every edit of a running
            // farm, and that edit must not send the recalled troops out.
            Invoke(account, "SetAutoFarmPlan", PlanElement("""
                {"enabled":true,"slot_limit":5,"slots":[
                  {"index":0,"enabled":true,"resource":1,"node_level":1,
                   "hero1":42,"vehicle_id":0,"troop_id":7,"troop_count":20,"target_percent":100}]}
                """));

            Assert.Contains(0, Recalled(account));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void RecalledSlots_ClearOnFreshStart()
    {
        var account = NewAccount();
        try
        {
            var stopped = EnabledPlan();
            stopped.Enabled = false;
            SetField(account, "_farmPlan", stopped);
            Recalled(account).Add(0);

            Invoke(account, "SetAutoFarmPlan", PlanElement("""
                {"enabled":true,"slot_limit":5,"slots":[
                  {"index":0,"enabled":true,"resource":1,"node_level":1,
                   "hero1":42,"vehicle_id":0,"troop_id":7,"troop_count":20,"target_percent":100}]}
                """));

            Assert.Empty(Recalled(account));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void StopRunningFarm_RecallsEveryActiveMarchWithoutWaiting()
    {
        var account = NewAccount();
        try
        {
            SetField(account, "_farmPlan", EnabledPlan());

            // One march known through its target machine, another only
            // through the dispatch-time MarchIndex -> slot mapping (its busy
            // gate already released). Stopping must recall both slots: the
            // recall is issued fire-and-forget, never waited on, so this
            // returns with the slots parked as recalled and no connection.
            var ledger = (FarmTargetLedger)GetField(account, "_farmTargets")!;
            var machine = ledger.Begin(0, 42, new AutoFarmSlotPayload { Index = 0 },
                new WorldEntity { EntityId = 42, Kind = 103 }, DateTime.UtcNow);
            machine.MarchIndex = 4;
            var marchSlots = (Dictionary<ulong, int>)GetField(account, "_farmMarchSlots")!;
            marchSlots[7] = 1;

            Invoke(account, "SetAutoFarmPlan", PlanElement("""
                {"enabled":false,"slot_limit":5,"slots":[
                  {"index":0,"enabled":true,"resource":1,"node_level":1,
                   "hero1":42,"vehicle_id":0,"troop_id":7,"troop_count":20,"target_percent":100}]}
                """));

            Assert.Contains(0, Recalled(account));
            Assert.Contains(1, Recalled(account));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void StopAlreadyStoppedFarm_DoesNotRecallAnything()
    {
        var account = NewAccount();
        try
        {
            // Only the enabled -> disabled transition recalls; re-saving a
            // stopped plan must not send MoveBack commands (and must not
            // park slots) on its own.
            var stopped = EnabledPlan();
            stopped.Enabled = false;
            SetField(account, "_farmPlan", stopped);
            var ledger = (FarmTargetLedger)GetField(account, "_farmTargets")!;
            var machine = ledger.Begin(0, 42, new AutoFarmSlotPayload { Index = 0 },
                new WorldEntity { EntityId = 42, Kind = 103 }, DateTime.UtcNow);
            machine.MarchIndex = 4;

            Invoke(account, "SetAutoFarmPlan", PlanElement("""
                {"enabled":false,"slot_limit":5,"slots":[
                  {"index":0,"enabled":true,"resource":1,"node_level":1,
                   "hero1":42,"vehicle_id":0,"troop_id":7,"troop_count":20,"target_percent":100}]}
                """));

            Assert.Empty(Recalled(account));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void StartingAutoFarm_TurnsAutoBountyOff()
    {
        var account = NewAccount();
        try
        {
            SetField(account, "_bountyAuto", true);

            Invoke(account, "SetAutoFarmPlan", PlanElement("""
                {"enabled":true,"slot_limit":5,"slots":[
                  {"index":0,"enabled":true,"resource":1,"node_level":1,
                   "hero1":42,"vehicle_id":0,"troop_id":7,"troop_count":20,"target_percent":100}]}
                """));

            // The two features drive different maps over the same
            // heroes/troops, so they must never run at once.
            Assert.False((bool)GetField(account, "_bountyAuto")!);
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void StartingAutoBounty_StopsRunningAutoFarm()
    {
        var account = NewAccount();
        try
        {
            SetField(account, "_farmPlan", EnabledPlan());

            Invoke(account, "SetBountyAuto", true);

            var plan = (AutoFarmPlanPayload)GetField(account, "_farmPlan")!;
            Assert.False(plan.Enabled);
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void SetAutoFarmPlan_NullSlotsIsInvalidPlanNotNullReference()
    {
        var account = NewAccount();
        try
        {
            var ex = Assert.Throws<ArgumentException>(() =>
                Invoke(account, "SetAutoFarmPlan",
                    PlanElement("""{"enabled":true,"slot_limit":5,"slots":null}""")));
            Assert.Contains("invalid", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void SetAutoFarmPlan_NullSlotElementIsInvalidPlanNotNullReference()
    {
        var account = NewAccount();
        try
        {
            Assert.Throws<ArgumentException>(() =>
                Invoke(account, "SetAutoFarmPlan",
                    PlanElement("""{"enabled":true,"slot_limit":5,"slots":[null]}""")));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void DisabledAllianceHelpMode_StopsHelpAndRejectsEnable()
    {
        var account = NewAccount();
        try
        {
            SetField(account, "_helpEnabled", true);

            Invoke(account, "SetAllianceHelpMode", "disabled");

            Assert.Equal("disabled", GetField(account, "_helpMode"));
            Assert.False((bool)GetField(account, "_helpEnabled")!);
            var exception = Assert.Throws<ArgumentException>(() =>
                Invoke(account, "SetAllianceAutoHelp", true));
            Assert.Contains("disabled", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False((bool)GetField(account, "_helpEnabled")!);
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void AllianceTechnology_SustainedBattleRemainsAvailableAtMaxLevel()
    {
        var techs = new Dictionary<uint, GuildTechInfoData>
        {
            [AllianceTechCatalog.SustainedBattleTechnologyId] = new(1, 0),
            [24002] = new(10, 0),
            [24004] = new(10, 0),
            [24006] = new(10, 0)
        };

        var selected = PickGuildTechTarget(
            techs, AllianceTechCatalog.SustainedBattleTechnologyId);

        Assert.Equal(
            (AllianceTechCatalog.SustainedBattleTechnologyId, false, 1u),
            selected);
    }

    [Fact]
    public void AllianceTechnology_FiniteTechnologiesPrecedeRepeatableFallback()
    {
        var techs = new Dictionary<uint, GuildTechInfoData>
        {
            [21001] = new(0, 0),
            [AllianceTechCatalog.SustainedBattleTechnologyId] = new(1, 0),
            [24002] = new(10, 0),
            [24004] = new(10, 0),
            [24006] = new(10, 0)
        };

        var selected = PickGuildTechTarget(techs, recommendedId: 0);

        Assert.Equal((21001u, false, 1u), selected);
    }

    [Fact]
    public void AllianceTechnology_MissingSkillStateFallsBackToOpenRegularTechnology()
    {
        var techs = new Dictionary<uint, GuildTechInfoData>
        {
            [24006] = new(0, 0),
            [21001] = new(0, 0)
        };

        var selected = PickGuildTechTarget(techs, recommendedId: 24006);

        Assert.Equal((21001u, false, 1u), selected);
    }

    [Fact]
    public void AllianceTechnology_DoesNotTreatMissingTechnologyStateAsUnlocked()
    {
        var selected = PickGuildTechTarget(new Dictionary<uint, GuildTechInfoData>(), recommendedId: 21001);

        Assert.Equal((0u, false, 0u), selected);
    }

    [Fact]
    public void AllianceTechnology_RequiresRepeatableNodePrerequisitesBeforeFallback()
    {
        var techs = new Dictionary<uint, GuildTechInfoData>
        {
            [AllianceTechCatalog.SustainedBattleTechnologyId] = new(1, 0),
            [24002] = new(10, 0),
            [24004] = new(10, 0),
            [24006] = new(9, 0)
        };
        var skills = new Dictionary<uint, GuildTechSkillData>
        {
            [24006] = new(4_000_000, 0)
        };

        var selected = PickGuildTechTarget(techs, recommendedId: 0, skills);

        Assert.Equal((0u, false, 0u), selected);
    }

    [Fact]
    public void AllianceTechnology_IncrementalUpdatesDoNotReplaceFullSnapshotReadiness()
    {
        var account = NewAccount();
        try
        {
            SetField(account, "_guildTechDonateInfo", new GuildTechDonateInfoData(0, 1, 1_000_000));
            ((Dictionary<uint, GuildTechInfoData>)GetField(account, "_guildTechInfos")!)[21001] = new(0, 0);

            Assert.Null(Invoke(account, "SnapshotGuildTech"));

            SetField(account, "_guildTechSnapshotReceived", true);
            Assert.NotNull(Invoke(account, "SnapshotGuildTech"));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void AllianceTechnology_UsesMarkedSkillWhenItsStateIsPresent()
    {
        var selected = PickGuildTechTarget(
            new Dictionary<uint, GuildTechInfoData>
            {
                [24006] = new(0, 0),
                [23018] = new(1, 0),
                [23019] = new(1, 0)
            },
            recommendedId: 24006,
            new Dictionary<uint, GuildTechSkillData> { [24006] = new(0, 0) });

        Assert.Equal((24006u, true, 1u), selected);
    }

    [Fact]
    public void AllianceTechnology_StatusIncludesCatalogAndMarkedSkillProgress()
    {
        static long Number(JsonNode? value)
        {
            using var document = JsonDocument.Parse(value!.ToJsonString());
            return document.RootElement.GetInt64();
        }

        JsonObject? emitted = null;
        var account = NewAccount((type, _, payload) =>
        {
            if (type == "alliance_tech_status")
                emitted = payload;
        });
        try
        {
            SetField(account, "_guildTechDonateInfo", new GuildTechDonateInfoData(0, 1, 1_000_000));
            SetField(account, "_guildTechSnapshotReceived", true);
            SetField(account, "_guildTechRecommendedId", 24001u);
            SetField(account, "_guildTechRecommendedIsSkill", true);
            ((Dictionary<uint, GuildTechInfoData>)GetField(account, "_guildTechInfos")!)[24001] = new(0, 0);
            ((Dictionary<uint, GuildTechSkillData>)GetField(account, "_guildTechSkills")!)[24001] =
                new(125_000, 0);

            Invoke(account, "EmitAllianceTechStatus", false);

            Assert.NotNull(emitted);
            Assert.True(emitted!["known"]!.GetValue<bool>());
            Assert.Equal(24001L, Number(emitted["marked_id"]));
            var rows = emitted["techs"]!.AsArray();
            Assert.Equal(AllianceTechCatalog.All.Count, rows.Count);
            var marked = Assert.Single(rows, row => Number(row?["id"]) == 24001L);
            Assert.Equal("Resource Reaping", marked!["name"]!.GetValue<string>());
            Assert.True(marked["is_marked"]!.GetValue<bool>());
            Assert.Equal(125_000L, Number(marked["progress"]));
            Assert.Equal(400_000L, Number(marked["required"]));
            Assert.Equal(275_000L, Number(marked["remaining"]));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void AllianceTechnology_StatusKeepsDifferentGuildsAndMarksSeparate()
    {
        static long Number(JsonNode? value)
        {
            using var document = JsonDocument.Parse(value!.ToJsonString());
            return document.RootElement.GetInt64();
        }

        var emitted = new Dictionary<string, JsonObject>();
        object NewAllianceAccount(string accountId, ulong guildId, string guildName, uint markedId)
        {
            var account = NewAccount((type, id, payload) =>
            {
                if (type == "alliance_tech_status" && id is not null)
                    emitted[id] = payload!;
            }, accountId);
            SetField(account, "_guild", new GuildState
            {
                Known = true,
                GuildId = guildId,
                Name = guildName
            });
            SetField(account, "_guildTechDonateInfo", new GuildTechDonateInfoData(0, 1, 1_000_000));
            SetField(account, "_guildTechSnapshotReceived", true);
            SetField(account, "_guildTechRecommendedId", markedId);
            SetField(account, "_guildTechRecommendedIsSkill", true);
            ((Dictionary<uint, GuildTechInfoData>)GetField(account, "_guildTechInfos")!)[markedId] = new(0, 0);
            ((Dictionary<uint, GuildTechSkillData>)GetField(account, "_guildTechSkills")!)[markedId] = new(0, 0);
            return account;
        }

        var first = NewAllianceAccount("alliance-a.json", 101, "Alliance A", 24001);
        var second = NewAllianceAccount("alliance-b.json", 202, "Alliance B", 24002);
        try
        {
            Invoke(first, "EmitAllianceTechStatus", false);
            Invoke(second, "EmitAllianceTechStatus", false);

            Assert.Equal(2, emitted.Count);
            Assert.Equal(101L, Number(emitted["alliance-a.json"]["guild_id"]));
            Assert.Equal(202L, Number(emitted["alliance-b.json"]["guild_id"]));
            Assert.Equal(24001L, Number(emitted["alliance-a.json"]["marked_id"]));
            Assert.Equal(24002L, Number(emitted["alliance-b.json"]["marked_id"]));
        }
        finally
        {
            Shutdown(first);
            Shutdown(second);
        }
    }

    [Fact]
    public void Reconcile_AdoptsMarchForOutcomeUnknownSlotAndClearsQuarantine()
    {
        var account = NewAccount();
        try
        {
            var definition = FarmCatalog.NodesOf(FarmCatalog.FoodType).FirstOrDefault();
            Assert.True(definition is not null, "farm catalog has no food node definition in the test host");

            SetField(account, "_farmPlayerId", 999UL);
            var unknown = (Dictionary<int, DateTime>)GetField(account, "_farmOutcomeUnknownSinceUtc")!;
            unknown[0] = DateTime.UtcNow;
            var nodes = (FarmNodeCache)GetField(account, "_farmNodes")!;
            nodes.InsertOrMerge(new WorldEntity
            {
                EntityId = 42, Kind = 103, PlayerId = 999, IsOccupied = true,
                HasPosition = true, X = 100, Y = 100,
                ResourceConfigId = definition!.ConfigId
            }, DateTime.UtcNow);

            var slot = new AutoFarmSlotPayload { Index = 0, Enabled = true, Resource = FarmCatalog.FoodType };
            var handled = (bool)Invoke(account, "ReconcileFarmSlot", slot)!;

            // The slot's own occupied node is conclusive evidence: adopt the
            // march, clear the unknown-outcome quarantine, and resume the
            // slot's farm cycle — no reconnect required.
            Assert.True(handled);
            var ledger = (FarmTargetLedger)GetField(account, "_farmTargets")!;
            Assert.True(ledger.Contains(0));
            Assert.False(unknown.ContainsKey(0));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void Reconcile_OutcomeUnknownSlotWithinWindowStaysBlocked()
    {
        var account = NewAccount();
        try
        {
            var unknown = (Dictionary<int, DateTime>)GetField(account, "_farmOutcomeUnknownSinceUtc")!;
            unknown[0] = DateTime.UtcNow;

            var slot = new AutoFarmSlotPayload { Index = 0, Enabled = true, Resource = FarmCatalog.FoodType };
            var handled = (bool)Invoke(account, "ReconcileFarmSlot", slot)!;

            // Inside the recovery window and with no march sighting, the
            // slot waits (handled) without dispatching blindly — but the
            // quarantine is time-boxed, not a dead end.
            Assert.True(handled);
            Assert.True(unknown.ContainsKey(0));
            var ledger = (FarmTargetLedger)GetField(account, "_farmTargets")!;
            Assert.False(ledger.Contains(0));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public void Reconcile_OutcomeUnknownSlotAfterWindowClearsAndResumes()
    {
        var account = NewAccount();
        try
        {
            var unknown = (Dictionary<int, DateTime>)GetField(account, "_farmOutcomeUnknownSinceUtc")!;
            // Dispatched 2 minutes ago: past the 1-minute recovery window.
            unknown[0] = DateTime.UtcNow.AddMinutes(-2);
            SetField(account, "_farmPlayerId", 999UL);

            var slot = new AutoFarmSlotPayload { Index = 0, Enabled = true, Resource = FarmCatalog.FoodType };
            var handled = (bool)Invoke(account, "ReconcileFarmSlot", slot)!;

            // The window passed with no conclusive sighting: the slot
            // clears its own quarantine and falls through to dispatch
            // (handled == false) instead of sleeping until a reconnect.
            // The server's 5017/5043 rejection ladders guard the probe.
            Assert.False(handled);
            Assert.False(unknown.ContainsKey(0));
        }
        finally
        {
            Shutdown(account);
        }
    }

    [Fact]
    public async Task EnqueueGiftCollect_AfterShutdownReturnsPromptlyInsteadOfHanging()
    {
        var account = NewAccount();
        Shutdown(account);

        // The fleet pass walks a snapshot of accounts; an account removed
        // before its turn must fail fast, not leave the scheduler thread
        // parked in the 300 s completion wait (its command thread is gone
        // and will never complete the pending collect).
        var task = Task.Run(() => Invoke(account, "EnqueueGiftCollect", 1));
        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, completed);
    }

    [Fact]
    public async Task EnqueueAllianceTechDonate_AfterShutdownReturnsPromptlyInsteadOfHanging()
    {
        var account = NewAccount();
        Shutdown(account);

        var task = Task.Run(() => Invoke(account, "EnqueueAllianceTechDonate", 1));
        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, completed);
    }

    [Fact]
    public void GiftCollectWorker_ParksOnWakeEventWhileDisabled()
    {
        var service = new BackendService();
        var wake = (ManualResetEventSlim)typeof(BackendService)
            .GetField("_giftCollectWake", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(service)!;
        try
        {
            typeof(BackendService)
                .GetMethod("EnsureGiftCollectWorker", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(service, null);
            wake.Set();

            // The loop must consume (reset) the manual-reset wake before
            // parking; otherwise Wait() returns instantly forever and the
            // scheduler thread spins a core while gift collection is off.
            Assert.True(WaitUntil(() => !wake.IsSet, TimeSpan.FromSeconds(5)),
                "gift-collect wake stayed set; the worker would hot-spin while disabled");
        }
        finally
        {
            typeof(BackendService)
                .GetField("_giftCollectStop", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(service, true);
            wake.Set();
            var thread = (Thread?)typeof(BackendService)
                .GetField("_giftCollectThread", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(service);
            thread?.Join(2000);
        }
    }

    [Fact]
    public void FarmAutoCycleWorker_ResetsWakeBeforeWaiting()
    {
        var account = NewAccount();
        try
        {
            // A prior cancellation sets the manual-reset wake. The next
            // cycle's delay wait must reset it under the farm lock before
            // parking, or Wait(delay) returns instantly and the delay task
            // busy-spins until the wake time.
            Invoke(account, "CancelFarmAutoCycle");
            SetField(account, "_farmAutoCyclePending", true);
            var generation = (int)GetField(account, "_farmAutoCycleGeneration")!;
            SetField(account, "_farmAutoReconnectAtUtc", DateTime.UtcNow.AddMinutes(5));
            var wake = (ManualResetEventSlim)GetField(account, "_farmAutoCycleWake")!;

            Invoke(account, "StartFarmAutoReconnectDelay", generation);

            Assert.True(WaitUntil(() => !wake.IsSet, TimeSpan.FromSeconds(5)),
                "farm auto-cycle wake stayed set; the delay task would busy-spin");
        }
        finally
        {
            try { Invoke(account, "CancelFarmAutoCycle"); } catch (Exception) { }
            Shutdown(account);
        }
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return true;
            Thread.Sleep(25);
        }
        return condition();
    }
}
