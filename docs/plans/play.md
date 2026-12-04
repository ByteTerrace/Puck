# Play

Remaining gameplay, population, audio, finder, MCP and federation packages for the reference game in `worlds/debug`. Settled choices live in [play decisions](../decisions/play.md) and design in [the reference game design](../game/design.md). Most packages below stay dormant until the core fundamentals (frame bar, networking, composition, language) settle.

## Active / near-term packages

- **Playthrough substrate remainder:** remove the per-operand catalog walk and add `chance` level hidden operands. *Check:* the `chance` operands' discriminating cases through `puck_exec` on the debug world.
- **The seat:** tune `worlds/standard/camera.puck` `chaseCamera` and per-mode values in an owner feel sitting; build touch-triggered win slice, navigation/equip facets, compile/install-time lowering of local `body:n` to `WorldEntityAddress`, and re-verify entity-addressable combat rules and elemental interactions. *Check:* the feel sitting, carried by the landing commit message; `puck sweep` signals for the camera template and the win slice; the content proofs from the debug world itself.
- **Composed play:** add checkmate/stalemate verdicts to `worlds/games/chess.puck` and prefix its row names so two chess instances (tabletop + text), two solitaire tables, and two-participant poker run concurrently in one world. *Check:* the debug world boots through `puck_world_start` with the shared chess package and the parlor package; their `*-tests.puck` scenarios reproduce; the three compositions run in one world, read through `puck_exec`.
- **Readable interaction:** see [below](#readable-interaction).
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
| 0. Research round | Readable combat and telegraphs in shipped games (Sekiro's deflect, Zelda's flurry rush, For Honor's guard, fighting-game frame data), prediction and rollback netcode (GGPO and successors), sub-tick input, and what determinism and fields make possible | A consensus, and this section revised from it |
| 1. Predicted sweep and frontier | The motion program's swept volume over a horizon and its frontier, in fixed point on the tick; the one derivation whose conservative box V2 reads | A swing's predicted volume contains every pose it reaches, across a run with feints, and two runs reproduce it |
| 2. First contact | The field-against-field first-contact query with time, angle and velocity, on the certified contact solver | Two blades meeting at known times and angles report them exactly, reproducibly |
| 3. Sub-tick presses | Press timing inside the command snapshot, replayed exactly | A recorded duel replays with identical grades |
| 4. The salle and the duel kit | The place, and the standard's duel kit with diegetic telegraphs | Two local seats duel; parry, evade and feint read from the blades alone |
| 5. Remote | Prediction and rollback, from step 0's design, on a remote seat's own-body prediction | A remote duel feels as fair as a local one at an authored latency |

## Population & content wave (behind job system & fundamentals)

- **Signal widening:** rewrite quarantined `four-corners-sharded` federation scenarios as `puck sweep` signals on `worlds/debug`, add binding-destination escalation witness (refusing non-privileged administrative verb bindings with control), and add live signals for WASM addon HUD+replay continuation, region-conditioned music, and movement/seam frame captures.
- **Frames envelope ratification:** one frame document shape (root, sibling, body-parented) with analytic interval proofs over angular speed, min feature size, mass ratio, kit speed envelopes, and symmetric adjacency overlap.
- **Neighbour tape & ghosts:** hoist neighbour-field derivation to delivery, tape per-tick neighbour records pinned at tick start, add read-only ghosts, and carry per-entity scale on `WorldSnapshot`.
- **Content wave:** port remaining missing experimental capabilities into `worlds/debug` modules (studio prologue, arena spawners/bosses, arcade hearth, plaza/market/dive/kart/jump places) and delete quarantined originals once successor signals exist. *Check:* every ported feature runs as a `puck sweep` signal or a `puck_world_start` capture.

## Dormant packages (after fundamentals)

- **Finder foundation, parties/matching & admission/release:** durable idempotent operation receipts, unembodied authenticated sessions, row-scoped group authority and consent outside authoring undo, pure bounded matcher over immutable snapshots (`Draft` -> `Active`), multi-source roster admission with `Puck.Attestation` proofs and OBO request-confined OAuth, verified at 1,000 queued participants / 250 active groups. *Checks:* the existing membership, role, mutation-outcome, authority-store, retirement, silo-lifecycle and checkpoint-codec laws hold as regressions with consent, session, durable-result and roster-survival cases added; a real-process `puck sweep` signal covers group authority, recipient consent, reload survival and qualified membership across two authenticated authorities, with dropped replies and a takeover while the old writer keeps running, and every denial has a successful control and an actor distinct from the target. Several authenticated clients form a party without coordinator bodies; last-place races, disconnect grace, voluntary leave and leadership transfer run through normal commands and UI; an independent exhaustive solver checks the matcher on small candidate sets. A real multi-process test with separate sources, lost prepare and commit replies, target and coordinator restarts and delayed stale proofs leaves no duplicate bodies, assignments or leaked capacity, and the load envelope (1,000 queued participants with 250 active groups; 25 accepted operations a second for 30 minutes with 100-a-second bursts; durable results p95 within 1 s and p99 within 3 s; a newly feasible request considered within 2 s; admission reopened within 60 s of a replacement host) is measured on a named SKU.
- **Federation wave & remainder:** provenance signing, bilateral duel/wager attestations, Orleans silo clustering past `Localhost` (`Puck.World.Silo`), cross-process tape verification, camera-projection portal clicks, per-viewport split-screen sessions, retry-safe cross-document write-back, real-RTT latency equalisation, and the gated ladder (extension-selected renderers, first-class sinks, screen-as-placement-facet, proximity co-location, Native AOT). *Check:* `four-corners-sharded` and its successors green under real separate authorities; the playthrough's replay tape reproduces the run elsewhere.
- **MCP local & remote surfaces:** add `Participant` profile over `WorldAgentBridge` (closed observe/act unions, per-binding ordered mutations, clean disconnect), dedicated document/recording/rule-cost tools on local MCP; add isolated parity runner jobs, approved source handles, Participant authority bindings and durable delegated mutations on remote HTTP MCP (`Puck.Mcp.Azure`), tested against a live Entra tenant. *Checks:* a Participant cannot reach exec, files, frame or tape by guessing tool names or changing profile arguments; grant and revoke, channel reorder, body reuse, observe denial, cancellation and saturation run against the real host, with the console available throughout. Each remote item is established against the real tenant and the deployed host: owner routing, live consent, reauthentication, durable-job restart, a lost ARM response, binding revocation and replay suppression (the Azure suite runs against scripted services today).
- **Housekeeping (last):** move `PlayerRoster` live server reads through a remote-default link query, wire real launcher self-update signature verification (`puck publish --sign`), normalize namespaces, and run the manual verification pass. *Check:* a signed release manifest verified by the launcher.

---

[Plans](README.md) · [Decisions](../decisions/play.md) · [Open items](open-items.md#next)
