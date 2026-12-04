# The toybox: the gallery's Wonderland floor

Level 1 of `worlds/gallery`: a colourful gaming floor where stairs and the lift shrink arriving players to tiny size so full-size entry becomes a puzzle using the flaw. What is built lives in [worlds/gallery/README.md](../../worlds/gallery/README.md).

## Open work

- **Spiral stairs shrinking flights:** switchbacks walk end to end, but a body stalled ~1.1 m up the south-east spiral at size 0.65; walk it tangentially and fix the cause.
- **Rental stalls (`worlds/gallery/building/rentals.puck`):** defer `WorldMachineHost.CreateRunning` until `runsWhen` first holds instead of creating all 48 runtimes at install; gate rental rules on body size (like `worlds/standard/contexts/terminal.puck`'s `needs`) so small bodies cannot rent.
- **Cartridge library & rack:**
  - Add a presentation-side title label filled from the machine host's library (so titles past shipped defaults show filenames rather than slot numbers without putting filenames in state/document).
  - Extend rack slots and handheld insertion to HGB/AGB (`cgb`/`dmg`/`agb` and `roms/hgb`, `roms/agb`) via per-body `contentBy`.
  - Add an on-screen library picker/eject menu on television sets using the presentation-side title list.
  - Review rack (bay 9) and console (0.9 m `+x`) placements on a walk/captures; show a blank label or refusal tone when a cartridge title is missing locally.
- **The flaw & full-size entry puzzle (awaiting owner approval of proposal):** build the hollow interior, tiny-body openings, exits and size-imprint mechanic (touching the flaw imprints your current size as a silhouette; entering tiny and leaving via an exit restores the imprinted full size inside level 1) to replace the free level-3 wonder key.
- **Barrier & wonder key look pass:** inspect key chest offset/scale across body sizes, barrier glass from both sides, and off-state readability.
- **Central tree look & physics:** break up conical trunk grain into twisting streaks, give crown clusters leaf-level breakup/skylight, fix fork sweep offsets so leaf sprays connect cleanly, taper balcony branch tips, and diagnose why a body pressed against trunk bark fails to step up bark shelves.
- **Climbing.** The hold system and `climbAction` are built (`WorldBody.CommandOnFace`, `GuardHeldFace`, `HoldOwnsHeading`, `worlds/standard/player/actions.puck`), with climbability resolved by precedence ([decision](../decisions/play.md#decided-here)); the hold system climbs a face, so a route's holds guide the eye and hands rather than gate the climb ([the lab book](../../worlds/debug/labs/README.md#climbing)). Open:
  - A look pass on her climb and its camera: the `cling` pose, the hand and toe effectors and `wallFraming` (`worlds/standard/camera.puck`) are authored blind; her legs keep the air pose's tuck under the toe effectors; a mantle pose can read the `mantling` timer through a mirrored row; a wrap has no pose of its own.
  - Corners the wrap does not take: a wall thinner than the row's corner depth, a corner whose far face lies beyond the row's `reach`, and a top corner taken as whichever of mantle and wrap the command reaches first.
  - A kit-level trigger list: a kit's own binding for a channel replaces an imported one, so an avatar with its own `run` action must list the ability's fact triggers; a list of their own would let abilities compose.
  - The wheel per seat: `staminaGauge` mirrors one row for the world; several seats need a row keyed by body and a panel reading its seat's key, as `cameraOnWall` is.
  - Wet and icy surfaces as a grip class per material, and a rule that raises the drain on them.
  - A vault for walls between her step height and her waist.
  - Hands on holds: an effector target that seeks the nearest grip a world marks (a hold's placement, or a material with a grip class) within reach, so a route can be climbed as set.
  - The hall's wall and net have no scenario of their own: `climbing-wall-tests.puck` and `net-tests.puck` play the lab's copies; what only the hall adds (the doorway onto level 3, the panel in the toybox's lattice) is judged by the benchmark routes `climbing-wall` and `net-climb`.
  - The analytic cast's cost: each cast step reads every holdable collider; a world making everything holdable wants the holdable set behind `FixedColliderGrid`.

---

[Plans](README.md) · [Gallery README](../../worlds/gallery/README.md) · [Open items](open-items.md#next)
