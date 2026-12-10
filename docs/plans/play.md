# Play

Remaining gameplay, population, audio, finder, MCP and federation packages for the reference game in `worlds/debug`. Settled choices live in [play decisions](../decisions/play.md) and design in [the reference game design](../game/design.md). Most packages below stay dormant until the core fundamentals (frame bar, networking, composition, language) settle.

## The forcing artifact

The debug world, the proving ground and
[forcing world](state-and-language.md#the-forcing-world) that
[runtime and delivery](runtime-and-delivery.md) ships as the product, is
played: by a group the finder assembled from several source authorities, in a
place dense with creatures, with an agent authoring one place through MCP
while the humans walk through it. The party crosses the debug world's place
boundaries and seams, plays its cabinets and its chess, go and card tables, and
leaves with a replay tape; a few thousand creatures are densely packed on the
ground and in water at the three frame-rate bars (60 FPS on the RTX 2060, 60 on
the RTX 4070, 45 on the Steam Deck, every frame at the highest quality), with
per-body scale consistent across every seam; two friends and compatible
strangers accept their roles and activity, enter from different source
authorities, lose a member, reconnect, backfill, and finish together; a
Participant-profile agent plays with nothing but perception and actuation, and
an Operator-profile session edits a place live and captures the composed frame
that proves the edit arrived. The quilt, the island and the One World are not
the forcing artifact and are not re-admitted; what they prove that the debug
world cannot yet show is ported into the debug world first.

**Check:** `puck_world_start` boots `worlds/debug` and reads no bracketed
stderr line; `puck_exec` lines read `world.imports` and stand a seat in each
place with `body.pose spawn:<place>`; a `puck sweep` signal runs group
authority, recipient consent, and qualified membership across two
authenticated authorities with both streams drained and a control for every
claim; the acceptance playthrough runs end to end through real authenticated
processes and reports rendered whole-frame cost at the creature workload on each
bar; the Participant agent completes the run without reaching exec, files, the
framebuffer, or the tape by any tool name or profile argument; the Operator's
captured PNG returns from `FrameCaptureRequest.Completion`.

## Active / near-term packages

- **Playthrough substrate remainder:** remove the per-operand catalog walk and add `chance` level hidden operands. *Check:* the `chance` operands' discriminating cases through `puck_exec` on the debug world.
- **The seat:** tune `worlds/standard/camera.puck` `chaseCamera` and per-mode values in an owner feel sitting; build touch-triggered win slice, navigation/equip facets, compile/install-time lowering of local `body:n` to `WorldEntityAddress`, and re-verify entity-addressable combat rules and elemental interactions. *Check:* the feel sitting, carried by the landing commit message; `puck sweep` signals for the camera template and the win slice; the content proofs from the debug world itself.
- **Composed play:** add checkmate/stalemate verdicts to `worlds/standard/games/chess/rules.puck` and prefix its row names so two chess instances (tabletop + text), two solitaire tables, and two-participant poker run concurrently in one world. *Check:* the debug world boots through `puck_world_start` with the shared chess package and the parlor package; their `*-tests.puck` scenarios reproduce; the three compositions run in one world, read through `puck_exec`.
- **Readable interaction:** see [below](#readable-interaction).
- **Power-suit equipment as runtime attachments** ([the rulings](../decisions/play.md#power-suits-and-equipment)):
  colourways already switch at runtime (`powerSuitColourway`); the items do not yet. The blocker is structural: an item
  today emits whole body parts with the bones they swing on (`heelThrustersShapes` emits the pelvis root and the legs, a
  chest item the torso and arms), and an attachment may hang only from its base, never from another choice's shapes. The
  work: split `worlds/standard/equipment/power-suit/` into a base that holds the chassis skeleton every suit shares (the
  bones with their swings, drivers, IK effectors, worn screens and the wearer's head) and items that hold armour alone,
  parented to those bones; give the heel jets to the legs item outright (their plumes ride its heel lenses and fire on
  lane 3, which only flight lights, so a suit without a back item, granting no flight, never fires them), retiring
  `hasHeelJets`; make each look one power-suit look with a choice per equipment slot read from one register per slot
  (derived from `equipmentSlots`) plus the colourway choice, so a set becomes the register values a suit swap writes; make
  `wearsJetpack` read the back slot's register; and play a look's `Detach`/`Attach` effects on the pieces an attachment
  swap takes off and puts on, so an item swap sheds and fits plates as a form change does. *Check:* the Moth lab's three
  suits read as before from every side (the worn screen, `moth.style`, the suit swap, damage steps), each slot swaps alone
  at runtime baking only that item's groups, and flight follows the back item.
- **Audio remainder (`Puck.Audio`):** add a text-to-syllable-count producer for `VoiceBabbler.ComputeTriggerTicks`; place babble at live body positions; prove region-conditioned `music.transition` locally and over `--connect`; promote sole-coverage `experimental/scripts` checks (`mux-check.cs`, `audio-device.cs`, `audio-mix.cs`) into law tests or `puck` verbs. *Check:* the audio guide's and reference's recipes run against the real executable, and `experimental/scripts` holds no sole coverage.

## Readable interaction

A forcing function for general player interaction, not a sword feature. The
owner's rulings:

- Local and remote, player against player and player against environment,
  co-operative and free-for-all are all intended; authors always rule which.
- The proof of concept is playable and fun first, closer to Zelda and Sekiro in
  spirit but Puck's own; authors make their own choices.
- Telegraphs are diegetic first (the blade's motion, its glint, its shadow);
  authors may add clearer indicators at their discretion.
- This is a forcing function for general player interaction, not a sword
  feature.

**The future is readable.** A motion program is a pure function of time and
state, so the engine can compute the volume a moving part will sweep over the
next ticks; that volume is the truth a telegraph shows.

**One derivation, two consumers, and the presentation bound stays out of
simulation.** [Visibility](visibility.md)'s V2 also derives a bound from a
motion program, and the two are not one mechanism. A predicted sweep here feeds
contact and grading, so it is simulation: fixed point, on the CPU inside the
tick, replayed and hashed (rule 4). V2's path is presentation only (a slot no
effector, contact, IK or rule reads, in a GPU kernel in float). They share the
derivation, a swept bound read from a motion program's amplitudes and pivots,
written first in fixed point; V2's culling bound is that derivation's
conservative box. A presentation bound never feeds a contact or a grade.

Strikes, their predicted sweep and their first contact are the engine's ([physics](../reference/physics.md#strikes),
[state in worlds](../reference/state/worlds.md), `worlds/debug/labs/strikes.puck`), and so is when a press acts: an
action fires at its press's judged time inside the tick, a strike counts from there, and rules read the firing to grade
it against a meeting ([input](../reference/input.md#when-a-press-acts)). The standard's fighting kit plays on them
(`worlds/standard/fighting/`, proven in `worlds/debug/labs/fighting-kit.puck`): strikes, an evade, a grab and a throw
released and launched in one operation (`releaseCarried`), and a guard graded by press time. What they leave open: a
presentation read of the strike itself for the telegraph (the kit's tell is a timer started from the strike's own
startup, which the avatar's rig animates; reading the strike's phase and sweep straight from the body's snapshot would
need no second timer), V2c reading the sweep's conservative box as
its culling bound, the sweep's frontier (the leading surface a telegraph shows beside the volume), a predicted
sweep for a whole motion program's moving part, of which a strike's sphere is the first instance, and a moving rigid
body as a striker, so a thrown prop meeting a fighter makes a witness the way a strike does.

| Step | Lands | Check |
|---|---|---|
| 5. Remote | [Remote fights](#remote-fights): each seat's input stamped with the tick its own prediction shows it at and held by the authority until then; a strike's contact shown early as a keyed cue, every outcome only from the authority | A recorded bout replayed with one seat remote under an authored latency, jitter and loss reaches the same verdicts, with no duplicated cue or reversed confirmed outcome |

Step 0, the research round, ran across two families: the Claude half read the engine's movement, physics, rule effects
and seats, and the Codex half is [a research record](play/research-arena.md). They agree on the order above and on
these findings. The movement (jump, air jumps, dash, mantle, climb, jetpack, lock-on), the rigid solver, carrying and
releasing a body, the tether's kept swing, the rule effects that move bodies (`planarImpulse`, `setVerticalVelocity`,
`applyRigidImpulse`), body registers, timers, holodeck pools and the attachment and form-transition looks all exist.
A hit computed from distances in rules would be a second, faked combat system beside the strike stage. The group
camera fits every fighter's body inside the view (`WorldCameraProgramOp.FitGroup`, the standard's `groupCamera`).
Own-body prediction does not cover another body or a rule's write, so a contested grab or pickup needs step 5.

### The arena

The owner's ruling: "a new world in the same direction as our RTS work where you prove four player 3D arena combat
that is modeled after PS, but very puck." The arena is the forcing artifact for this section's steps. It is a world of
its own, shaped as [Ambertide](../../worlds/ambertide/README.md) is: Power Stone sets how it plays (four fighters in
compact, fully 3D, interactive arenas; props and fighters grabbed and thrown; scenery climbed; weapons that spawn;
gems, three of which transform a fighter into a powered form until a timer runs out, a gem knocked loose by a hit;
health and knock-outs over rounds), never its look, names or assets. The Moth leads a cast of the world's own. What
makes it Puck's: the arena's moving scenery shows where it is going from its own motion, through the same derivation
that makes a fighter's windup readable (the predicted sweep).

[Lanternfray](../../worlds/lanternfray/README.md) is that world. It stands the court, the cast, the rounds, the gems with
their powered form, the weapon pool and the throwable prop on the standard's `combat/` modules, with the strikes lab's jab
and swing standing in for the fighting kit's moves until the kit is wired in. Its README names what is open: the kit's
grab, evade and timed defense, a fighter carrying and throwing the prop, the moving scenery's path drawn from its own
motion, and the occlusion of a framed fighter by foreground scenery.

The first playable slice is one compact two-level arena with the Moth and three fighters on the fighting kit, one
throwable prop, one spawned weapon, one climbable route and the three-gem form with its own move and a visible expiry,
playing whole rounds of health and knock-outs. Its checks:

- four local seats play a round to its knock-out and reset, read from `world.state` and `body.where`: a contested
  pickup, a gem knocked loose, three gems taken once, the form's expiry restoring the base kit, a legal throw;
- a settled capture holds all four fighters at their widest spread, at opposite corners and on both levels;
- the same match on a hosted authority, after step 5, under bounded latency, jitter and loss, reaches the same verdicts
  for the same admitted inputs.

### Remote fights

Step 5's design: how a seat on another machine fights as fairly as a local one. The sources and the comparison with
rollback, lag compensation and lockstep are in [the remote research record](play/research-remote.md).

**What exists.** A remote seat predicts its own body exactly. `WorldSeatPrediction` restores the authority's
continuation of that body (`WorldOwnBody`, sent to its owner alone) into a private population and steps it with the
authority's own body step through the batches the authority has not yet taken. It replays from a continuation only
when a part of the body or a taken batch differs, and that replay is the client's rollback. The strike rides the body's
motion section, so its clock is predicted; no strike stage, rule, register write or cue runs in the prediction, and
every other body is drawn between its last two delivered poses. The authority never rewinds. It takes a remote batch on
the tick it arrives (`WorldTick.ApplyFederatedIntents`), and `WorldInputOwner.TryAdmit` moves any claimed capture time
older than `inputHistory.maximumLatenessSeconds` (zero unless authored) to that tick. Since a seat stamps its events
with the tick after the latest delivered one (`WorldRemoteAuthority.NextInputTick`), which has passed by the time they
arrive, every remote press loses its sub-tick offset today. A cue is made only on the authority and delivered once, in
its own tick's delivery.

**The decisions.**

1. **The authority never rolls back; a seat's input waits for its tick.** A seat stamps each batch and each event with
   the authority tick its prediction shows it at (the seat clock plus its lead) and the offset inside that tick. The
   authority holds an early batch in the owner's pending queue, which already holds a burst for later ticks, and admits
   it on its stamped tick. A batch that arrives after its tick is moved to the tick it arrives on by the existing retime
   rule and counted (`world.tick.federated-retimed`). The seat's own body answers its press at once whatever the stamp,
   so stamping ahead costs no felt delay, while the press time reaches the authority exactly and the prediction takes
   each batch on its stamp instead of inferring a schedule. An authority that re-simulated late input would snapshot the
   world every tick, re-step up to seats times window ticks per tick, and change state already delivered to everyone,
   so it could confirm nothing before the window closed. That fits four fighters and not a zone. The lead covers the
   jitter the seat has measured; stamps never go back within an input epoch, so a lead shrinks only by holding the
   stamp while the clock catches up.
2. **The client's rollback stays its own-body replay.** Its depth is the lead plus the delivery's age, bounded by the
   sent history (`WorldSeatSentInput.Capacity`) and the path (`WorldSeatPrediction.PathTicks`).
3. **Other bodies are drawn where they were delivered, and a strike's future from its law.** A fighter is never
   extrapolated: a guessed swing or dodge would show motion that may not happen. A strike's path is a pure function of
   its clock, so once its start is delivered the client draws its remaining sweep exactly, ahead of the delivered pose.
   Observers therefore receive a body's strike (its law and clock, not its met set) in the body's sample.
4. **One timeline, no lag compensation.** Rewinding targets to where each striker saw them would make two strikers in
   one tick read two pose images, where the strike stage takes every meeting of a tick against one image so a
   simultaneous trade reports both hits. It would also let a slower link buy time against a defence window.
5. **Contact is predicted as a cue; outcomes are confirmed only.** A strike names a contact cue (the authored surface;
   none by default). The authority's strike stage emits it for each meeting, keyed by the striker, its generation, the
   strike's serial (a per-body count of strikes started, carried with the strike) and the struck body. The striker's
   client runs the same contact kernel (`FixedStrikeContact.TryFirstContact`) for its own predicted strike against the
   other fighters as drawn, and plays the cue in its own view alone, as the guess layer draws an unanswered edge
   (`IWorldSeatGuess`). The seat's own continuation decides the cue: the met set of the strike with that serial holds the
   struck body (confirmed) or the strike's window closed without it (denied, and the cue is withdrawn by an authored
   look whose default stops it). Everything a rule writes, health, a gem knocked loose, a pickup, a grab's hold or a
   round, is shown only from deliveries.

**The bounded read set.** Each contested interaction is settled once, by the authority, at the tick it happens, because
every seat's input for that tick has been admitted by then or moved to a later one. A rule's reads are already declared
(`IRuleOperand.Addresses`, collected per cue by `WorldRuleHost.CueReads`), so nothing new is declared.

| Interaction | The authority settles it from | The client predicts |
|---|---|---|
| A hit | The strike stage: the striker's strike, clock and pose at the tick's start and end, and each candidate's pose and collider; then the rule's declared reads (the combat rows, a guard's firing time) | Its own strike's contact, as a cue |
| A grab | The grab's reach against the target's pose and collider, the target's escape press, the carry facet and mass; then the release-and-launch | Its own windup; a carried seat is not predicted, as a ridden one is not |
| A pickup | The reach's sweep over the bodies standing in it at the tick's end, in sweep order, and the pool's rows | Its own body entering the reach |

**The invariants and the one place each is enforced.**

| Invariant | Enforced at | Where it stops |
|---|---|---|
| The authority's state is a function of the admitted inputs at their admitted ticks | `WorldTick.ApplyFederatedIntents`, the one door a remote batch enters by, through `WorldInputOwner.TryAdmit`; the fold reads only the time the door admitted, never the claim; the tape records each tick's held packets, so a replay decides the same | An operator's restore or rewind, which opens a new delivery span |
| No cue plays twice | On the authority, a cue rides only its own tick's delivery; on the client, one ledger in `WorldPresentationCueFeed.Capture`, the function both delivery paths call, which predicted cues also pass, keyed as above | A new delivery span clears the ledger with the feed |
| A confirmed outcome never reverses | No remote write lands on a past tick (the first door), and the client shows outcomes only from `WorldStateMirror`, which only deliveries write; the prediction's population is its own | An operator's restore or rewind |

**Fairness, and the check that proves it.** "As fairly as a local one" is three measures. Timing: every remote press
lands at the tick and offset its seat stamped, and every batch moved later is counted. Verdicts: the same admitted
inputs reach the same meetings, grades and health. The view gap: a remote seat sees the others later by its lead plus
the delivery's age, which `world.prediction` reports in ticks; a defender's window is a strike's startup less that gap,
so authors size startups against the latency their arena admits. The check records a four-seat bout and replays it with
one seat's recorded batches sent from a second process over a conditioned link, stamped with their recorded ticks, the
other seats' input coming from the tape. With a lead that covers the conditions it gives the same per-tick hashes and
verdicts; a control leg whose lead is below the conditions shows the batches moved later and names the verdict that
changed. Both legs count predicted, confirmed, withdrawn and duplicated cues, and duplicates must be zero.

**The link conditioner.** Puck has a seeded jitter-and-stall schedule on its peer streams (`PeerDeliverySchedule`,
`--peer-jitter-ms`), with no fixed latency and no loss. Loss matters most on a reliable stream, where one retransmission
stalls every record behind it, and only a conditioner below QUIC shows it. It belongs in `Puck.Networking` as a
decorator of `IPeerTransport` that dials through a seeded relay of UDP datagrams (latency, jitter, hold windows and loss
per mille, from a `Puck.Maths` stream). On the client it conditions both directions, so a hosted authority needs no
change. It replaces the stream schedule, whose flags it takes over.

| Step | Lands | Check |
|---|---|---|
| 5a. The admitted press time | Step 3's press times, which `WorldAcceptedInput.Fold` lands on the body, come from what `WorldInputOwner.TryAdmit` admitted rather than the packet's claim, so a claim the door moved fires at the admitting tick; the prediction folds a batch its answer shows was moved as the door moved it | A focused law: a remote batch claiming a capture ten ticks old fires its action at the admitting tick's start, and one inside the lateness allowance at its claim |
| 5b. The strike's serial | A per-body strike serial carried with the strike; the met set left out of the prediction's compared parts, since only the strike stage reads it | Over a bout in which a remote seat lands hits and nothing else diverges, `world.prediction check on` counts no motion-part correction and no replay mismatch |
| 5c. Stamped input | A seat stamps batches and events with its predicted tick, never going back in an epoch; the authority holds early batches to their tick and answers how long each waited; the prediction takes each batch on its stamp and sizes its lead from the waits | On the `--remote local` pair under `--peer-jitter-ms`, with a lead covering the schedule's stalls, `world.tick.federated-retimed` stays zero and `world.prediction` counts no input correction; the strikes lab reads a remote press's offset through `fired(..., time)` as stamped |
| 5d. The link conditioner | The conditioned transport and its relay; `Puck.World` and `puck benchmark --remote` take latency, jitter and loss; the stream schedule is deleted | A networking law over the relay: the seeded loss drops the datagrams its stream predicts, and a QUIC connection through 3% loss completes its streams |
| 5e. Contact cues | A strike's authored contact cue, emitted by the strike stage with its key and delivered to a recipient whose view holds both bodies; the striker's contact probe; the cue ledger, with the authored withdrawal | On the pair at 100 ms and 30 ms of jitter: a landed jab plays one cue on the striker's client, a near miss one predicted cue withdrawn and no confirmed one, a hit the striker did not see one confirmed cue, and the ledger counts no duplicate |
| 5f. Telegraphs over the wire | Observers receive a body's strike in its sample, and step 4's telegraph draws its sweep from the clock carried to the presented time | A remote observer's drawn sweep matches the striker's own at the same authority tick, read through `body.where` on both |
| 5g. The bout replay | A tape replay that withholds one seat's input and admits it from a client over the conditioned link, staged as the benchmark's `--remote local` pair is | The fairness check above, on the fighting-kit lab and then Lanternfray |
| 5h. The hosted arena | Lanternfray admits network players through the standard's visitor row and runs on the development deployment | The bout replay against the hosted authority, read from the client's counters and mirror, with the conditioner adding the authored latency, jitter and loss to the real link |

The builds rewrite the decisions they change: [a remote seat plays as it plays locally](../decisions/worlds-and-federation.md#a-remote-seat-plays-as-it-plays-locally)
for stamped input, and [a remote seat predicts its own body](../decisions/worlds-and-federation.md#a-remote-seat-predicts-its-own-body)
for the strike and the contact cue. Two questions stay open, each settled by a reading: whether other fighters held at
their delivered poses belong in the prediction (read from `world.prediction`'s corrections by part over a bout), and
whether reliable streams hold under loss (the bout replay's count of batches moved later feeds
[replication's transport step](replication.md#decision-3-the-transport-lane)).

## Population & content wave (behind job system & fundamentals)

- **Signal widening:** rewrite quarantined `four-corners-sharded` federation scenarios as `puck sweep` signals on `worlds/debug`, add binding-destination escalation witness (refusing non-privileged administrative verb bindings with control), and add live signals for WASM addon HUD+replay continuation, region-conditioned music, and movement/seam frame captures.
- **Frames envelope ratification:** one frame document shape (root, sibling, body-parented) with analytic interval proofs over angular speed, min feature size, mass ratio, kit speed envelopes, and symmetric adjacency overlap.
- **Neighbour tape & ghosts:** hoist neighbour-field derivation to delivery, tape per-tick neighbour records pinned at tick start, add read-only ghosts, and carry per-entity scale on `WorldSnapshot`.
- *The population's check* (signal widening, frames and the neighbour tape, built against the [engine job system](engine-job-system.md)'s partitions, since a few thousand creatures at the three bars is a sizing input to it): each proof's positive and discriminating legs as `puck sweep` signals; a debug-world run at the acceptance workload with rendered whole-frame cost on each bar; the falsifiers do not fire (density-dependent unbounded perception work, slot reuse inheriting another creature's memories, duplicate hearsay increasing corroboration, checkpoint divergence, incompatible followers borrowing a narrow route, split and replan bursts breaking the frame budget).
- **Content wave:** port remaining missing experimental capabilities into `worlds/debug` modules (studio prologue, arena spawners/bosses, arcade hearth, plaza/market/dive/kart/jump places) and delete quarantined originals once successor signals exist. *Check:* the forcing artifact's boot check on the debug world; every ported feature runs as a `puck sweep` signal or a `puck_world_start` capture.

## Dormant packages (after fundamentals)

- **Finder foundation, parties/matching & admission/release:** durable idempotent operation receipts, unembodied authenticated sessions, row-scoped group authority and consent outside authoring undo, pure bounded matcher over immutable snapshots (`Draft` -> `Active`), multi-source roster admission with `Puck.Attestation` proofs and OBO request-confined OAuth, verified at 1,000 queued participants / 250 active groups. *Checks:* the existing membership, role, mutation-outcome, authority-store, retirement, silo-lifecycle and checkpoint-codec laws hold as regressions with consent, session, durable-result and roster-survival cases added; a real-process `puck sweep` signal covers group authority, recipient consent, reload survival and qualified membership across two authenticated authorities, with dropped replies and a takeover while the old writer keeps running, and every denial has a successful control and an actor distinct from the target. Several authenticated clients form a party without coordinator bodies; last-place races, disconnect grace, voluntary leave and leadership transfer run through normal commands and UI; an independent exhaustive solver checks the matcher on small candidate sets. A real multi-process test with separate sources, lost prepare and commit replies, target and coordinator restarts and delayed stale proofs leaves no duplicate bodies, assignments or leaked capacity, and the load envelope (1,000 queued participants with 250 active groups; 25 accepted operations a second for 30 minutes with 100-a-second bursts; durable results p95 within 1 s and p99 within 3 s; a newly feasible request considered within 2 s; admission reopened within 60 s of a replacement host) is measured on a named SKU.
- **Federation wave & remainder:** provenance signing, bilateral duel/wager attestations, Orleans silo clustering past `Localhost` (`Puck.World.Silo`), cross-process tape verification, camera-projection portal clicks, per-viewport split-screen sessions, retry-safe cross-document write-back, real-RTT latency equalisation, and the gated ladder (extension-selected renderers, first-class sinks, screen-as-placement-facet, proximity co-location, Native AOT). *Check:* `four-corners-sharded` and its successors green under real separate authorities; the playthrough's replay tape reproduces the run elsewhere.
- **MCP local & remote surfaces:** add `Participant` profile over `WorldAgentBridge` (closed observe/act unions, per-binding ordered mutations, clean disconnect), dedicated document/recording/rule-cost tools on local MCP; add isolated parity runner jobs, approved source handles, Participant authority bindings and durable delegated mutations on remote HTTP MCP (`Puck.Mcp.Azure`), tested against a live Entra tenant. *Checks:* a Participant cannot reach exec, files, frame or tape by guessing tool names or changing profile arguments; grant and revoke, channel reorder, body reuse, observe denial, cancellation and saturation run against the real host, with the console available throughout. Each remote item is established against the real tenant and the deployed host: owner routing, live consent, reauthentication, durable-job restart, a lost ARM response, binding revocation and replay suppression (the Azure suite runs against scripted services today).
- **Housekeeping (last):** move `PlayerRoster` live server reads through a remote-default link query, wire real launcher self-update signature verification (`puck publish --sign`), normalize namespaces, and run the manual verification pass. *Check:* a signed release manifest verified by the launcher.

---

[Plans](README.md) · [Decisions](../decisions/play.md) · [Open items](open-items.md#next)
