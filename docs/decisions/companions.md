# Companions across instances

A companion is an autonomous body that belongs to a player and goes where the
player goes: the debug world's faerie is the first. When its player crosses a
portal into another instance, something has to drive the companion there, its
state has to survive the trip, and it has to come home as itself. This decision
settles who drives it, what travels, and what happens when a world does not
take it.

The design weighs author and player concerns, and the owner answered the
product questions.

## The owner's rulings

- Companions are not networked players: an instance's `networkPlayers` cap
  counts remote humans only.
- A companion is the player's. It travels with the player's identity, into
  other people's worlds too.
- It behaves the same by default in every world. A host world may substitute
  its own behaviour only when its author declares that on purpose.
- Separated from its player, it goes home. A world that does not take it sends
  it home and tells the player (the owner's direction, adopted as the engine's
  rule below).
- Federation stays in scope: a companion crosses into a world on another server
  as it does into a colocated one; the design may not cut remote crossings to
  avoid their trust and return problems.
- A player never waits at a door for a companion. A companion whose hop home
  stays `Pending` past the destination's lease crosses later or not at all:
  the player crosses, goes on, and is told that the companion follows later or
  not at all.

## Code never crosses; the destination decides what runs

A crossing companion carries data only: its role, the mobility identity of the
player it follows, its identity projection with its durable state, its named
action registers, and the identity of its preferred driver (an addon pinned by
hash). It never carries executable code, add-on memory, or a stream of control
from home.

The destination decides from its own document. If it accepts visiting drivers
for the role, or mounts the same pinned driver, that driver runs the companion,
and the companion behaves exactly as at home. If its author declares a different
driver for the role, that one runs instead, by the author's choice. If it
declares nothing for the role, it refuses the companion at reservation.

The alternatives are rejected: migrating the driver's code puts
code from another machine in a world that never chose it and needs a
checkpoint format for add-on memory that ordinary checkpoints refuse; driving
it from home makes it a Live traveller, which counts as a human under the cap
rule, ties its movement to the link and needs the link's deliveries on the
replay tape.

### A world may accept visiting drivers by policy

The driver could travel with the body: otherwise every world that wants
companions duplicates a particular addon's pin, and a companion is inert or
refused wherever an author did not. The design keeps both halves: a world's role
declaration has a fourth choice, `accept`. A world that accepts runs the
visitor's own pinned driver, resolved by its hash from the content store and
verified, mounted in the world's own addon runtime under that world's fuel,
budget and grants (Drive over the arriving companion only). The author still
chooses, so no world runs behaviour it never agreed to; a companion is welcome
in every world that accepts, with nothing duplicated; and because lasting state
lives in registers, not in add-on memory, nothing new has to be checkpointed.
The Puck standard package (`worlds/standard/`) declares `accept` for the
companion role, so every world that imports it takes companions as they are.

## A world that does not take it sends it home

A companion is only ever where a world has said it may be; otherwise it is
home. A destination that declares nothing for its role refuses it at
reservation, before anything departs, and the player is told (a HUD notice on
the player's own crossing). The same rule covers a companion left behind when
its player crosses without it, and a player who leaves the game while their
companion is away: it returns to its home placement.

This is the healthy rule for the engine because it has one answer everywhere:
no world runs behaviour its author never chose, no companion is stranded, and
no generic follow behaviour has to exist for worlds that never asked for it.

## Home takes it back as itself

Home re-adopts a returning companion by its mobility incarnation into its
original placement, with that placement's kit, look and driver, whatever body
slot the escrow lands it at. While the companion is away its placement counts
it as present, so a reload at home does not spawn a replacement. Grants that
drive a companion name its placement, never a body slot
([named by its placement](#a-companion-is-named-by-its-placement)).

## A stranded companion waits in custody; only home recalls it

A companion is stranded when it must go home and cannot: home is not running,
its server is unreachable, or the link is down.

An owned traveller has a *title* (that it exists and whose it is, held by its
home), an *image* (its durable identity state and registers) and *custody*
(which authority embodies it now, at which epoch). A crossing moves custody,
never title. Across a partition nobody can tell lost from slow, so elapsed time
is never evidence of loss. The invariant the engine never breaks: at most one
committed embodiment of an incarnation at any point, no silent re-issue of its
title, and no destruction of its committed state without a record from an
authority entitled to make it.

- **The custodian sheds the body, never the custody.** A stranded companion
  stays embodied for an authored grace window, then detaches into a durable
  return record (an in-doubt departure toward home) and frees its slot, so the
  world holding it can reap or stop. The record is retried until home settles
  it; the custodian never drops it on a timer.
- **Home never refuses its own returning companion for capacity.** Its away
  entitlement holds the slot, and home may accept custody before it has room to
  embody it.
- **Only home ends or recalls a title.** Recall restores the companion from its
  last committed image under a new epoch and tells the player what was lost.
  It is safe only because home authorizes every custody hop: no onward crossing
  or return commits without home's record, so a stale copy that later
  reappears is refused and retired at its custodian, never duplicated or
  merged. Home never recalls on silence while the owner is also unreachable,
  since they may be together in a partitioned world.
- **By default it waits.** The engine's default is to wait in durable custody;
  a recall happens by the player's request or an author's declared recall
  window. The standard package declares that window as the margin by which a
  custodian may miss its lease, so waiting forever is never the standard's
  answer ([lease-missed recall](worlds-and-federation.md#recall-after-a-missed-lease)). Refilling with a new identity happens only for a traveller its author
  declares a disposable role (a summon, a hireling, an escort), and it is
  named to the player as a different individual.
- **Every transition is a record** made by the deciding authority (departure,
  detach, settlement, recall, release), every window counts that authority's
  own ticks, and replay re-drives taped outcomes rather than re-deciding them.

The rule is the engine's for any owned traveller (items, mounts, vehicles,
summons), not the companion's alone. The redesign that builds it carries the
records, the fence and the laws. A scarce traveller whose title sits at a
settlement domain takes that domain as its home, with the player's host as a
custodian ([bodies under custody](worlds-and-federation.md#bodies-move-under-custody-and-the-active-seat-is-the-domains-right)).

## State that persists is declared

What a companion must remember across crossings (its name, mood, affinity,
progress) lives in its durable identity state and named registers, which travel
and are checkpointed. Add-on private memory does not travel; a driver that keeps
decision state only in its own globals restarts that state on arrival, so a
driver keeps its lasting state in registers.

## Trust, determinism and cost

The receiving side classifies what it admits from what it can verify (the
cap-trust rule): an arriving companion is autonomous, lands with no grant from
its sender, and receives Drive from the destination's own policy, scoped to the
landed generation. Home mints a companion's incarnation with a title mark that
is part of its identity, so a sender cannot pass the companion off as an
ordinary traveller: a marked incarnation lands only under a hop home confirms,
and an unmarked copy is another incarnation home holds no title of. The destination's replay tape pins its own add-on receipts,
so a replay of the destination needs nothing from home. One driver instance per
role per instance drives every arriving companion of that role, under that
world's fuel and budget; placement capacity bounds how many a world takes, and
a full world refuses at reservation.

## The standard companion

The companion is the standard package's (`worlds/standard/companion.puck`), so
any world imports it, and one serves each owner. The owner's ruling that it is a
diegetic marker ([play](play.md#the-game)) and that worlds will unlock and
interact with it across worlds shaped three choices.

**Behaviour is authored, the flight is the driver's.** A companion is three
layers: the data a world offers it (its interests, the threats and sounds it
senses), its authored rules (what it notices, where a guide sends it, how it
glows), and the pinned addon that flies the body. The rules project everything
the driver needs into the owner's sense row each tick, so an author directs the
companion by writing rules and data, never WAT. The driver keeps what an addon
does well: the integer flight decisions, the breadcrumb route through doors and
stairs, seeded idling and evasion. It identifies its body and its owner from the
grants it is disclosed (the body it drives is itself, the other body it observes
is its owner), so nothing in it names a body number.

**The guide outranks curiosity.** The guide is a point, a body or a place (a
place is its point) with a mode: hover over it, hover and pulse, or lead the
owner toward it. Quests, lock-on and a player's marks write it as cells, a short
mark lapses on its own, and the driver flies to it ahead of any curiosity or of
the owner's route, giving way only to an evasion or a portal approach. Interests
are a table the world fills, keyed by index, and the nearest within reach is
found by one fold (`argmin`, [expressions](../reference/state/expressions.md#fold-over-a-row)),
not a rule per point.

**What it learns is its owner's.** An unlock (an ability, a piece of knowledge)
is a fact on the owner's identity, written by any world through the one fact
door and read by every world the owner visits, since an identity's facts travel
with it. The companion's own state stays registers and rows, which cross with
its body. The standard's facts carry a `companion` prefix until identity records
gain package namespaces ([what a visited world may write](worlds-and-federation.md#what-a-visited-world-may-write));
an unlock then becomes a record field in the standard's namespace, and only the
standard's unlock templates change. The debug world's garden teaches sight
(`companionSight`), which the gallery reads.

**A gadget is a carried placement.** What a companion carries (a torch, a
camera) is an ordinary placement attached to its placement, so it rides the body
wherever the driver flies it and the driver never learns of it. A gadget that
needs the companion to behave differently says so through the body's own
registers: the torch turns the companion to face ahead of its owner through the
walk program's facing counters, which outrank the driver's own facing along its
flight, and its flight goes on unchanged. The companion's camera is not a gadget: it is the
companion's own eye (`companionEye`), the standard's riding camera
(`ridingCamera`) on its body looking the way it faces, with nothing carried or
drawn ([play](play.md#the-game)), never a camera mechanism of its own. The
[companion lab](../../worlds/debug/labs/README.md#companion) proves each of these.

Each companion's body holds the `companion` role and follows its owner's seat,
so the custody path above carries it with its owner. What the standard does not
yet have: a destination that runs the visitor's driver for the role (the
protocol's step 9).

## A companion is named by its placement

The census, not the document, decides which population slot an inhabited
placement's body holds: inhabitants take the highest free slots when a
placement grows, a retirement frees one, and a companion coming home is
re-adopted into whichever slot custody held for it. A slot number written into
a world is therefore wrong after any change to the inhabited placements before
it, and the body that inherits the old slot inherits every rule write and every
grant that named it. So a world names a companion's body only as its
placement's inhabitant, and the engine resolves that name where it reads the
census, never at compile time.

**The invariant.** Everything bound to a placement reaches exactly the body the
population's inhabitant table names for that placement now, and no other:
`WorldPopulation.TryInhabitantBody` (the slot is active and still bound to the
placement) and its inverse `WorldPopulation.InhabitedPlacement`. Each surface
reads that one answer through one door:

- A rule reads and writes the body as `placement, companion0`
  (`bodyState(placement, companion0, companionKind)`, a write keyed
  `bodyIndex(placement, companion0)`), compiled to the placement's ordinal and
  resolved each evaluation through `WorldPopulation.BodyForPlacementOrdinal`, the
  table the census rebuilds.
- A grant names it `inhabitant:companion0`. `WorldGrants.Allows` is the one door:
  a check over `body:<n>` that no row holds by index is held by the inhabitant
  row of the placement `n` inhabits now (`StableNameOf`, the same door that
  holds a positional screen by its name), and its payload reads (budget, hold
  ceiling, reach) key by the row that decided it. A handle table and an addon's
  disclosure project the row to the body it names now, and re-project whenever
  the census moves (`WorldGrants.InhabitantVersion`) as they do when a grant
  moves; a manifest request names the body the same way
  (`WorldGrants.Requests`). An inhabitant row is never exclusive: exclusivity is
  decided by the body asked about before any name is tried, so a reservation by
  placement could not make its holder the body's sole owner.
- A camera rides it as `placement(placementId: "companion0")`, resolved each
  frame against the client's mirror of the same table (`WorldPoseTable.TryInhabitant`),
  and a seat framing anchored there fades whichever body inhabits it.

**When the inhabitant changes.** A reconcile that seats the placement's body at
another slot moves every surface with it on the next read: the rule's next
evaluation, the driver's next disclosure (its old handles go stale and the new
set names the new body), the camera's next frame. While the placement has no
inhabitant (its count cell reads 0, its body retired, or its companion away
with its owner in another world) a rule's `bodyIndex(placement, …)` reads -1,
which the standard's companion rules gate on, a grant reaches no body, and the
driver is disclosed no body to drive. A companion abroad is a transferred
body bound to no placement of the world it visits, so that world's own
`inhabitant:` rows never reach it. When home re-adopts it
(`WorldPopulation.ReadoptInhabitant`), its placement names it again and every
surface follows.

The neutral default is nothing: a placement no body inhabits names no body,
and nothing about it is companion-specific. A number is still the spelling
where one is meant: an operator's `world.grant … body:<n>`, a test that pins a
slot, a seat's own body.

## The custody protocol

The protocol is stated as per-authority state, durable records and typed
messages, and checked by an executable small-scope model
(`tests/Puck.World.Protocol.Tests/CompanionCustodyModel.cs`) that explores it
under message loss, duplication and reordering, crash-restart, partition,
deadlines, refused and uncertain appends and forging custodians. A protocol
change is made in the model first, and the engine follows it. Steps 1 to 5
are built; [the plan](../plans/companion-redesign.md) holds the rest.

**One reducer.** Every durable fact is a function of an authority's records
through one reducer (`CustodyModel.Fold`; checkpoint restore, crossing-log
recovery and tape re-drive call the same function), which the model checks
against an independent derivation (`CustodyModel.Shadow`). The only volatile
state is leases, pre-departure attempts, verification answers, retry counters
and fault marks, which a crash clears. Home derives, per incarnation it
minted, one of `Home`, `Pending(K)`, `Away(X, e)` or `Released`; an
incarnation home did not mint is `NotMyTitle`, which ends nothing. A custodian
derives the bodies it embodies, its in-doubt departures, a shed image's
attempts, the keys it minted, leased and tombstoned, which companions are
stranded and past their grace window, and the settlement notices home has not
acknowledged.

**Durable records.** Each is written by the deciding authority before the step
becomes visible to a peer, in the crossing log (`IWorldCrossingLog`), captured
by every checkpoint and taped for replay; every handler appends at most one
record, so recovery can find the state between any two. The records are
`Minted`, `Hop`, `Leased`, `Departure`, `Arrival`, `Dead`, `Settlement`,
`HopDone`, `HopAcked`, `Retire`, `Recall`, `Noticed`, `Install`, `Stranded`,
`GraceElapsed` and `Write` (`WorldCrossingRecord` and the escrow-once lane's
`Lease` and `Tombstone`). An append answers `Durable`, `Refused` or
`Uncertain`; after `Uncertain` the authority latches, appending and acting on
nothing until recovery reads the log, and a latched home confirms no grant at
all, since a release or recall carries no key.

**Messages.** All are idempotent by key and member, may be lost, duplicated or
delayed, and are always answered; a lane delivers in order within one
connection generation. `HopRequest`, `HopQuery`, `CustodyQuery` and
`HopSettled` are leaves on the federation `Transaction` lane beside `Reserve`,
`Commit` and `Status`. A `HopQuery` names its phase (the reservation's or the
commit's), and an answer counts only for a request of its own phase waiting
for it, so a late or duplicated answer cannot stand for another. A
destination lands a companion only after home confirms a currently valid grant
(not settled, superseded by a recall, cancelled or released). `CustodyQuery`
is served only to the authority that minted the incarnation, answered from
durable records, writing the tombstone first for a key it leased and lost.

**Transitions.** An onward hop allocates (`Minted`), authorizes at home
(`Hop`, one record naming every companion granted), reserves at the
destination (per-member verdicts, home's confirmation held per phase),
departs, arrives and settles (`HopDone`, `HopAcked`). A stranded companion's
custodian records `Stranded` and, after the authored grace window of that
visit, `GraceElapsed`, then sheds: a durable return obligation under a fresh
key from the same allocator, never on a timer, whose only ends are home's
`Committed`, `Stale` or `Released`. Only home ends or recalls a title: a recall
(the player's request or an authored window) supersedes every pending hop at a
higher epoch and owes its own `Noticed`; only the taped install that removes a
placement's role releases a title. The installed definition owns bindings;
custody records own title, hold and epoch. A restart restores the checkpoint,
redoes every record through the reducer and re-sends what the records say is
unanswered. An authority holding a title away, a pending hop, an in-doubt
departure or a shed image is not reaped (`WorldInstanceHost.CustodyHeldBy`).

**Trust.** Abroad, a companion follows a player member of the same commit,
bound by id to the slot and generation that member landed at; at home, it
follows whoever holds the home seat. Its driver's rights are derived at every
check (Drive and Observe over its own bodies at their landed generation,
Observe over the followed slot), and body, Control, Mutate and Edit grants are
refused to a role driver. The title is home's records, read through one
verification door, so an authenticated former custodian cannot place a
fabricated ticket; a body a custodian keeps after moving a companion on is a
puppet at the old epoch, refused on contact and retired.

**The held slot.** While custody is `Pending` or `Away`, or a departure in
doubt names the companion, home's held slot is reserved for the title: the
census, `ReconcileInhabitCounts`, admission allocation and
`PreferredOrLowestFree` read one predicate, `IsHeld(slot)`, derived from the
records. A verified return's lease is bound to that exact slot, and home never
refuses its own verified return for capacity.

## Building it

The faerie's lasting state moves into registers. The
[companion protocol plan](../plans/companion-redesign.md) owns the
remaining custody transitions, lifetime handling, and debug-world trip; the
[Transfers, federation and server packet](../plans/open-items.md#transfers-federation-and-server)
ranks that work.
