using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;

namespace FesticalDoomsday.Client.Tests;

public class FarmPolicyTests
{
    [Fact]
    public void ArmySelection_UsesRemainingStackWithoutMarchCapacityLimit()
    {
        var slots = new[]
        {
            new AutoFarmSlotPayload
            {
                Enabled = true,
                Hero1 = 10,
                TroopId = 100,
                TroopCount = 70
            },
            new AutoFarmSlotPayload
            {
                Enabled = true,
                Hero1 = 11,
                TroopId = 100,
                TroopCount = 30
            }
        };

        Assert.Equal(70UL,
            FarmArmySelectionPolicy.TroopsStillFree(100, slots, 2u, 100, 0));
        Assert.Equal(30UL,
            FarmArmySelectionPolicy.TroopsStillFree(100, slots, 2u, 100, 1));
        Assert.Equal(0UL,
            FarmArmySelectionPolicy.TroopsStillFree(100, slots, 2u, 100, -1));
    }

    [Fact]
    public void ClassifyStop_PrefersNearbyNodeOverNearbyCastle()
    {
        var stop = FarmMarchGeometry.ClassifyStop(
            x: 1050, y: 1050,
            hasCastle: true, castleX: 1000, castleY: 1000,
            hasNode: true, nodeX: 1060, nodeY: 1060);

        Assert.Equal(FarmMarchStop.AtNode, stop);
    }

    [Fact]
    public void ClassifyStop_ReturnsHomeWhenCloserToCastle()
    {
        var stop = FarmMarchGeometry.ClassifyStop(
            x: 3000, y: 3000,
            hasCastle: true, castleX: 3000, castleY: 3000,
            hasNode: true, nodeX: 50000, nodeY: 50000);

        Assert.Equal(FarmMarchStop.Home, stop);
    }

    [Fact]
    public void RearmsRecalledSlots_OnlyForFreshStart()
    {
        Assert.True(FarmRecallPolicy.RearmsRecalledSlots(
            planWasRunning: false, nextPlanEnabled: true));
        Assert.False(FarmRecallPolicy.RearmsRecalledSlots(
            planWasRunning: true, nextPlanEnabled: true));
        Assert.False(FarmRecallPolicy.RearmsRecalledSlots(
            planWasRunning: false, nextPlanEnabled: false));
    }

    [Fact]
    public void ObserveMissing_TransientGapIsNotConclusiveUntilCacheTtlPasses()
    {
        var now = DateTime.UtcNow;
        var durations = FarmTargetDurations.Default;
        var machine = new FarmTargetMachine(42, new AutoFarmSlotPayload { Index = 0 },
            new WorldEntity { EntityId = 42, Kind = 103 }, now);

        // First absence: a view gap, not a vanished node.
        Assert.Equal(FarmTargetVerdict.AwaitingArrival, machine.ObserveMissing(now, durations));
        Assert.Equal(FarmTargetVerdict.AwaitingArrival,
            machine.ObserveMissing(now.AddMinutes(5), durations));

        // Still missing after the node-cache TTL: conclusive.
        Assert.Equal(FarmTargetVerdict.LostNodeGone,
            machine.ObserveMissing(now.Add(durations.NodeCacheTtl).AddMinutes(1), durations));
    }

    // Live-verified 2026-12-08 (GUI session, account 135): the march's
    // stationed-in/arrival stop and the node's free cache entry raced — the
    // free sighting ~0.5 s after arrival concluded "returned" mid-gather and
    // the re-dispatch earned a 5017 hero-busy rejection. A free sighting may
    // only conclude the gather once the 0x298D sync has actually seen the
    // node occupied (SeenOccupied) and the arrival grace has passed.
    [Fact]
    public void ObserveNode_ActiveViaArrivalStop_FreeSyncSightingsDoNotConcludeReturned()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var machine = new FarmTargetMachine(42, new AutoFarmSlotPayload { Index = 0 },
            new WorldEntity { EntityId = 42, Kind = 103 }, sentAt);
        machine.MarkActivated(sentAt.AddSeconds(42));
        Assert.False(machine.SeenOccupied);

        var free = new WorldEntity { EntityId = 42, Kind = 103, IsOccupied = false, RemainingResource = 1_000_000 };
        Assert.Equal(FarmTargetVerdict.StillActive,
            machine.ObserveNode(free, sentAt.AddSeconds(42.5), FarmTargetDurations.Default));
        Assert.Equal(FarmTargetVerdict.StillActive,
            machine.ObserveNode(free, sentAt.AddSeconds(90), FarmTargetDurations.Default));
    }

    [Fact]
    public void ObserveNode_SeenOccupied_FreeWithinGraceWaits_FreeAfterGraceReturns()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var machine = new FarmTargetMachine(42, new AutoFarmSlotPayload { Index = 0 },
            new WorldEntity { EntityId = 42, Kind = 103 }, sentAt);

        var occupied = new WorldEntity { EntityId = 42, Kind = 103, IsOccupied = true, RemainingResource = 1_000_000 };
        Assert.Equal(FarmTargetVerdict.Activated,
            machine.ObserveNode(occupied, sentAt.AddSeconds(10), FarmTargetDurations.Default));
        Assert.True(machine.SeenOccupied);

        var free = new WorldEntity { EntityId = 42, Kind = 103, IsOccupied = false, RemainingResource = 999_000 };
        // 5 s after activation: inside the arrival grace, not conclusive.
        Assert.Equal(FarmTargetVerdict.StillActive,
            machine.ObserveNode(free, sentAt.AddSeconds(15), FarmTargetDurations.Default));
        // 25 s after activation: the march really left the node.
        Assert.Equal(FarmTargetVerdict.Returned,
            machine.ObserveNode(free, sentAt.AddSeconds(35), FarmTargetDurations.Default));
    }

    [Fact]
    public void RecentlyResolvedNode_TracksTheSlotsLastNodeInsideTheWindow()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var ledger = new FarmTargetLedger();
        ledger.Begin(0, 42, new AutoFarmSlotPayload { Index = 0 },
            new WorldEntity { EntityId = 42, Kind = 103 }, sentAt);
        var resolvedAt = sentAt.AddSeconds(60);
        ledger.Resolve(0, returned: true, resolvedAt);

        Assert.True(ledger.RecentlyResolvedNode(0, 42, resolvedAt.AddMinutes(2), TimeSpan.FromMinutes(3)));
        Assert.False(ledger.RecentlyResolvedNode(0, 42, resolvedAt.AddMinutes(4), TimeSpan.FromMinutes(3)));
        Assert.False(ledger.RecentlyResolvedNode(0, 43, resolvedAt.AddMinutes(2), TimeSpan.FromMinutes(3)));
        Assert.False(ledger.RecentlyResolvedNode(1, 42, resolvedAt.AddMinutes(2), TimeSpan.FromMinutes(3)));
    }

    // An adopted march was never measured outbound, so its walk-home hold
    // used travel = 0 → the 15 s floor, while the real walk takes ~40 s:
    // the immediate re-dispatch earned a 5017. The caller-supplied distance
    // estimate must size the hold instead.
    [Fact]
    public void Resolve_WithTravelEstimate_HoldsByTheEstimateForUnmeasuredMarches()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var ledger = new FarmTargetLedger();
        ledger.Begin(0, 42, new AutoFarmSlotPayload { Index = 0 },
            new WorldEntity { EntityId = 42, Kind = 103 }, sentAt);

        var resolvedAt = sentAt.AddSeconds(100);
        ledger.Resolve(0, returned: true, resolvedAt, travelEstimate: TimeSpan.FromSeconds(60));

        // 60 s trip → hold = 60*1.5 + 10 = 100 s (not the 15 s floor).
        Assert.Equal(resolvedAt.AddSeconds(100), ledger.RetryAtUtc(0));
    }

    [Fact]
    public void WorkerPolicy_KeepsWorkerOnlyWhileMarchesNeedWatching()
    {
        Assert.True(FarmWorkerPolicy.ShouldExit(
            stopRequested: true, planEnabled: true, liveTargets: 3));
        Assert.True(FarmWorkerPolicy.ShouldExit(
            stopRequested: false, planEnabled: false, liveTargets: 0));
        Assert.False(FarmWorkerPolicy.ShouldExit(
            stopRequested: false, planEnabled: false, liveTargets: 2));
    }

    private static FarmTargetMachine ActiveMachine(DateTime sentAt, TimeSpan travel)
    {
        var machine = new FarmTargetMachine(42, new AutoFarmSlotPayload { Index = 0 },
            new WorldEntity { EntityId = 42, Kind = 103 }, sentAt);
        machine.MarkActivated(sentAt + travel);
        return machine;
    }

    [Fact]
    public void EstimateGatherFinish_UsesLearnedDepletionRate()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var machine = ActiveMachine(sentAt, TimeSpan.FromSeconds(20));
        machine.NoteRemainingResource(10_000, sentAt.AddSeconds(20));
        machine.NoteRemainingResource(9_000, sentAt.AddSeconds(70));

        // 1000 resources in 50 s = 20/s; 9000 left = 450 s from the last sample.
        var finish = machine.EstimateGatherFinishUtc(sentAt.AddSeconds(70), catalogRatePerSecond: null, marchLoad: 100_000);

        Assert.Equal(sentAt.AddSeconds(70 + 450), finish);
    }

    [Fact]
    public void EstimateGatherFinish_FallsBackToCatalogRateAndMarchLoad()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var machine = ActiveMachine(sentAt, TimeSpan.FromSeconds(20));
        var sampleAt = sentAt.AddSeconds(20);
        machine.NoteRemainingResource(1_000_000, sampleAt);

        // March fills first: amount is the march load, not the whole stock.
        var finish = machine.EstimateGatherFinishUtc(sampleAt, catalogRatePerSecond: 35, marchLoad: 5_500);

        Assert.NotNull(finish);
        Assert.True(Math.Abs((finish!.Value - sampleAt).TotalSeconds - 5500.0 / 35) < 0.01);
    }

    [Fact]
    public void EstimateGatherFinish_IsNullBeforeEnteringTheFarm()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var machine = new FarmTargetMachine(42, new AutoFarmSlotPayload { Index = 0 },
            new WorldEntity { EntityId = 42, Kind = 103 }, sentAt);

        Assert.Null(machine.EstimateGatherFinishUtc(sentAt.AddMinutes(1), 35, 5_500));
    }

    [Fact]
    public void EstimateHomeUtc_AddsReturnTripToGatherFinish()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var machine = ActiveMachine(sentAt, TimeSpan.FromSeconds(20));
        machine.NoteRemainingResource(1_000, sentAt.AddSeconds(20));
        machine.NoteRemainingResource(500, sentAt.AddSeconds(45));
        // Learned rate: 500 in 25 s = 20/s; 500 left = 25 s of gathering.
        var at = sentAt.AddSeconds(45);
        var gatherFinish = machine.EstimateGatherFinishUtc(at, null, 100_000);
        Assert.Equal(at.AddSeconds(25), gatherFinish);

        var home = machine.EstimateHomeUtc(at, TimeSpan.FromSeconds(20), catalogRatePerSecond: null, marchLoad: 100_000);
        Assert.Equal(at.AddSeconds(45), home);
    }

    [Fact]
    public void EstimateHomeUtc_ReturningCountsFromGatherEnd()
    {
        var sentAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var machine = ActiveMachine(sentAt, TimeSpan.FromSeconds(20));
        var drainedAt = sentAt.AddSeconds(120);
        var verdict = machine.ObserveNode(
            new WorldEntity { EntityId = 42, Kind = 103, IsOccupied = true, RemainingResource = 0 },
            drainedAt, FarmTargetDurations.Default);

        Assert.Equal(FarmTargetVerdict.EnteredReturning, verdict);
        var home = machine.EstimateHomeUtc(drainedAt, TimeSpan.FromSeconds(60), catalogRatePerSecond: null, marchLoad: 100);
        Assert.Equal(drainedAt.AddSeconds(60), home);
        Assert.Null(machine.EstimateHomeUtc(drainedAt, outboundTravel: null, catalogRatePerSecond: null, marchLoad: 100));
    }
}
