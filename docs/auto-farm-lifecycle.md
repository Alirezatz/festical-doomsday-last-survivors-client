# Auto Farm — farm lifecycle state machine (design)

Scope: `FesticalDoomsday.Client` backend (`BackendService.Account`), one Auto Farm slot.
The states are driven by captured protocol signals (`0x28FE/0x28FF` MapSearch,
`0x278F` create-march reply, `0x298D` entity sync, `0x2798` view-map reply,
`0x2BBB` region). `0x298D` remains entity evidence, but it is not the primary
source for choosing a currently free node.

## States (per slot)

```
                dispatch                 0x278F error != 0            (conclusive)
   Idle ───────────────► Dispatched ────────────────► Blocked(backoff by error class)
                            │  ▲                         │  after ladder delay
            0x278F ok       │  │ 30 s, no reply            ▼
                            ▼  │                        Idle
                     PendingConfirm ──(no occupied sighting for 15 min)──► Unknown (1 min recovery window)
                            │                                                       ▲
         node occupied      │                                                       │
                            ▼                                                       │
                          Active ──(node.Remaining==0 still occupied)──► Returning  │
                            │                                             │         │
         node free /        │                                  node free / vanish   │
         vanish / remaining=0 (expires)
                            ▼                                             ▼         │
                          Idle (run a fresh MapSearch for the resource — every march
                          gets a fresh server-selected candidate)
```

Unknown: never treated as success, and never blocks the fleet. A slot-level
unknown (no `0x278F` reply within 30 s, the PendingConfirm TTL expiring, or a
node that never shows occupied) quarantines only that slot
(`_farmOutcomeUnknownSinceUtc`, measured from its dispatch) while the other
slots keep farming. The quarantine is time-boxed by an evidence ladder, so the
slot resumes on its own with no reconnect and no user action: conclusive
evidence (the adoption path spotting the slot's own occupied node, a home stop,
or a collect report) clears it immediately; otherwise, once the 1-minute
recovery window passes with no sighting, the farm clears it and probes with a
fresh dispatch — the server's busy-army rejections (5017/5043) and their retry
ladders guard the probe if the march is in fact still out. The only thing that
stops a slot (or the farm) outright is the user's own Stop.

## Which wire signal drives which transition

| Transition | Driver |
|---|---|
| Idle → TargetSearch | slot has no live candidate: `0x28FE` is sent with resource type and requested level |
| TargetSearch → Idle | `0x28FF` succeeds: candidate entity/position is stored and the slot proceeds to dispatch |
| TargetSearch → RetryLevel | `0x28FF` reports an error: the pending search descends to the next fallback level |
| TargetSearch → Blocked | no usable target remains after fallback; the slot retries on the normal search schedule |
| Idle → Dispatched | `0x278E` sent by the worker (reply queue drained first, see D4) |
| Dispatched → PendingConfirm | `0x278F` with field 99 == 0 (conclusive success) |
| Dispatched → Blocked | `0x278F` with field 99 != 0 — retry ladder keyed by error code (distinct counters per class) |
| Dispatched → Unknown | no `0x278F` within 30 s |
| PendingConfirm → Active | `0x298D`: matching `kind=103` node reports occupied (component 2 profile present **or** component 9 field 5 != 0) |
| PendingConfirm → Lost(node gone) | node absent from the cache or reports remaining 0 — MapSearch finds a fresh target for the next march |
| PendingConfirm → Unknown | no occupied sighting for 15 min — slot-level unknown with a 1-minute recovery window |
| Active → Returning | `0x298D`: node present but `component 9 field 4` (remaining) dropped to 0 while still occupied |
| Active/Returning → Idle (Returned) | `0x298D`: node explicitly **free**, or node vanished/evicted — conclusive "gathering ended" |
| Returning → Idle (Returned) | 45 min TTL without a conclusive signal |
| any → Lost | node confirmed/targeted but absent from the map view past the node TTL |

## The region dependency (D7)

Auto Farm cannot do anything until the game announces the session's world region
(`0x2BBB IntoRegionNotice`) and this account's castle position (component 1 of its
own `kind=101` entity in `0x298D`). Without both there is no `0x2797` to send and
no coordinates to target, so the worker parks in `waiting_map`, retries the
refresh on reconnect, and — after 60 s of silence — reports a hard, actionable
error status naming the missing piece ("the world region (0x2BBB …)" vs "the
castle position" vs "the world kingdom") instead of sitting silently forever.
Every connection completes the full world handshake at connect time — there is
no degraded session mode — so when the region has not been announced yet the
worker simply keeps waiting (and reporting, after 60 s) until the pushes
arrive, and works as soon as they do.

## The march entity

The dispatch reply names the marching army's own entity id (reply field 1.3 —
verified live: the id reappears in the 0x2957 stop-move frames at the node's
coordinates). The backend registers every dispatched entity and watches its
stops: standing at the node confirms the walk-home measurement, and standing
next to the castle means the march is home — the walk-home hold drops and the
slot may re-dispatch immediately. The registry lives independently of the
target machine (which resolves the moment the node frees), so the home stop is
always recognized. Verified live (TestACC, 5 slots × 5 troops, 5.5 min):
31 dispatches, 26 home events, zero stalls.

## The march cycle

A march that left its node (the node freed) is **still walking home** — the
hero stays busy until it arrives. The ledger measures the outbound trip
(dispatch → first occupied sighting) and holds the slot for the same duration
plus a margin before re-dispatching, so the army is not rejected as busy. The
hold **always** applies — short trips take the `WalkHomeHoldFloor` (15 s) —
because a node right next to the castle frees while its march is still seconds
from home, and dispatching in that window is exactly the busy-army error 5043;
the march's own home stop (`0x2957`) lifts the hold early whenever the march
entity is known. A residual busy-army rejection retries flat every 25 s instead
of growing a ladder. The march's stops are classified by which place they stand
nearer to (`FarmMarchGeometry.ClassifyStop`): a stop on the node is the arrival
— **even when the node sits right next to the castle** — and only a stop nearer
the castle than to its node is the return home. The old castle-first ±20000 box
read every such arrival as "back home" and resolved gathering marches, which
freed the slot to dispatch a busy army. Every successful or rejected node is
eligible again through MapSearch; no lost/suspect/rejected-node exclusion list
is retained.

## Recall (returning a march home)

The dispatch reply carries the march slot the server assigned (its march-info
field 1; verified live: a reply with field 1 = 5 answers the MoveBack sweep on
index 5, and empty slots answer error 5005). The farm stores that index on the
slot's target machine and recalls with the game's own MoveBack command
(`0x2790`, TargetType 3, `MarchIndex` + region id). A recalled slot is paused:
the farm never re-dispatches it until the panel resumes it, so "recall" really
means "bring the troops home". Recalled slots are still reconciled, so the
return home is detected (the march resolves, the card flips to Resume), and a
fresh Start/Stop re-arms every recalled slot.

**Stopping the farm recalls everything, without waiting.** When a running
plan transitions enabled → disabled, every out march (target machine, busy
entry or dispatch-time MarchIndex mapping) is parked as recalled and issued
its MoveBack back-to-back, fire-and-forget — no reply is awaited and the
return walk is never blocked on; the troops come home on the server's
schedule while the account stays stopped. Re-saving an already-stopped plan
recalls nothing (only the transition counts).

**Auto Farm and Auto Bounty are mutually exclusive.** The two features drive
the account around different maps over the same heroes/troops, so they must
never run together: starting Auto Farm turns Auto Bounty off (its claimed
formation is released to the farm), and starting Auto Bounty stops a running
Auto Farm through the normal stop path (worker stop + fire-and-forget recall
of every march), so the armies serve Bounty instead. The switch is enforced
in the backend (`SetAutoFarmPlan`/`SetBountyAuto`), covering both frontends
and the CLI; the panel state follows from the emitted `bounty_state` /
`farm_status` events.

## The panel snapshot (`farm_state`)

The Auto Farm window asks the backend for a `farm_state` snapshot when it opens
(and re-renders on every `farm_status`). Each of the five slots reports its live
state — `empty / marching / gathering / returning / blocked / cooldown / off` —
plus the composition of the march it holds (heroes, vehicle, troop stack and
count, target position), so the cards show *what is actually out* rather than
what the plan hopes to send.

## The plan rules the panel mirrors

1. A hero can lead only one march (server error 5017 otherwise): the plan may not
   carry the same hero on two active slots, the panel's roster grays out
   heroes another slot claims, and `farm_plan` validation rejects duplicates.
   Vehicles are exempt — the same vehicle may carry every march.
2. Troop counts are independent per slot: changing one slider does not change
   the range or count of another slot. Each slider can use up to the stack the
   account owns; the plan rejects a combined amount above that stock, and no
   automatic balancing reduces or redistributes the user's choices.
3. A slot participates only when its composition is complete (hero + troop +
   count); untouched slots are skipped silently instead of raising errors, and
   the panel's single Start Farm button saves the plan and applies it in one
   click.
4. Two panel switches ride with the plan: **Human Simulator** — after every
   return the next dispatch waits a random 5–30 s (`human_simulate`), on top of
   the walk-home hold, so the account's rhythm looks like a person playing —
   and **Developer Mode** (`developer_mode`) — the cards show every march event
   (dispatch, arrival, home, rejections, the human-sim pause); with it off the
   participating slots stay on a calm "Gathering" chip and never churn, while
   the console log keeps everything. The account card's AUTO FARM button lights
   up green (its `active` style) while the backend runs the enabled plan.

## Hero portraits

`Assets/portraits/hero/hero_<id>.png` contains the round hero icons used by the
panel, and `Assets/portraits/heroskin/` contains the available full-body art.
Heroes without an image use the fallback avatar.

## Invariants

1. A free node **during PendingConfirm is expected** (the march is en route) and is
   never a failure and never a return signal. It is reported as a visible
   "waiting for the march" state, rate-limited.
2. The back-off ladder applies only to **server rejections** (`0x278F` field 99 != 0),
   keyed by error-code class. Heuristic clocks never produce a failure by themselves.
3. A target is removed only on a conclusive signal: node explicitly free, remaining
   dropped to 0, node vanished/evicted. Everything else is a bounded wait with a
   visible per-slot status.
4. Stale `0x278F` replies cannot confirm a dispatch: the worker drains the farm reply
   queue **before** every send and dequeues only after the send. Any reply it takes is
   attributable to the request it just sent. Slots are serialized (one worker thread,
   plus a dispatch gate), so two slots can never consume each other's replies.
5. `0x2798` with field 99 != 0 is a **failed** refresh: dispatch never happens on
   stale data; the worker keeps `waiting_map` and retries.
6. Nodes carry `LastSeenUtc`; anything not refreshed for 10 minutes is evicted. Nodes
   that vanish must not pin a slot — a targeting slot discovers the eviction and takes
   the conclusive "gone" path.
7. Merge rule for `0x298D` deltas (single rule, in `WorldEntity.MergeNodeUpdate`):
   explicit occupancy signal (component 2 or component 9 field 5) wins; else if the
   delta reports remaining == 0 the node is treated as free (depleted ⇒ conclusive);
   else the previous occupancy state is kept (a silent delta never flips occupancy).
   Config/level/stock keep "explicit wins, unknown never erases known".
8. Error **5017** on `0x278F` means the server refuses the formation itself, and the
   dominant live cause is: **one of the slot's heroes is already leading another
   march** — a manual march, or one sent before Auto Farm started. Verified live
   (2026-11-28, TestACC): the same node and troops are accepted with a free main hero
   and rejected with `98069927` while its hero is out. The client cannot see which
   hero stands on which node (`0x298D` carries no march composition), so this class
   is reported as `error_kind=hero_busy` with an actionable message and retries on a
   slower floor (2 min) — the slot self-heals once the hero's march returns. The
   hero-overlap check between Auto Farm slots (`waiting_formation`) still prevents
   sharing a hero inside the plan; it just cannot cover marches the farm does not
   track.
9. Error **5043** on `0x278F` is the busy-army class for the troops: the dispatch
   fired while the slot's army is still inside its previous march. Verified live
   (2026-11-29, the fullgether capture): the real client re-marches each of five
   nodes (717–14,635 units from the castle) minutes apart and is accepted every
   time — the refusal only ever fires for a dispatch sent while the previous march
   is still out. Like 5017 it says nothing about the node: the node stays a
   candidate and the slot retries flat (25 s). The always-armed walk-home hold
   (15 s floor) and the nearer-place stop classification are what prevent the
   premature dispatch in the first place; a residual 5043 is the safety net, not
   the plan. Reported as `error_kind=army_busy`.

## Exclusions

Nodes are not excluded after loss, return, suspect rejection, or busy-army
rejection. MapSearch runs for every new march and lets the server choose a fresh
candidate. The only node-level exclusion is the live target assignment: one active
march cannot be assigned twice to the same slot cycle. Server busy-army rejections
(5017/5043) remain handled by cooldown/backoff and never poison a node.

## Target acquisition and node level

The target machine is search-first. Before dispatch, the slot must obtain a
candidate through `0x28FE`/`0x28FF` MapSearch:

1. `0x28FE` carries `SearchType`, `SearchLevel`, and the castle position.
   Search types are 1 FOOD, 2 WOOD, 3 STEEL, and 4 OIL.
2. A success reply `0x28FF` carries entity id, position, search type and
   search level. The reply is authoritative for that resource search and becomes
   the candidate inserted into the local node ledger.
3. A reply with `ErrorCode != 0` is negative for the requested level. The
   pending attempt decrements that level and searches again. The ladder is
   `7 → 6 → 5 → 4 → 3 → 2 → 1 → 0`; `0` means automatic level selection.
   The configured slot level is not changed during fallback.
4. At level `0`, the server can return any compatible node level. The slot
   reports the real returned level and dispatches to that result.
5. If level `0` is also rejected, the pending search is cleared; the worker
   retries later. No stale cache candidate is dispatched while MapSearch is
   actively determining the next target.

Only one pending MapSearch entry exists per resource type:

- `Requested`: search is in flight or waiting for a reply.
- `Replied`: candidate is known and waiting for dispatch.
- `InMarch`: the chosen candidate is owned by an active march, preventing
  duplicate searches for the same resource while it is in use.

A repeated search while `Requested` or `InMarch` is not sent. `Requested` retries
sending after 30 seconds if no reply has arrived. On success, the entry is retained
until the march target is resolved; on explicit node loss or removal, the entry is
released and a fresh search starts.

The legacy `FarmNodeCache` remains fallback/support data and receives/merges
MapSearch candidates and `0x298D` updates. It is not allowed to override a live
MapSearch result. Cache behavior still follows stock evidence: known remaining > 0,
unknown remaining (null), then never known-0. Search is asynchronous; the dispatch
loop may inspect the reply later and must never consume a stale reply from another
slot. Reply and dispatch accounting stay serialized under `_farmLock` and by the
worker's reply drain.

The panel exposes node level as **Auto** or a resource-specific level in the
supported range `1..MaxNodeLevel`. Auto persists as `NodeLevel=0`; a numeric
choice is preserved on Save and remains the preferred search level. Negative
MapSearch replies change only the temporary attempt level, never the saved plan.

## Live-verified corrections (2026-12-08, GUI session, account 135)

A 16-minute Debug capture from the Avalonia UI (3 slots, ~40 march cycles)
showed 16 server rejections — **all of them 5017 hero-busy** — plus one
no-reply timeout that stopped the whole worker. Frame-level tracing of one
march (`0x285e` move path → `0x2957` stop at the node → `0x2bd6` out-stationed
→ `0x2957` stop home) pinned the chain:

1. **Premature "returned" at arrival.** The march's arrival stop activated
   the target, but the node's occupancy in the `0x298D` sync still read free
   for a few seconds (the sync lags the stationed-in notice). The next
   reconcile concluded *Returned* ~0.5 s after arrival, mid-gather. Fix:
   a free sighting concludes *Returned* in Active only after the sync has
   actually seen the node occupied (`SeenOccupied`) **and** a 20 s arrival
   grace (`ActiveFreeGrace`) has passed; the home stop / collect report
   remains the conclusive end otherwise.
2. **Adoption of the slot's own finishing march.** Right after that
   premature resolve, the adoption path re-adopted the same node (still
   reading occupied, owned by us) as a fresh Active machine with no measured
   travel — its later resolve collapsed the walk-home hold to the 15 s
   floor while the real walk took ~40 s. Fix: adoption skips the node the
   slot resolved within the last 3 minutes (`RecentlyResolvedNode`), and
   `Resolve` takes a caller-supplied travel estimate (castle↔node distance
   over the learned march speed) for unmeasured machines.
3. **No march-busy gate.** Nothing stopped a slot from dispatching while its
   own previous march was still out — the timers were the only guard, and
   they lost the race above into 5017 (~30% of attempts in the capture; the
   CLI manual runs never raced this way because a human-paced loop
   effectively waited for return). Fix: an accepted dispatch registers a
   per-slot busy entry released only by home evidence (castle stop or the
   collect report) or a fallback bound (travel + catalog-rate gather +
   travel + 5 min). Dispatch while busy is skipped locally
   (`waiting_march_home`), never sent.
4. **No-reply timeout killed the farm.** A dispatch sent while the previous
   march was still walking home had its `0x278F` answered ~17 s later (the
   server apparently completes the creation once the army lands), past the
   12 s gate — and the timeout set the global unknown flag and stopped the
   worker for every slot until reconnect. Fix: the gate waits 30 s, and a
   timeout now unknowns only that slot (`_farmOutcomeUnknownSinceUtc`); the
   other slots keep farming and a late reply is drained as stale (the
   adoption path picks the march up if it was accepted).
5. **Unknown-outcome quarantine needed a reconnect.** That slot-level block
   originally lasted until reconnect/session reset, so one unanswered dispatch
   idled its slot forever. Fix: the quarantine is time-boxed from the dispatch
   (`FarmOutcomeUnknownRecoveryWindow`, 1 min) with an evidence ladder —
   adoption, home stop, or collect report clear it immediately; on expiry the
   slot probes with a fresh dispatch (guarded by the existing 5017/5043
   rejection ladders) and resumes farming on its own. Only a user Stop stops
   a slot now, and the dead fleet-wide `_farmMarchOutcomeUnknown` flag is gone.

## Server-authoritative march lifecycle (2026-12-14, steam account, 5 slots × 5 troops)

Two server notices the farm previously ignored are now first-class signals,
verified live against the installed client (1.63):

- **`0x2794 MarchRemoveNotice {MarchIndex}`** — the server frees a march
  slot. The farm records `MarchIndex → slot` at dispatch acceptance (the
  mapping deliberately outlives the busy gate, which the home stop usually
  releases first) and, on this notice, clears the slot's busy gate, its
  unknown-outcome quarantine and its ledger walk-home hold (a rejection
  backoff is left untouched). Live: 23 server releases consumed in a
  5.6-minute window, zero server rejections.
- **`0x380B StartMarchTimeDataNotice {MarchEntityId, StartTime, EndTime}`** —
  the server's own march end time replaces the estimated busy-until bound
  when it arrives (seconds or ms); an already-passed end time is treated as
  conclusive home evidence. (Not observed being pushed for gather marches
  in the verification sessions; the handler is inert until it appears.)

Dispatch-time changes that landed with the same pass:

- **ArmyData corrected to the 1.63 layout**: awakened markers are fields 5
  (`Hero1IsAwaken`) and 7 (`Hero2IsAwaken`) — the old builder wrote them to
  fields 3 and 5. Equipped skin ids (23/24) and init battle powers (25/26)
  from `HeroInfo` (fields 22/25) are now sent when non-zero.
- **Science-gated nodes are never targeted when the technology is known to
  be unresearched**: `world_resource.RequestScience` (steel 5001, oil 5002)
  is carried in the farm catalog and checked against the session's
  `AllTechNotice` state; unknown tech state does not filter.
- **March-speed prior from the troop table**: the first busy bound of a
  session scales the safe default by the launching stack's catalog `Speed`
  relative to the marchable median (805); measured trips still blend over it.
- **Queue gate**: a dispatch is skipped locally (no server rejection spent)
  while every plan slot is occupied by a live target or a busy march.
- **Auto-disconnect guard**: the auto-disconnect cycle never fires while a
  slot's dispatch outcome is unknown — the resolving evidence only arrives
  while connected.
- **`farm_roster` event**: `farm_state` now also emits the session roster
  (heroes/troops/special vehicles/castle/tech gates) so headless drivers
  can build valid plans.

Live comparison on the steam account (castle 25, both farm technologies
researched, 5 slots × 5 troops of stack 111, food): baseline (pre-change
build) 27 accepted / 0 rejected / 5 walk-home blocks in 5.6 min; final
build 28 accepted / 0 rejected / 4 walk-home blocks in the same window
with 23 `MarchRemoveNotice` releases consumed, and 48 accepted / 0
rejected in a 10.4-minute run (≈4.6–5.0 accepted/min throughout — the
cycle is travel-bound at this scale, and this account's gentle config
produces no server rejections even unpatched; the structural win is that
slot release is now server-driven instead of estimate-driven, and the
5017/5043-prone paths are gated locally). A further 10-minute run was cut
short at ~3.5 minutes of farming when the account was opened in the GUI
(single-session login invalidated the test session): 19 accepted /
0 rejected up to the cut.