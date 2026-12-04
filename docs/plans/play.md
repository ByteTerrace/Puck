# Play

Remaining gameplay, population, audio, finder, MCP and federation packages for the reference game in `worlds/debug`. Settled choices live in [play decisions](../decisions/play.md) and design in [the reference game design](../game/design.md). Most packages below stay dormant until the core fundamentals (frame bar, networking, composition, language) settle.

## Active / near-term packages

- **Playthrough substrate remainder:** remove the per-operand catalog walk and add `chance` level hidden operands.
- **The seat:** tune `worlds/standard/camera.puck` `chaseCamera` and per-mode values in an owner feel sitting; build touch-triggered win slice, navigation/equip facets, compile/install-time lowering of local `body:n` to `WorldEntityAddress`, and re-verify entity-addressable combat rules and elemental interactions.
- **Composed play:** add checkmate/stalemate verdicts to `worlds/games/chess.puck` and prefix its row names so two chess instances (tabletop + text), two solitaire tables, and two-participant poker run concurrently in one world.
- **Readable interaction (folded from retired plan):** build five steps for melee/combat readability — (1) predicted sweep & first-contact query along limb/motion arcs, (2) authored telegraph windows readable by targets and rules, (3) timed parry/block windows judged against incoming strikes, (4) hit-stop/recoil cues as authored state/presentation events, and (5) a combat yard probe exercising strikes, telegraphs and parries (consumed by [instrument play](instrument-play.md) after stage 5).
- **Audio remainder (`Puck.Audio`):** add a text-to-syllable-count producer for `VoiceBabbler.ComputeTriggerTicks`; place babble at live body positions; prove region-conditioned `music.transition` locally and over `--connect`; promote sole-coverage `experimental/scripts` checks (`mux-check.cs`, `audio-device.cs`, `audio-mix.cs`) into law tests or `puck` verbs.

## Population & content wave (behind job system & fundamentals)

- **Signal widening:** rewrite quarantined `four-corners-sharded` federation scenarios as `puck sweep` signals on `worlds/debug`, add binding-destination escalation witness (refusing non-privileged administrative verb bindings with control), and add live signals for WASM addon HUD+replay continuation, region-conditioned music, and movement/seam frame captures.
- **Frames envelope ratification:** one frame document shape (root, sibling, body-parented) with analytic interval proofs over angular speed, min feature size, mass ratio, kit speed envelopes, and symmetric adjacency overlap.
- **Neighbour tape & ghosts:** hoist neighbour-field derivation to delivery, tape per-tick neighbour records pinned at tick start, add read-only ghosts, and carry per-entity scale on `WorldSnapshot`.
- **Content wave:** port remaining missing experimental capabilities into `worlds/debug` modules (studio prologue, arena spawners/bosses, arcade hearth, plaza/market/dive/kart/jump places) and delete quarantined originals once successor signals exist.

## Dormant packages (after fundamentals)

- **Finder foundation, parties/matching & admission/release:** durable idempotent operation receipts, unembodied authenticated sessions, row-scoped group authority and consent outside authoring undo, pure bounded matcher over immutable snapshots (`Draft` -> `Active`), multi-source roster admission with `Puck.Attestation` proofs and OBO request-confined OAuth, verified at 1,000 queued participants / 250 active groups.
- **Federation wave & remainder:** provenance signing, bilateral duel/wager attestations, Orleans silo clustering past `Localhost` (`Puck.World.Silo`), cross-process tape verification, camera-projection portal clicks, per-viewport split-screen sessions, retry-safe cross-document write-back, real-RTT latency equalisation, and the gated ladder (extension-selected renderers, first-class sinks, screen-as-placement-facet, proximity co-location, Native AOT).
- **MCP local & remote surfaces:** add `Participant` profile over `WorldAgentBridge` (closed observe/act unions, per-binding ordered mutations, clean disconnect), dedicated document/recording/rule-cost tools on local MCP; add isolated parity runner jobs, approved source handles, Participant authority bindings and durable delegated mutations on remote HTTP MCP (`Puck.Mcp.Azure`), tested against a live Entra tenant.
- **Housekeeping (last):** move `PlayerRoster` live server reads through a remote-default link query, wire real launcher self-update signature verification (`puck publish --sign`), normalize namespaces, and run the manual verification pass.

---

[Plans](README.md) · [Decisions](../decisions/play.md) · [Open items](open-items.md#next)
