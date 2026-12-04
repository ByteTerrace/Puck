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

**The invariant** has two halves, and it binds every arrival, not only one
that calls itself a return:

1. *Presence.* At one authority an incarnation is in exactly one standing:
   **embodied** (a body carries it, live or parked), **leased** (an accepted
   arrival holds it), **leaving** (detached for a crossing that has not
   settled, or that settled as not arrived and whose body is not yet back),
   **away** (this authority's settled crossing landed it elsewhere) or
   **unknown**. An arrival is leased only from away or unknown.
2. *Custody.* An authority that holds a record of where an incarnation went
   lands it only from its custodian of record, at an epoch no lower than the
   record's. The custodian of record is the one the authority's own record
   names or, at a world that did not mint the incarnation, the one its minting
   authority names when asked. A record is written by its authority's own
   durable settlement and moves only on the word of the custodian it names.
   An authority never takes a sender's word about an incarnation it minted
   itself: with no record, it did not send it.

"Only the current custodian can land a return, once the crossing has settled"
is the same rule made checkable: the current custodian is the one the deciding
world's own record names, because nothing a sender asserts is evidence, and
settled means the settlement record is durable.
`WorldTransferReservationRequest.ReturnsToOrigin` stays the sender's statement
and can only add a refusal: a world with no record refuses an arrival that
claims to be a return.

**The door** is one new method on the transfer escrow (`WorldTransferEscrow`),
`ArrivalRefusal`: a pure function of the authenticated caller
(`WorldTransferCaller.Authority`), the member's mobility identity, the
incarnation's standing and the answers in hand, giving the named refusal or
none. The standing is read from the custody reducer
(`WorldCompanionCustody`, renamed `WorldCustody` because it no longer serves
companions alone) and from the population. Every arrival passes it:

- a reservation, for each member (`ReserveAdmitted`): a plain traveller, a
  companion, a seam crossing and an `$origin` return are one reservation;
- the commit, again, under the authority gate (`CommitLease`), since a
  standing can change between the two;
- recovery, where the crossing log's redo restores a lease (`RestoreLease`);
- a replay's re-drive (`TryReland`), which lands the recorded verdict, asks no
  one, and still passes the presence half.

The pass that decides what to ask another authority (`ReservationHopQuestion`,
`CommitHopQuestion`) calls the same function, so a question and a verdict
cannot disagree. The standing itself changes in three places, each already
shared by live play, recovery and replay: the detach and its rollback
(`WorldServer.DetachForTransfer`, `RestoreDetachedForTransfer`), the fold of a
durable crossing record (`WorldServer.ApplyCustodyRecord`), and the escrow's
one landing.

**Who the record names.** The authority that minted an incarnation (the
`Authority` of `WorldMobilityIdentity.Incarnation`) keeps its custody record.
For a titled incarnation that record is the title the custody protocol already
keeps, and its title authority grants each hop before it happens. For every
other incarnation the minting authority keeps a row of the same shape, without
the grant:

- Its own settlement writes the row: away with custodian X, at the epoch the
  traveller landed with. It lands the traveller again only from X.
- When X hands the traveller on to Y, X reports the settled hand-off to the
  minting authority. Because X is the custodian the row names, the minting
  authority records the hop and settles it from Y's own answer
  (`IWorldCustodyPeer.QueryCustody`, which already answers only the minting
  authority), and the row names Y. A report from anyone else changes nothing.
  The report follows the hand-off and never holds it up.
- Any other world keeps a row from its own settled departure. It lands the
  traveller from the custodian that row names; from any other sender it asks
  the minting authority, and lands the traveller only if the answer names the
  sender.
- A world that did not mint the incarnation and has no row applies its
  admission row's `carries` (below).

A grant before the hop buys exclusivity, which only a title needs. A report
after it buys the way back, which every traveller needs. Both use the custody
protocol's existing messages (`RequestHopAsync`, `SettleHop`, `QueryCustody`,
`ConfirmHopsAsync`) and its durable outbox (`OwedHopNotices`); no message kind
is added. So `A -> B -> C -> A` lands: B reports when its hand-off to C
settles, A's row names C, and C's return matches it. A seam is a hand-off like
any other, so a traveller that walked on across seams comes back the same way.

The alternatives, weighed on the same five counts:

- **Binding to the next custodian alone** is sound, free and replayable, and
  stays the first test a row applies. Alone it refuses `A -> B -> C -> A`.
- **Signed hand-off chains.** The returning world can check only links signed
  by authorities its own admission rows pin, so a link from a world it never
  met proves nothing; a chain grows with every hand-off, seams included, where
  the way back does not; a link has no expiry (federation claims are short and
  wall-clock windowed, so a durable link is a new class of credential), which
  leaves every former custodian able to extend a valid prefix for ever; and a
  signature checked inside a step breaks the rule that a simulation records an
  admission verdict instead of verifying.
- **Asking down the chain at return time** (the custodian the record names,
  then whoever it names) costs nothing per hop but needs every intermediate
  world alive when the traveller returns, and in a hosted world wakes each
  zone on the path. Forwarding routes show the price: an instance cannot be
  reaped while a route passes through it (`HasForwardingFrom`).
- **A grant for every hop of every traveller** blocks each seam on the minting
  authority. It is decided for characters, at the hub plan's H14, where
  exclusivity is the point, and is unnecessary anywhere else.

**What the returning world holds and verifies.** Its own durable records; the
namespace of whoever is speaking; and answers to questions it asked itself,
recorded before use. Nothing is signed for custody. The one cryptographic fact
is the one the federation handshake already proves against this world's
admission rows (a `signsDirectly` pin or a vouching root, with a short-lived
claim checked when the connection opens): the caller's namespace, carried into
the step as `WorldTransferCaller`.

**Replay** decides from recorded state alone. The standing is a fold of
records the tape carries (`WorldServer.CustodyTap`) and of detaches and
restores the tape carries as its departure entries. The minting authority's
answer is an input to the reservation, as a hop grant's confirmation is
today, and is fixed in the durable arrival record, which a re-drive lands
without asking. An accepted report is a durable hop record, folded on replay
and never decided again. No decision reads a clock.

**Memory.** One row for each incarnation that is leaving or away, held in the
escrow checkpoint as a table, not as a history of records, and covered by the
reducer's state hash. The table is bounded by
`WorldTransferEscrowCheckpoint.MaxRows`; at the bound the oldest away row goes,
one for an incarnation minted elsewhere first, and the loss is counted. A
forgotten traveller is unknown here, never wrongly landed. A report costs one
message, one question and one acknowledgement, only when neither end of the
hand-off is the minting authority and the reporting world can reach it (a row
of the same host, or an endpoint its admission rows vouch for,
`WorldAdmissionEntry.ReachedAt`). An authority with rows away stays reachable
or carries them in its durable image, as one with titles abroad does
(`TitlesAbroad`).

**What a hostile peer can still do** once it has seen a traveller's
incarnation and epoch:

- At the minting authority, or at any world whose row names another custodian:
  nothing. Its arrival is refused, its report is ignored, and a refusal writes
  no row and no epoch, so it cannot fence the real traveller out. The
  high-water epoch an arrival is compared against is the row's, never the
  largest epoch any sender claimed (`TryKnownMobilityEpoch` is deleted).
- At a world that did not mint the traveller and has no row, under
  `carries: any`, it can land a body under that name while it is admitted
  there. The real traveller is refused entry to that one world while the
  impostor stands; afterwards the world's row names the impostor's sender, so
  the real arrival asks the minting authority and replaces the row.
  The default, `carries: minted`, and `confirmed` close this.
- A former custodian can do the same at a world that did not mint the
  traveller and whose own row still names it; `carries: confirmed` closes it.
  At the minting authority it loses its word when its report is recorded.
- The custodian the record names can keep, copy or return the body at will.
  That is custody; outside a settlement domain parallel presence is accepted
  and earns nothing settled, and where it matters the incarnation carries a
  title.

**Settlement.** When a departure is recorded, and when it is cleared:

| Event, and its door | Standing afterwards |
|---|---|
| A body is detached (`DetachForTransfer`) | leaving, under that transfer |
| The durable departure record folds, live or in the log's redo | leaving, unchanged |
| The durable settlement names the member landed | away: the destination, at one past the epoch it left with |
| The settlement names the member retired | none |
| The settlement names the member neither landed nor retired (an aborted crossing, a destination that answers it holds nothing, a member the destination left out) | leaving, until the rollback puts the body back |
| The rollback restores the body (`RestoreDetachedForTransfer`) | embodied |
| The rollback finds its slot occupied | leaving: the retained obligation holds the incarnation, and every arrival of it is refused until the body is back |
| The traveller lands here again | embodied |
| The traveller is retired (`RetireIncarnation`, or its custodian's notice) | none |

A refused reservation detaches nothing and writes no row. A restore reads the
table from the image and redoes the crossing log from
`WorldTransferEscrowCheckpoint.CrossingSequence`, through the same fold. An
inexact image follows [the rule above](#an-unreachable-title-authority-a-crash-and-an-inexact-image):
it asks the minting authority before it relies on a row. A row whose custodian
is unreachable waits, as a title does; the standard's
[recall margin](#recall-after-a-missed-lease) ends the wait and drops the row,
after which the copy abroad cannot come back as that incarnation, as a
recalled title's twin cannot.

A refusal for a standing that may yet change (leaving, or away with a
custodian whose report has not arrived) is transient
(`WorldTransferReservationReply.Transient`): the destination could not decide
yet, so the source keeps its attempt and asks again until the attempt's own
deadline, and an origin door does not take its fallback on the first answer.

**Live embodiment.** Every member of every arrival satisfies all four, at the
reservation and again at the commit, inside `ArrivalRefusal`:

- no body here carries the incarnation, live or parked. The population keeps
  an index from incarnation to body index, replacing the scan in
  `EmbodiesIncarnation`;
- no other lease holds it;
- it is not leaving here;
- no other member of the same reservation names it.

A re-drive checks them too. They read recorded state, so a failure there is a
replay refusal.

**The authored surface.** One new choice is an author's: what a peer's word is
worth for a traveller neither it nor this world minted. It is `carries` on the
admission row (`WorldAdmissionEntry`):

- `minted`, the default: with no row of this world's, only an incarnation the
  peer's own namespace minted lands, the rule a closed rewind group already
  applies to its guests (`WorldTransferBoundary.GuestReservationRefusal`).
- `any`: the traveller lands unless this world's own row names another
  custodian.
- `confirmed`: the traveller lands only when its minting authority confirms
  the peer holds it, whatever this world's own row says.

Why `minted` is the default. A peer's word about a traveller it did not mint is
the one claim no record here can check, so the engine's default takes only the
word a peer can be held to: about its own incarnations. Every direct link lands
under it, the moon and the world-link lab among them, and it closes the first
residual above. What it refuses is the traveller that reaches a world through a
peer that did not mint it and that the world holds no row for, the third hop
of A to B to C; an author who wants such chains opts into `any`, which also
reopens the first residual, or into `confirmed`, which closes both residuals
and makes each such arrival wait on the minting authority. The cross-family
review weighs this default with the rest of the design.

The recall margin and a door's `fallback` and `onRefused` are authored
already.

**Building it.** [The plan](../plans/open-items.md#transfers-federation-and-server)
holds the order, the files and the laws. In short: the custody model first;
then the ledger and the door together, which delete the departure table
(`WorldTransferEscrow.Departures.cs`), the three refusal paths the door
replaces (`TravelerRefusal`'s custody clauses, `CompanionRefusal`'s,
`ReturnRefusal`), `TryKnownMobilityEpoch` and the scan in
`EmbodiesIncarnation`; then the report and the confirmation; then `carries`.
The laws are the four failing schedules, the three-world return, replay from
the tapes alone and restore from a checkpoint.

**Why.** A record a world wrote itself is the only evidence it has about a
traveller, and the custody protocol already keeps such records, with a durable
outbox, a model and a replay tap. A second mechanism beside it (the departure
table, a signed chain) is weaker and duplicates it. Extending the reducer to
every traveller also leaves the hub plan's H14 less to build: a character
becomes a titled incarnation whose hops take the grant.

**Evidence.** The four failing schedules, which
[the build's laws](../plans/open-items.md#transfers-federation-and-server)
keep with the files and types the build changes;
[the custody protocol](../plans/companion-redesign.md#1-vocabulary), whose
reducer, messages and outbox this extends; [the way back](play.md#portals-and-their-panels),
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
Equal continuations and equal input give equal bodies, so a correction is a real
divergence. The prediction stops at what lies outside the body after the
continuation's tick (other bodies, a moving solid's later motion, a rule's
register write), which the next delivery corrects; a body riding another is not
predicted. The authority stays authoritative: nothing a prediction does reaches
it. The client project cannot name the step, so the only prediction runs
behind `IWorldSeatPrediction` in the composition root, from the client's own
copy of the document (the presentation tier withholds the step's content), and
stops before any step through a portal door. Each seat's predicted body is kept
as a path digested part by part each tick (`WorldPopulation.PredictedBodyParts`)
and replayed from a continuation only when a part or a taken batch differs;
`world.prediction check on` replays every continued prediction and counts the
tips that differ. A seat's prediction is bound to the delivery span of its
authority's mirror and the incarnation of its body: a restore, a cut or a new
body replaces the span while the endpoint, the index and the seat clock can
stand, and every tick of the replaced span is another timeline's, so the one
door every prediction passes (`WorldSeatPrediction.TryPredict`) forgets the
cached answer, the path, the trail of tips, the correction, the leads, the sent
batches and the seat clock's anchors at that move (`WorldSeatSentInput.Restart`),
even when the seat is bound to no route between the two spans, and refuses an
answer whose span moved while it was computed. `WorldSeatPredictionSpanLawTests`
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
with the sources read for them; [disclosure, decision 5](../plans/disclosure.md#5-a-delta-is-a-difference-of-views-owned-by-the-stream).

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
goes.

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
[a hosted world on a client](../plans/open-items.md#a-hosted-world-on-a-client).

## A remote seat plays as it plays locally

A seat joined to an authority in another process plays as it plays locally,
and each defect the headless pair showed is fixed at its cause.

**Input arrives without a backlog, is re-timed at the door and is never
dropped silently** (`WorldTick.ApplyFederatedIntents`, the one place a remote
batch enters the tick). The client writes each batch as it is made and waits
for no acknowledgement, since the answer returns in deliveries
(`WorldInputAnswer`); batches are never merged or replaced, because one can
carry a pointer's movement or a return to neutral with no event to mark it.
The authority decides when a remote input happened: a claimed capture time
inside the world's lateness allowance
(`WorldInputHistory.MaximumLatenessSeconds`) in an interval it still holds is
kept, and any other is moved to the tick that applies it, at or after the
stream's last event, so events stay in order. A world that wants remote timing
honoured more exactly authors a larger allowance and accepts that a player may
act on what it let them see. A batch naming an epoch the authority has left is
dropped; a current-epoch batch refused for any reason but permission resets
that input owner into a new epoch the client continues from. **Invariant:**
every event a remote seat sends in the current epoch is applied once, in order,
or its stream restarts and says so; the door is the only caller of the
admission for a remote batch, and its refusal branch has no path past the
reset. A seat submits once per delivery; the authority repeats the held image
on each tick, so a world stepping several times per delivery loses no input.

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
`motion.maxSmoothError`. The lead is measured, not mapped: the least of the
recent answers' authority tick less the seat-clock tick the batch was sent at.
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
funds a bounded prototype. [Owner decisions](../plans/open-items.md#owner-decisions)
lists them with the condition that brings each back.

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
- the arrival door and the custody row every traveller gets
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
