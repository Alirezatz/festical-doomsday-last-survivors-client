using System.Collections.Concurrent;
using FesticalDoomsday.Client.Models;

namespace FesticalDoomsday.Client.Backend;

/// <summary>
/// The per-slot farm target state machine and the bookkeeping around it
/// (node cache, exclusions, server-error ladders, the create-march reply
/// gate and the map-refresh tracker). Pure logic, no I/O: every decision
/// takes <c>now</c> so the offline verifies can drive it deterministically.
///
/// Wire signals that feed it (see docs/auto-farm-lifecycle.md):
///   0x278E sent            → Dispatched (target record created)
///   0x278F field 99 == 0   → PendingConfirm
///   0x278F field 99 != 0   → Blocked (backoff ladder by error-code class)
///   0x298D kind=103 node   → PendingConfirm/Active/Returning transitions
///   0x2957 stop at node    → arrival (confirms a pending target exactly)
///   0x2957 stop at castle  → the march is home (hold lifted)
///   node absent (TTL)      → conclusive "gone"
/// </summary>

/// <summary>How far one target has progressed.</summary>
public enum FarmTargetPhase
{
    /// <summary>March dispatched and acknowledged (or adopted); not seen at the node yet.</summary>
    PendingConfirm,

    /// <summary>The node reported occupied; the march is on it.</summary>
    Active,

    /// <summary>The node drained to 0 while occupied; the march is on its way back.</summary>
    Returning
}

/// <summary>What the machine concluded from one observation. The caller maps these to statuses.</summary>
public enum FarmTargetVerdict
{
    /// <summary>Node still occupied; nothing new to report.</summary>
    StillActive,

    /// <summary>PendingConfirm → Active. The node reported occupied.</summary>
    Activated,

    /// <summary>PendingConfirm, node free with stock &gt; 0: the march is still en route. Not a failure.</summary>
    AwaitingArrival,

    /// <summary>Active → Returning. The node drained to 0 while occupied.</summary>
    EnteredReturning,

    /// <summary>Returning, still occupied with stock &gt; 0 (or stale). Nothing new.</summary>
    StillReturning,

    /// <summary>
    /// Conclusive end: the node is free again, or vanished/was evicted, or the
    /// returning march outlasted its TTL. Remove the target, exclude the node,
    /// re-dispatch a different node.
    /// </summary>
    Returned,

    /// <summary>
    /// Conclusive: the node vanished (depleted/despawned) before the march was
    /// ever seen on it, or reported remaining 0 while unconfirmed. Remove the
    /// target, exclude the node, re-dispatch is safe. Not a failure.
    /// </summary>
    LostNodeGone,

    /// <summary>
    /// No conclusive signal within the pending TTL. The outcome is UNKNOWN:
    /// remove the target and report it; the slot is quarantined only briefly
    /// (adoption or home/collect evidence clears it at once, otherwise the
    /// recovery window measured from dispatch clears it and the farm probes
    /// again — no reconnect required).
    /// </summary>
    LostUnknown
}

/// <summary>Time bounds the farm lifecycle runs on.</summary>
public sealed class FarmTargetDurations
{
    /// <summary>How long a PendingConfirm target may go unconfirmed before the outcome is unknown.</summary>
    public TimeSpan PendingConfirmTtl { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How long Returning may last without a conclusive free/vanish signal before it is called returned.</summary>
    public TimeSpan ReturningTtl { get; init; } = TimeSpan.FromMinutes(45);

    /// <summary>
    /// Grace after entering Active before a free-node sighting may conclude
    /// "returned". The node's occupancy in the 0x298D sync lags the march's
    /// stationed-in notice by a few seconds, so a free sighting immediately
    /// after activation is stale data, not a finished gather (verified live:
    /// the free sighting landed ~0.5 s after the arrival stop and resolved
    /// the march mid-gather, straight into a 5017 hero-busy rejection).
    /// </summary>
    public TimeSpan ActiveFreeGrace { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long a lost/depleted node is excluded from re-selection per slot.</summary>
    public TimeSpan LostExclusion { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How long a node a rejected dispatch aimed at is left out of the
    /// selection (only when the rejection says something about the node).
    /// </summary>
    public TimeSpan RejectionExclusion { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Node cache TTL: anything not refreshed by a map view for this long is evicted.</summary>
    public TimeSpan NodeCacheTtl { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How long a dispatched army's own entity id stays registered after its
    /// dispatch. The registration is what recognizes the army's stop next to
    /// the castle as "back home", and a march gathers for hours before it
    /// walks back — so it must outlive the gather, not the walk.
    /// </summary>
    public TimeSpan MarchEntityTtl { get; init; } = TimeSpan.FromHours(12);

    public static FarmTargetDurations Default { get; } = new();
}

/// <summary>Why a slot waits before it may march again.</summary>
public enum FarmCooldownKind
{
    /// <summary>The slot is not waiting.</summary>
    None,

    /// <summary>
    /// Its march left the node and is walking home; the slot marches again
    /// when the army is seen home (or when the measured trip is over).
    /// </summary>
    WalkHome,

    /// <summary>The server refused the last dispatch; the rejection ladder decides when to ask again.</summary>
    Rejected
}

/// <summary>One farm target (a march to one node) with its phase and timestamps.</summary>
public sealed class FarmTargetMachine
{
    public ulong EntityId { get; }
    public DateTime SentAtUtc { get; }
    public AutoFarmSlotPayload Slot { get; }
    public WorldEntity Target { get; }
    public FarmTargetPhase Phase { get; private set; }

    /// <summary>When the march first reached its node; the walk home mirrors this trip.</summary>
    public DateTime? ActivatedAtUtc { get; private set; }
    public bool ActiveReported { get; set; }
    public DateTime PhaseSinceUtc { get; private set; }

    /// <summary>
    /// The march slot the server assigned to this dispatch (create-march reply);
    /// the recall command addresses the march by it. 0 for adopted marches,
    /// whose slot is unknown.
    /// </summary>
    public ulong MarchIndex { get; set; }

    /// <summary>
    /// The marching army's own entity id (create-march reply). Its stop-move
    /// notices give the exact arrival at the node and back home.
    /// </summary>
    public ulong MarchEntityId { get; set; }

    /// <summary>
    /// The node was seen occupied through a 0x298D sync at least once since
    /// dispatch. A march activated by its own arrival stop (0x2957) whose
    /// node sync has not caught up yet must not be concluded "returned" from
    /// the still-free cache entry — the sync occupancy lags the stationed-in
    /// notice by seconds (verified live, 2026-12-08).
    /// </summary>
    public bool SeenOccupied { get; private set; }

    public FarmTargetMachine(ulong entityId, AutoFarmSlotPayload slot, WorldEntity target, DateTime sentAtUtc)
    {
        EntityId = entityId;
        SentAtUtc = sentAtUtc;
        Slot = slot;
        Target = target;
        Phase = FarmTargetPhase.PendingConfirm;
        PhaseSinceUtc = sentAtUtc;
        // Seed the stock estimate from the dispatch-time node snapshot so a
        // gather ETA exists from the first active observation, before the
        // learned-rate samples accumulate.
        LastRemainingResource = target.RemainingResource;
        LastRemainingAtUtc = target.RemainingResource is null ? null : sentAtUtc;
    }

    /// <summary>Construct already in Active (adopted pre-existing march).</summary>
    private FarmTargetMachine(ulong entityId, AutoFarmSlotPayload slot, WorldEntity target,
        DateTime sentAtUtc, FarmTargetPhase phase, bool activeReported)
        : this(entityId, slot, target, sentAtUtc)
    {
        Phase = phase;
        PhaseSinceUtc = sentAtUtc;
        ActiveReported = activeReported;
    }

    public static FarmTargetMachine Adopt(ulong entityId, AutoFarmSlotPayload slot, WorldEntity node, DateTime now) =>
        new(entityId, slot, node, now, FarmTargetPhase.Active, activeReported: true);

    /// <summary>
    /// The march's own entity was seen standing at its node: that is the exact
    /// arrival. It starts the walk-home measurement, and — the entity is our
    /// own army, a direct witness of it — it also confirms a target the node's
    /// occupancy flag has not reported yet, so a node that is slow to flip can
    /// no longer run the target into the pending TTL. Returns true when this
    /// call confirmed the target.
    /// </summary>
    public bool MarkActivated(DateTime when)
    {
        if (ActivatedAtUtc is null)
        {
            ActivatedAtUtc = when;
            PhaseSinceUtc = when;
        }

        if (Phase != FarmTargetPhase.PendingConfirm)
            return false;

        Phase = FarmTargetPhase.Active;
        ActiveReported = true;
        return true;
    }

    /// <summary>Fold one "node present" observation into the state machine.</summary>
    /// <summary>When the node was first absent from a view; a transient gap must not conclude anything.</summary>
    public DateTime? FirstMissingAtUtc { get; private set; }

    /// <summary>Latest observed remaining stock of the target node while gathering.</summary>
    public ulong? LastRemainingResource { get; private set; }

    /// <summary>When <see cref="LastRemainingResource"/> was observed.</summary>
    public DateTime? LastRemainingAtUtc { get; private set; }

    /// <summary>
    /// The node's measured depletion rate (resources/second) while this march
    /// gathers, learned from consecutive remaining-stock observations. This
    /// absorbs hero/tech gathering bonuses and other gatherers on the same
    /// node, which the static catalog rate cannot see.
    /// </summary>
    public double? GatherRatePerSecond { get; private set; }

    /// <summary>
    /// Fold one remaining-stock observation into the rate estimate. Only
    /// decreases while <see cref="FarmTargetPhase.Active"/> are sampled: the
    /// depletion before our march arrived belongs to other gatherers.
    /// </summary>
    public void NoteRemainingResource(ulong remaining, DateTime now)
    {
        if (Phase != FarmTargetPhase.Active)
        {
            // Still en route: keep the seeded stock fresh without learning a
            // rate from other gatherers' depletion.
            LastRemainingResource = remaining;
            LastRemainingAtUtc = now;
            return;
        }
        if (LastRemainingResource is { } previous &&
            LastRemainingAtUtc is { } previousAt &&
            remaining < previous)
        {
            var elapsed = (now - previousAt).TotalSeconds;
            if (elapsed >= 1)
            {
                var rate = (previous - remaining) / elapsed;
                GatherRatePerSecond = GatherRatePerSecond is { } old
                    ? old * 0.5 + rate * 0.5
                    : rate;
            }
        }

        LastRemainingResource = remaining;
        LastRemainingAtUtc = now;
    }

    /// <summary>
    /// Estimated moment gathering finishes (the march starts walking home):
    /// the node drains or the march fills, whichever comes first. Uses the
    /// measured depletion rate when available and falls back to the catalog
    /// node rate. Returns null while the march has not entered the farm or
    /// no usable rate/stock observation exists yet.
    /// </summary>
    public DateTime? EstimateGatherFinishUtc(DateTime now, double? catalogRatePerSecond, ulong marchLoad)
    {
        if (Phase == FarmTargetPhase.Returning)
            return PhaseSinceUtc;
        if (Phase != FarmTargetPhase.Active || LastRemainingResource is not { } remaining)
            return null;
        if (remaining == 0)
            return now;

        var rate = GatherRatePerSecond ?? catalogRatePerSecond;
        if (rate is not { } perSecond || perSecond <= 0)
            return null;

        var amount = marchLoad > 0
            ? Math.Min((double)remaining, (double)marchLoad)
            : remaining;
        return now.AddSeconds(amount / perSecond);
    }

    /// <summary>
    /// Estimated moment the army is back at the castle: gather finish plus
    /// the return trip (the outbound trip mirrored). The caller supplies the
    /// travel estimate (measured outbound trip, or distance over the learned
    /// march speed for adopted marches whose outbound trip is unknown).
    /// </summary>
    public DateTime? EstimateHomeUtc(
        DateTime now,
        TimeSpan? outboundTravel,
        double? catalogRatePerSecond,
        ulong marchLoad)
    {
        if (outboundTravel is not { } travel || travel < TimeSpan.Zero)
            return null;
        if (Phase == FarmTargetPhase.Returning)
            return PhaseSinceUtc + travel;
        return EstimateGatherFinishUtc(now, catalogRatePerSecond, marchLoad) is { } finish
            ? finish + travel
            : null;
    }

    public FarmTargetVerdict ObserveNode(WorldEntity node, DateTime now, FarmTargetDurations durations)
    {
        FirstMissingAtUtc = null;
        if (node.IsOccupied)
            SeenOccupied = true;
        if (node.RemainingResource is { } remaining)
            NoteRemainingResource(remaining, now);
        switch (Phase)
        {
            case FarmTargetPhase.PendingConfirm:
                if (node.IsOccupied)
                {
                    Phase = FarmTargetPhase.Active;
                    PhaseSinceUtc = now;
                    ActivatedAtUtc = now;
                    return FarmTargetVerdict.Activated;
                }

                // A drained node cannot be gathered anymore; treat as gone, not as failure.
                if (node.RemainingResource == 0)
                    return FarmTargetVerdict.LostNodeGone;

                // March still en route. This is never a failure.
                return now - SentAtUtc > durations.PendingConfirmTtl
                    ? FarmTargetVerdict.LostUnknown
                    : FarmTargetVerdict.AwaitingArrival;

            case FarmTargetPhase.Active:
                if (node.RemainingResource == 0 && node.IsOccupied)
                {
                    Phase = FarmTargetPhase.Returning;
                    PhaseSinceUtc = now;
                    return FarmTargetVerdict.EnteredReturning;
                }

                if (!node.IsOccupied)
                {
                    // A free sighting concludes the gather only when the sync
                    // has actually seen this march on the node (SeenOccupied)
                    // and the arrival grace has passed. Activated by the
                    // 0x2957 arrival stop alone, the cache still shows the
                    // node free for a few seconds — concluding here resolved
                    // the march mid-gather and re-dispatched its busy hero
                    // straight into server error 5017 (live-verified).
                    if (!SeenOccupied)
                        return now - SentAtUtc > durations.ReturningTtl
                            ? FarmTargetVerdict.Returned
                            : FarmTargetVerdict.StillActive;
                    if (now - PhaseSinceUtc < durations.ActiveFreeGrace)
                        return FarmTargetVerdict.StillActive;
                    return FarmTargetVerdict.Returned;
                }

                return FarmTargetVerdict.StillActive;

            case FarmTargetPhase.Returning:
                if (!node.IsOccupied)
                    return FarmTargetVerdict.Returned;

                if (now - PhaseSinceUtc > durations.ReturningTtl)
                    return FarmTargetVerdict.Returned;

                return FarmTargetVerdict.StillReturning;

            default:
                return FarmTargetVerdict.StillActive;
        }
    }

    /// <summary>
    /// Fold "node absent from the map view" into the state machine. A single
    /// absence is usually a view/cache gap, so absence only becomes conclusive
    /// once it has persisted for the node-cache TTL; before that the verdict
    /// stays non-conclusive for the current phase.
    /// </summary>
    public FarmTargetVerdict ObserveMissing(DateTime now, FarmTargetDurations durations)
    {
        FirstMissingAtUtc ??= now;
        if (now - FirstMissingAtUtc.Value < durations.NodeCacheTtl)
        {
            return Phase switch
            {
                FarmTargetPhase.PendingConfirm => FarmTargetVerdict.AwaitingArrival,
                FarmTargetPhase.Returning => FarmTargetVerdict.StillReturning,
                _ => FarmTargetVerdict.StillActive
            };
        }

        return Phase switch
        {
            FarmTargetPhase.PendingConfirm => FarmTargetVerdict.LostNodeGone,
            _ => FarmTargetVerdict.Returned
        };
    }
}

/// <summary>
/// Per-account farm target bookkeeping: the live targets, recently-resolved
/// node exclusions and the server-rejection ladder. Replaces the raw
/// <c>_farmTargets</c> dictionary; every entry is cleared on reconnect and shutdown.
/// </summary>
public sealed class FarmTargetLedger
{
    private readonly Dictionary<int, FarmTargetMachine> _targets = new();
    // Recently resolved nodes are account-wide, not per slot: two marches of the
    // same account must not ping-pong onto a node that just finished.
    private readonly List<(ulong EntityId, DateTime ExpiresUtc)> _exclusions = new();
    private readonly Dictionary<int, (DateTime RetryAtUtc, FarmCooldownKind Kind, string ClassKey)> _nextAttemptUtc = new();
    private readonly Dictionary<int, Dictionary<string, int>> _serverErrorClasses = new();
    private readonly Dictionary<int, int> _serverErrorTotal = new();
    // The node each slot most recently resolved, and when. Adoption must not
    // re-adopt the slot's OWN just-finished march (its node still reads
    // occupied in the sync for a few seconds after the resolve) as if it
    // were a pre-existing march from before the farm started.
    private readonly Dictionary<int, (ulong EntityId, DateTime ResolvedAtUtc)> _lastResolved = new();

    public FarmTargetLedger(FarmTargetDurations? durations = null) =>
        Durations = durations ?? FarmTargetDurations.Default;

    public FarmTargetDurations Durations { get; }

    /// <summary>Retry floor for rejections that reflect a hero already out on another march.</summary>
    public static readonly TimeSpan HeroBusyRetryFloor = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The shortest walk-home hold. Even a node beside the castle frees while
    /// its march is still walking home, and dispatching in that window is the
    /// busy-army rejection (error 5043). The march's home stop lifts the hold
    /// early whenever the march entity is known, so the floor only bounds the
    /// blind case (no 0x2957 home sighting).
    /// </summary>
    public static readonly TimeSpan WalkHomeHoldFloor = TimeSpan.FromSeconds(15);

    public int Count => _targets.Count;

    public bool TryGet(int slotIndex, out FarmTargetMachine? machine) =>
        _targets.TryGetValue(slotIndex, out machine);

    public bool Contains(int slotIndex) => _targets.ContainsKey(slotIndex);

    /// <summary>Drop only the node exclusions. Targets, cooldowns and ladders survive; session-boundary callers pair this with <see cref="ClearTargets"/>.</summary>
    public void ClearExclusions() => _exclusions.Clear();

    /// <summary>Drop targets, cooldowns and server-error ladders (reconnect / session reset). Exclusions survive unless the caller also clears them.</summary>
    public void ClearTargets()
    {
        _targets.Clear();
        _nextAttemptUtc.Clear();
        _serverErrorClasses.Clear();
        _serverErrorTotal.Clear();
        _lastResolved.Clear();
    }

    /// <summary>Drop targets and exclusions (full shutdown).</summary>
    public void ClearAll()
    {
        ClearTargets();
        _exclusions.Clear();
        _serverErrorClasses.Clear();
        _serverErrorTotal.Clear();
    }

    public IReadOnlyCollection<FarmTargetMachine> Targets => _targets.Values;

    /// <summary>Ids of nodes currently targeted by any slot (do not double-assign).</summary>
    public IReadOnlySet<ulong> TargetedIds =>
        _targets.Values.Select(target => target.EntityId).ToHashSet();

    /// <summary>Ids every dispatch must leave alone right now: targeted nodes plus recently resolved nodes (expired entries purged). Account-wide.</summary>
    public IReadOnlySet<ulong> ExcludedIds(DateTime now)
    {
        _exclusions.RemoveAll(entry => entry.ExpiresUtc <= now);
        var excluded = _exclusions.Select(entry => entry.EntityId).ToHashSet();
        foreach (var target in _targets.Values)
            excluded.Add(target.EntityId);
        return excluded;
    }

    /// <summary>Record a new dispatch and return the machine.</summary>
    public FarmTargetMachine Begin(int slotIndex, ulong entityId, AutoFarmSlotPayload dispatchedSlot,
        WorldEntity target, DateTime now)
    {
        var machine = new FarmTargetMachine(entityId, dispatchedSlot, target, now);
        _targets[slotIndex] = machine;
        return machine;
    }

    /// <summary>Adopt a march the server already confirmed on a matching, occupied node.</summary>
    public FarmTargetMachine Adopt(int slotIndex, ulong entityId, AutoFarmSlotPayload slot, WorldEntity node, DateTime now)
    {
        var machine = FarmTargetMachine.Adopt(entityId, slot, node, now);
        _targets[slotIndex] = machine;
        return machine;
    }

    public void Remove(int slotIndex) => _targets.Remove(slotIndex);

    /// <summary>Clear one slot's retry pause (the march entity confirmed it is home).</summary>
    public void ClearSlotCooldown(int slotIndex) => _nextAttemptUtc.Remove(slotIndex);

    /// <summary>Exclude one node from re-selection until <paramref name="expiresUtc"/>.</summary>
    public void Exclude(ulong entityId, DateTime expiresUtc) =>
        _exclusions.Add((entityId, expiresUtc));

    /// <summary>True when this slot resolved a march on <paramref name="entityId"/> within <paramref name="window"/> — that occupied sighting is the slot's own finishing march, not a pre-existing one to adopt.</summary>
    public bool RecentlyResolvedNode(int slotIndex, ulong entityId, DateTime now, TimeSpan window) =>
        _lastResolved.TryGetValue(slotIndex, out var last) &&
        last.EntityId == entityId &&
        now - last.ResolvedAtUtc < window;

    /// <summary>
    /// Conclusive resolution: drop the target and hold the slot while the
    /// march walks home. A node the march successfully gathered from is not
    /// excluded — it stays a candidate until it is drained.
    /// <paramref name="travelEstimate"/> supplies the outbound-trip estimate
    /// for machines that were never measured (adopted marches): without it
    /// their walk-home hold collapses to the 15 s floor while the real walk
    /// takes ~40 s, and the next dispatch earns a 5017 hero-busy rejection.
    /// </summary>
    public void Resolve(int slotIndex, bool returned, DateTime now, TimeSpan? travelEstimate = null)
    {
        FarmTargetMachine? machine = null;
        if (_targets.TryGetValue(slotIndex, out var current))
        {
            machine = current;
            _lastResolved[slotIndex] = (machine.EntityId, now);
            // A node the march successfully gathered from is NOT excluded: the
            // march goes back to the same node until it is drained (the user's
            // rule: stay on one node until it is finished, then move on). Only
            // nodes that vanished or were rejected stay excluded. Concurrent
            // targeting is already prevented by the live TargetedIds set.
            if (!returned)
                _exclusions.Add((machine.EntityId, now + Durations.LostExclusion));

            _targets.Remove(slotIndex);
        }

        if (returned)
            NoteDispatchAccepted(slotIndex); // a completed march clears the rejection ladder

        if (machine is null)
            return;

        // Armed after the ladder clear above (NoteDispatchAccepted wipes it).
        // "The node freed" and "the node is gone" both mean the march LEFT the
        // node and is still walking home. Hold the slot for the measured
        // outbound trip (the return trip mirrors it) plus a margin, so the
        // army is not rejected as busy on the first re-try. The hold always
        // applies: a node right next to the castle frees while its march is
        // still seconds from home, and dispatching in that window is exactly
        // the busy-army error 5043 — so even the shortest trip gets the floor.
        // A march that was never seen on its node turned around somewhere on
        // the way: the time it has been out is the upper bound of its way back.
        var travel = travelEstimate
            ?? (machine.ActivatedAtUtc is { } activated
                ? activated - machine.SentAtUtc
                : returned ? TimeSpan.Zero : now - machine.SentAtUtc);
        _nextAttemptUtc[slotIndex] = (
            now.AddSeconds(Math.Max(travel.TotalSeconds * 1.5 + 10, WalkHomeHoldFloor.TotalSeconds)),
            FarmCooldownKind.WalkHome,
            string.Empty);
    }

    // ---- server-rejection ladder -------------------------------------------

    /// <summary>Next time this slot may dispatch again (rejection backoff or walk-home hold); null when not waiting.</summary>
    public DateTime? RetryAtUtc(int slotIndex) =>
        _nextAttemptUtc.TryGetValue(slotIndex, out var wait) ? wait.RetryAtUtc : null;

    public bool IsCoolingDown(int slotIndex, DateTime now) =>
        _nextAttemptUtc.TryGetValue(slotIndex, out var wait) && now < wait.RetryAtUtc;

    /// <summary>What the slot is waiting for: its own march to walk home, or the server's rejection to age.</summary>
    public FarmCooldownKind CooldownKind(int slotIndex) =>
        _nextAttemptUtc.TryGetValue(slotIndex, out var wait) ? wait.Kind : FarmCooldownKind.None;

    /// <summary>Per-class rejection counters (e.g. "error_5005", "error_5016", "no_reply").</summary>
    public IReadOnlyDictionary<string, int> ServerErrorClasses(int slotIndex) =>
        _serverErrorClasses.TryGetValue(slotIndex, out var classes)
            ? classes
            : new Dictionary<string, int>();

    public int ServerErrorTotal(int slotIndex) =>
        _serverErrorTotal.GetValueOrDefault(slotIndex);

    /// <summary>
    /// Book one dispatch the server refused: drop its target record, arm the
    /// rejection ladder and — only when the refusal says something about the
    /// <em>node</em> — keep that node out of the next selections. A refusal
    /// that is about the formation (the hero already leads another march) says
    /// nothing about the node, which stays a perfectly good target; excluding
    /// it would make the retries march further and further out for no reason
    /// and run the view out of nodes. Returns the delay applied.
    /// </summary>
    public TimeSpan NoteRejectedDispatch(int slotIndex, FarmTargetMachine dispatched, WorldEntity target,
        string classKey, bool nodeSuspect, DateTime now,
        TimeSpan? minimumDelay = null, TimeSpan? flatDelay = null)
    {
        if (_targets.TryGetValue(slotIndex, out var current) && ReferenceEquals(current, dispatched))
            _targets.Remove(slotIndex);

        if (nodeSuspect)
            Exclude(target.EntityId, now + Durations.RejectionExclusion);

        return NoteServerError(slotIndex, classKey, now, minimumDelay, flatDelay);
    }

    /// <summary>
    /// Count one rejected dispatch (or a no-reply outcome) and arm the backoff
    /// ladder. Returns the delay applied. The ladder is only fed by server
    /// rejections — never by heuristic clocks. A class whose rejection reflects
    /// a long-lived condition (for example error 5017: the hero is already out
    /// on another march) passes a <paramref name="minimumDelay"/> so the ladder
    /// starts slower instead of re-asking every 30 seconds.
    /// </summary>
    public TimeSpan NoteServerError(int slotIndex, string classKey, DateTime now,
        TimeSpan? minimumDelay = null, TimeSpan? flatDelay = null)
    {
        if (!_serverErrorClasses.TryGetValue(slotIndex, out var classes))
            _serverErrorClasses[slotIndex] = classes = new Dictionary<string, int>();
        classes[classKey] = classes.GetValueOrDefault(classKey) + 1;

        _serverErrorTotal[slotIndex] = _serverErrorTotal.GetValueOrDefault(slotIndex) + 1;
        // The ladder is keyed by error class (distinct counters per class):
        // a class's first rejection starts at the bottom even when other
        // classes have already driven this slot deep into their ladders.
        var classCount = classes[classKey];
        var delaySeconds = flatDelay is { } flat
            ? flat.TotalSeconds
            : Math.Max(
                minimumDelay?.TotalSeconds ?? 0,
                Math.Min(300, 30 * (1 << Math.Min(classCount - 1, 4))));
        _nextAttemptUtc[slotIndex] = (now.AddSeconds(delaySeconds), FarmCooldownKind.Rejected, classKey);
        return TimeSpan.FromSeconds(delaySeconds);
    }

    /// <summary>The server accepted (or at least did not reject) this slot's dispatch: clear the ladder.</summary>
    public void NoteDispatchAccepted(int slotIndex)
    {
        _serverErrorClasses.Remove(slotIndex);
        _serverErrorTotal.Remove(slotIndex);
        _nextAttemptUtc.Remove(slotIndex);
    }
}

/// <summary>Where a marching army's stop happened, relative to the node it was sent to and the home castle.</summary>
public enum FarmMarchStop
{
    /// <summary>Neither on the node nor next to the castle: not a point of the march's life.</summary>
    Elsewhere,

    /// <summary>Standing on the node it was sent to: the march arrived.</summary>
    AtNode,

    /// <summary>Standing next to the home castle: the march is back.</summary>
    Home
}

/// <summary>
/// Tells an army's arrival at its node from its return home by the position
/// its stop-move notice carries. Pure geometry, so it is verified offline.
/// </summary>
public static class FarmMarchGeometry
{
    /// <summary>
    /// A stop within this distance of a place counts as standing on it:
    /// 20,000 map units, a little over three grid cells (a cell is 6,000).
    /// </summary>
    public const long ArrivalRadius = 20000;

    /// <summary>
    /// Classifies the stop at (<paramref name="x"/>, <paramref name="y"/>).
    /// The nearer of the two places wins: a resource node right next to the
    /// castle must not be mistaken for "back home" — an outbound march that
    /// stops on it is arriving, not returning.
    /// </summary>
    public static FarmMarchStop ClassifyStop(long x, long y,
        bool hasCastle, long castleX, long castleY,
        bool hasNode, long nodeX, long nodeY)
    {
        var castleDistance = hasCastle ? Distance(x, y, castleX, castleY) : long.MaxValue;
        var nodeDistance = hasNode ? Distance(x, y, nodeX, nodeY) : long.MaxValue;
        if (nodeDistance < ArrivalRadius && nodeDistance <= castleDistance)
            return FarmMarchStop.AtNode;
        return castleDistance < ArrivalRadius ? FarmMarchStop.Home : FarmMarchStop.Elsewhere;
    }

    private static long Distance(long ax, long ay, long bx, long by) =>
        Math.Max(Math.Abs(ax - bx), Math.Abs(ay - by));
}

/// <summary>Whether a re-applied plan may send the recalled slots out again.</summary>
public static class FarmRecallPolicy
{
    /// <summary>
    /// Only a fresh Start re-arms them. Every edit of a running plan (a slot
    /// toggled, a slider moved, a resource picked) re-sends the whole plan,
    /// and that must not send the recalled troops out again behind the user's back.
    /// </summary>
    public static bool RearmsRecalledSlots(bool planWasRunning, bool nextPlanEnabled) =>
        nextPlanEnabled && !planWasRunning;
}

/// <summary>When the farm worker thread ends.</summary>
public static class FarmWorkerPolicy
{
    /// <summary>
    /// The worker leaves when it is told to (disconnect, an unknown dispatch
    /// outcome) or when a stopped farm has no march left to watch. A stopped
    /// farm keeps its worker while marches it sent are still out, so their
    /// return is still recognized and shown.
    /// </summary>
    public static bool ShouldExit(bool stopRequested, bool planEnabled, int liveTargets) =>
        stopRequested || (!planEnabled && liveTargets == 0);
}

/// <summary>
/// The map node cache: every node carries the time it was last seen; entries
/// not refreshed for the TTL are evicted so "depleted/gone" nodes can be
/// rediscovered as free. Replaces the plain <c>_farmNodes</c> dictionary.
/// </summary>
public sealed class FarmNodeCache
{
    private readonly Dictionary<ulong, WorldEntity> _nodes = new();

    public FarmNodeCache(TimeSpan? nodeTtl = null) => NodeTtl = nodeTtl ?? TimeSpan.FromMinutes(10);

    public TimeSpan NodeTtl { get; }

    public int Count => _nodes.Count;

    public IReadOnlyCollection<WorldEntity> Values => _nodes.Values;

    public bool TryGet(ulong entityId, out WorldEntity? node)
    {
        var found = _nodes.TryGetValue(entityId, out var value);
        node = value;
        return found;
    }

    public bool Contains(ulong entityId) => _nodes.ContainsKey(entityId);

    /// <summary>Insert or merge a synced entity; refreshes its last-seen time.</summary>
    public void InsertOrMerge(WorldEntity entity, DateTime now)
    {
        entity.LastSeenUtc = now;
        if (entity.Kind == Protocol.CollectEntityKind &&
            _nodes.TryGetValue(entity.EntityId, out var current))
        {
            entity = WorldEntity.MergeNodeUpdate(current, entity);
            entity.LastSeenUtc = now;
        }

        _nodes[entity.EntityId] = entity;
    }

    /// <summary>Remove entries not refreshed within the TTL; returns the evicted ids.</summary>
    public IReadOnlyList<ulong> EvictStale(DateTime now)
    {
        var stale = _nodes.Where(pair => now - pair.Value.LastSeenUtc > NodeTtl)
            .Select(pair => pair.Key)
            .ToList();
        foreach (var id in stale)
            _nodes.Remove(id);
        return stale;
    }

    public void Clear() => _nodes.Clear();
}

/// <summary>
/// The create-march (0x278F) reply gate. The worker drains it right before
/// every send, so any reply taken afterwards is attributable to the request
/// just sent. Stale, pre-dispatch replies can never confirm a dispatch.
/// </summary>
public sealed class FarmReplyGate
{
    private readonly BlockingCollection<CreateMarchResult> _replies = new();

    // Replies still owed by timed-out dispatches. The create-march reply
    // carries no target/hero correlation, so a reply that lands after its
    // dispatch timed out is indistinguishable from the next dispatch's
    // reply by payload — only FIFO order separates them. The worker marks
    // each timeout here, and the next await discards that many leading
    // replies instead of attributing the stale one to the new slot (which
    // would register the wrong march entity under the wrong slot). Only
    // the serialized farm worker touches this counter.
    private int _staleExpected;

    /// <summary>Record that one timed-out dispatch may still produce a late reply to discard.</summary>
    public void ExpectStale() => _staleExpected++;

    /// <summary>Drop every queued reply; returns how many were discarded.</summary>
    public int DiscardStale()
    {
        var discarded = 0;
        while (_replies.TryTake(out _))
            discarded++;
        if (discarded > 0)
            _staleExpected = Math.Max(0, _staleExpected - discarded);
        return discarded;
    }

    public void Enqueue(CreateMarchResult reply) => _replies.TryAdd(reply);

    /// <summary>
    /// Dequeue the next genuine reply within <paramref name="timeout"/>,
    /// discarding any replies still owed by timed-out dispatches first;
    /// null means the outcome is unknown.
    /// </summary>
    public CreateMarchResult? AwaitNext(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero || !_replies.TryTake(out var reply, remaining))
                return null;
            if (_staleExpected > 0)
            {
                _staleExpected--;
                continue;
            }

            return reply;
        }
    }

    public int Count => _replies.Count;
}

/// <summary>Result of one map-refresh attempt (0x2797 → 0x2798).</summary>
public enum FarmMapRefreshResult
{
    Success,
    Rejected,
    TimedOut
}

/// <summary>
/// Tracks one outstanding map refresh: the worker snapshots the versions
/// before sending 0x2797 and then waits for either a success or a rejection.
/// A non-zero field 99 on 0x2798 is a failed refresh and must never arm a dispatch.
/// </summary>
public sealed class FarmMapRefreshTracker
{
    private readonly AutoResetEvent _signal = new(false);
    private readonly object _gate = new();
    private ulong _okVersion;
    private ulong _failVersion;
    private ulong _snapshotOk;
    private ulong _snapshotFail;
    private int _lastErrorCode;

    /// <summary>Error code of the last failed refresh (0 when the last one succeeded or none failed).</summary>
    public int LastErrorCode
    {
        get { lock (_gate) return _lastErrorCode; }
    }

    /// <summary>Snapshot the current versions before issuing the request.</summary>
    public void NoteRequest()
    {
        lock (_gate)
        {
            _snapshotOk = _okVersion;
            _snapshotFail = _failVersion;
        }

        _signal.Reset();
    }

    /// <summary>Record the server's 0x2798. Non-zero field 99 = rejected.</summary>
    public void NoteReply(bool success, int errorCode)
    {
        lock (_gate)
        {
            if (success)
                _okVersion++;
            else
            {
                _failVersion++;
                _lastErrorCode = errorCode;
            }
        }

        _signal.Set();
    }

    /// <summary>Wait for the outcome of the request marked by <see cref="NoteRequest"/>.</summary>
    public FarmMapRefreshResult AwaitOutcome(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            _signal.WaitOne(TimeSpan.FromMilliseconds(50));
            lock (_gate)
            {
                if (_okVersion != _snapshotOk)
                    return FarmMapRefreshResult.Success;
                if (_failVersion != _snapshotFail)
                    return FarmMapRefreshResult.Rejected;
            }
        }

        lock (_gate)
        {
            if (_okVersion != _snapshotOk)
                return FarmMapRefreshResult.Success;
            if (_failVersion != _snapshotFail)
                return FarmMapRefreshResult.Rejected;
        }

        return FarmMapRefreshResult.TimedOut;
    }
}

/// <summary>What the UI should do with a Farm plan right now (D9).</summary>
public enum FarmPlanSend
{
    /// <summary>Connected: send the plan to the backend now.</summary>
    Send,

    /// <summary>Not connected: keep the saved plan; it is applied on the next connect.</summary>
    OfflineWillStart,

    /// <summary>Auto Farm is disabled; nothing to send.</summary>
    Stopped
}

/// <summary>Pure decision behind the Save button's messaging (D9).</summary>
public static class FarmPlanSendPolicy
{
    public static FarmPlanSend Decide(bool connected, bool planEnabled) =>
        !planEnabled ? FarmPlanSend.Stopped
        : !connected ? FarmPlanSend.OfflineWillStart
        : FarmPlanSend.Send;
}

/// <summary>How much of one army stack remains after all participating slots reserve their selections.</summary>
public static class FarmArmySelectionPolicy
{
    public static ulong TroopsStillFree(
        ulong owned,
        IReadOnlyList<AutoFarmSlotPlan> slots,
        uint slotCount,
        uint troopId,
        int excludeSlot)
    {
        var planned = 0UL;
        var count = (int)Math.Min(slotCount, (uint)slots.Count);
        for (var index = 0; index < count; index++)
        {
            if (index == excludeSlot)
                continue;

            var slot = slots[index];
            if (!slot.Enabled ||
                slot.TroopId == 0 ||
                slot.TroopCount == 0 ||
                slot.Hero1 == 0)
                continue;

            if (slot.TroopId == troopId)
                planned += slot.TroopCount;
            if (slot.VehicleId == troopId)
                planned += 1;
        }

        return owned - Math.Min(owned, planned);
    }

    public static ulong TroopsStillFree(
        ulong owned,
        IReadOnlyList<AutoFarmSlotPayload> slots,
        uint slotCount,
        uint troopId,
        int excludeSlot)
    {
        var planned = 0UL;
        var count = (int)Math.Min(slotCount, (uint)slots.Count);
        for (var index = 0; index < count; index++)
        {
            if (index == excludeSlot)
                continue;

            var slot = slots[index];
            if (!slot.Enabled ||
                slot.TroopId == 0 ||
                slot.TroopCount == 0 ||
                slot.Hero1 == 0)
                continue;

            if (slot.TroopId == troopId)
                planned += slot.TroopCount;
            if (slot.VehicleId == troopId)
                planned += 1;
        }

        return owned - Math.Min(owned, planned);
    }
}
