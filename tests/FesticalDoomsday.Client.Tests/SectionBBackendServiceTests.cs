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

    private static object NewAccount()
    {
        Action<string, string?, JsonObject?> emit = static (_, _, _) => { };
        var ctor = AccountType.GetConstructors()
            .Single(c => c.GetParameters().Length == 3);
        return ctor.Invoke(["sectionb-test-account.json", emit, null]);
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

    private static HashSet<int> Recalled(object account) =>
        (HashSet<int>)GetField(account, "_farmRecalledSlots")!;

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
    public void Reconcile_DoesNotAdoptMarchForOutcomeUnknownSlot()
    {
        var account = NewAccount();
        try
        {
            var definition = FarmCatalog.NodesOf(FarmCatalog.FoodType).FirstOrDefault();
            Assert.True(definition is not null, "farm catalog has no food node definition in the test host");

            SetField(account, "_farmPlayerId", 999UL);
            ((HashSet<int>)GetField(account, "_farmOutcomeUnknownSlots")!).Add(0);
            var nodes = (FarmNodeCache)GetField(account, "_farmNodes")!;
            nodes.InsertOrMerge(new WorldEntity
            {
                EntityId = 42, Kind = 103, PlayerId = 999, IsOccupied = true,
                HasPosition = true, X = 100, Y = 100,
                ResourceConfigId = definition!.ConfigId
            }, DateTime.UtcNow);

            var slot = new AutoFarmSlotPayload { Index = 0, Enabled = true, Resource = FarmCatalog.FoodType };
            var handled = (bool)Invoke(account, "ReconcileFarmSlot", slot)!;

            // The slot's march outcome is unknown until reconnect: adoption
            // must not resurrect it as a tracked Active march.
            Assert.False(handled);
            var ledger = (FarmTargetLedger)GetField(account, "_farmTargets")!;
            Assert.False(ledger.Contains(0));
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
