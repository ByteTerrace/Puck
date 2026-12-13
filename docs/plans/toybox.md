# The toybox: the gallery's Wonderland floor

Level 1 of `worlds/gallery`: a colourful gaming floor where stairs and the lift shrink arriving players to tiny size so full-size entry becomes a puzzle using the flaw. What is built lives in [worlds/gallery/README.md](../../worlds/gallery/README.md).

## The owner's requirements

- **Arrival makes you small.** Every way onto level 1 (the four corner stairs, the lift, the tree's branches) shrinks
  you smoothly as you go in and grows you as you leave, and outside observers see the true size. The size that
  feels right is chosen by whimsy and player feel, tuned live.
- **No cheating.** Every other floor can be reached by jetpack; level 1 cannot (the lattice). The size puzzles can't
  be bypassed by flying, the lift or squeezing in at full size.
- **Full-size entry is a puzzle that involves the flaw.** The owner's direction: "our full size experiment should
  somehow involve walking through and exiting the flaw in some way ... entrances and exits to the flaw placed in key
  locations that allow a player to come up with the idea of becoming small, walking through the flaw, and then
  exploiting some mechanic to become big again in the toy floor. Make it intuitive so that the player really feels
  like they learned it naturally and on their own." Authors and debuggers get shortcuts to set the pass and their size.
- **The game stations:** twelve humble gaming decks on the floor, six in two-player arcade cabinets and six on
  televisions with proper consoles and controllers, all diegetic.
- **The rental stalls:** two opposite corners each rent out twelve humble gaming bricks and twelve advanced gaming
  bricks. The devices are finite, each one an individual object a later puzzle can name; renting only for now
  (take-home devices are later work). Handhelds must run efficiently at scale with proper scoping.
- **The central tree.** A giant, beautiful, natural tree grows at the hall's exact centre (tile (26, 14), bay 6 on the
  nave's centre row), its trunk taking at least the nine tiles a display's pad does, with two branches reaching each
  of levels 1 to 3. It is a diegetic tutorial: players learn they can climb it and walk its branches to other floors.
  The branches are "magical" too: the pair into level 1 shrinks a player like the stairs do.
- **Climbing at Breath of the Wild / Tears of the Kingdom quality or better.** A real climbing ability, not a
  walkable ramp: grabbing and climbing surfaces, with the feel, camera and animation that quality bar implies.

## Proposed: the flaw remembers your size

A proposal for the full-size puzzle. The owner kept it tabled: the flaw stays tabled and the level-3 wonder key stays free ([for the owner](owner.md#deferred)). It uses only mechanics a player has already met.

1. **The flaw imprints the size of whoever touches it.** Touching the flaw anywhere stores your current size in
   it, shown in its light as a glowing silhouette of you at that size, which follows you along the tube for a
   moment. Players meet this on level 0 at full size, before they know what it means.
2. **The flaw's openings fit only tiny bodies.** A player on level 1 finds an opening small enough to enter, and
   walks inside. Travelling inside the flaw keeps your size, so the first discovery is the escape: leaving the flaw
   on another floor while still tiny.
3. **An exit restores the imprint.** Leaving the flaw through an exit gives you back the size the flaw last stored
   for you. A player who imprinted at full size, then shrank on the stairs, entered the flaw and left by an exit on
   level 1 arrives full size inside the toybox.
4. **What teaches it:** the silhouette makes the stored size visible every time, and one exit near the stairs on
   level 0 restores a full-size player who is already full size, a harmless first exit. The insight is to imprint
   big, travel small and exit where you want to be big.

## Open work

- **Spiral stairs shrinking flights:** switchbacks walk end to end, but a body stalled ~1.1 m up the south-east spiral at size 0.65; walk it tangentially and fix the cause.
- **Rental stalls (`worlds/gallery/building/rentals.puck`):** defer `WorldMachineHost.CreateRunning` until `runsWhen` first holds instead of creating all 48 runtimes at install; gate rental rules on body size (like `worlds/standard/contexts/terminal.puck`'s `needs`) so small bodies cannot rent. The handheld rental kiosk on level 1 (`rental-counter`) is plain and badly placed: move it closer to the stairs and give it character.
- **Cartridge library & rack:**
  - Add a presentation-side title label filled from the machine host's library (so titles past shipped defaults show filenames rather than slot numbers without putting filenames in state/document).
  - Extend rack slots and handheld insertion to HGB/AGB (`cgb`/`dmg`/`agb` and `roms/hgb`, `roms/agb`) via per-body `contentBy`.
  - Add an on-screen library picker/eject menu on television sets using the presentation-side title list.
  - Review rack (bay 9) and console (0.9 m `+x`) placements on a walk/captures; show a blank label or refusal tone when a cartridge title is missing locally.
  - A World booted from a worktree finds only shipped homebrew, because `toyboxLibrary` reads the checkout's untracked `roms/`: make the local content folder one per-user setting every checkout reads.
- **The flaw & full-size entry puzzle (tabled by the owner, with the wonder key staying free):** build the hollow interior, tiny-body openings, exits and size-imprint mechanic (touching the flaw imprints your current size as a silhouette; entering tiny and leaving via an exit restores the imprinted full size inside level 1) to replace the free level-3 wonder key. The flaw itself is tabled (the owner's call): no floor in `worlds/gallery/building/layout.puck` enables the `flaw` module, and its route (`flawRoute`) and look stay authored. Picking it up: name `flaw` on a floor, judge it at night, and take the owner's direction on the route.
- [low] **Draw the carried wonder key again:** the owner removed it because it got in the way of shots and wants it back later, on a cord at the chest, lit (`rental-key-lit`) while on and dull (`rental-key`) while off, a body-attached placement per seat in `galleryRentals` (`worlds/gallery/building/rentals.puck`); git history holds the rows.
- **Barrier & wonder key look pass:** once the key is drawn again, inspect key chest offset/scale across body sizes, barrier glass from both sides, and off-state readability.
- **Central tree look & physics:** break up conical trunk grain into twisting streaks, give crown clusters leaf-level breakup/skylight, fix fork sweep offsets so leaf sprays connect cleanly, taper balcony branch tips, and diagnose why a body pressed against trunk bark fails to step up bark shelves.
- **Climbing.** The hold system and `climbAction` (`WorldBody.CommandOnFace`, `GuardHeldFace`, `HoldOwnsHeading`, `worlds/standard/player/actions.puck`) resolve climbability by precedence ([decision](../decisions/play.md#decided-here)), climbing a face so a route's holds guide the eye and hands rather than gate the climb ([the lab book](../../worlds/debug/labs/README.md#climbing)). Open:
  - A look pass on the avatar's climb and its camera: the `cling` pose, the hand and toe effectors and `wallFraming` (`worlds/standard/camera.puck`) are authored blind; its legs keep the air pose's tuck under the toe effectors; a mantle pose can read the `mantling` timer through a mirrored row; a wrap has no pose of its own.
  - Corners the wrap does not take: a wall thinner than the row's corner depth, a corner whose far face lies beyond the row's `reach`, and a top corner taken as whichever of mantle and wrap the command reaches first.
  - A kit-level trigger list: a kit's own binding for a channel replaces an imported one, so an avatar with its own `run` action must list the ability's fact triggers; a list of their own would let abilities compose.
  - The wheel per seat: `staminaGauge` mirrors one row for the world; several seats need a row keyed by body and a panel reading its seat's key, as `cameraOnWall` is.
  - Wet and icy surfaces as a grip class per material, and a rule that raises the drain on them.
  - A vault for walls between the body's step height and its waist.
  - Hands on holds: an effector target that seeks the nearest grip a world marks (a hold's placement, or a material with a grip class) within reach, so a route can be climbed as set.
  - The hall's wall and net have no scenario of their own: `climbing-wall-tests.puck` and `net-tests.puck` play the lab's copies; what only the hall adds (the doorway onto level 3, the panel in the toybox's lattice) is judged by the benchmark routes `climbing-wall` and `net-climb`.
  - The analytic cast's cost: each cast step reads every holdable collider; a world making everything holdable wants the holdable set behind `FixedColliderGrid`.

---

[Plans](README.md) · [Gallery README](../../worlds/gallery/README.md) · [Open items](open-items.md#next)
