# Companion custody protocol

Per-authority crossing-log state machine (`WorldCrossingRecord.cs`) checked by the executable small-scope model (`tests/Puck.World.Protocol.Tests/CompanionCustodyModel.cs`, `CompanionCustodyModelLawTests.cs`) and refinement suite (`CompanionCustodyRefinementLawTests`). Every protocol change is expressed in the model first before updating engine code. Settled rulings live in [companions decisions](../decisions/companions.md) and [lease-missed recall](../decisions/worlds-and-federation.md#recall-after-a-missed-lease).

The protocol as built (per-authority state, durable records, messages,
transitions, trust derivation and the held slot, sections 2 to 7 of the
specification) is recorded in [the companions register](../decisions/companions.md#the-custody-protocol)
and stated in full by the model's code; section numbers below (5.1 onward
hop, 5.3 resolving a pending hop, 5.4 stranding and shed, 5.5 recall and
release) name its transitions.

## 1. Vocabulary

An owned traveller has a **title** (that it exists and whose it is), an **image** (its
identity projection and registers) and **custody** (the authority embodying it now, at
which epoch). The **title authority** is the home that minted the incarnation; every
other authority that embodies the traveller or holds its detached image is a
**custodian**. A crossing moves custody, never title.

| Identifier | Definition | Engine home |
|---|---|---|
| Incarnation `I` | The companion's mobility incarnation, carrying the title mark | `WorldEntityAddress` minted by home, `Titled` set for an inhabitant of a role placement |
| Custody epoch `e` | The traveller's ownership epoch; every landing, the return home included, lands at `e + 1` | `WorldMobilityIdentity.Epoch`, advanced by the escrow's `Advance()` at each landing |
| Hop key `K` | The source-scoped transfer key of the crossing that moves custody, allocated durably before it is sent | `WorldTransferKey`; the allocation is the escrow-once lane's durable `NextTransferId` |
| Member id `m` | A request-local id the source assigns at enqueue; it never changes when the cohort is filtered; a companion's is its incarnation | `WorldTransferReservationMember.MemberId` and `WorldTransferCommitMember.MemberId` |
| Custody ticket | `(home, I, K, e')`: "home recorded hop `K` moving `I` to its destination at epoch `e'`" | `WorldTransferCompanion.Ticket`, on the reservation and the commit member |

The ticket is not a secret and is never trusted on its own. A destination verifies it with
home before leasing the companion (section 5.1); home verifies a return against its own
record (section 5.2). The authenticated channel identifies the party speaking (in process,
the host; remotely, the federation lane's authenticated namespace), and home's record says
which custodian holds the title at which epoch. Nothing a sender asserts is evidence.

**The title mark is part of the incarnation.** Home mints a titled incarnation
(`WorldEntityAddress.Titled`) for every body it spawns into a placement whose role makes
it an owned traveller, and the mark takes part in the identity. A destination refuses a
titled incarnation that arrives without its companion leaf, so a source that strips the
leaf cannot land home's companion as an ordinary traveller; an address stripped of the
mark is a different incarnation, of which home holds no title (`NotMyTitle`), so it moves
no custody and is refused on any return. Players and other untitled travellers cross as
before.

**Keys, leases and tombstones use the existing crossing log**
(`WorldCrossingRecord.cs`: `Allocation(Next)`, `Lease(Key, Floor)`, and
`Tombstone(Key)`, with the reservation's `SourceFloor`). For every
traveller: transfer ids are allocated durably before use (`Allocation` advances `Next`
ahead of the first send, so a crash after a reservation and before the departure never
reuses the id); a key is leased at most once at a destination (`Lease`, with the source's
settled floor); and a tombstone is written before a destination answers `Missing` to a
commit or a status query or refuses a reservation for a key it leased before, so `Missing`
is final and a later reservation or commit under the key is refused. This protocol relies
on those records and does not restate them in the engine; the model carries them as
`Minted`, `Leased` and `Dead` because its invariants depend on them, and a shed image's
later attempts are new allocations (section 5.4).

## 8. The model

`CompanionCustodyModel.cs` is the protocol, with one home, two custodians, one player
and one or two companions, each authority a list of records with one append per handler.
Faults: message loss, duplication and reordering; crash-restart (volatile state cleared,
records kept); partition and heal; deadlines (lease expiry, grace windows, hop and
verification waits); refused and uncertain appends (lost or landed); the author's install;
the player's recall, disconnect and reconnect; a former or current custodian forging a
reservation toward home or the other custodian; another human filling the destination's
cap so the player's own admission fails; a destination refusing one leased companion at
the landing; the driver writing durable state; home's census. `CompanionCustodyModelLawTests`
explores every reachable state under a fault budget, one scope per fault class and route,
and asserts on each state:

1. the reducer and the independent shadow derivation agree on every body, epoch and title;
2. at most one embodiment at the current epoch;
3. home embodies a title only when it says `Home` or has authorized but not yet departed
   it; the held slot holds no other body while the title is away or pending;
4. no lost title: a copy abroad is the one the title names, the title's pending hop names
   it, or it is stale;
5. fencing: every landing at a custodian rides a `Hop` home granted to that custodian at
   that epoch, and every re-adoption lands one epoch above the custody it left;
6. follows, read from the recorded member id, names a player standing at the recorded
   slot; humans within the cap and companions never counted; no two bodies share a slot;
7. a dead key never lands and a key is leased once; a recall's epoch exceeds every issued
   epoch; durable state never regresses below home's last committed image except by
   recall.

From every quiescent state it runs a fair completion (heal, recover latched authorities,
deliver everything, run every protocol move, let deadlines pass when nothing else moves)
and requires: no departure, attempt, lease, held reservation or pending hop remains; every
recall and release is noticed; each title is embodied exactly once where the title says,
at the title's epoch, following its player or at home, or released and embodied nowhere;
and every write reached the embodied copy unless a recall discarded what left with it. A
cycle without a new record is a livelock.

Every transition is also checked for the append boundary (at most one record per authority
per step), and the shadow derivation covers each body's epoch, slot, generation, image and
recorded binding with its followed generation, not only presence. The canonical state text
keeps each lane's message order (lanes themselves sort, being independent), so two
schedules with different lane heads are different states. The explorer is depth-first over
the fault budget with the visited set held as 128-bit digests of that text (two independent
64-bit folds), reports states, quiescent states converged, depth, wall time and peak
managed memory per scope, and caps each scope (1.5 million states by default, and 4 to 6 million for the
combined scopes: the two-companion four-fault scope reaches about 4.4 million and the
onward log-and-crash scope about 2.8 million; the cost is about 100 MB of managed
memory per million states).

The traces and the small scopes (under about 100,000 states) run with the ordinary suite.
The large scopes are the **model check**, explicit tests carrying `Category=ModelCheck`:

```text
dotnet build tests/Puck.World.Protocol.Tests/Puck.World.Protocol.Tests.csproj -c Release -nodeReuse:false
dotnet test tests/Puck.World.Protocol.Tests/Puck.World.Protocol.Tests.csproj -c Release --no-build --explicit on --filter-trait Category=ModelCheck
```

The build lane uses the model check to explore each protocol transition and
its failure schedules. A protocol change is expressed in the model first; the
check supplies evidence for that lane and is not a landing gate. It takes several minutes and a few hundred megabytes; the ordinary suite stays
under a minute. Scopes combine fault classes
(two companions with admission failure, partial landing, crash and loss in one scope; log
failures with crashes on the onward route; repeated deadlines so a shed image fails more
than once; a custodian with one slot fewer than home so a cohort exhausts its companion
capacity), bounded by count per class, never by forbidding interleavings: retries fire
only after a loss (a retry with nothing lost is the duplicate the `Dup` fault produces), a
status query may race the delayed commit it asks about, and shedding runs whatever
attempt is in flight.

**The built crossing paths are checked against the model.** `CompanionCustodyRefinementLawTests`
(`tests/Puck.World.Server.Tests`, in the ordinary suite) runs real authorities (`CompanionRows`:
home and two custodians in one host, each with a durable crossing log) while the model follows:
every peer call at the `IWorldPeerCall` and `IWorldCustodyPeer` seams and every crossing-log append
must be a transition the model enables from its current state, records are compared at every
append, and the derived state (titles, embodiments and epochs, bindings, slot generations, leases,
in-doubt departures, owed notices) at every drain boundary and after each authority restarts from
its image plus its log. Faults are every single-fault schedule over the decision points a fault-free
run finds: loss and duplication of any call, a crash before or after any append (with and without a
checkpoint ahead), refused and uncertain appends, an install, a stranger filling the cap, a forged
reservation and a refusal at the landing; a latched authority recovers at the next drain boundary,
as the model's fair completion recovers it. A model move the engine has not built yet (sweep,
strand, shed, retire, resolve) is reported as deferred, not as a failure, and so is a retry past the
model's per-obligation retry count, which bounds the model's state space where the engine retries
every drain.

The fixture retains all three authorities and uses local player seats. Its result
therefore excludes automatic reaping, explicit stop, and remote-player forwarding;
the adversarial crossing laws separately exercise reaping and a partial onward
remote-player crossing. It also does not cover two concurrent federation questions
or sustained transient refusals through the engine's retry ceiling. The deferred
moves and these exclusions are limits of the refinement claim, not successful
checks of those behaviours. Incoming federation actors still cannot claim `World`.

Model simplifications the build must not read as protocol: the player's own transfer
beyond the cap and one free slot is not modelled; `Uncertain` is modelled at the record
level, not as the escrow's full suspension; signed tickets are not modelled (verification
is the query).

## 9. Build plan

Durable record kinds for later steps already exist in
`WorldCrossingRecord.cs`; their presence does not complete the transitions
below. The remaining build work is steps 6 to 10, using the existing model and
real authority fixtures as evidence:

6. **Separation, stranding, shed and retire.** The drain's sweep; `Stranded` and
   `GraceElapsed` with authored windows; the shed as allocate-then-depart under the common
   allocator; fresh-key attempts; the `Retire` step on home's `Stale`/`Released`; the
   generation-bound follows binding. Laws: `AnUnansweredReturnStillShedsAfterTheGraceWindow`,
   `ShedAttemptsNeverReuseAKey`, `ShedKeysComeFromTheCommonAllocator`, `M2_TheGraceWindowAndTheShedReturnSurviveACrash`,
   `ABindingNamesTheFollowedGeneration`, `AStrandingDoesNotCarryIntoALaterVisit`, `ReleaseIsHomesRecordAndTheCustodianRetiresOnContact`,
   `AForgedReturnToHomeIsStaleWhileTheCurrentCustodianKeepsCustody`.
7. **Recall and release.** `Recall` from `Away`, and from `Pending` once the hop's right
   has expired (5.5), under its preconditions, with the `Noticed` obligation; `Install` as
   release; the player's notices. The lease-missed recall: a title whose custodian, or
   whose pending hop's destination, has missed its lease by the authored margin is
   recallable by home, and the same rule covers a home restarted without its checkpoint,
   whose `NotMyTitle` answer this step must turn into a recallable title rather than a
   wait ([the decision](../decisions/worlds-and-federation.md#recall-after-a-missed-lease)).
   The model is amended first: its pending-recall obligation today says a pending title
   always waits (`APendingTitleWaitsForItsHopBeforeARecall`), which holds only while the
   hop's lease is live. It gains two obligations: a pending title becomes recallable once
   its destination misses the lease by the margin, and a late answer to a superseded hop is
   stale. The check that shows the step worked is
   [the hub's exit from an unreachable host](hub-and-saves.md): Exit to hub recalls a
   character whose pending hop's destination is partitioned, after the authored margin
   and never before it.
   A scarce companion whose title sits at a settlement domain takes that domain as home
   and the player's host as custodian, which waits for
   [the settlement door](open-items.md#settlement-trust-roles-and-revocation). Laws:
   `Recall_SupersedesTheAwayCopyWhichRetiresOnReappearance`, `ALaterHopDoesNotContradictAnEarlierRecall`,
   `EveryRecallIsNoticedOnItsOwn`, `APendingTitleWaitsForItsHopBeforeARecall`, `AReleaseDuringAPendingHopWaitsForTheHopToResolve`,
   `H5_ReleaseIsHomesRecordAndTheCustodianRetiresOnIt`.
8. **Lifetime.** Reaping widened to titles away, pending hops, in-doubt departures and shed
   images; the silo's deactivation sweeping before its final checkpoint as the explicit
   stop already does (`WorldInstanceHost.Stop`), with shed images waiting for step 6.
   Today `WorldSiloHost.DeactivateCoreAsync` retires without sending visiting companions
   home and freezes without the final custody check (`WorldServer.TryFreezeForRetirement`):
   route it through `WorldInstanceHost.Stop` with the silo store as `DurableImages`, with a
   completion that waits for a durable image. Retries per obligation bounded
   by the lease deadline and the drain: a source now gives a reservation up after
   `TransferRetryCeiling` transient refusals where the model only re-sends, so the model
   needs the give-up move. Status racing a delayed commit across a reconnect. No law yet
   shows the federation correlation of custody steps (`WorldRemoteAuthority`'s `HopQuery`,
   `HopRequest`, `CustodyQuery`, `HopSettled`): two concurrent questions about different
   keys must not share an answer.
   Laws: `AStatusQueryMayPassADelayedCommitAfterAReconnect`, `AReconnectResendsADelayedReservation`, `ARefusedAppendIsATransientRefusalTheRequesterRetries`,
   `AnUncertainArrivalIsResolvedOnlyByTheDestinationsRecovery`.
9. **Role drivers and disclosure.** The rest of [the companion decision](../decisions/companions.md):
   the destination honouring its role declaration (the visitor's pinned driver under
   `accept`, a substituted driver, or refusing), so the standard companion is driven where
   it arrives (`TryRoleVerdict` before stored grants, (role, pin) runtimes, the one
   `body.where` door, `worlds/standard/` declaring `accept`); the player's HUD notice on a
   refusal; the companion's lasting state in registers (the debug world's faerie moved to
   registers). These are engine construction with their existing regression legs, not
   model traces.
10. **The debug world.** The faerie crosses into the night painting and the garden and
    comes home; the sweep's companion signals; the player's notices on the HUD.

The lane uses the model and real-instance checks to examine each step, and
amends the model first when a transition needs correction. These checks are
the lane's tools, not preconditions for landing. The debug-world trip and its
captures demonstrate the composed behavior.

## 10. Owner calls

- Decided by the MMO foundations round
  ([lease-missed recall](../decisions/worlds-and-federation.md#recall-after-a-missed-lease)):
  waiting forever and recalling are one mechanism. A title whose custodian, or whose
  pending hop's destination, has missed its lease by the margin the standard package
  authors is recallable, and so is a title of a home restarted without its checkpoint. A
  second embodiment left at the dead destination earns nothing settled and issues claims
  only in that host's namespace, so it costs nothing; waiting forever would let a host with
  a `*` admission row trap every companion and character that visits it. Step 7 builds it.
- A companion that follows its player into a world reachable from home but whose hop home
  refuses as `Pending` for longer than the destination holds the lease crosses later or not
  at all (the player goes on alone and is told). Whether the player should be able to wait
  at the door for the hop is a product call, which waits on the owner
  ([for the owner](owner.md#decide)).

---

[Plans](README.md) · [Decisions](../decisions/companions.md) · [Hub and saves](hub-and-saves.md)
