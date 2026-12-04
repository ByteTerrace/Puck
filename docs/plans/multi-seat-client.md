# A multi-seat client

Four local seats on one `--connect` client joined to remote authorities under per-seat identities, sharing one world replica per distinct world. Built: step 1 (`TransferScope.Party` boot join and per-seat input routing on `WorldSeatAuthorityRouter`), per-run session-qualified client authority identities (`<domain>/<subject>/<session>`), deterministic stream-liveness reconnect-grace retirement (`ReclaimExpiredParks`), jittered peer delivery schedule (`--peer-jitter-ms`/`--peer-jitter-seed`), authority-state remote seat judging (`WorldSeatSenses`, `PoseSpawn`), and first-pass own-body prediction (`WorldSeatPrediction`, `WorldOwnBodyStream`).

This memo's decisions owe a cross-family review, which runs beside the build because [decision 2](#decision-2-a-member-proves-its-own-identity) is a trust boundary.

## Decision 2: a member proves its own identity

**What must be decided.** Who the destination believes a member is, and on
what evidence.

**Options.**

1. *The client's authority vouches.* The destination keeps today's rule: the
   arrival verdict names the source authority and the member's identity is
   whatever that authority says. Any modified client can then arrive as any
   user. It is the right rule for a companion or a guest and the wrong one for
   a player's account.
2. *A claim signed by the seat's key, bound to the transfer alone.* The member
   carries a claim over the transfer's key (source authority, transfer id,
   member id) and the destination authority's identity. No extra round trip,
   since a transfer id is used once (`WorldDrainedTransferIds`). Its freshness
   rests on a second replay argument beside the door's own.
3. *A claim over a challenge the destination issues.* The reservation's reply
   carries a nonce for each leased member. The commit carries each member's
   signed claim over that nonce, bound to both authorities' transport keys and
   to the member's place in the transfer. The destination verifies each through
   `WorldAdmissionDoor.TryAdmit`, the door a directly connecting peer passes.

**Ruling: the challenge.** A reservation is already two steps, reserve then
commit, so the challenge costs no round trip, and the door's existing rule (a
claim must carry the exact endpoint-bound challenge this attempt was issued)
covers replay with no new argument.

**The design.**

- *The challenge.* `WorldTransferReservationReply` gains one nonce for each
  leased member (`WorldAdmissionDoor.NewChallenge`). The destination keeps them
  with the lease (`WorldTransferEscrow`'s lease record), so they are
  checkpointed with it and die with it.
- *The binding.* The claim's payload is
  `ChannelBinding.Bind` over the nonce, the two authorities' transport key
  hashes, and a label that names this use and carries the transfer key and the
  member id. A claim made for one member of one transfer verifies for nothing
  else.
- *The claim.* The commit carries, for each member, the claim and its chain
  (zero or two bindings, as the door's trust modes allow), or nothing.
- *The verdict.* A member with a claim that verifies is admitted under the
  verdict its own domain and subject earn from the `admission` rows. A member
  with no claim is a **guest**: admitted under the arrival verdict of the
  source authority, and only if that row says it admits guests
  (below). A member whose claim fails is refused by name; it is never demoted
  to a guest, so a failed proof cannot be used to probe for the guest row.
- *The key stays with the seat.* The client reaches a seat's key only through
  a seat credential source: given a challenge payload it returns a claim and
  chain, or declines. The engine's own source reads a key file for each seat,
  as `--federation-key-file` does for the authority; a platform identity
  provider is another implementation behind the same abstraction, selected as
  `WorldConnectionAuthentication` selects the connection's authenticator. No
  provider type crosses into the engine (AGENTS.md, provider independence).
- *An OAuth identity.* A member may instead carry a token for the
  destination's installed authentication provider, which validates it and
  yields an issuer and subject for `WorldAdmissionDoor.TryMatchOAuthEntry`. The
  token is bound to the challenge by the provider's own audience and nonce
  rules; a provider that cannot bind a token to a nonce is not accepted for
  members.

**The invariant.** A member is admitted under an identity only if a holder of
that identity's key answered this destination's challenge for this member of
this transfer. **What enforces it:** `WorldAdmissionVerdict` is produced only
by `WorldAdmissionDoor`, and the participant door
(`WorldGrants.TryAdmitVerifiedParticipant`) accepts nothing else, so no ingress
can assemble an identity; the member path gains exactly one call, to
`WorldAdmissionDoor.TryAdmit` with the lease's stored nonce. **Where it
stops:** the proof is of key possession at admission. It says nothing about
which person holds which controller afterwards, and a client holding four keys
drives four bodies.

**What holds today, before this decision is built.** Nothing enforces the
invariant yet: a member is admitted under the arrival verdict of the authority
that handed it over, so every seat of a client is that client's authority and
no more. Two things the build must keep from the path that exists. The
destination resolves a traveller's principal from its own transfer table
(`WorldServer.TryTransferredPrincipal`) and stamps it on every routed
submission and input (`WorldLocalForwardedAuthority.TryApplyIntent`,
`WorldLocalForwardedAuthority.TryApplySubmission`), so a client never names
the principal it acts as; a member's verdict must be bound to that table's
entry at the commit and nowhere else. And a connection's credential is
rechecked against the admission policy an install published
(`WorldServer.AdmissionPolicy`), on the connection's own thread; the member's
claim is verified the same way, against that list, and commits under the
authority gate only while the list is still the same instance.

**Attacks it closes.**

- *A client claims another user's account.* It holds no key that answers the
  challenge, and a failed claim is a refusal.
- *A recorded commit is replayed.* The nonce is the lease's and a lease is
  consumed by its commit.
- *A claim is moved to another seat of the same party* (to take the member
  with the better grants). The member id is inside the bound payload.
- *A claim made toward one host is forwarded to another.* Both transport key
  hashes are inside the bound payload.
- *A host farms proofs to use elsewhere.* A host can only obtain a claim over
  its own key hash, which no other host presents.

**Cost.** One signature per member per admission, verified off the tick thread
as a peer's is (`WorldPeerHost` verifies against a snapshot of the document and
commits on the tick thread only if the `admission` section is the same
reference). The reservation's commit handler does the same.

**The authored surface.** An `admission` row already says which arrivals it
admits by kind ([a hosted world on a client](remote-content.md#decision-5-a-remote-seat-plays)).
A federated-authority row gains an authored count of guests it admits per
arriving client (none unless authored). The standard package's visitor
template authors none, and a couch-play template authors three, so a signed-in
player can bring friends where the world's author allows it.

## Decision 3: one replica of a world for the seats in it

**What must be decided.** How many streams and mirrors a client holds for a
world that several of its seats are in, and what each seat may be shown.

**Options.**

1. *A stream per seat* (today). Four copies of one world on one client, four
   times the authority's egress for one screen, and four residencies for
   [streaming and memory](streaming-and-memory.md) to unite after the fact.
2. *One stream per client per world, carrying the union.* The authority
   composes one recipient view for the client's members in that world. The
   client holds one mirror, one residency and one mesh store for it, and its
   panes are views of that one world.

**Ruling: one stream per client per world.**

**The design.**

- *The recipient is the group.* An observation names the set of route
  credentials it serves (`WorldFederationRequest.ObserveTraveler` takes one
  today). The authority's recipient view for the group
  (`WorldRecipientView`) discloses a row if any member may see it.
- *Each disclosed row carries the members it is disclosed to,* as a mask over
  the group's members. The client presents a row in a seat's pane only when
  that seat's bit is set. A hand of cards dealt to seat 2 is in the client's
  mirror and is drawn in seat 2's pane alone.
- *Interest is the group's.* Under
  [replication](replication.md#decision-6-interest-and-priority-under-a-byte-budget),
  a body's priority for the group is the greatest of its priorities for the
  members, and the group spends one byte budget. A party standing together
  costs about one player's egress; a party spread across a zone costs what
  its union costs.
- *Answers stay per owner.* `WorldInputAnswer` already names its owner, so the
  client matches each seat's answered sequence on the one stream, which is
  what [replication](replication.md#decision-7-the-seats-own-body) needs to
  predict each seat's own body.
- *Membership follows the routes.* A seat joining or leaving the world adds or
  removes its credential from the group. The stream is cut and re-primed only
  for what the leaving member alone could see: rows whose mask becomes empty
  are withdrawn through
  [the withdrawal chokepoint](disclosure/withdrawal-chokepoint.md).

**The invariant.** A client is delivered a row only while at least one of its
admitted members in that world may see it, and presents it only in the panes
of members that may. **What enforces it:** the group view is built from the
members' own views by union, so it cannot contain a row no member's view
holds; the mask is written by the same pass. **Where it stops:** one process
holds the union, and one screen shows every pane. Two people on one couch can
read each other's panes, and a modified client can show any row it was
delivered in any pane. An author who needs a secret kept from a co-seat
authors that the secret's world admits no co-located members
(the guest count and a per-row cap on members per client), and the engine
refuses the second member rather than pretend to hide the row.

**Attacks it closes.** A seat cannot widen what the client receives beyond the
members' own disclosures by joining and leaving, since the mask is recomputed
and emptied rows are withdrawn. A client cannot hold a stream for a world none
of its seats is in: the group's last credential closes it.

## Decision 4: input is each seat's, on shared lanes

Nothing new is designed here; the rule is stated so the build keeps it.

- A seat submits to the authority its route names, under its own principal,
  once for each tick it has observed and at once when its input changes
  ([a hosted world on a client](remote-content.md#decision-5-a-remote-seat-plays),
  whose push shortfall is the delay this closes).
- The client forwards each seat's batches under that seat's route credential.
  The destination admits them through `WorldTick.ApplyFederatedIntents` under
  the member's own principal and Drive grant. A batch naming a body its
  credential does not hold is refused by name.
- Batches are never merged across seats: each owner has its own epoch and
  sequence (`WorldInputOwner`).

**The invariant.** A seat's input moves only a body that seat's admitted
principal may drive. **What enforces it:** the Drive check on the submitting
principal at the one door a remote batch enters. **Where it stops:** as
[decision 2](#decision-2-a-member-proves-its-own-identity) says, the client
process holds every seat's credential.

## Decision 5: a seat that leaves takes only itself

- Each seat's route is its own cell of `WorldSeatAuthorityRouter`, and an
  onward handoff retargets that cell alone
  (`WorldSeatAuthorityRouter.CompareExchangeEntity`).
- The client's replicas are the distinct worlds its seats' routes name. A
  replica is held while any seat is in it and released when the last leaves.
  Four seats in four worlds are four replicas and four streams; four together
  are one of each.
- *Identity at the next authority.* A handoff from host A to host B is between
  the two hosts, and the client is not on that lane. B admits the traveller as
  A's arrival, a guest of A, until the seat proves itself: B issues the
  member's challenge on the route update the client already receives, and the
  client answers on the routed lane it opens to B. Until then the traveller
  holds what B's row gives a guest of A. A claim is always made by the key's
  holder to the authority that will rely on it; a host never relays one.

**Attack it closes.** A host cannot vouch a traveller into an account at
another host: the second host believes only a claim over its own challenge.

## Decision 6: authors decide the range

The engine builds mechanisms; each of these is `.puck`, and the standard
package (`worlds/standard/`) chooses the defaults a world imports or
overrides.

| Policy | Mechanism it is authored over |
|---|---|
| A party is leashed | The tether constraint between the party's bodies, or a range rule that reads their poses |
| A door carries the whole party or one seat | The transfer's scope and `partyAllOrNothing` on the destination row |
| Close seats share one view | A camera program that frames the party, and the panes' layout rule |
| Unproven co-seats are admitted | The guest count on the federated-authority admission row |
| A secret is kept from co-seats | The cap on members per client on the row that admits to the secret's world |

## Decision 7: what names a client's authority, and when its travellers lapse

**What must be decided.** What federation `sourceAuthority` identity a
non-listening client (`--connect`) presents across restarts and across multiple
client processes that load the same world package or hold the same development
key, and how an authority reclaims a transferred human traveller when its client
exits without sending `SessionRequest.Leave`.

**Evidence from the tree.**

- A transfer is keyed by `WorldTransferKey(SourceAuthority, TransferId)`
  (`WorldTransferEscrow.Reserve`), guarded by a monotonic `SourceFloor` per
  `SourceAuthority`, and each arriving body is indexed by
  `WorldEntityAddress(Authority, Index, Generation)`.
- A client started without a persisted crossing log resets `NextTransferId` to
  `0` and seat `Generation` to `1` on every run. When `Program.cs` derived the
  signing oracle's subject solely from `host.authorityNamespace ?? "boot"` and
  `WorldAttestedAuthenticator.VerifyAsync` returned `claim.Header.Subject`
  alone, a second run of the same client was refused with
  `transfer 0 was already leased or answered here`, and two clients booting the
  same world package (even with distinct keys!) or sharing a pair key minted
  identical `sourceAuthority` strings and colliding incarnations.
- A signed-in player's client (`IssuedKeySigningOracle`) mints a per-process
  session and authenticates as `<issuer domain>/<subject>/<session>`, retaining
  that identity across socket reconnects within one run while isolating separate
  runs and windows.
- On `WorldPeerHost`, a transferred federated human (`RemoteHuman &&
  AuthorityTransferred`) was retired only on an explicit forwarded
  `SessionRequest.Leave`; a client that exited or crashed closed its
  `ObserveTraveler` and `IntentStream` lanes while leaving its traveller body
  active and holding a `networkPlayers` slot and exclusive `Drive` grant.

**Options.**

1. *A durable per-client authority identity across restarts, backed by a client
   crossing log.* The client persists `NextTransferId` and seat generations in
   its local state directory and signs as `<key-domain>`. Fails in three places
   at scale: two windows or machines holding the same player credential still
   collide live on `TransferId`, `SourceFloor` and `WorldEntityAddress`; a
   fresh install, browser host, wiped state directory or un-flushed crash loses
   its counter and is fenced out by the server's `m_answered` / `SourceFloor`
   until the server restarts; and it treats a client's transient `boot` launchpad
   as a persistent federated world, although player continuity belongs to
   seat/member identity ([decision 2](#decision-2-a-member-proves-its-own-identity)),
   never to the client's boot container.
2. *A per-run session-qualified client authority identity bound into the
   federation handshake proof, paired with stream-liveness parking and
   reconnect-grace retirement at the authority.* A listening world (`--listen`
   or a silo row) keeps its exact `host.authorityNamespace` so named
   `FederatedAuthority` rows match world peers unchanged. A non-listening client
   mints one 128-bit session id at process boot, signs `challenge || session`
   under its key in `LocalKeySigningOracle`, and authenticates as
   `<domain>/<subject>/<session>` in `WorldAttestedAuthenticator`, whose domain
   is the direct key's or the issuer root's fingerprint. Transport reconnects within
   that run keep the same identity, so in-doubt commit recovery,
   `ObserveTraveler` and `IntentStream` resume seamlessly. When all active
   traveller streams (`ObserveTraveler` and `IntentStream`) for a live local
   transferred human close (or all federation connections from `sourceAuthority`
   close before a stream attaches), `WorldPeerHost` parks the peer through
   `DisconnectPeerConnection`; re-attaching a stream before
   `bodies.reconnectGraceSeconds` expires unparks it and re-mints its `Visitor`
   grants, while expiry on the simulation tick (`ReclaimExpiredParks`) retires
   both the body and its `WorldTransferEscrow` mobility admission.

**Ruling: per-run session-qualified client authority identity with
stream-liveness grace.** It gives key-attested and signed-in clients one
namespace shape, requires no durable crossing log on disposable client
installs, isolates both sequential rejoins and concurrent clients sharing a
document namespace or key, and reclaims abandoned slots deterministically on the
authority's tick.

**The invariants.**

- *Session binding:* a connection authenticates as `<domain>/<subject>/<session>`
  only if the private key for `<domain>` (verified against an `admission` trust
  entry that admits `<subject>`) signed the exact `challenge || session` bytes
  issued on that connection, and every subsequent transfer, observation, intent
  and submission leaf on that connection must carry that exact `sourceAuthority`.
  **What enforces it:** `WorldAttestedAuthenticator.VerifyAsync` derives
  `VerifiedPeerIdentity.Authority` exclusively from the verified
  `SignedAttestation` header and signed payload bytes, and `WorldPeerHost`
  checks ordinal equality against the connection's authenticated
  `sourceAuthority` at every frame door.
- *Deterministic grace retirement:* whether a disconnected traveller is still
  embodied or retired at tick `T` is a pure function of the ordered
  `PeerDisconnected` / `PeerAdmitted` lifecycle events recorded on the tick
  thread and the world's compiled `PopulationReconnectGraceTicks` evaluated at
  `ReclaimExpiredParks(T)` — never wall-clock time on a socket thread. **What
  enforces it:** socket threads only enqueue tick-thread lifecycle transitions
  when a traveller's active stream count crosses zero or rises from zero while
  parked; `ApplyPeerDisconnected` stamps `ParkedUntilTick = tick + graceTicks`
  and `ReclaimExpiredParks` sweeps deadlines strictly by simulation `tick`,
  after which `WorldTransferEscrow.PruneDepartedAdmissions` drops departed
  mobility and border records.

**Attacks it closes.**

- *Cross-client namespace collision and denial of service:* another client
  booting the same `.puck` world cannot squat `sourceAuthority = "debug"` or
  advance its `SourceFloor` to fence other visitors out, because `<domain>` and
  `<session>` come from the verified signature.
- *Session hijacking across keys:* a holder of one trusted key cannot claim
  another key's `<domain>` or `<subject>`, nor forge an already-admitted
  client's `<session>` under that key.
- *Slot exhaustion by crashed clients:* a client that vanishes without sending
  `Leave` holds its `networkPlayers` slot at most for the world's authored
  `bodies.reconnectGraceSeconds`.

## Decision 8: a remote seat is judged by its authority's state

A remote seat met five failures on a loaded machine that it never met on a
quiet one: a seat delivered no body, a refused control line, a wall with the
stick held and the body still, a pose that did not land, and a lift step that
never settled. A loaded host and a wide-area link are the same condition to a
client: deliveries arrive late, in bursts, and with gaps. Each failure was the
code reading wall time, or an answer the authority had not yet given, as if it
were the authority's state.

**The reproduction is a maintained option of the pair.** Every peer stream
can run on a seeded delivery schedule (`PeerDeliverySchedule`): each message is
held up to the jitter, one in eleven reads is held two to four times as long so
the messages behind it arrive as a burst, and writes stall in windows. Order is
kept and steady throughput is not throttled. `Puck.World` takes
`--peer-jitter-ms` and `--peer-jitter-seed`; `puck benchmark --remote` takes
`--jitter-ms` and `--jitter-seed` and hands each process of the pair its own
seed derived from the run's, so a failure under a schedule reproduces.

**What each failure was, and the fix at its cause.**

- *No body delivered.* The client acknowledged each delivery by writing on the
  same loop that reads them, so a stalled write stopped reads, the authority's
  queue for that subscriber filled, and the authority detached the observer.
  The acknowledgement is cumulative (the latest stream stamp), so the client
  keeps only the latest and writes it from its own task
  (`WorldRemoteAuthority`'s observation loop). The authority's per-subscriber
  bound (`WorldFederationProjectionSink.PendingDeliveryLimit`) holds seconds of
  deliveries, not a fraction of one. A traveller's stream also ended whenever
  the authority's document changed, found by comparing whole serialized
  projections at every delivery; the feed sends such a change as a delta, so
  the stream no longer compares them. Prototype fetches take their own lane
  (`WorldFederationLane.Content`), so a large fetch never queues a seat's input
  behind it.
- *A refused control line, and a pose that did not land.* A remote seat's
  `body.pose spawn:<id>` is resolved by the authority that declares the spawn
  (`WorldCommand.PoseSpawn`), not by the client's copy of a document it may
  not stand in; a spawn only the host's boot world declares carries the body
  home there, as a local seat's does. The pose step counts as landed when a
  delivery shows the body's pose epoch, authority or body changed from the
  read before the pose, and waits for it in the authority's ticks.
- *A wall with the stick held.* The wall watch starts only once the authority
  has answered the push (`WorldInputAnswer`), and watches only a stick asking
  for enough speed to leave the watch's distance in its ticks.
- *A tight step that never settled.* Against a remote clock the stick scaled a
  delivered speed that was already a lag old, under a floor of a fifth of a
  walk, so a body at rest beside a 10 cm goal was sent off at full deflection
  and oscillated about it. The stick asks for an absolute speed instead. Toward
  a stop that speed follows the braking curve started a measured control lag
  late, and is at most half the speed that closes the remaining distance in one
  lag, so each overshoot is smaller than the distance it had to cover and the
  approach converges at any lag. A corner plans against the latest lag rather
  than the longest, since a turn taken late only widens it; braking for every
  corner against the longest lag left a narrow lane walked at a crawl, and not
  braking at all bounced the body between its walls.
  A stop plans against the longest round trip met lately, decaying eight
  ticks each second, since a burst after a held delivery is random. Running
  raises only the top speed the stick's speed is asked against, so a held run
  never outruns a stop; a dash, whose burst cannot be taken back, waits for
  room to stop from twice a run. The step lands once the body is inside its
  goal with the release answered and the body at rest.
- *A chapter's clock.* A chapter's time limit counts the authority ticks
  delivered for the seat's body, so a slow delivery spends none of it; the
  client's own ticks bound it only as a backstop several times longer. The
  clock is a charged budget (`WorldSeatDriver.ChargedTicks`): it stops while the
  driver awaits a navigation bake, a tap's party or a yield, so the report
  prints it beside the span the authority actually ticked
  (`WorldSeatDriver.AuthoritySpan`) and, against a local remote pair, the
  authority boot instance's own completed ticks over the route, read from its
  `world.rate`.

**Invariants and what enforces each.**

| Invariant | Enforced by | Where it stops |
|---|---|---|
| A route chapter is judged from authority state the client was delivered | `WorldSeatDriver` reads the body only through `WorldSeatSenses`, which reads the delivered mirror and the authority's input answers; it steers from `WorldSeatSenses.Predict` and judges walls, the corridor and its clock from the delivered reading | The client-tick backstop still ends a chapter whose authority never delivers |
| A delivery is never refused for a slow acknowledgement | The acknowledgement is one latest-stamp slot written by its own task; the read loop never writes | A consumer behind by more than the subscriber bound is still detached and re-primes |
| A remote spawn names the authority's own row | `PoseSpawn` is resolved in `WorldDocument.ApplyCommand` against the authority's definition | A spawn neither world declares is refused by name |
| A jittered run reproduces | Each stream's schedule is a `Pcg32XshRr` stream from the run seed, the side and the stream's ordinal | Ordinals follow connection order, which the host's scheduling decides |

**Where it stops: a seat that steers from delivered state is as slow as its
lag.** With the five failures fixed, the remote debug route arrives on every
chapter with no jitter, in both `--remote local` and `--remote issued`, and
under 250 ms jitter on one schedule. On others the city painting, the
route's longest walk, runs just past its 120 s: about 3,700 authority ticks
under jitter against about 1,900 quiet, since every corner and every tight
goal is approached a control lag late. At 500 ms jitter the lift also runs
past its limit, and four seats under jitter meet each other in the city's
terrace lane and at the lift's door. The structural answer is a seat that
steers from its own predicted body, the client running its sent input ahead
of the last delivery and correcting to it, so its control loop no longer
holds the round trip; lengthening the chapter's limit would only hide it.
[Decision 9](#decision-9-a-remote-seat-predicts-its-own-body) builds it.

## Decision 9: a remote seat predicts its own body

**What must be decided.** How a seat whose authority is a network away moves
as soon as its input changes, without a second implementation of motion and
without the authority giving up its say.

**Options.**

1. *Extrapolate the delivered pose.* Carry the last delivered position forward
   at its delivered velocity, bent by the stick. Cheap, and a second motion
   model: it walks through walls the step would stop at, and every kit's
   program (a dash, a glide, a ship's thrust) would need its own copy.
2. *Run the authority's own body step on the client, from the authority's exact
   continuation.* The strict school of
   [replication's decision 7](replication.md#decision-7-the-seats-own-body):
   the authority sends the body's owner the exact state of its body after a
   tick; the client restores it and steps it again through the input the
   authority had not yet taken.
3. *Lengthen the route's limits.* Hides the lag; a player still feels it.

**Ruling: the authority's own step, from its exact continuation.** Puck's step
is deterministic and fixed point, so a client that holds the same continuation
and replays the same input reaches the same body bit for bit, and a correction
is a real divergence, never rounding.

**The design.**

- *The continuation.* After every tick the authority captures, for each remote
  human, the body's population entry (its sections, in the order
  `WorldPopulationEntryCheckpoint.Walk` visits, and its registers), the poses of
  the world's attached solids and the bodies carrying them
  (`WorldOwnBodyImage`, encoded by its generated wire record codec). It rides the
  snapshot as `WorldOwnBody`, an owner-scoped record beside `WorldInputAnswer`;
  each stream sends it as its difference from the continuation the owner holds
  (`WorldOwnBodyStream`), checked against the authority's digest on arrival,
  so the federation sink discloses each to its owner alone
  (`WorldOwnedRecords.ForOwner`) and every other sink drops it.
- *The predictor.* The composition root, which can reach the step, holds one
  private `WorldPopulation` per seat with its own arena (`WorldSeatPrediction`),
  built from the client's own copy of the document the seat's authority runs.
  The step's code is content the client ships; the presentation-tier document
  an authority delivers withholds it (`bodyMotionPrograms`, kits' actions, the
  state rows a field reaction reads), so a population cannot be built from that
  alone. Today the client resolves its boot document by `documentId`; a world it
  reaches only through a crossing (the garden, the city, the moon) is not yet
  predicted, and resolving those from the package by pin, as creations already
  are, is the next step. It restores the
  continuation at the body's own index with its whole entry
  (`WorldPopulation.RestorePredicted`, the body and entry halves of a
  checkpoint restore shared with `WorldPopulation.Restore`) and steps it with
  the authority's own tick of bodies (`WorldPopulation.StepBodies`), so the
  attached solids refresh, the body rides them, sleeps and wakes as it does at
  the authority. The continuation also carries the entries of the bodies that
  carry the world's attached solids (never a body a human occupies), restored
  beside the seat's body so the solids move as they do at the authority.
- *The input.* The client keeps every batch a remote seat sends, stamped with
  the authority tick it was sent at. The seat clock
  (`WorldClient.SeatClockSeconds`, which runs on through a stalled delivery) is
  mapped onto the authority's ticks by the deliveries themselves
  (`WorldAuthorityClock`): each delivered tick anchors the mapping, and it
  carries the least delayed delivery of the last half second forward, never the
  seat clock alone over a run, since each process drops the steps it cannot
  keep up with and the two clocks drift apart without bound. An answer names
  the authority tick a batch was taken at; less that batch's stamp it gives the
  lead, the link's delay in authority ticks, and the tick an input sent now
  lands at is the mapped tick plus the lead. A prediction steps from the
  continuation's tick to that tick, ending before any step through a portal
  door (`WorldFaceCatalog.PortalDoors`), where the authority hands the body to a
  world the prediction does not hold, and taking at each tick the batches sent
  by then, folded and written through
  the same doors the authority uses (`WorldAcceptedInput.Admitted`,
  `WorldAcceptedInput.Fold`, `WorldBody.TakeOwnerInput`), and holding the last
  one, its relative movement and its presses spent
  (`WorldAcceptedInput.HeldRepeat`), on a tick with none, as
  `WorldTick.ApplyFederatedIntents` does through the same two methods.
- *What reads it.* A route's seat driver steers from the predicted body
  (`WorldSeatSenses.Predict`), so a corner is turned and a stop is braked for
  as a local seat does; walls, the corridor, the chapter's clock and every path
  it plans are still judged from the delivery.
- *Confirmation.* Each prediction's tip is kept by the authority tick it
  reached; when a continuation for that tick arrives, the distance between them
  is the prediction's error. The driver steers from a prediction only while the
  authority's last answer missed it by less than
  `WorldSeatSenses.ConfirmedMetres`, so a prediction that runs through
  something it cannot see (another body, a portal's carry) hands steering back
  to the delivery until the authority confirms it again. What is predicted is the seat's own body: a body
  riding another (a mount) is not predicted, and neither is anything the seat
  does not drive.

**The invariant.** Equal step code, an equal continuation and equal input give
an equal body. **What enforces it:** the client project cannot name the step,
so the only prediction there is runs the one step behind
`IWorldSeatPrediction`, implemented in the composition root with no motion code
of its own; and the input reaches the predicted body only through the fold and
the owner-input write the authority uses. **Where it stops:** the step also
reads what lies outside the body. The static ground, gravity, orbits, kits and
motion programs come from the client's copy of the document and the attached
solids' poses from the continuation, then from the attached refresh the
authority runs; another body (and a solid attached to one), field regions,
state-bound values the authority changed and a rule's write to the body's
registers are not predicted, and show as a correction at the next delivery,
named by the part of the continuation that differed. When the sent
history no longer holds the batch the continuation holds, the seat steers from
the delivery.

**The path.** Each seat's predicted body is kept between predictions as a path,
its body's continuation digested part by part (`WorldPopulation.PredictedBodyParts`)
each tick, and each prediction steps only the ticks new since the last. A
delivery leaves the path standing when the path's body at the continuation's
tick agrees with the continuation in every part and every batch the path took from there is
the one a replay takes now; otherwise the path is replayed from the
continuation, once per correction, and the correction is counted against each
part that differed. `world.prediction check on` replays every
continued prediction from its continuation and counts the tips that differ.

**Attacks it closes.** A prediction writes nothing an authority or the
delivered mirror reads: its population and arena are its own. A client that
predicts wrongly, or lies about its prediction, gains nothing, since the
authority steps the body from the input alone.

**Cost.** Bytes: one encoded entry per remote seat per delivery, and one for
each body carrying an attached solid. Work: the
authority ticks new since the last prediction, each one step and one digest of
one body per seat, and one restore and a round trip of steps per correction.
The digest-first form of replication's decision 7 (send eight bytes while the
client's digest matches) is the step that cuts the bytes.

## Decision 10: a route authors its party

**What must be decided.** How a route written for one body is played by four
seats at once without the seats fighting over one goal point.

**Evidence.** The four-seat leg crowds steps written for one body: four seats
posed at one spawn, four seats sent to one point within 0.12 m at the lift's
panel, four seats walking one terrace lane. `WorldSeatDriver` answers with
heuristics written in C#: a staggered start of four seconds a seat
(`WorldBenchmarkCommandModule`'s lead-in), spare spots beside a claimed goal
(`ResolvePartyHoldSpot`, `SpotClaimed`), a goal widened by the bodies parked
near it, and a yield to a seat nearer the goal (`TryYieldAtPoint`). Each is a
guess at where a follower should stand, made with constants no author chose.

**Options.**

1. *Per-seat goals written into every step.* Exact, and four times the route
   text for every party size.
2. *A party mechanism in the route model.* The route authors its party once,
   and the engine derives each seat's goal from the leader's.

**Ruling: a party mechanism in the route model.** A route row authors a
party's spacing (`.puck` data in the route, with a standard default). Seat
rank `r` (the route's own seat is rank 0) follows in file: its goal for a point
step is the leader's point moved back `r` spacings along the seat's own path to
it, which stays on ground the path already walked; a place step is reached on
entering the place, as now; a pose sets rank `r` down `r` spacings behind the
pose along its heading, resolved by the authority that declares the spawn
(`WorldCommand.PoseSpawn` gains the distance); and a press step is pressed by
rank 0 alone while the others stand, a `press until` waiting for each seat to
stand in its place. The driver's heuristics above and the staggered start are
deleted when this lands. **Status:** decided, not built; the four-seat leg is
the check.

## Open steps

1. **Step 1 remaining checks:** verify `world.tick.federated-restarts == 0` over a long run and run the four-seat benchmark on `worlds/debug`.
2. **Step 2 — Per-member identity proof.** Add per-member nonces to `WorldTransferReservationReply` (stored on the escrow lease), bind each seat's signed claim over `ChannelBinding.Bind(nonce, transportKeys, transferKey, memberId)` in the commit, verify through `WorldAdmissionDoor.TryAdmit` (never demoting a failed claim to guest), add a seat credential source (`--federation-key-file` style per seat, plus nonce-bound OAuth when supported), and add authored `guests` count on federated-authority admission rows (`worlds/standard/` default 0, couch-play template 3). *Check:* 4 pinned seats land under 4 identities; unpinned key fails while others land; replayed or swapped member claim fails challenge.
3. **Step 3 — One stream and mirror per world.** Extend `WorldFederationRequest.ObserveTraveler` to a set of route credentials per client per world; compose a union `WorldRecipientView` tagging each disclosed row with a seat visibility mask; share one client mirror, residency, mesh store and group byte budget (`WorldInterestFrame`) across co-located seats; withdraw rows whose mask empties on departure. *Check:* 4 co-located seats open 1 observation and 1 mirror with near-1-seat delivery bytes; private row carries only its entitled seat's bit.
4. **Step 4 — Onward handoff of one seat.** When one seat crosses from host A to host B, leave the other three seats' stream untouched without re-priming; host B admits the seat as A's guest until the seat answers B's challenge on the new routed lane. *Check:* 2 streams open, 0 re-primes on host A, leaving seat upgrades to its own grants on host B.
5. **Step 5 — Seat-masked presentation & authored caps.** Filter presentation panes by seat visibility masks, add per-client member caps on admission rows (for worlds requiring secrecy between co-seats), and ship standard templates. *Check:* windowed leg shows private row only in its entitled pane; capped world refuses second co-seat by name.
6. **Own-body prediction follow-ups (decision 9):**
   - Resolve non-boot crossed worlds (garden, city, moon) from the package by content pin so `WorldSeatPrediction` predicts across crossings, not just the boot world.
   - Move `WorldOwnBody` to digest-first answers ([replication](replication.md#the-build-order) step 6) and confirm `puck benchmark --route debug --remote local --headless --jitter-ms 250 --seats 4` arrives on every chapter across seeds.
## Open questions and their owners

- *Whether a platform token can be bound to a nonce* is each provider's
  property. The owner of a provider project answers it when that provider is
  added; until then members prove themselves with keys.
- *The four-view frame bar* is read by the benchmark's four-seat route
  ([the benchmark](open-items.md#the-benchmark)), which the measure lane owns.
- *Per-viewport screen destinations* (a screen that shows a different
  destination to each viewer) stay with
  [panes](open-items.md#panes-split-screens-the-player-drives); the seat mask
  of [decision 3](#decision-3-one-replica-of-a-world-for-the-seats-in-it) is
  the input that work needs.
- *A remote seat that predicts its own body*
  ([decision 8](#decision-8-a-remote-seat-is-judged-by-its-authoritys-state))
  is the next lane on this plan. Its check: `puck benchmark --route debug
  --remote local --headless --jitter-ms 250` arrives on every chapter for
  several seeds, the city painting in about its quiet tick count, and with
  `--seats 4`. The lane first searches the client for an existing correction
  easer or replay of sent input to build on (`WorldClient`'s per-entity
  correction easers are the lead).

7. **Authored route party spacing (decision 10):** add party spacing to route rows (`worlds/standard/` default) so seat rank `r` follows `r` spacings behind rank 0 along the path/spawn heading (`WorldCommand.PoseSpawn` distance) and rank 0 alone presses buttons; delete `WorldSeatDriver` C# crowd heuristics (`ResolvePartyHoldSpot`, `SpotClaimed`, `TryYieldAtPoint`) and staggered starts.

---
