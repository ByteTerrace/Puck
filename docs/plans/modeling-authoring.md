# Modeling authoring

Compiler lowerings and inspection tools that remove blind manual quaternion, sign-mirroring and absolute-coordinate arithmetic from SDF creation authoring. Every construct lowers to existing canonical shape rows at zero runtime cost and keeps a per-field inverse for `world.save` (or refuses by name). **Status:** language constructs wait for owner review ([open items](open-items.md#awaiting-the-owners-review)); Moth and swallow modeling stays held for a pair session.

## Proposed constructs & slices

1. **S1 — `mirror` block and `CreationMirror` (supersedes G16 if approved by owner).**
   - Add `CreationMirror.Mirror(ShapeDocument, axis)` as the single total classification of frame-bearing fields (mirroring position, quaternion `q_m`, extruded prism `q_m ⊗ j`, sweep curve points, shear odd terms, bump centre, twist/bend signs; refusing unsupported members like `warp`/`displace`/`cells`/`erode`/`panel`/`trims`/`jitter`/`wallpaper` by name with a new PUCK code, verified by `CreationMirrorLawTests`).
   - Add `mirror <x|y|z> as <name> [["a", "b"]] { }` lowered like a 2-step `for`, passing side 1 through `CreationMirror`, with `world.save` reflecting edits back through the inverse.
   - Verify with `mirror-block` corpus pairs and rewrite `worlds/debug/birds.puck` (reporting any hand-mirror discrepancies with `puck mesh preview` sheets).
2. **S2 — Rotation builtins & `--frame` readout (owns [S9](state-and-language.md#s9--the-authoring-consensus) wave 4 creation rotations).**
   - Add compile-time double-folded builtins (`turn`, `turns`, `between`, `frame`, `yawPitchRoll`, `turned`) in `DocumentBuiltins`, refusing zero axes / opposite vectors by name and canonicalizing via `WorldDocumentRowDefaults.CanonicalizeRotation`.
   - Extend quaternion sign canonicalization to text runs, placements and animation frames (`run-and-frame-rotation-sign`).
   - Add `puck creation shape --frame` printing local axes in creation-frame words and oriented half-extents (naming thin axes), plus `world.save` inverses for `turn` and `yawPitchRoll`.
3. **S3 — `relativeTo` placement & `relative-placement` migration.**
   - Consume source-level `relativeTo: "<shape>"` during lowering (composing position, rotation, joint, swing pivots/axes, slide axes and sweep curves through the named earlier shape's rest frame, never its scale); refuse unconsumed `relativeTo` in `WorldDocumentMembers`.
   - Add `world.save` rigid-frame inverse, `relative-placement` corpus pair, and `PuckMigrations` `relative-placement` rewrite (`puck migrate --check` on Moth arms/legs).
4. **S4 — Shape-attributed preview compare.** Add `puck mesh preview --against <dir>` using `MeshVisibility.Triangle` and the triangle-to-shape map to report changed pixels and every affected shape name per view before taking captures.
5. **S5 — Named frames (`anchors { }`).** Declare named local frames on shapes/creations usable by `relativeTo: "shape.anchor"`, `WorldPlacementAttach`, and [editor](editor.md) E3/E7 snap/measure/gizmo targets.

Remaining engine limits outside this memo: moving-blend material coordinates (open items), thin tips `< 1.5` cells ([bake detail](open-items.md#bake-detail)), true distance under non-uniform scale ([rendering](rendering.md#bake-quality)), and live `.puck` expression console input / `world.flip` / shape selection ([editor](editor.md)).

---

[Plans](README.md) · [Editor](editor.md) · [State and language](state-and-language.md) · [Open items](open-items.md#awaiting-the-owners-review)
