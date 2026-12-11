# A multi-seat client

Four local seats on one `--connect` client joined to remote authorities under per-seat identities, sharing one world replica per distinct world (`WorldSeatAuthorityRouter`, `WorldSeatPrediction`, `WorldOwnBodyStream`).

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
admits by kind ([a hosted world on a client](remote-content.md)).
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
  ([a hosted world on a client](remote-content.md),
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
6. **Own-body prediction follow-ups (decisions 7 to 9, in [the worlds and federation register](../decisions/worlds-and-federation.md#a-clients-federation-identity-is-per-run-and-its-travellers-lapse-on-the-authoritys-tick)):**
   - The predictor builds its population from the client's own copy of a document (`WorldPackageDocuments`: the boot document and the documents its `references` rows name). A world the boot document does not reference, or a copy that differs from the authority's, needs the document resolved from the client's package by content pin (`WorldProjectionContent`), so `WorldSeatPrediction` predicts across every crossing.
   - Move `WorldOwnBody` to digest-first answers ([replication](replication.md#decision-7-the-seats-own-body), its step 6), which cuts `WorldOwnBodyStream` to eight bytes while the digest matches, and confirm `puck benchmark --route debug --remote local --headless --jitter-ms 250 --seats 4` arrives on every chapter across seeds, the city painting in about its quiet tick count.
   - Other bodies and a moving solid's motion past the continuation's tick are not predicted, so a seat on a moving car is corrected by its travel. [Play](play.md)'s readable-interaction step 5 builds on this prediction.
7. **Authored route party spacing (decision 10):** add party spacing to route rows (`worlds/standard/` default) so seat rank `r` follows `r` spacings behind rank 0 along the path/spawn heading (`WorldCommand.PoseSpawn` distance) and rank 0 alone presses buttons; delete `WorldSeatDriver` C# crowd heuristics (`ResolvePartyHoldSpot`, `SpotClaimed`, `TryYieldAtPoint`) and the benchmark's staggered lead-in. *Check:* `puck benchmark --route gallery-quick --remote local --seats 4 --headless` arrives on every chapter.

## Beside the steps

- [high] **The frame bar with four views.** No route reads the 4070's own
  bar, 60 FPS at 2560 by 1440 with four panes on the quality table's nested
  rows (split screen is a mode of that device, the lead's decision).
  [The benchmark](open-items.md#the-benchmark), which the measure lane owns,
  needs a four-seat route against a remote authority.
- [high] **Per-viewport screen destinations.** One image per screen index
  cannot show different destinations to split-screen viewers
  ([worlds](../architecture/worlds.md#observation-and-display)): each viewport
  needs its own screen destination, with the seat mask of
  [decision 3](#decision-3-one-replica-of-a-world-for-the-seats-in-it) as
  input. This plan is the work's home until
  [the panes packet](open-items.md#panes-split-screens-the-player-drives)
  takes it.
- [high] **Local seats on the authority's own process see its full state.**
  The deal's per-reader disclosure (`WorldPlacementDeal`, through
  `WorldStateDisclosure.Disclose`) reaches the wire and a seat's console but no
  local view, so at the game station every Crazy Eights hand, the computers'
  and a remote player's alike, draws face up on the hosting machine
  (`worlds/standard/games/cards/crazy-eights-station.puck`'s hidden racks). Each
  local view needs the disclosure its seat reads, as a remote seat already gets;
  the same view-scoped reading would let a holographic prompt show only to the
  player it serves (the game station's SELECT A GAME plates, which the other
  seated players now see edge-on). The draw-audience tags
  (`SdfMeshAudience`) already separate what one residency shows each view.
- The fixed CPU cost per view is [the CPU frame](open-items.md#the-cpu-frame)'s.

## Open questions and their owners

- *Whether a platform token can be bound to a nonce* is each provider's
  property. The owner of a provider project answers it when that provider is
  added; until then members prove themselves with keys.

---
