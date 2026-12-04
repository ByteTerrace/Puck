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
- **Climbing (folded from retired climbing plan):** wall-clinging, mantling, stamina/grip surface precedence (`collision.defaultHold` -> material/surface class -> `grip { holdable }`) and `worlds/debug/labs/climbing.puck` foundation exist. Remaining work to reach Breath of the Wild / Tears of the Kingdom feel:
  - Tune wall-jump, mantle-over-ledge, stamina-depletion slip/fall and climbing camera framing in a feel sitting on `worlds/debug/labs/climbing.puck`.
  - Add authored hand/foot surface-effector climbing rig clips and integrate climbing onto the gallery's central tree trunk and branches.
  - Verify overhang/convex-edge corner wrapping and remote-seat climbing prediction without jitter.

---

[Plans](README.md) · [Gallery README](../../worlds/gallery/README.md) · [Open items](open-items.md#next)
