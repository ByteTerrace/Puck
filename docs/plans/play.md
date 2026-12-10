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

| Step | Lands | Check |
|---|---|---|
| 1. Predicted sweep and frontier | The motion program's swept volume over a horizon and its frontier, in fixed point on the tick; the one derivation whose conservative box V2 reads | A swing's predicted volume contains every pose it reaches, across a run with feints, and two runs reproduce it |
| 2. First contact | The field-against-field first-contact query with time, angle and velocity, on the certified contact solver, read by rules as a witness | Two strikes meeting at known times and angles report them exactly, reproducibly |
| 3. Sub-tick presses | Press timing inside the command snapshot, replayed exactly and graded against the contact time | A recorded bout replays with identical grades |
| 4. The fighting kit | The standard's fighting kit in a lab importing only the standard: light and heavy strikes with startup, active and recovery times, an evade, a grab, a timed defense; a carried fighter released and launched in one operation; diegetic telegraphs | Two local seats fight: a rotating strike, a near miss, a simultaneous trade and a press either side of the defense window read back their contact times, grades and health, and replay to the same hashes |
| 5. Remote | Prediction and rollback over own-body prediction, with a bounded read set for contested hits, grabs and pickups, the authority settling them | A remote seat fights as fairly as a local one at an authored latency, jitter and loss, with no duplicated cue or reversed confirmed outcome |

Step 0, the research round, ran across two families: the Claude half read the engine's movement, physics, rule effects
and seats, and the Codex half is [a research record](play/research-arena.md). They agree on the order above and on
these findings. The movement (jump, air jumps, dash, mantle, climb, jetpack, lock-on), the rigid solver, carrying and
releasing a body, the tether's kept swing, the rule effects that move bodies (`planarImpulse`, `setVerticalVelocity`,
`applyRigidImpulse`), body registers, timers, holodeck pools and the attachment and form-transition looks all exist.
Hits do not: nothing reports a strike meeting a body, and a hit computed from distances in rules would be a second,
faked combat system beside steps 1 and 2. The group camera framer (`WorldNamedCameraFramer`) keeps a group's centroid
and mean spread, so an outlying fighter can leave the frame; it should frame the fighters' projected extents. Own-body
prediction does not cover another body or a rule's write, so a contested grab or pickup needs step 5.

### Strikes: the design for steps 1 and 2

A strike is what a body's action reaches with, and the engine reports where it meets another body; what a meeting
does (damage, knockback, a freeze) is the world's rules, so the engine stays generic and its default is no strike.

- **What a strike is.** A kit action's effect, `strike`, names it and gives a sphere of `radius` whose centre moves in
  the striker's body frame from `from` to `to` over `active` ticks after `startup`, along the timed move's own law
  (`FixedTimedMove`'s curve, arc and yaw), so one law moves a body and its reach. The striker's action state holds the
  strike's start tick and the bodies it has met, so a checkpoint carries both.
- **Its predicted sweep (step 1).** The volume a strike sweeps between ticks t and t + h is the union of the capsules
  joining its centre's samples, each widened by the bound on how far the arc strays from the chord between them, in
  fixed point. A conservative box of that volume is the bound V2c's culling reads. The telegraph draws the sweep from
  the body's current pose.
- **First contact (step 2).** Each tick a strike is active, the sphere's path from its last pose to its new one meets
  every other body's collider on its own path from its last pose to its new one, through the body broadphase. The
  earliest time in the tick at which they touch is solved in fixed point. A meeting makes one witness: the striker,
  the struck body, the strike, the tick and its fraction, the point, the normal, the relative velocity and the angle to
  the struck body's facing. A strike meets each body once.
- **Rules read the witnesses.** `forEach: strikes()` sweeps the tick's witnesses in a total order (striker, strike,
  struck body), read with `strike(each, striker|struck|name|time|angle|speed)`. Every witness of a tick is taken
  against the poses before any rule writes, so two fighters striking each other in one tick both report, and the
  world's rule decides the trade. A struck prop is a body like any other, so a rule throws it with
  `applyRigidImpulse`, and a struck fighter is pushed with `planarImpulse` and frozen for a moment by its own
  `localTimeRate`.
- **The invariant and its door.** The witnesses are a function of the state and the admitted inputs alone: one stage,
  after the bodies' motion step and before the rules, computes every witness in fixed point, and nothing else writes
  them.

### The arena

The owner's ruling: "a new world in the same direction as our RTS work where you prove four player 3D arena combat
that is modeled after PS, but very puck." The arena is the forcing artifact for this section's steps. It is a world of
its own, shaped as [Ambertide](../../worlds/ambertide/README.md) is: Power Stone sets how it plays (four fighters in
compact, fully 3D, interactive arenas; props and fighters grabbed and thrown; scenery climbed; weapons that spawn;
gems, three of which transform a fighter into a powered form until a timer runs out, a gem knocked loose by a hit;
health and knock-outs over rounds), never its look, names or assets. The Moth leads a cast of the world's own. What
makes it Puck's: the arena's moving scenery shows where it is going from its own motion, through the same derivation
that makes a fighter's windup readable (step 1).

The first playable slice is one compact two-level arena with the Moth and three fighters on the fighting kit, one
throwable prop, one spawned weapon, one climbable route and the three-gem form with its own move and a visible expiry,
playing whole rounds of health and knock-outs. Its checks:

- four local seats play a round to its knock-out and reset, read from `world.state` and `body.where`: a contested
  pickup, a gem knocked loose, three gems taken once, the form's expiry restoring the base kit, a legal throw;
- a settled capture holds all four fighters at their widest spread, at opposite corners and on both levels;
- the same match on a hosted authority, after step 5, under bounded latency, jitter and loss, reaches the same verdicts
  for the same admitted inputs.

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
