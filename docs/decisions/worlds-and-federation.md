# Worlds and federation: decisions

The choices behind trust, custody, settlement and seams between worlds, as the
MMO foundations round settled them. Each entry states what was decided, the
reasoning that still holds and the evidence it rests on;
[the synthesis memo](mmo-foundations/synthesis.md) holds the options weighed,
the attacks each closes ([the attack catalogue](mmo-foundations/attacks.md),
[attacks on the synthesis](mmo-foundations/synthesis-attacks.md)) and the
review answers. The current
model, and what the code does today, is owned by
[Worlds and federation](../architecture/worlds.md); this page owns where that
model is going. The work these decisions order lives in
[open items](../plans/open-items.md#settlement-trust-roles-and-revocation) and the plans
named under [building it](#building-it).

Every decision here weighs its question at the scale of
[Puck's purpose](../../AGENTS.md#pucks-purpose): an MMO the size of World of
Warcraft in which every zone, character and server is a world with its
authority placed per world. Twelve questions the first revision of the memo
put to the owner proved settled by rulings already in `AGENTS.md` and the
world model's invariants; each is stated below with the ruling it rests on.
Three stay the owner's, and the owner has deferred them
([deferred calls](#the-owners-deferred-calls)).

## What the owner said in the MMO foundations round

The owner's statements the round worked from, beside the purpose AGENTS.md
records:

- Portals are meant to solve many of an MMO's hard problems.
- The card and board game systems exist to satisfy the "casino fantasy" that
  many RPGs implement poorly.
- Puck's world model (every zone, character and server is the same kind of
  world, with its authority placed per world) changes how nearly everything is
  implemented. Remote servers can and will be authoritative; escrow and the
  related concepts exist because of the tension between worlds of different
  authority.
- Visible portals are the wrong default for shards and layers; hidden seams may
  fit them.
- The line between client and server is blurred in Puck because of federation.
  Direct player-to-player interaction, if implemented, is in effect raw PvP.
- Azure and Entra are one provider, not the design: identity, issuance, key
  lifetimes, revocation, storage and hosting sit behind Puck's own
  abstractions, so Puck could move off Azure.
- Local games reveal the MMO ([the ruling](play.md#the-game)); it came after
  the round closed and changes none of its decisions, but puts the move from a
  local authority to a hosted one into a player's first hours.

## Three answers for anything worth fighting over

**Decided.** Every class of value takes one of three answers, chosen by the
consequence of copying or falsifying it, never by its schema name: the issuer
keeps the record and escrow moves it; a claim travels signed with its
provenance; or an authority neither party controls decides. What nothing
protects stays the player's own unsigned data.

| Class | Answer |
|---|---|
| Currency and stackable goods | Issuer-kept record moved by escrow; units are created only at the settlement door, and an award by any other authority is a unique redemption against a budget the door delegated |
| Unique tradeable items | Issuer-kept record (title at the issuer) moved by escrow and custody |
| Table stakes | A reservation at the settlement door, every input of a hand under one domain, one terminal decision per hand from the vouched table authority the reservation names |
| Reward paid for a claim (a first clear's chest) | Signed evidence plus an issuer-kept redemption id the door consumes once within a named redemption domain |
| Progress a world gates on (clears, unlocks, levels) | Signed claim with provenance from the world that granted it |
| Reputation | Collections merge per issuer by the reader after its own filter; current standing is an issuer-versioned claim the reader replaces by the newest version, so a penalty takes effect |
| Appearance, ungated progress | Unsigned; an issuer-kept entitlement only when scarce or sold |
| Machine save RAM | Unsigned, forkable personal data; a competitive result exists only when the run executes on an authority the player does not host |
| Companions and characters | Bodies under the custody protocol's title and custody ([below](#bodies-move-under-custody-and-the-active-seat-is-the-domains-right)); the character's identity document is the player's and holds references, signed claims and receipts |

**Why.** A signed balance is ruled out by the attestation reference
([ruled out](../reference/attestation.md#ruled-out)), a copied non-exclusive
claim gains nothing, and one body per incarnation says nothing about supply.
The table is a proposal for the standard package to author, never an engine
enum: the engine ships mechanisms and the game supplies names (the world
model's invariant 3).

**Evidence.** [Synthesis, classes of value](mmo-foundations/synthesis.md#2-classes-of-value).

## Scarce value settles at one door per domain

**Decided.** Scarce value lives as issuer-kept records behind one
transactional settlement door per settlement domain, at an authority the player
does not host. The door is a world like any other, chosen per trust community,
small, and replaceable, while zones, characters and tables stay where their
authors put them.

- **The invariant.** Within a domain, every scarce right is available, held for
  one unresolved transaction, transferred, consumed or destroyed, and no two
  accepted effects consume the same right and version.
- **The one enforcement point** is the door's commit: it authorises, compares
  the fence and deduplicates in one durable write, and alone creates units.
  Every other authority's award draws a budget the door removed from
  circulation before delegating it, so an award id deduplicates a retry and
  the budget bounds a re-issue.
- **Receipts.** Every terminal decision is a signed receipt (issuer, subject,
  operation id, prior and next version, outcome) delivered to each party, held
  on a row that refuses when full and never evicts, or pulled from the door
  when the holder is offline.
- **Restore.** Economic decisions, consumption and refusal high-water marks sit
  outside gameplay rollback; a restored door reconciles against its
  counterparties' receipts or withdraws its namespace.
- **Where the guarantee stops.** At authorities the domain does not accept, at
  effects that bypass the door, and at the issuer itself: an issuer that
  equivocates or restores its own store is detected by two receipts for one
  right and version, never prevented, because prevention needs a common final
  decision outside the issuer.

Nothing enforces this today: the companion reducer fences bodies, not value,
and no spend door exists.

**Why.** A duplicate of anything scarce is the one MMO failure that cannot be
repaired locally (CCP's node failure duplicated ships despite a reinforced
node), and a settlement world is the one option that closes double spending by
a dishonest home and the crash duplicate for value, once every reward and spend
uses its door. It reintroduces a
centre only per trust community, which "trust is declared per world instead of
assumed" ([the idea in plain terms](../architecture/worlds.md#the-idea-in-plain-terms))
allows; a friends-only world that wants no centre runs forkable personal
worlds and settles nothing.

**Evidence.** [Synthesis, decision 3](mmo-foundations/synthesis.md#decision-3-custody-of-owned-things)
and [the Settlement abstraction](mmo-foundations/synthesis.md#3-abstractions-not-providers);
attacks B1, B2 and B5 in [attacks on the synthesis](mmo-foundations/synthesis-attacks.md).

### Settlement domains are sealed

**Decided.** No scarce right issued in one domain is accepted in another: a
hand's or a trade's inputs are all reserved under one domain before play, and
the door refuses a mixed-domain operation by name. Exchange between economies
is a later round's mechanism, picked from lane B's three (a common escrow
authority, independent ledgers with enforceable conditional exchange, or
limited bilateral credit).

**Why.** A domain is a key, and anyone with a few accounts can name one and
mint honestly by its own rules. The world model's invariant 5 settles who
decides: "Meaning is bilateral. The engine never adjudicates trust", so the
engine never says one economy is the economy, and acceptance stays the
reader's policy.

### Neutrality is a vouched role

**Decided.** A dealer, a referee, a witness, an issuer and the holder of a
delegated budget are roles a settlement domain grants to a namespace, recorded
as data the door checks; the door accepts a hand's terminal decision, a fight's
outcome or a silence attestation only from an authority vouched for that role
and named in the reservation before the hand or fight begins. Who may be
vouched (the studio's authorities only, operators a root vouches for, or any
community that names them) is each domain's declared policy.

**Why.** The only verified fact about an arrival is its namespace, and a seated
player with a second key file can host a "neutral" table. Invariant 5 leaves
the role list to each domain; the wider the list, the more trust rests on
reading who vouched whom, which is the domain's cost.

### A failed or cheating issuer

**Decided.** The engine fails closed: an equivocation proof or a namespace
withdrawal freezes that issuer's rights, and the door refuses them by name.
What follows (honour the rights to the last receipt counterparties hold, void
them, or split the loss) is the domain's authored reconciliation, run by the
door after the freeze.

**Why.** Signatures cannot choose a reconciliation, and invariant 5 keeps the
engine out of adjudicating trust.

### Tradeable or bound

**Decided.** Each item class declares its transfer; the engine default is
bound, so a sale of a class that declared no transfer is refused by name. The
standard package picks its values.

**Why.** "Authors rule" in `AGENTS.md`: a rule of play is an authored
parameter with a neutral engine default, and the fail-closed default is the
neutral one.

## Bodies move under custody, and the active seat is the domain's right

**Decided.** Bodies (companions as built, characters at the hub plan's H14)
move under the custody protocol's title, custody and epochs. Two changes the
attack pass forced:

- A scarce companion whose title sits at a settlement domain has that domain as
  the protocol's home; the player's host is a custodian, and recall is the
  issuer's decision at the owner's request, so one right is never split across
  two authorities.
- Where a settlement domain requires single presence (ranked tables, scarce
  drops, time-gated rewards), the active seat is a domain right: one active
  incarnation per identity per domain, consumed at each landing and released at
  departure. Outside any domain, parallel presence is accepted and earns
  nothing settled.

**Why.** A home that titles its own body is the attacker in the self-owned
character, and it could confirm one incarnation into many worlds at once; only
an authority the player does not host can hold the seat for value.

**Evidence.** [Synthesis, decision 3](mmo-foundations/synthesis.md#decision-3-custody-of-owned-things);
attacks B4 and B17 in [attacks on the synthesis](mmo-foundations/synthesis-attacks.md);
[the custody protocol](../plans/companion-redesign.md#1-vocabulary).

### Recall after a missed lease

**Decided.** A title whose custodian has missed its lease by a margin the
standard package authors is recallable by the title authority. The same rule
covers a home restarted without its checkpoint. A twin left at a dead
destination can earn nothing settled and issues claims only in that host's
namespace.

**Why.** Under "wait forever", a host with a `*` admission row traps every
character that visits it, and because the twin earns nothing settled, the
second body costs nothing. The two questions of waiting or recalling are one
mechanism, so it is engineering, not an owner call. It refines the
[companion decision](companions.md#a-stranded-companion-waits-in-custody-only-home-recalls-it):
the engine default still waits, and the standard package authors the recall
window.

### An unreachable title authority, a crash and an inexact image

**Decided.** An unreachable title authority has no automatic substitute: a
committed custodian keeps its rights within their scope, a pending move stays
pending, and a new exclusive grant waits. A crashed place or an inexact image
never asserts custody from its image; it asks the title authority for current
rights before enabling economic actions, and the world starts with the
affected value doors frozen, narrating why. Refusing to start is the stopgap.
The freeze is reviewed as a door of its own when the settlement door is built.

**Why.** Every studied service froze the doors that move the affected value
until it was resolved, and New World's freeze opened a new duplication path,
so the frozen door gets its own review.

### Epochs survive restart

**Decided.** Epochs stay monotonic through one durable allocator per title
(the authority store already models one for activations,
`WorldAuthorityBlobStore.AcquireActivationAsync`), and any desktop that is a
destination keeps a durable crossing log and durable images, as the silo keeps
`RowCrossingLog`. When one host both restores images and spawns resolver
instances, its generation identity is qualified so a restored generation is
never confused with a spawned one.

**Why.** Epochs fence only with a durable allocator and a comparison at every
accepted effect; a desktop without a log loses its consumed epochs at a crash.

### Every arrival is decided by custody records, at one door

**Decided; not built.** The code runs the departure table this replaces
(`WorldTransferEscrow.Departed`), which is unsound in four ways. It binds a
return to no custodian, so any admitted peer can land a traveller that is
standing somewhere else. It counts a departure from the detach, before the
crossing settles. A rollback that finds its slot occupied leaves the departure
standing. And an arrival that does not call itself a return consults no record
at all, not even for a body already standing here. The four share a cause: a
mobility identity is what a sender says, and the table remembers only that an
incarnation once left.

**The scope is direct links.** A traveller moves between the world that
minted it (the `Authority` of `WorldMobilityIdentity.Incarnation`) and one
other world: out, and back. A world can decide that much from its own durable
records and the authenticated namespace of whoever is speaking
(`WorldTransferCaller.Authority`). A chain, a traveller handed to a third
world by a world that did not mint it, is refused, on one host exactly as
across hosts. The third world holds no record of the traveller, and nothing
its sender says tells the traveller's custodian from a former custodian or a
stranger. Telling the minting authority of each hand-off afterwards does not
help: its record still names the old custodian while the report is on its
way, so that custodian can win a race back. Asking another world is no better:
the answer is that world's word, and needs a route to it that a working link
between two other worlds does not provide. Chains come back with
[signed custody](../plans/open-items.md#transfers-federation-and-server),
which gives the third world something it can verify.

**The invariant** binds every arrival, whatever it calls itself, and has two
halves.

1. *Presence.* At one authority an incarnation has exactly one standing:
   **embodied** (a body carries it, live or parked), **leased** (an accepted
   arrival holds it), **leaving** (detached for a crossing whose outcome has
   not yet put it away or back), **away** (this authority minted it and its
   own settled crossing landed it elsewhere) or **none**. A lease is granted
   only from away or none, and keeps the row it was granted from until its
   landing clears it.
2. *Custody.* An authority lands an incarnation it minted only from the
   custodian its away row names, at exactly the epoch the row holds. With no
   row it did not send the traveller, whatever the sender says. It lands an
   incarnation it did not mint only from the authority that minted it.

A titled incarnation keeps its own form of the custody half: its away row is
its title, and a hop to a world that is not its home lands under the grant
its title authority gave for that hop, which the custody protocol decides as
it does today. The presence half binds it like any other.

| Its standing here | This authority minted it | The sender minted it | A third world minted it |
|---|---|---|---|
| Embodied, or leased to another transfer | Refused | Refused | Refused |
| Leaving | Refused for now | Refused for now | Refused |
| Away, the row naming the sender at the arrival's epoch | Lands | | |
| Away, naming another custodian or another epoch | Refused | | |
| None | Refused: it did not send the traveller | Lands | Refused: a chain |

"Refused for now" is the transient reply
(`WorldTransferReservationReply.Transient`): a traveller that walks straight
back can reach its origin before the origin has settled its departure, so the
sender keeps its attempt and asks again. Every other refusal is final for
that attempt. Away rows exist only at the minting authority, which is why two
cells are empty: a world that did not mint a traveller lands it on its
minting authority's word alone, so a row there would decide nothing.
`WorldTransferReservationRequest.ReturnsToOrigin` decides nothing at the door.
It still says which face the destination sets the traveller down out of.

**The door** is one new method on the transfer escrow (`WorldTransferEscrow`),
`ArrivalRefusal`: a pure function of the authenticated sender, the member's
mobility identity and the incarnation's standing here, giving the named
refusal or none. It reads no clock, no admission row and, for an untitled
traveller, no other authority. Two writers call it, and nothing else writes
what they write:

- `InstallLease`, the only writer of a lease, for each member;
- `CommitLease`, before each landing (`LandMember`), with the member's own
  lease allowed and every other standing refused, since a row can end between
  the lease and the commit.

So every path that comes to hold a lease or land a body passes it:

| Path | How it reaches the door |
|---|---|
| A reservation: a door, a seam, an `$origin` return or a companion, from a world of the same host or another | `ReserveAdmitted` asks the door before it writes its lease record, and `InstallLease` asks again as it installs |
| A lease whose record settles later | Nothing more: the lease was installed through the door when it was decided and is held meanwhile (`SettleLease` installs none) |
| A commit | `CommitLease`, for each member |
| An arrival whose record settles later | `SettleArrival` installs the narrowed lease through `InstallLease` and lands it through `CommitLease` |
| A checkpoint restore | `Restore` installs each lease through `InstallLease`, after the population and the rows are restored, and refuses an image that puts one incarnation in two standings |
| The crossing log's redo | A lease record installs nothing (`RedoLease` leaves its key dead); an arrival record lands through `TryReland`, which reaches `InstallLease` and `CommitLease` |
| A replay's re-drive | `TryReland`, as the redo does; a refusal there is a replay refusal |

The door gives the same answer on every path because it reads only recorded
state: the population, the lease table and the rows, which a checkpoint
carries and only recorded events move. Live play, the redo and a replay
therefore run both halves, and none trusts a recorded verdict in place of the
check. The pass that decides what to ask a title authority
(`ReservationHopQuestion`, `CommitHopQuestion`) calls the same function, so a
question and a verdict cannot disagree.

**The evidence, and when it is held.** All of it is in hand before a
reservation is decided, and none arrives after a lease holds:

- the sender's namespace, proved by the federation handshake against this
  world's admission rows when the connection opened, or given by the host
  that runs both worlds, and carried into the step as `WorldTransferCaller`;
- this authority's own rows, which only its own durable records write;
- for a titled member, its title authority's confirmation of the hop. The
  destination's host asks for it before it calls the reservation and again
  before the commit, and the arrival record fixes the answer by naming only
  the members that landed, so a later landing of that record asks no one.

Nothing is signed for custody.

**Settlement.** The rows live in the escrow, one for each incarnation that is
leaving or away here, checkpointed as a table and covered by the authority's
state hash. A leaving row holds the transfer the body left under, its
destination, the epoch it left at and the detached body itself
(`WorldDetachedBody`), so a rollback restores what the row holds and nothing
else. An away row holds the custodian and the epoch the traveller landed
there with. Each change below happens in one place that live play, the
crossing log's redo and a replay share, in this order:

| Event, and its one place | Standing afterwards | The body's epoch |
|---|---|---|
| A body is detached at epoch *e* (`WorldServer.DetachForTransfer`) | Leaving | |
| The departure record is refused, so nothing was sent | Embodied, by the rollback below | *e* |
| The departure record is durable (the fold of `WorldCrossingRecord.Departure`) | Leaving; from here only a settlement moves it | |
| The durable settlement names the member landed | Away at the destination at *e* + 1, where this authority minted it; none anywhere else | |
| The settlement names it retired | None | |
| The settlement names it restored | Leaving, with the restore owed at the epoch the settlement records | |
| The rollback restores the body (`RestoreDetachedForTransfer`) | Embodied | The row's: *e*, or *e* + 2 when the destination answered that the sender's entry there had ended |
| The rollback finds its slot occupied | Leaving, the restore still owed; every arrival of it is refused until a later rollback | |
| An arrival of it lands here, where its commit stands | Embodied; its away row is cleared | One past the arrival's |
| Its custodian's retirement, or this authority's recall, is recorded | None | |

The settlement record (`WorldCrossingRecord.Settlement`) names every member
of its departure once: landed, retired, or restored at an epoch. That makes
the restored credential a recorded fact. Today the live path chooses it, the
redo restores the departing one and the tape carries neither. The fold of a
record comes before the restore it orders on every path, and only a durable
record folds, so a refused or uncertain settlement writes no away row. A
speculative landing, one a commit makes to build an arrival record that is
still in flight, clears nothing.

Because the row holds the body, the rollback takes a transfer and an
incarnation and can restore only a row that names both and is free to come
back: one whose departure record was refused, or whose settlement restored it.
The host's in-doubt transfer keeps what its transport needs and no body, a
replay keeps no side table of detached bodies, and a checkpoint taken while a
traveller is leaving carries everything a restore or a replay needs to finish
the crossing.

**Live embodiment.** The presence half holds every member to four checks, at
the lease and again at the landing:

- no body here carries the incarnation, live or parked;
- no other lease holds it;
- it is not leaving here;
- no other member of the same reservation names it.

The first is the population's own invariant as well as the door's. The
population keeps an index from incarnation to body index, and every write of
a body's mobility identity goes through it and refuses a second holder: a
landing, a rollback's restore, `WorldPopulation.SetMobility` and a
checkpoint's entries. A parked peer's resume and a crossing inside one
authority move a body the index already holds. The index answers for a body
that never crossed too, whose incarnation is its authority, index and
generation (`WorldPopulation.ResolveIncarnation`), and it replaces the scan in
`EmbodiesIncarnation`.

**What ends a row.** Ending a row never reopens admission. An authority mints
generations forward only, so an incarnation with no row is refused at its
minting authority for good, and no other world lands it from anyone else.

- *Nothing is evicted.* Away rows exist only at the minting authority, one for
  each traveller it minted that is away. At the table's bound
  (`WorldTransferEscrowCheckpoint.MaxRows`) the next departure of a traveller
  minted here is refused before anything detaches, counted and narrated. A
  leaving row is a detached body of this authority, so bodies bound it.
- *Retirement.* An away row ends on its custodian's word that it retired the
  traveller. The word comes from the namespace the row names and names the
  row's epoch, the custodian makes it durable before it speaks, and this
  authority records it durably before the row goes
  (`WorldCrossingRecord.Retire`). Word from anyone else, or about another
  epoch, ends credentials and forwarding routes as it does today
  (`RetireIncarnation`) and leaves the row. A leaving row never ends by
  retirement: its settlement decides it.
- *Recall.* The standard's [recall margin](#recall-after-a-missed-lease) ends
  an away row whose custodian stays unreachable, by the same record, and
  leaves alone a row a lease holds. The copy abroad then cannot come back as
  that incarnation, as a recalled title's twin cannot.
- *Restore.* Each restore is exact by its own rule, and the image is checked
  as it is installed (the door's restore path above). A recovery redoes the
  crossing log from the image's `CrossingSequence`
  (`WorldInstanceHost.RecoverCrossings`). A history seek refuses to cross a
  change of standing, as it already refuses to cross an arrival. A rewind
  group's baseline holds no leaving row and no away row naming a world outside
  the group (`WorldReleaseRewindBoundary.RequireContained`).
- *No log.* An authority with no crossing log folds a record as it makes it,
  and its rows end with its activation. A spawned instance that runs again
  takes a lifetime-qualified identity (`WorldServer.AuthorityIdentity`), so it
  did not mint its earlier life's travellers. A listening world that keeps
  its namespace across a restart holds no row for them. Both refuse the
  return and neither lands a copy. A traveller comes home across a restart
  only where the log is durable, which
  [epochs survive restart](#epochs-survive-restart) already requires of a
  destination.

**A refused arrival leaves the traveller where it stands.** The source learns
the refusal at the reservation, before anything detaches. A door then does
what it authors: an origin door takes its `fallback`, a door whose destination
refuses for good does what its `onRefused` says, and a seam stays closed
(`WorldAdjacencyUnavailable.Closed`). The fallback's reservation passes the
same door, so a fallback that would be a chain is refused as well, and the
refusal is narrated on `world.portal` and `world.transfer`. The moon's frame
is the live case. A traveller the world-link lab minted, standing on the moon
after its lab has stopped, is offered to the frame's fallback, the debug
world. The debug world refuses a traveller the moon did not mint, and the
frame turns the traveller back as a mirror. A world an arrival started only to
refuse it is reaped while it stays empty.

**The authored surface.** The door adds no authored field. What a refusal does
is authored already: a door's `fallback` and `onRefused`
(`WorldPlacementPortal`), a seam's `onUnavailable`, the standard's recall
margin, and the admission rows that decide who may arrive at all
(`WorldAdmissionDoor.TryAdmitArrival`). The engine's own rule for what a
sender may carry is the fail-closed one: its own incarnations and nothing
else, the rule a closed rewind group already applies to its guests
(`WorldTransferBoundary.GuestReservationRefusal`). A sender's word about a
traveller it did not mint is the one claim no record here can check, so the
neutral default takes only the word a sender can be held to. That rule becomes
the default of an admission row's `carries`, named `minted`, when signed
custody gives an author a second value to choose. Until then a field with one
legal value would be a choice the document cannot make, so none is added. The
door reads no admission row, which is why a seat crossing between two worlds
of one host, which selects none, is decided exactly as a peer's is.

**What a hostile or broken peer can still do** once it has seen a traveller's
incarnation and epoch:

- *A stranger* (an admitted peer that neither minted the traveller nor is
  named by its row): nothing. Its arrival is refused and writes no row and no
  epoch, so it cannot fence the real traveller out. The high-water epoch every
  sender's claim used to raise (`TryKnownMobilityEpoch`) is deleted.
- *A former custodian*: nothing at any honest world. The minting authority's
  row no longer names it, and no other world lands a traveller it did not
  mint.
- *The custodian the row names* can keep the body, copy it, retire it or
  return it. That is custody. The minting authority lands one return for each
  away row, at the row's epoch, so a second copy is refused and so is one at
  an inflated epoch, which could otherwise spend the traveller's epochs. A
  copy the custodian hands to a world that lands it against this rule is that
  world's twin: it can come back to the custodian, at an epoch the minting
  authority will not take.
- *A minting authority* can mint and send what it likes under its own
  namespace. A world that lands its traveller takes that authority's word
  about its own incarnations and about nothing else, and the admission rows
  decide whose word is heard.
- *A world that lost its records* refuses its own travellers' returns (the
  "no log" case above). They stay where they are, and no copy lands.
- *A custodian that never answers* leaves its away row waiting, as a title's
  does, until the authored recall margin ends it.

Outside a settlement domain parallel presence is accepted and earns nothing
settled; where it matters the incarnation carries a title.

One case is open and unverified. A seat that joins a hosted world from a
client appears to be minted under the client's per-run identity
([a client's federation identity](#a-clients-federation-identity-is-per-run-and-its-travellers-lapse-on-the-authoritys-tick)),
which would make its first door to another world a chain. The build item
settles which authority mints a joined seat before the door lands.

**Building it.** [The plan](../plans/open-items.md#transfers-federation-and-server)
holds the order, the files and the laws. In short: a model of the direct
case; the population's index; the rows and the settlement record, which
delete the departure table (`WorldTransferEscrow.Departures.cs`); the door,
which deletes `TryKnownMobilityEpoch`, the scan in `EmbodiesIncarnation` and
the custody clauses of `TravelerRefusal`, `CompanionRefusal` and
`ReturnRefusal`, each of which keeps the request and slot checks that are its
own; then retirement and the restores. Chains, and the `carries` field, are
[signed custody](../plans/open-items.md#transfers-federation-and-server)'s.

**Why.** A record a world wrote itself, and the proven namespace of whoever
is speaking, are the only evidence it has about a traveller. Between a
minting authority and one custodian that evidence is complete: each world can
tell from its own rows who holds the traveller. Past one hand-off it is not,
and no arrangement of reports or questions among worlds that do not trust one
another completes it. The rule is therefore drawn where the evidence ends,
it is the same rule on one host as across hosts, and a traveller it refuses
loses nothing but the crossing. It also leaves the hub plan's H14 its shape: a
character is a titled incarnation, whose hops take its title authority's
grant.

**Evidence.** The four failing schedules, and the cases a review of this
design's first form added (a lease installed past the door, a credential that
differed between live play, redo and replay, evidence arriving after a
lease, eviction that reopened admission), which
[the build's laws](../plans/open-items.md#transfers-federation-and-server)
keep with the files and types the build changes;
[the custody protocol](../plans/companion-redesign.md#1-vocabulary), whose
titles and grants the door reads; [the way back](play.md#portals-and-their-panels),
whose landing this decides.

## What a visited world may write

**Decided.**

- **One write door.** A visited world writes a visitor only in its own package
  namespace and never a home-scoped class, through one authorisation on the
  doors rule effects and the console share (`WorldOwnedWorlds.TrySetFact`, which
  `WorldRuleHost.PersistIdentityFact` and `identity.fact.set` reach) and on
  `Decide`, keyed by the executing world's document and package.
  `WorldIdentity.TryAdopt` applies the same rule to what a body carries home
  from another host.
- **Write-through as earned.** A progress award goes home as a pending claim
  with a unique award id, behind a durable award commit (award id, credited
  effect and outcome in one write) whose receipt distinguishes applied, durably
  accepted, pending and uncertain. A settled class goes to the settlement door
  as an operation, and home holds the receipt. A displayed award is pending
  until the accepting authority acknowledges it.
- **Remote write-back is signed.** Across machines, adoption is built as signed
  submissions over (authority, package, fact), never as the unsigned adoption
  colocated seats use; a reader's issuer policy maps an authority namespace to
  the packages it may write, refuses a package with no authority mapped, and is
  the identity map in process.
- **Whose level.** A level can be one issuer's record, a per-world claim readers
  filter, or the player's own number; the engine supports all three and the
  standard package authors the answer.

**Why.** A namespace is policy over who may write what, home scope is policy
over what may be written abroad at all, and a signature is provenance a third
reader can check; dropping one reopens an attack the other two do not reach.
The package is the namespace, so one package's worlds share it by design. The
signed form binds the package to a key because a package name is an authored
string and the namespace is the only verified fact about a federated arrival.
"A level is a durable counter someone called a level" (invariant 3), and the
standard is authored, never baked in.

**Evidence.** [Synthesis, decision 4](mmo-foundations/synthesis.md#decision-4-value-across-trust-boundaries);
attacks A1 to A3 in [the attack catalogue](mmo-foundations/attacks.md#a1-the-self-owned-character).

## Player state across author edits

**Decided.** The engine carries a character's saved state across an edit that
keeps a row's declaration. The identity holds template ids and per-instance
values, tuning is read from the template where it is used, and an undeclared
row drops by name through the image ladder's row-by-row admission rather than
setting the whole identity aside. A row whose meaning changed takes an
authored `.puck` conversion keyed by the template version, the only path for
it; a conversion is a pure function of the stored document, the template
version and the program, so it replays. A refund of a settled class is a
settlement operation keyed by (identity, conversion id), so it never runs
twice. The only literal reset is an epoch realm: a new world beside the
permanent one, merged back by a conversion. Whether a world resets its
characters at an edit is its author's choice.

How long set-aside data (a dropped row, a refused image, a quarantined
identity) is kept, and who may restore it, is an operator setting with a
neutral engine default and a restore verb.

**Why.** Every studied game keeps tuning in templates; copying the template at
seed fails at the first retune. "Authors rule" makes carrying the neutral
default and the conversion the author's program, and keeps retention, an
operating policy, out of engine design.

**Evidence.** [Synthesis, decision 2](mmo-foundations/synthesis.md#decision-2-player-state-across-author-edits);
[durable images](../plans/hub-and-saves.md#durable-images).

## Seams

**Decided.**

- Seams are hidden for spatial shards (`WorldAdjacency`) and population
  layers, and visible portals where the fiction is travel or a change of
  scope.
- A population layer moves only under an unobservability predicate the layer
  authority evaluates over its own state (no combat, no channel in progress, in
  a transition volume or by a prompt), with an increasing hop cooldown the
  layer set's authority keeps per identity subject, never read from the
  mobility record the source writes; a party's hop is gated on its slowest
  member. The predicate gates a mechanism the engine still needs: layer
  ordinals under one destination in the resolver and the durable identity, and
  a deferral queue in the transfer door.
- A frameless portal is authored, not built: a `threshold` template in the
  standard package, a box face whose aperture the glass fills with no frame.
- Interest management maps onto the disclosure tiers: `Frames` is the camera,
  `Presentation` is the recipient view's rows plus a body set under radius,
  hysteresis and cadence tiers, and `Replica` is the whole disclosed document
  for trusted shadows. Body disclosure joins the recipient view with a spatial
  grid, hysteresis, a window or camera anchor for an unembodied observer, and
  cadence tiers.
- Reactive spatial splitting is rejected; it contradicts "do not run an
  authority boundary through a place designed to be contested"
  ([scale and authority](../architecture/worlds.md#scale-and-authority)).

**Why.** Every studied game's hidden seams failed by moving under a live player
or by being hopped to farm or escape; Blizzard shipped framed-everywhere's
mid-cast vanish first and built the predicate as the fix. Framed transitions
everywhere remain a world's choice. How the standard's layer move feels is the
owner's deferred call.

**Evidence.** [Synthesis, decision 5](mmo-foundations/synthesis.md#decision-5-seams).

### Body interest and acknowledgements

Body interest belongs to the disclosure plan's I1. The authority decides which
bodies a recipient can see. A screen session, a traveling player and a
federation observer all need that decision, including when a definition change
requires a new primer while the world is paused. Putting a second radius or
audience test in the transport would let those paths disagree.

`WorldRecipientView.Bodies` supplies the live policy and the authority-assigned
body. `WorldInterestFrame` indexes one publication and shares a radius query
among observers at the same position. Between samples the federation sampler
retains disclosed continuity events. It asks for the body table when a frame
is due. Cues and music check individual body membership at the tick they occur.

A federation receiver acknowledges a snapshot's stream, generation and ordinal
after reconstructing and delivering it. `WorldBodyHistory` accepts an exact
stamp from that stream's retained body images. The next delta carries changed
entries and the slots that left that image. When the acknowledged image expires
or a cut starts a new generation, the next snapshot carries a complete table.
Traveler relays forward the acknowledgement to the authority that encoded the
image. Streams sharing a projected table and baseline share the encoded body
bytes. Each stream still owns its stamps, cells, input answers and cues.

A definition edit travels on the same stream as the rows it changed
(`WorldPresentationRows`), through the same recipient view and delivery cursor
as a whole document. Its record takes a stamp but retains no body image, so
body deltas keep naming acknowledged snapshots across it. The cursor observes
the body policy before taking the rows, and a policy that moved owes a cut,
which sends the stream through its document door and a new primer.

### A remote seat predicts its own body

A seat whose authority runs in another process steps its own body ahead of the
last delivery with the authority's own body step, never a second motion model
(an extrapolation walks through walls and needs a copy per kit; the open
follow-ups are [the multi-seat plan's](../plans/multi-seat-client.md#open-steps)).
After each tick the authority captures each remote human's population entry and
the world's attached solid poses and delivers them to that body's owner alone
(`WorldOwnBody`, owner-scoped like `WorldInputAnswer`). The client restores the
continuation into a private population of the delivered document and replays
the batches the authority had not yet taken, through the fold and owner-input
write the authority uses (`WorldAcceptedInput.Fold`, `WorldBody.TakeOwnerInput`).
The fold reads a press's time only from what an input owner's door admitted
(`WorldAdmittedPresses`, from `WorldInputOwner.TryAdmit`), never from the time a
batch claims, so a claim the authority moved fires where it moved it; the
prediction judges each batch by the door's own retime rule
(`WorldInputOwner.PredictRemote`).
Equal continuations and equal input give equal bodies, so a correction is a real
divergence. The prediction stops at what lies outside the body after the
continuation's tick (other bodies, a moving solid's later motion, a rule's
register write), which the next delivery corrects; a body riding another is not
predicted. The authority stays authoritative: nothing a prediction does reaches
it. The client project cannot name the step, so the only prediction runs
behind `IWorldSeatPrediction` in the composition root, from the client's own
copy of the document (the presentation tier withholds the step's content), and
stops before any step through a portal door. Each seat's predicted body is kept
as a path digested part by part each tick (`WorldPopulation.PredictedBodyParts`),
each part as the step writes it (a strike is compared without the bodies it met,
which only the authority's strike stage reads and writes:
`BodyMotionSection.Predicted`), and replayed from a continuation only when a part
or a taken batch differs;
`world.prediction check on` replays every continued prediction and counts the
tips that differ. A seat's prediction is bound to the delivery span of its
authority's mirror and the incarnation of its body: a restore, a cut or a new
body replaces the span while the endpoint, the index and the seat clock can
stand, and every tick of the replaced span is another timeline's, so the one
door every prediction passes (`WorldSeatPrediction.TryPredict`) forgets the
cached answer, the path, the trail of tips and the correction at that move,
even when the seat is bound to no route between the two spans, and refuses an
answer whose span moved while it was computed. The sent batches, the lead, the
last stamp and the seat clock's anchors guard their own span
(`WorldSeatSentInput.Follow`), which every send and every prediction passes
first, so whichever runs first after the move forgets them. `WorldSeatPredictionSpanLawTests`
restores a checkpoint under a predicting traveller seat to prove it.

### The wire's transport lane

**Decided.**

- Replicated state is designed for reliable, ordered QUIC streams. No design
  may depend on unreliable delivery, because the runtime Puck builds on has no
  QUIC datagram API. `IPeerConnection` keeps its datagram members
  (`MaxDatagramBytes`, `SendDatagramAsync`, `ReceiveDatagramAsync`) as the
  seam a datagram lane would fill, and `QuicPeerTransport` reports their
  absence.
- A record's form does not depend on the lane that carries it. A body's record
  is a difference against what that stream's recipient holds; only the rule
  for when the sender may count a record as held differs between a reliable
  stream and an unreliable one. A datagram lane, if one arrives, changes the
  transport and that rule, never the codecs.
- A change mask or a baseline is computed per recipient stream, by comparing
  what the recipient holds with what its view now discloses. It is never an
  authority-wide dirty flag, which a write the recipient cannot see would set.
- Building Puck's own binding to msquic for datagrams is a second QUIC binding.
  It is taken up only when a measurement of how late samples are applied under
  packet loss shows that reliable streams cost more than the binding would.

**Why.** .NET 11's `System.Net.Quic` exposes streams and no datagram member;
the proposal to add one is open with no approved API. msquic underneath does
send datagrams, so the gap is in the managed surface, and closing it ourselves
means replacing a host primitive the runtime rule says to build on. The games
of the genre Puck aims at ship on reliable ordered connections, while shooters
send state unreliably so that priority decides what follows a lost packet;
which of those Puck's action play needs is a measurement, and keeping the
record form independent of the lane makes the answer reversible. The third
point is the disclosure guarantee applied to the wire: a recipient's delivery
count and sizes are functions of its own view.

**Evidence.** [Replication and the wire, decision 3](../plans/replication.md#decision-3-the-transport-lane)
and [decision 4](../plans/replication.md#decision-4-what-a-delta-is-a-difference-against),
with the sources read for them; [disclosure's delta decision](state-and-language.md#a-delta-is-a-difference-of-views-owned-by-the-stream).

## Reading and acting across worlds

**Decided.** A world reads another world's value through a followed row
(`WorldStateFollow`): a state row of its own that names a destination and a row
of that world, which the following authority adopts from its session
observation of the leader at a tick boundary, as a taped write the world's own
program makes. Only the leader writes the value; every other writer of a
followed row is refused by name. An action in one world with an effect in
another is the same thing turned round: the acting world owns a row, the other
world follows it, and the other world's own rules decide what it does there. A
door opened onto another world is two doors paired this way: the source offers
in a row, the destination grants in a row of its own under its own lease and
refusal, each follows the other, and each door opens only while both stand.
That pairing is authored once, as the standard's agreement template
(`worlds/standard/agreement.puck`): an agreement between two worlds, each owning
its half, which a door, a trade or any other handshake across worlds imports
under its own name. The debug world's moon painting and its valley frame are
two agreements, each with its own socket on the moon, so each door's way home
leads back to it. A door that stands shut holds no session onto the far world:
its owner's observation through the glass closes with the door and opens with
it, so a shut door costs its registration alone.

A followed row reads its leader's value at every tick, between adoptions as at
them, whatever rate the follower's document authored: an adoption carries the
leader's whole line (its advance and envelope into the row's declaration, and
its base and epoch moved onto the follower's engine ticks,
`StateAdvance.TryCarry`), so a moving value such as a day is adopted once and
then read alike on both sides until the leader writes it or changes its rate.
Following exactly is the engine's neutral default and the only mode. A world
that wants its own pace on another world's clock follows the clock and nests a
clock of its own on the followed row (`advance { by: ... }`), which runs at any
rate, or any shape of rate, the author gives it over the leader's turn.

**Options weighed.**

| Option | What it is | What it closes | What it leaves open |
|---|---|---|---|
| A. A shared authored clock | Both documents count one engine tick from one start | Nothing to transport | Agrees only while both authorities share an engine tick and a start, which a remote authority does not; cannot be written, so it takes away the lever for moving the time; serves clocks only |
| B. A presentation-side follow | A clock or value read through the presenting client's session of the other world | The look on a client that holds the session | The follower's rules, its other recipients and a client holding no session each read another value; no rule can act on it |
| C. An authority-side followed row | This decision | One value for every reader of the follower, rules included; replay from the tape; acting by reading | A rule writing a followed row is not refused yet (the next adoption restores the leader's value); an action that carries who acted needs addressed effects |
| D. A message one world sends into another's rules | An addressed event | Carries the actor | A second transport beside sessions, and the interaction settlement the world model names as unbuilt |

**Why.** A followed row reuses the doors that already hold: the destination's
admission and disclosure decide what the follower may read (a row the leader
does not disclose is never adopted), the session observation is
remote-capable, and the taped mutation door gives replay without a new tape
entry. It keeps the invariant that no world writes another's state, and it
places the one writer of each value with the authority that owns it, wherever
the value is read.

**Attacks it closes.** A leader can lie only about its own row, and what it
sends is input the follower's rules bound. A follower cannot move the leader's
value. A spammed offer costs the destination a row it reads and a rule it
decides with; its socket opens only by its own rule, under its own lease, and
frees itself when the source falls silent. A door bound to its opener admits
no one else, by the source's gate, and the destination's admission still judges
every traveller.

**Rulings it rests on.** Cross-world interaction is a flagship feature
(AGENTS.md, "Puck's purpose"); authors rule (every policy is a row and a rule);
Puck code over engine code (the handshake is rules); the world model's
invariants that one authority simulates a body and that foreign state enters at
one boundary.

**Evidence.** [Cross-world interaction](../plans/cross-world.md);
[portals in play, section 4](../plans/portals-in-play.md#the-design);
`worlds/debug/follows-tests.puck`; the old debug world's moon doors,
`experimental/debug-world/moon-door-tests.puck` (prior art).

## Who a follower follows, and what a read starts

**Decided.** A world reads another through three standing links, which it holds
for as long as it runs and which no state of its own opens or closes: a followed
row, a sky view and a seam (an adjacency's view of its neighbour). Each names
one destination of the reading world's own document, and each answers who it
reads by what it is:

- **A value has one leader, named by the follower's author.** A followed row
  holds one value for every reader of its world, so it follows the destination
  its own row names, row by row. It never follows the world a traveller came
  from, or whichever world links it.
- **A sky view of the world under a seam shows what the seam joins.** What a
  viewer sees could be the viewer's own, but a view of the planet below the
  moon's seam that showed each traveller its own origin would show one world
  and land the traveller in another. Such a view is the world's, like the seam
  it looks across. A view of each viewer's own is for a window that joins
  nothing, such as the way back's glass, which shows the mirror until a window
  can show each viewer its own.
- **A seam is a physical join**, an adjacency of the world to the one
  neighbour its document names.

**A standing read starts nothing.** It reads its destination while something
else runs it: a traveller's arrival (through a door, a seam or the way back), a
window a world places (a door's glass, a screen), or the host. Meanwhile a
followed row holds the line it last adopted, or its authored one; a sky view
draws its fallback; a seam sees nothing across it, and a body that crosses it
starts the neighbour as any arrival does. Starting a destination for its
standing reads is the reading world's authored option, the destinations row's
`starts` (`WorldDestination.Starts`), which the standard's library entry carries
(`portalEntry(starts:)`). It is off by default. A read without it only looks up
what already runs: it mints no session generation, adopts no instance and asks
no admission, so reading a world leaves no trace in the session identities a
replay records. A read with it activates its destination through the path a
door takes, with no start path of its own. A door or a screen starts what
it opens onto whatever `starts` says, since a window is opened and closed by its
own state and attention, and a traveller's crossing always starts where it
goes. Windows keep that rule rather than obeying `starts` (owner), and what a
window costs is the author's to trade. Every mechanism that bounds a window's
cost is an authored option with a neutral default: drawing its world from a far
product below a size (`farProductBelow`), its refresh rate, its tiers. Most
authors accept a trade of quality for performance once they are given the
choice, so the engine gives it and does not decide for them.

**Options weighed.**

| Option | What it is | What it closes | What it leaves open |
|---|---|---|---|
| A. Follow the linking world | A followed row follows the world its visitor came from, or whichever world observes it | A visitor's own world agrees with the follower | Any world that links the follower moves a value every reader of it shares; a destination linked by thousands of worlds has no one value; two linking worlds at once have no answer |
| B. A leader per row, authored | This decision | One writer per value, chosen by the follower's author; a linking world cannot move it | A world reached from somewhere other than its home keeps its own value |
| C. A leader named by state | A row of the follower names the destination that leads each followed row | A world with several homes picks between them in play, by its own rules | A widening of B, not built: no world has several homes yet, and it still chooses only among the follower's own destinations |
| D. Reads start their destinations | Every followed row, sky view and seam starts its destination | The read value is always there | Starting one world starts every world its links reach: the world-link lab started the moon, and the moon started the debug world; a zone would start its continent |
| E. Reads never start, with no option | | The neutral default | A world whose leader nothing else runs (a test world, an agreement behind a shut door) could not read it at all |

**Why.** At the scale Puck aims at, every zone, character and server is a
world, and standing links between them form a graph. A read that starts its
destination starts the whole part of that graph its links reach, and keeps it
running for as long as any world in it runs: the cost grows with how linked a
world is, not with what anyone visits. Arrivals and windows are bounded by
travellers and by the doors' own state and attention, so they are what start
worlds. A followed value with an authored leader keeps the invariant of
[reading and acting across worlds](#reading-and-acting-across-worlds): one value
has one writer, the authority its follower's author named.

**Attacks it closes.** A world that links a shared destination can neither move
its values nor make it run by reading it: a spam of links costs the destination
nothing. A follower's value is written only by the leader its own document
names. A world that wants its leader running says so in its own document, and
pays for it.

**Where it stops.** A standing read of a destination served by a remote
authority reads it only once something here has connected to that authority
(an arrival, a window, `starts`): learning whether a document's world runs
elsewhere needs its admission, which a standing read does not make. A read
waiting for a destination is asked again whenever an instance of the host
starts or stops, never every tick (`WorldInstanceHost`'s standing-read wait).

**Rulings it rests on.** Authors rule (a neutral default that starts nothing,
and an authored option for the policy); cross-world interaction is a flagship
feature (AGENTS.md, "Puck's purpose"); every design weighed at MMO scale.

**Evidence.** The world-link lab (`worlds/debug/labs/world-link.puck`), whose
boot starts the moon but not the debug world;
`worlds/debug/follows-tests.puck`, whose leader starts only by its row's
`starts`; [cross-world interaction](../plans/cross-world.md).

## Influence between worlds is a delayed value and a tide

**Decided.** A world's own gravity field dominates inside it, and no world
reaches into another's bodies. What one world feels of another is a value it
follows, delivered late, and reduced before it touches a body:

- **A far mass is a tide.** A far source pulls a world's frame and everything
  in it alike, so the uniform part of its pull is dropped and the remainder is
  the tidal tensor at the world's tide origin, evaluated once per source per
  tick. A body's acceleration is its world's field plus that tensor applied to
  its offset from the origin.
- **Influence travels at an authored speed.** A followed row carries a delay
  (`WorldStateFollow`), which the author derives from distance over a
  propagation speed. The follower adopts each value the leader held that long
  ago, in the order the leader wrote them. A source that vanishes is one write
  its own authority makes; every follower meets it at its own delay.
- **Light is the same value.** A light's power is a state row, so sunlight is a
  followed row with a delay and an eclipse is a rule over delayed rows.
- **An unwatched body rides a closed form.** An orbit is a conic whose phase is
  an exact rational of the engine tick, so its position at any tick is computed
  without stepping the ticks between. Whether a body rides is a state row the
  author's rules write, so leaving the rails and rejoining them is the
  author's policy. A body rejoining closes on the orbit at an authored speed;
  rejoining on a conic fitted to where a perturbed body then is, is the
  [plan's first open item](../plans/cross-world.md#open-cross-world-interactions).
- **A seam between two pulls is derived.** Where two worlds' pulls balance
  follows from their masses and separation; the author computes it in the
  document, so a seam moves when a mass is edited.

**Options weighed.**

| Option | What it is | What it closes | What it leaves open |
|---|---|---|---|
| A. One solver across worlds | Every massive body in every world joins one solve | Exact pairwise pull | Needs every authority's bodies in one place at one tick: lockstep, and a foreign authority able to move this world's bodies |
| B. A hand-placed uniform per world | The moon's faint `uniform` standing in for the valley | Nothing to transport | Wrong by construction (a uniform pull moves nothing relative to the frame it also pulls), and it changes only by an author's edit |
| C. A delayed followed value reduced to a tide | This decision | Each authority computes its own bodies from values it reads; cost is per world, never per body pair; lag is the physics, so no authority waits on another | A tide is the first-order term: a body far from the tide origin relative to the source's distance reads it less exactly, which bounds how large one world may be against how near its neighbour stands |
| D. Addressed impulses between worlds | A world sends forces into another's bodies | Carries any force | A second transport beside sessions, and a foreign writer of this world's bodies |

**Why.** Reading is the one way anything crosses between authorities
([reading and acting across worlds](#reading-and-acting-across-worlds)), and a
delayed read keeps it honest at scale: an authority never waits for another's
tick, a leader's value is input its followers' own rules bound, and thousands
of worlds cost each other one row and one tensor apiece. The delay is correct
rather than a compromise, because no influence outruns its own propagation.
Dropping the uniform term is what makes the reduction exact enough to be
useful: a world is a freely falling frame, so only the difference of a far pull
across it is felt inside it.

**Invariants and where each is enforced.**

- A lagged follow never delivers a value earlier than its delay after the
  follower first observed it, and delivers values in the leader's order. The
  one place that holds it is the follow adoption at the host boundary
  (`WorldAdjacencyFields`' follow adoption); every other writer of a followed
  row is already refused. It holds across a restart: the delay line, with the
  leader it was measured against, is part of the follower's host row
  checkpoint, so a restored follower adopts each line at the tick it was due.
  A restore that finds another leader answering measures afresh.
- A tide moves no body's frame: the uniform term is never added. The tensor is
  built in one function and applied in the gravity fold, so no caller can add a
  far source's whole pull.
- An orbit's position is a function of the engine tick and its elements alone.
  The elements are authored values and the phase is an integer division of
  ticks, and the orbit field (`WorldOrbitField`) holds no state between steps,
  so a checkpoint, a replay and a world that skipped ticks all read the same
  position. A body off its orbit closes on it by a rule that reads only where
  the body and the orbit stand that tick.
- A star is a world of its own on closed-form orbits (`FixedConicOrbit`). Other
  worlds in its system follow its clock and derive their directional light and
  disc from the viewer's position (`WorldRenderLightSource`) with no per-tick
  position replication.

**Attacks it closes.** A hostile leader can lie only about its own rows: an
absurd mass is input the follower's own gravity section scales and its rules
may clamp, and it cannot move a body the follower's authority simulates. A
follower cannot learn a leader's value before the leader's disclosure
delivers it, and the delay adds no channel that carries anything earlier.

**Rulings it rests on.** Cross-world interaction is a flagship feature;
authors rule (every speed, mass, delay and threshold is authored, and the
standard package holds the designs); Puck code over engine code (a launch, a
gravity flip and a sun going out are rules over these mechanisms); brute force
is a defect when mathematics answers directly (a tide per world, a closed-form
orbit).

**Evidence.** [Cross-world interaction, physics across worlds](../plans/cross-world.md#physics--celestial-worlds-open-items).

## Simulation follows attention

**Decided.** A world's state never depends on who observes it unless the
world's own document says it may. The document says so by stating the least
attention the world steps at (`simulation.stepsAt`, a `WorldAttention`); a
world that states none steps on every tick whoever watches. Below its bar a world lapses: its host steps nothing in it, and its
clocks move over the unstepped ticks in closed form (`WorldTick.Lapse`). No
tick is ever replayed to catch up.

Four things make that precise.

- **Attention is an authority fact.** A world is `Occupied` when a human
  stands in it, `Watched` or `Glimpsed` through another world's session
  according to how far the observing surface's attention reaches
  (`WorldSessionAttention`, measured in fixed point from the surface to the
  nearest occupied body of the world that declares it) and what that world's
  own attention passes on, and `Unobserved` otherwise. The host reads it once a
  host step (`WorldInstanceHost`'s `ReadAttention`). No camera, frustum, frame
  or wall clock enters the reading, so a presentation cannot change what an
  authority computes, and a remote authority reads the same facts a local one
  does.
- **A lapse is input, and the tape records it.** The same document and the
  same input, the lapses included, give the same state on every run. Two runs
  of one host with the same input lapse the same ticks, because the reading
  above is a function of authority state and reads nothing about whether a row
  is recorded. The host writes each lapse on the row's tape as it makes it
  (`WorldReplayEntry.Lapse`, from `WorldReplayTape.NoteLapse`), in order among
  the tick's other entries, and a replay or a reproduction applies it through
  the same door. A recorded run and an unrecorded run of one world therefore
  reach the same state.
- **Time is a law, and a lapse keeps it.** A lapse moves the tick ordinal and
  the engine tick together, in the ratio a step moves them. Every value that
  is a function of those clocks reads after a lapse what it would have read had
  the world stepped: an advancing row, a cycle, an eased follower, the music
  clock, and the comparison a deadline makes with the tick. A day keeps time, a
  timer that ran out while nobody looked has run out, and a follower of the
  world's clock predicts it correctly throughout.
- **Everything else holds.** Bodies stand where they stood, rules that were
  not evaluated did not fire, machines did not run. Input that only a step
  applies (a mutation, an adopted followed row, a session's press) is held for
  one and owes the world that step, so its rules see it; nothing buffered
  applies outside a step, which is also where a replay applies it. An operation
  that applies at once (a grant, a console command, a session's admission) is
  applied while the world lapses and is seen at its next step.

Within a world that is stepping, the same idea applies to bodies by an authored
tier and needs no input at all: a kit's `autonomy.far` names coarser cadences
for a body farther than a distance from every occupied body, read from the
bodies' own fixed-point positions when one of the body's cadences comes due.
Which cadence a body keeps is a function of the world's state.

It applies to hosted machines the same way. A machine that authors an
`attention` (`WorldMachineAttention`) is advanced only on the ticks it is
attended: a participant holds a control application on a screen that shows it
(someone is engaged with it or playing it), or a body a human occupies or
possesses (a free camera, a vehicle) stands
within the authored distance of one of those screens, measured in fixed point
from the screen's place, and, where the author says how far behind a screen's
face still counts (`behind`), on the side its picture faces, and, where the
author names a place (`region`), from inside that place, so a screen behind a
wall runs for no one outside it. Inside is the place's region occupancy, which
the world-events feed senses after the same advance. On every other
tick it is **suspended**: its clock
stops, it keeps its hardware state, and it resumes from that state on the tick
it is attended again. The tick decides it in one place, `WorldTick`'s
`GateMachines`, after the population's advance, so a body that walks into reach
or engages resumes its machine on that tick. A machine that authors no
attention runs on every tick. The verdict is a function of the
tick's state and is stored nowhere: no tape entry, checkpoint or hash carries
it, and a replay derives it again.

A suspended machine does not catch up, and that is the defined behaviour. The
two exact answers for an unattended machine are to run it and to stop its
clock. An emulated console has no closed form over time shorter than running
it, so catching up on resume means emulating every skipped tick at once: the
cost the suspension removed comes back as a hitch that grows with the time
nobody looked, and a machine left for an hour would hold its world's tick for
minutes. Stopping the clock is exact, costs nothing to enter or leave, and is
what `running` and `runsWhen` already do. What an author accepts by opting in
is that the machine's own time is the time it was attended: an attract loop
continues from where it was last seen, and a cartridge's clock does not count
the hours the room was empty. A machine whose state must follow world time (a
jukebox a rule reads, a link partner in another room) authors no attention.
A cable link advances while anyone attends any member, since its members
exchange on every cycle.

Attention is measured to the screens that show the machine, not to what a
camera shows of them, for the reason option D below is refused: a client's
view must never reach an authority's state. Where a body stands, and which
side of a screen's face it stands on, are the authority's own facts and say
most of what a view test would: a body behind a wall-mounted screen sees no
picture. A distance also resumes a machine before a walker is near enough to
read its picture, where a view test would resume it a network round trip after
the camera turned.

**Options weighed.**

| Option | What it is | What it closes | What it leaves open |
|---|---|---|---|
| A. Every world steps always | A view never pauses a destination | Observation can never change an outcome | Cost grows with worlds that exist, not worlds that matter: a hub of destinations pays for every one, and a shard pays for every empty zone |
| B. The engine skips only what it can prove | A world advances straight to the next tick at which anything can happen, proved per subsystem (deadline tables, cadences, a rule's gate bounded over an interval of ticks) | Exact: skipped ticks are the ticks that would have changed nothing | A moving body, a running machine or a rule with no bound makes every tick an event; proving the bound for rules is an interval evaluator the rule compiler does not have |
| C. The author states what attention buys, and attention is input | This decision | Unobserved worlds cost a clock move; the default is option A; replay holds because the lapse is input | What a lapsed body should have done is not simulated (see below); a world that neighbours another always steps |
| D. A presentation tells the authority what it shows | The client's views drive the simulation rate | The cheapest signal | Presentation feeds simulation: a modified client steers what the authority computes, and two viewers disagree |

Option C is taken, with option B as the direction its exact part grows in: a
lapse is already exact for everything that is a law of time, and each
subsystem that can prove its next event (the deadline tables can today)
narrows what an author has to accept.

**Why.** At the scale Puck aims at, most worlds are unobserved at any moment,
and their cost has to be nothing. No engine in the genre simulates what nobody
can see; what differs is whether the authority or the client decides, and
whether the result is reproducible. Puck places the decision with the
authority, from facts every authority holds, and the permission with the
author: a card table's world, a dungeon instance or a town can each say whether
being unwatched may freeze it, while a world that says nothing keeps today's
guarantee. Keeping time a law across a lapse is what makes the lapse
acceptable for a persistent world: schedules, days and timers stay true, so a
visitor finds a world whose clock never stopped.

**Attacks it closes.** A viewer cannot change another world's outcome unless
that world's author allowed attention to matter, and then only through the
levels the author named. A client cannot claim attention it does not have: the
reading uses the authority's positions and sessions, never a client's report.
An observer in another process counts as watching (`IWorldWatchingSink`), so a
remote viewer's world is not frozen under it by a host that cannot measure it.

**Where it stops.** A world that neighbours another through an adjacency, or
holds a transfer in flight, always steps, since a neighbour and a lease read
its ticks one by one. A row whose tape is driving a replay takes its lapses
from the tape, never from the host's reading. A lapsed body does not coast: a
citizen is where it stood, not where its errand would have taken it. A
machine's attention reads only its own world: an observer looking in from
another world, through a painting or a portal, attends nothing, because how
near anyone stands to that surface is a fact of the observing world and reaches
this one only as input. [Cross-world interaction](../plans/cross-world.md)
owns the adjacency, the coast and the observer's reading as steps.

**Rulings it rests on.** Determinism pins the mapping (rule 4); authors rule (a
world's document, never the engine, decides whether attention may matter);
brute force is a defect where a closed form answers; the CPU, GPU and memory
foundation, which names simulation that runs for nobody as an architecture
defect.

**Evidence.** `worlds/debug/attention-tests.puck`; `worlds/debug/machine-attention-tests.puck`;
and a clean measurement window on the RTX 4070 in which unseen worlds ticked at
full rate: the city's instance spent several milliseconds of step a frame while
the player walked the hall (that machine's readings belong to the commit that
filed them, per AGENTS.md rule 9).

## The tables

**Decided.**

- **An independent dealer first.** A hidden-hand table's authority is never a
  seated party, and a non-seated authority a seated player's account controls
  is seated. That is the standard casino's trust policy and the precondition of
  its hidden-hand guarantee, never an engine restriction: an open-hand,
  score-only game runs on any host. The engine makes the policy checkable
  through the vouched table role.
- **A seat's view is the seat's own session.** A seat's private view is a
  session the seat's own authority opens with the table, delivered to the
  seat's client by the table, never through the room; a room's screen shows the
  table's public tier. A screen in a player's room observes a nested
  destination as the room's authority (`WorldServer.TryObserveAsSession`), so
  the room's screen cannot be the casino.
- **Stakes** are reservations at the settlement door, every input of a hand
  under one domain, frozen with roster, buy-ins, rules identity, the table
  authority and recovery policy before a hand starts, with one terminal
  decision per hand id. A wager's debits and pot update are one operation or
  none, and recovery replays the same operation id.
- **Public draws** bind per-participant commitments before any is opened, taped
  as inputs, with an abort policy that gives the last revealer no free reroll.
- **Fairness by replay** needs rules and terms pinned, every accepted action in
  order, commitments witnessed before their dependent actions, agreement on one
  history and the settlement receipt; every seat keeps the public transcript
  and its own receipts apart from the host. Replay proves execution from given
  inputs, never that the inputs were honest or complete.
- **Mucked hands** stay secret or are revealed by the table's authored rule; a
  secret muck keeps a redacted transcript, which is not full replay
  verification.

**Why.** Today a draw's seed folds only the document seed, the instance
identity and the site descriptor, and the authority reads its own arena whole,
so the host sees every hand and chooses the dice. Encrypted dealing removes the
dealer's knowledge but not seated players' collusion, and both need the same
escrow and transcript policy, which the independent dealer proves first.

**Evidence.** [Synthesis, decision 6](mmo-foundations/synthesis.md#decision-6-the-tables);
attacks A4 and A5 in [the attack catalogue](mmo-foundations/attacks.md#a4-the-host-sees-every-hand).

## Contested places and fights between player hosts

**Decided.**

- A contested place runs on an authority neither combatant controls, bound
  before the first swing: a silo or a vouched referee world.
- The seam contact field is clamped as a defect fix: a neighbour's bodies and
  geometry move a local body only through `WorldPopulation.AdmitAdjacencyResponse`,
  within one per-body budget, behind every ownership face the body is still
  owned behind, and the pair's responder is chosen by the two authority
  identities alone (`WorldCrossAuthoritySettlement`). It narrows seam shoving
  rather than closing it: a neighbour can still carry a still body toward the
  plane up to its threshold, and its reported bodies are not proved to exist.
  Taped neighbour records close the replay boundary.
- Mutual deterministic simulation (both peers step a duel over signed per-tick
  inputs and compare hashes) is the Puck-native prototype for duels between
  friends. Its peers agree one history first, by lockstep commitments or a
  vouched witness that signs receipt times and silence; a mismatch is an
  invalid history until a referee's replay names the peer whose signed hash
  disagrees. It removes the host's simulation advantage, not the referee, and
  cannot hold hidden state.
- Whether two player hosts may fight without a witness is per-world policy.
  Nothing settled rides on an unwitnessed fight: a LAN duel is a friends'
  feature where a stall is a draw by prior agreement, and a fight with stakes
  or durable progress runs on a vouched authority.

**Why.** Invariant 1 (only a body's authority writes it) leaves only physical
contact with a cross-authority rule today, and scarce rights move only through
a door that accepts outcomes from vouched roles, so "Authors rule" can leave
the choice of fights to each world.

**Evidence.** [Synthesis, decision 8](mmo-foundations/synthesis.md#decision-8-where-a-contested-place-runs);
[A10](mmo-foundations/attacks.md#a10-seam-shoving),
[B12](mmo-foundations/synthesis-attacks.md#b12-the-c2-witness-has-no-step)
and [B14](mmo-foundations/synthesis-attacks.md#b14-pinned-at-the-seam).

## Revocation below expiry

**Decided.** Short-lived bindings plus a signed refusal snapshot: a root
publishes a scoped, versioned list of refused keys, issuers and subjects, a
host persists its newest and records the version with each accepted decision,
and the peer host's existing re-verification on every policy change is the door
it plugs into. A revocation entry carries a not-after instant, so a stolen key
revokes what it signed after that instant and keeps the honest history before
it; a claim's acceptance time is the receiver's recorded tick-boundary
decision, never the claim's own date. External status becomes a recorded
decision so replay never refetches it. Key, issuer and subject bans are
separate, so rotating a key evades no account ban and revokes no historical
ownership. A stale snapshot refuses new valuable actions (spends, stakes, title
moves), never all actions. How long a world may act on a stale snapshot is a
per-domain setting with a neutral engine default.

**Why.** Attestation fetches nothing by rule, so a list must arrive as data;
moderation at MMO scale has no lever without revocation, and `Puck.Attestation`
has none. A short window makes bans bite fast and makes snapshot delivery a
single point of denial for the domain; the operator weighs that trade.

**Evidence.** [Synthesis, decision 9](mmo-foundations/synthesis.md#decision-9-revocation-below-expiry).

## What a player host may be

**Decided.** A friend's machine may host a world strangers visit. It keeps a
durable crossing log and images, so a crash loses position and not
possessions, and nothing a stranger would fight over is decided there: scarce
value and acknowledged progress settle at issuers not on that desktop, as the
visitor's own receipts. A player host's awards are claims in its own
namespace, counting where a reader's policy trusts that host; player-hosted
content feeds the main game only through a budget and a vouching the main
game's domain grants. A lost local disk reconciles from the surviving
settlement authority, and where no trusted record survives the rights are
unresolved, never minted again from an image.

**Why.** "Players hosting their own authoritative worlds is a goal"
([scale and authority](../architecture/worlds.md#scale-and-authority)), and
admission is each world's choice; the settlement invariant already keeps
anything scarce off a host the player controls. A host that wants its own
economy runs a domain of its own.

**Evidence.** [Synthesis, decision 10](mmo-foundations/synthesis.md#decision-10-what-a-player-host-may-be).

## Abstractions, not providers

**Decided.** Each trust question is asked of an abstraction, and today's
provider is one implementation ("Puck is provider-independent" in `AGENTS.md`):

- **Identity** guarantees that an arrival's source is a namespace a chain under
  a trusted root vouched for, bound to this connection's nonces, transport keys
  and direction, and that the namespace is the only verified fact about it. It
  wants a signature over the challenge, which a bearer token echoed beside the
  challenge is not. A role is a grant from a settlement domain, never a
  property a namespace asserts, and a second namespace is never assumed to be a
  second person.
- **Issuance** guarantees a namespace's key was issued under a root the
  verifier pins, with a window the verifier may shorten, and never assumes the
  issuer is reachable at verification.
- **Key lifetime** guarantees every claim and binding carries a window the
  verifier enforces, with ceilings per entry, root binding and subject binding
  and a replay horizon; a null ceiling is never assumed safe.
- **Revocation** is signed versioned data consumed offline at one door
  ([above](#revocation-below-expiry)).
- **Storage** is durable, fenced and conditionally written: a write names the
  version it read, a stale writer is refused by name, an allocation persists
  before it is exposed, and an OS-buffered write is never assumed durable.
- **Hosting** gives an authority a durable crossing log, a checkpoint cadence
  and a fenced activation, and never takes one placement system's
  single-activation promise for an economic record of title.
- **Settlement** is [the door](#scarce-value-settles-at-one-door-per-domain).
- **Deadlines** are declared passed only by the authority that owns the right,
  as a recorded decision at its own tick boundary from a host clock it trusts,
  replayed as data; a party never declares its counterparty's deadline, and a
  paused player host's ticks never serve as a shared economic deadline.

**Evidence.** [Synthesis, abstractions](mmo-foundations/synthesis.md#3-abstractions-not-providers).

## Players are admitted through their host's issuer

**Decided.** A host that admits players runs an attestation issuer
(`WorldAttestationIssuer`), and every world it hosts trusts the issuer's root.
A player's client generates a key for the run and never stores it, signs in
through the host's sign-in provider, and proves it holds that key. The issuer
then returns two bindings: its root vouches for an issuing key the issuer
process generated, and that issuing key vouches for the player's key under the
subject the sign-in established. From then on the client signs every
federation challenge with its own key and presents the chain
(`IssuedKeySigningOracle`), and the world verifies it offline as a `Vouches`
claim (`WorldAttestedAuthenticator`). The world never calls the provider, and
no world sees a sign-in credential. The world's `admission` rows still decide
what an authenticated namespace is admitted as. The debug world's
`FederatedAuthority` rows with domain `"*"` admit any authenticated session or
visitor, and a world that wants only one host's players names the issuer's
domain in its row instead.

The issuer is a host's, never a world's. A silo document names it once
(`issuer`: the root key file, the sign-in provider and how long a player's key
binding lasts), and a local World names the same shape with
`--issuer-config-file`. The root's trust row is added to each row's own
key-bearing rows when the row's authenticator builds its trust list
(`WorldAttestationIssuer.Trust`). It is never written into the world document.
A closed rewind group trusts the issuer's root alone, so it keeps admitting
players while it refuses every other authority; what a player's party is to
such a group is [decided below](#a-closed-rewind-group-admits-players-as-guests).
The issuance exchange rides the
federation wire: a client sends `Issue` in place of `Authenticate`
(`WorldFederationRequest.Issue`). The issuer checks the key's signature over the
transport-bound challenge (`WorldFederationCodec.BindIssuanceChallenge`) before
it asks the provider anything.

**The invariant and its enforcement.** A namespace is admitted only on a claim
signed by a key that is pinned or vouched for, bound to this connection's nonces
and transport keys. One door enforces it: `WorldAttestedAuthenticator.VerifyAsync`
over `WorldAdmissionDoor.TryBuildTrustList`, which every federation connection
crosses. No authenticator verifies a bearer credential at a world any more; the
only `IAuthenticator` on the federation wire is the attested one. The guarantee
stops at the issuer. A player is who the issuer's sign-in provider says, for as
long as the subject binding lasts (one hour by default, one day at most). A
stolen issuing key is vouched for at most `MaximumRootBindingAge`, thirty days,
and the issuer replaces its own issuing key every week. Revocation below expiry
is [the refusal snapshot](#revocation-below-expiry), which this does not build.

**Why.** [Identity](#abstractions-not-providers) asks for a namespace a chain
under a trusted root vouched for, bound to the connection by a signature over
the challenge. A bearer token echoed beside the challenge and checked with the
identity provider at every world would be a credential for its whole lifetime
at any world that trusted the provider. At MMO
scale each zone, moon and player-hosted world is a world of its own. Each must
verify a player without a call to the provider, the provider must be replaceable
behind one seam ("Puck is provider-independent"), and the provider must be
reached once per sign-in, not once per world or per connection. Keeping the
trust row out of the document keeps the deployed document the author's. If a
deployment's key were part of the composed definition, rotating the root would
change the definition outside its metadata, and the release would reset the
world's state.

Options weighed:
- A `Vouches` row injected into the deployed document at release. It is visible
  in the document, but every hosted world would carry a deployment's key, and a
  root rotation would reset state through the release's definition comparison.
- A document row naming an issuer by name, which the host resolves to a key.
  It needs a keyless `Vouches` row shape in the schema and a resolver at every
  trust-list builder, and it decides nothing the `FederatedAuthority` rows do
  not already decide.
- The deployment's Functions app as the issuer, over HTTPS. Its prototype
  issuance (`DefaultBindingService`) mints from caller-writable key blobs
  without proof of possession. It needs its own deploy and key custody, and it
  cannot be rehearsed with a local silo.
- A bearer token checked at each world. It was refused for the reasons above.

**Building it.** The sign-in provider is a `WorldSignInProvider` an extension
contributes: `azure.api-users` (`EntraSignIn`, in the Azure provider project)
in the deployment, and the engine's own `puck.accounts` (`WorldAccountSignIn`:
a host lists accounts and their public keys, and a player signs the exchange
with one) for player hosts and rehearsals. `puck benchmark --remote issued`
plays the route against a local authority that runs an issuer, with a client
that signs in through it and holds no key the document pins.

### A closed rewind group admits players as guests

**Decided.** A hosted silo that can restore its worlds to a recovery point
(`WorldSiloReleaseManagement.ClosedGroupRewind`) refuses every transfer from
outside its inventory, because a restore would forget what an outside source
remembers. A player's party comes from outside too: its source is the client's
own session. The group admits it as a guest, on five terms.

- **Who.** A network caller whose verified identity carries a session a chain
  under the host's own issuer root vouched for (`VerifiedPeerIdentity.Session`).
  A name never decides it. A world of the group is a caller inside the silo's
  process (`WorldTransferCaller.Colocated`), so a sign-in subject that spells
  a world's name is still outside. A federation connection that is not such a
  session is given no credential at all
  (`WorldTransferBoundary.CredentialRefusal`), so the doors that read a
  connection's namespace (leave, submission, observation) only ever read a
  guest's.
- **What.** Seats a person holds (a live source, or an idle one a person set,
  never a producer's), each landing at the world's own spawn with no arrival
  turn, naming an incarnation its own session minted, with no companion, no
  title, no carried motion and nothing to drive. The door shapes what it
  admits before anything compares, leases or records it
  (`WorldTransferBoundary.GuestReservationRefusal`,
  `WorldTransferBoundary.GuestCommitRefusal`): the border is the world's own,
  the body index is the world's to choose, and the identity lands as
  `WorldTransferBoundary.GuestIdentity` leaves it. Its id is the subject the
  issuer vouched for. Its name and colour are the player's own, shown and never
  read as proof. Its speeds, facts and records are not carried, because a
  world's rules read them and the group holds no copy to check them against: a
  guest moves at the world's kit rates and starts from the world's defaults. A
  guest takes nothing out either: a closed group sends no body outside itself.
- **How much.** A guest session holds at most
  `WorldTransferLimits.GuestTransferKeysPerSession` ledger rows in a world, and
  all guests together at most `WorldTransferLimits.GuestTransferKeys`. Guests
  are counted apart: the bounds on the group's own worlds count no guest's row,
  transaction or credential, so no number of players present refuses a portal
  inside the group. A guest's question about a key that holds no row is
  answered `Missing` and writes nothing.
- **How long.** A world keeps a session's transfer keys and traveler
  credentials only while the session holds a live reservation or a landed
  traveler there (`WorldTransferEscrow.ReclaimGuest`). For a session it holds
  nothing of it answers `WorldTransferStatus.Ended` and writes nothing. A
  traveler that walked on to another world of the group stays live at the
  world it left, as a credential and a route, until its body is retired where
  it stands; that world then tells the host, and every world that forwarded to
  it drops its route and credential
  (`IWorldTransferForwarder.RetireTraveler`). The player's absence travels the
  same way, so the body parks and its reconnect grace runs wherever it stands
  (`IWorldTransferForwarder.SetTravelerPresence`). Both words follow the
  forwarding route in every host, closed group or not, and across a socket
  (`WorldFederationRequest.Presence`, `WorldFederationRequest.Retire`). A route
  stands only while its next hop holds a credential for its traveler: a next
  hop that answers it holds none (`WorldFederationRefusal.TravelerUnknown`), or
  a colocated one found holding none after a recovery, ends the route.
- **At a restore.** A recovery point is a baseline
  (`WorldTransferEscrowCheckpoint.RewindBaseline`): restoring it ends every
  traveler minted outside the group and drops every row of an outside source,
  inside the restore function, before any tick or admission. A release restore
  refuses a point whose baseline is absent or names other authorities than its
  own inventory (`WorldReleaseRewindBoundary.RequireBaseline`).

**The invariant and its enforcement.** After any capture and restore the group
owes nothing to anyone outside it, and no player body exists twice. One door
enforces the live half: `WorldTransferEscrow.Admit` decides the caller of
reserve, commit, abort, acknowledge and status, and each runs behind the value
it returns (`WorldTransferAdmission`), so a new caller cannot reach the ledger
around it. Custody questions from the network are refused in `WorldPeerHost`
before the server is asked. The restore half is enforced by the checkpoint's
own bytes: `WorldPersistence.EndRewoundGuests` runs for every reader of a
baseline. Which sources are guests is the door's decision, recorded in the
ledger when a session's first reservation is admitted
(`WorldTransferEscrowCheckpoint.Guests`) and carried by each crossing record
and taped arrival, so a replay that has no boundary reclaims a session where
the live world did. The guarantee stops at the process (code inside the silo is
trusted), at the issuer (a player is who its sign-in says) and at the body:
what the world's rules gave a guest ends when its body does.

**Why.** The alternatives each fail a property the group needs. Turning the
closed group off gives up restore on the one live deployment. A join that is
not a transfer is a second mechanism beside the party join. Admitting by the
shape of a name lets any namespace imitate one. Ending guests on the restored
world's first tick lets a restored body take part in that tick, leaves it in a
replay from the same bytes, and never ends it in a world that does not step.

**The client's half.** `Ended` is terminal for everything a session had at a
destination. The client returns a cohort it still holds, a confirmed commit
included, and seats again a player whose traveler's observation is refused
with `WorldFederationRefusal.SessionEnded`
(`WorldInstanceHost.ReturnSeatHome`). Its ordinary join then enters as a first
entry.

**Evidence.**
`WorldReleaseCutoverLawTests.AClosedGroupAdmitsAPlayerAsAGuestAndARestoreEndsIt`
boots a two-row silo with `ClosedGroupRewind` and an issuer and a client that
joins over QUIC on loopback, and walks the design end to end: the seat lands
in the client's session; every shape a guest may not take (a companion, a
non-seat member, a producer's source, another session's incarnation, an
unvouched session, a caller named after a world of the group) is refused by
name or as outside, adding no ledger row; a capture with the player present is
a baseline; the restored rows hold no guest; and the client's seat comes home
once and joins again. Beside it, `GuestLedgerReplayLawTests` finds a
boundary-less replay's ledger equal to the live world's on every tick,
`ForwardedRouteRecoveryLawTests` drops a route to a traveler a neighbour retired
after a restore, and `FederationTravelerWordLawTests` carries absence and
retirement across a socket. What the design leaves unbuilt or unshown is in
[a hosted world on a client](../plans/remote-content.md).

## A remote seat plays as it plays locally

A seat joined to an authority in another process plays as it plays locally,
and each defect the headless pair showed is fixed at its cause.

**Input arrives without a backlog, waits for the tick it was stamped for and
is never dropped silently** (`WorldTick.ApplyFederatedIntents`, the one place a
remote batch enters the tick). The client writes each batch as it is made and
waits for no acknowledgement, since the answer returns in deliveries
(`WorldInputAnswer`); batches are never merged or replaced, because one can
carry a pointer's movement or a return to neutral with no event to mark it.

The authority never rolls back, so a remote seat's input waits for its tick.
The seat stamps each batch, and every event in it, for the authority tick its
own prediction shows it at: the seat clock plus its lead, with each event's
offset inside that tick (`WorldSeatSentInput.Stamp`, the one writer of a
stamp). Stamps never go back while the seat sends to one delivery span of one
authority at one rate, across owner incarnations, so a lead that shrinks holds
the stamp while the clock catches up, and events stamped for a held tick keep
their order inside it. The sent history guards its own span
(`WorldSeatSentInput.Follow`, called by every send and every prediction), so a
restore or a cut forgets the old span's stamps and lead before either reads
them, and a batch stamped on a span the mirror left while it was sent is not
recorded in the new one. A change of rate starts the history afresh: its lead
counts seat clock ticks of the old rate, and its last stamp may lie past the
new rate's narrower window. A stopped authority is stamped with no lead. A
seat matches an answer to its batch by the tick the batch was sent against,
since an answer always names a later tick than the authority had delivered
then, whether the batch was taken on its stamp or before it. The authority queues each packet with the tick it arrived for
(`WorldTick.PublishFederatedIntent`), holds one stamped ahead, with every
packet behind it, until its stamped tick, and admits it there with its offsets
intact (`world.tick.federated-held`). One that arrives after its tick is taken
on the tick it arrives for, and the door decides its time: a claimed capture
inside the world's lateness allowance
(`WorldInputHistory.MaximumLatenessSeconds`, zero unless authored) in an
interval it still holds is kept, and any other is moved to the admitting tick,
at or after the stream's last event (`world.tick.federated-retimed`). No
packet waits for its stamp more than a second from the tick it arrived for
(`WorldInputInterval.MaximumLeadTicks`, past which a seat's lead also raises no
stamp): one stamped further ahead is admitted when that hold runs out, its
claims moved (`world.tick.federated-ahead`), so no sender grows the queue or
claims a time further ahead, and nothing a stamp says restarts an owner's
input. A capture loss carries no time: it supersedes every packet still
queued and cancels on the tick it arrives for.

A stamp counts the ticks of the authority whose deliveries the seat read as it
stamped, and every batch names that tick numbering
(`IntentSubmission.TickSpace`): the authority's identity and delivery timeline
(`WorldServer.InputTickSpace`), which each input publication carries and the
seat takes from the one its input reconciled with. An authority that forwards
a departed traveller's input relays the stream of the authority the traveller
stands at, so the onward door carries the batch unchanged. A batch naming
another tick numbering than the authority's own, one a traveller's seat stamped
before it saw the crossing or one stamped before a restore, belongs to another
owner's input stream: the two owners can share a revision and an epoch, and its
sequences would refuse every fresh batch behind it. It is dropped where it
arrives (`WorldTick.PublishFederatedIntent`, counted as
`world.tick.federated-stale`), neither held nor admitted, so the queue, the
tape and a replay never read a tick space. The tape records each tick's queue,
held packets with their stamps and arrival ticks, so a replay decides the same.

Each answer names the tick it took a batch in and how long that batch waited
there (`WorldInputAnswer.Wait`): the tick the batch arrived for, less the seat
clock tick it was sent at, is its transit, the clocks' offset and the link's
delay in one measured figure that no stamp moves. The seat's lead is the
greatest transit among its last answered batches
(`WorldSeatSentInput.TransitWindow`), so it rises at once to cover a late
batch and settles as late ones leave the window; with no answer timed yet a
batch is stamped for the tick after the latest delivered one and is taken late.
The seat's own body answers a press at once whatever the stamp, since it is
predicted, so stamping ahead costs no felt delay.

A batch naming an epoch the authority has left is dropped; a current-epoch
batch refused for any reason but permission resets that input owner into a new
epoch the client continues from. **Invariant:** the authority's state is a
function of the admitted inputs at their admitted ticks, and every event a
remote seat sends in the current epoch is applied once, in order, or its
stream restarts and says so. The door is the only caller of the admission for
a remote batch, it admits a timed batch on its stamp, or when its hold runs
out, and never earlier, and its refusal branch has no path past the reset. A seat submits once per
delivery; the authority repeats the held image on each tick, so a world
stepping several times per delivery loses no input.

**Admission says what kind of arrival it admits.** An admission row
(`WorldAdmissionEntry`) names the kinds it admits, windows, visitors or both,
and a row that names none admits both; the validator's rule that rows differ
gains the kind. The standard package's visitor row grants an exclusive `Drive`
and an `Observe` over the body the admission assigns, and no engine default
admits anyone. The remote authority's name stays pinned by the client's own
document: a name read from the handshake would let any authority under a
shared root answer for the world the player meant to join.

**A client simulates only what it presents.** A host that does not listen
pauses its boot world while no seat stands in it, nothing it presents shows
it, and no transfer, custody or unsettled crossing refers to it
(`WorldInstanceHost.ReapIfEmpty`'s conditions); a paused world still drains its
administrative work and resumes when a seat returns.

**A remote seat presents its own prediction.** Each frame draws a joined seat's
body routed to another process at its prediction (`WorldSeatPrediction`),
interpolated between its last two ticks, in one place
(`WorldClient.PresentPredictedSeats`), so the chase camera, rig and anchors
follow it with no second path. A replaced path is a correction the player sees
only where it holds another pose for the tick last presented; it reaches the
frame as a numbered `WorldPredictionCorrection`, eased out over the seat's lead
by the delivered bodies' render-error easer, and snaps past the world's
`motion.maxSmoothError`. The prediction takes each batch on its stamp and
reaches the tick an input sent now is stamped for, so it infers no schedule;
the seat's map of its clock onto the authority's (`WorldAuthorityClock`) is a
reading of their drift for `world.prediction`, and no stamp is taken from it.
`world.prediction` and each benchmark chapter count the presented corrections.
A presentation-tier stream seals each delivery with a digest of what its
recipient must hold (`WorldProjectionProvenance.Check`, `WorldProjectionDigest`,
checked by `WorldProjectionHold.Audit`), and a snapshot record carries its whole
tick image's digest periodically (`WorldSnapshot.Check`), counted in
`WorldDeliveryWork`. A seat riding another body, or standing on a car a rule
moves, is not predicted exactly: the rules that move the car run only on the
authority, over state the client is not disclosed.

**A route's seat is judged by its authority's state.** A loaded host and a
wide-area link look the same to a client: deliveries arrive late, in bursts
and with gaps, so a seat driver that reads wall time or an unanswered input
as the authority's state fails. The benchmark's seat driver reads the body
only through `WorldSeatSenses`, which reads the delivered mirror and the
authority's input answers, steers from the predicted body while the
authority's last answer missed it by less than `WorldSeatSenses.ConfirmedMetres`,
and judges walls, the corridor and its chapter clock (`WorldSeatDriver.ChargedTicks`,
counted in delivered authority ticks) from the delivery. The client writes its
cumulative acknowledgement from its own task so a stalled write never stops
reads; a remote `body.pose spawn:<id>` is resolved by the authority that
declares the spawn (`WorldCommand.PoseSpawn`); a stick asks for an absolute
speed whose approach converges at any lag. The pair's seeded delivery schedule
(`PeerDeliverySchedule`, `--peer-jitter-ms`, `--peer-jitter-seed`, and
`puck benchmark --remote --jitter-ms`) reproduces a failure under jitter.

## A client's federation identity is per run, and its travellers lapse on the authority's tick

A listening world keeps its exact `host.authorityNamespace`. A non-listening
client mints one 128-bit session id at process boot, signs `challenge ||
session` under its key, and authenticates as `<domain>/<subject>/<session>`
(`WorldAttestedAuthenticator`), the domain being the direct key's or the
issuer root's fingerprint, so sequential rejoins and concurrent clients
sharing a document namespace or key never collide on a transfer key, a source
floor or an entity address, and a disposable install needs no durable crossing
log. Transport reconnects within a run keep the identity. When every traveller
stream of a transferred human closes, `WorldPeerHost` parks the peer; a stream
re-attached before `bodies.reconnectGraceSeconds` unparks it and re-mints its
`Visitor` grants, and expiry on the simulation tick (`ReclaimExpiredParks`)
retires the body and its escrow admission. **Invariants:** a connection
authenticates as a session only if the domain's key signed the exact bytes
issued on that connection, and every later leaf on it carries that exact
`sourceAuthority` (checked at every frame door); whether a disconnected
traveller is embodied at tick `T` is a pure function of the tick-thread
lifecycle events and the compiled grace (`ApplyPeerDisconnected` stamps the
deadline, `ReclaimExpiredParks` sweeps by tick), never wall-clock time on a
socket thread. Another client cannot squat a namespace or fence visitors out,
a key holder cannot claim another key's domain or forge a session, and a
crashed client holds its `networkPlayers` slot at most for the authored grace.
Rejected: a durable per-client identity backed by a client crossing log, which
still collides across two windows holding one credential, loses its counter on
a fresh install, and treats a client's boot launchpad as a federated world.

## The owner's deferred calls

Three questions stay the owner's, deferred until the systems they depend on
mature. Nothing in the order of work waits on them: the engine builds each
option as a mechanism, and an answer picks the standard package's values or
funds a bounded prototype. [For the owner](../plans/owner.md#deferred)
lists them; each returns under the condition given below.

1. **The casino product**: table-local score, earned chips, purchased chips,
   tradeable stakes or real money, for which territories and ages, a business
   and legal call. It returns when the economy's design exists. Table-local
   score takes the settlement door out of the tables' path; every other row
   needs it, and the last two need counsel before any schema. The door and the
   tables serve every row, so no step waits.
2. **The scope of hidden dealing**: whether Puck builds dealing that hides
   cards even from the dealer (verifiable encrypted dealing). Which dealer a
   table uses stays its author's choice. It returns when per-seat table
   sessions and the settlement door have landed. An independent dealer is built
   either way; the other answer funds the encrypted-dealing prototype and
   accepts its cost in proof work and abort handling.
3. **How the standard's layer move feels**: a transition area out of combat,
   or a countdown in place with a rising cooldown, a feel call. It returns when
   the layer mechanism exists. Both are authored data on one neutral layer
   mechanism, which the engine builds neutral.

What would reopen a decision here (a settlement latency the owner will not
accept, a working encrypted-dealing prototype, a desktop that fails to recover
crossings through a kill, a reproduction of parallel seating) is listed in
[the synthesis](mmo-foundations/synthesis.md#8-what-would-change-the-answer).

## Building it

The memo's [order of work](mmo-foundations/synthesis.md#6-the-order-of-work)
is filed where each step's cause lives, and each names its check in
[the memo's debug-world checks](mmo-foundations/synthesis.md#5-how-the-debug-world-proves-each-favoured-option):

- the write door, the durable award commit, identity recomposition and the
  desktop crossing log: [the hub plan's build order](../plans/hub-and-saves.md#build-order);
- the lease-missed recall: [the custody protocol's build plan](../plans/companion-redesign.md#9-build-plan);
- the arrival door for direct links, and signed custody for chains
  ([the decision](#every-arrival-is-decided-by-custody-records-at-one-door)),
  the seam clamp's residual rules, the neighbour replay packet, remote seating
  into a spawned place and the layer mechanism:
  [transfers, federation and server](../plans/open-items.md#transfers-federation-and-server);
- the settlement door, the identity abstractions and roles, revocation and the
  duel witness: [settlement, trust roles and revocation](../plans/open-items.md#settlement-trust-roles-and-revocation);
- per-seat table sessions and the tables with stakes:
  [card tables](../plans/open-items.md#card-tables-in-the-board-game-room);
- body disclosure in the recipient view: [disclosure](../plans/disclosure.md#open-items);
- signed remote write-back: [state and language](../plans/state-and-language.md#s7--records-and-pools)'s
  remote home adoption.

## What the state-of-the-art audit found ahead

An audit of Puck's algorithms against published and shipped practice judged
the federation and network side ahead in structure and a generation behind in scale:

- *One deterministic world per authority, with durably fenced crossings.* The
  audit placed this ahead of the shipped designs it compared: each world has one
  reproducible history, and a crossing is a durable record rather than a
  handoff message.
- *Deterministic work budgets.* A world's rule work per tick is priced and
  bounded in calibrated time (`WorldRuleTimePricing`) before it runs.
- *A new option that follows from both: tick dilation per world.* A world over its
  allowance steps slower in wall time while its history stays the same, as EVE
  slows a congested system, with no runtime split of the place. It is recorded in
  [the synthesis](mmo-foundations/synthesis.md#4-puck-native-combinations)
  and is open work, not a decision
  ([the transfers packet](../plans/open-items.md#transfers-federation-and-server)
  holds it with its check).
- *Behind in scale, and filed as open work:* interest priority
  under a byte budget, the wire's encoding, and incremental checkpoints
  ([replication and the wire](../plans/replication.md) holds their design and
  order; [the transfers packet](../plans/open-items.md#transfers-federation-and-server)
  the defects beside it).

---

[Decisions](README.md) · [Worlds and federation](../architecture/worlds.md) · [Companions](companions.md) · [Synthesis](mmo-foundations/synthesis.md)
