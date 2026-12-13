# Building in play work list

This finite work list consolidates the remaining unbuilt work for declarative modeling authoring (`turn`, `relativeTo`, `anchors`, preview attribution), in-play construction and terrain editing on aims, and moving, player-placed, and cross-world portals. Items are ordered for landing within three streams with explicit cross-stream dependencies by item number. An item's number is its name: a landed item's section goes, and the rest keep theirs. Delete this file when the last item lands. A threshold marked *(proposed)* is an agent's estimate the owner has not confirmed: an agent working its item asks the owner to confirm or change it before treating it as the bar.

## Settled

- **Held modeling surfaces.** Remaining modeling edits to the default humanoid character and the swallow wait for pair sessions with the owner; automation only rewrites sources when the compiled output matches.
- **Symmetry stays a `side` template.** Symmetric limbs use templates parameterized over `side` rather than a new `mirror` language block; `ShapeDomainOp` domain folds stay for static symmetric detail.
- **Zero-runtime-cost author lowerings with `world.save` inverses.** Orientation helpers (`turn`, `turns`, `between`, `frame`, `yawPitchRoll`, `turned`), `relativeTo`, and named local `anchors` fold in `double` at compile time into plain canonical rows and either invert on `world.save` (`turn`, `yawPitchRoll`, `relativeTo`) or refuse by name.
- **One construction store and analytic contact.** In-play placements and terrain cuts/fills commit through the existing grant, command, document, and journal path with seat-local previews, quantized edits, bounded lattice invalidation for hard cuts/fills, and analytic contact (never `SdfFieldShapes.SampledRegion`). Ground shape deltas and surface-intent layers stay separated, and `TryGrade` is the single integer bounded-difference grading primitive in `Puck.Maths`.
- **Single-tile burial and aims-based construction.** Source tiles (`WorldPlacementStamper.SourceTilesOf`) refuse burial from their padded closing box alone (never reading neighbor tiers), modules snap via attachments and sockets (never voxel unions), and the in-play construction tool moves onto `worlds/standard/editor.puck` aims/marks so the C# `build.*` command tool is deleted.
- **Moving doors ride pooled bodies.** Openable, movable, and player-placed doors are pooled placements attached via `WorldPlacementAttach` over a shared latched table per tick, with relative-velocity sweeping in `WorldFaceRegion`, arbitrary two-way orientation pairs that smoothly right bodies and views, leased cross-world sockets owned independently by each authority, dynamic opener-identity destination opening built last, and slope-planted feet inside session scenes.

## What exists

- `DocumentBuiltins` and `DocumentVectors` already lower `rotate`, `compose`, `rotatePoint`, and `polarPoint`; `WorldDocumentMembers` canonicalizes `DocumentQuaternion` signs through `WorldDocumentRowDefaults.CanonicalizeRotation`; `MeshVisibility.Triangle`, `PuckMigrations` (`CreationFrameMigration`), and `CreationCommand` (`puck creation shape`) exist.
- `worlds/debug/labs/construction.puck` and `worlds/standard/editor.puck` (`aimPlace`, `aimMove`, `aimRemove`) exist alongside the legacy C# `build.*` pipeline (`WorldEditorCommandModule`, `WorldEditorEditQueue`, `WorldBuildTargets`, `WorldEditorSeats`). `WorldPlacementStamper.SourceTilesOf`, `SdfFieldEvaluator.ChartSlopeBounds`, `SdfHeightField`, `SdfSheetDisplacement`, and `WorldFieldsSection` exist.
- Static portals (`WorldPlacementPortal`, `WorldPortalClosures`, `WorldPortalGate`, `worlds/standard/agreement.puck`), static `WorldFaceCatalog`/`WorldFaceRegion`, `WorldAdjacencyContactField`, `WorldSceneProof`, `WorldRenderSettings.NestedRefresh`/`NestedViewQuality`, and `WorldSessionStampSource.Field` wiring (`WorldSessionSceneEmitter.QueryField`) exist; `worlds/gallery/portal-library.puck` and `worlds/debug/labs/portals.puck` isolate gallery mirrors while `WorldPortalStraddle` skips faces with `Routes`.

## Stream 1: Modeling authoring

### 1. Orientation builtins, frame rotation-sign normalization, `--frame` readout, and `world.save` inverses
- **Delivers:** `DocumentBuiltins` adds compile-time double-folded `turn`, `turns`, `between`, `frame`, `yawPitchRoll`, and `turned` (refusing degenerate axes or opposite vectors by name); `CreationCanonicalizer` normalizes `Frames` quaternion signs alongside shapes and runs; `puck creation shape --frame` prints local axes and thin-axis extents; and `WorldSourceSave` inverts `turn` and `yawPitchRoll` while refusing non-invertible builtins by name.
- **Done when:** Corpus pairs match literals/identity (`turn([0, 1, 0], 90)`, `turns`, `frame`, `yawPitchRoll`), `between(a, -a)` fails compilation by name, `puck creation shape --frame` prints each swallow wing's thin axis, and live edits to a `turn` shape save back into the call.
- **Touches:** `DocumentBuiltins`, `DocumentScalars`, `CreationCanonicalizer`, `CreationCommand`, `WorldDocumentRowDefaults`, `WorldSourceSave`, `WorldSourceEdits`.
- **After:** none.

### 2. Source-level `relativeTo` placement and `relative-placement` migration
- **Delivers:** Lowering consumes source-level `relativeTo: "<shape>"` across position, rotation, joint, swing pivots/axes, slide axes, and sweep curves using the named earlier shape's rest frame (never its scale); unconsumed `relativeTo` fails in `WorldDocumentMembers`; `WorldSourceSave` inverts edits back to the relative offset; and `PuckMigrations` registers `relative-placement`.
- **Done when:** `relative-placement` corpus pairs hold, `puck migrate relative-placement worlds/standard/avatar --check` compiles `worlds/standard/avatar/humanoid/unsuited.puck` arms and legs to the exact prior document (within declared tail float moves), and a live child edit saves back as a relative offset.
- **Touches:** `DocumentLowering`, `WorldDocumentMembers`, `WorldSourceSave`, `PuckMigrations`, `worlds/standard/avatar/humanoid/unsuited.puck`.
- **After:** 1.

### 3. Shape-attributed mesh preview compare
- **Delivers:** `puck mesh preview --against <dir>` compares baseline and current preview renders using `MeshVisibility` and the triangle-to-shape map to report changed pixels and every affected shape name per view before emitting captures.
- **Done when:** Laws prove an isolated single-shape edit reports only that shape, a blend-seam edit reports both shapes, and an unchanged source reports zero changes.
- **Touches:** `MeshPreviewCommand`, `MeshRaster`, `MeshVisibility`.
- **After:** none.

### 4. Named local frames (`anchors`)
- **Delivers:** Shapes and creations declare named local `anchors` blocks consumed by `relativeTo` (`"shape.anchor"`), `WorldPlacementAttach`, and editor snap, measure, and gizmo targets.
- **Done when:** A placement attached to a parametric family's anchor tracks family height changes with the exact hand-authored offset, and a shape placed via a named anchor compiles to the exact prior document.
- **Touches:** `DocumentLowering`, `WorldDocumentMembers`, `WorldPlacementAttach`, `CreationCanonicalizer`.
- **After:** 2.

## Stream 2: Construction and terrain editing in play

### 5. Exact integer bounded-difference grading primitive (`TryGrade`)
- **Delivers:** `Puck.Maths` provides `TryGrade` solving open-chain and ring height grading inside per-point cut/fill intervals and slope bounds via deterministic two-pass integer relaxation, shared by construction leveling and authored path generators.
- **Done when:** `Puck.Maths.Tests` laws verify feasible chains, rings, and infeasible interval refusals bit-identically against an independent constraint-graph oracle.
- **Touches:** `src/Puck.Maths/`, `tests/Puck.Maths.Tests/`.
- **After:** none.

### 6. Coarsest-tier sibling closing faces on terrain source tiles
- **Delivers:** `WorldPlacementStamper.SourceTilesOf` tiles contour closing faces shared with sibling tiles at each tile's coarsest tier while keeping fine exterior cells in the same mesh and certifying burial from the tile's padded field alone.
- **Done when:** `puck mesh audit` reports 0 open or non-manifold edges on `worlds/debug/labs/highland.puck` and `worlds/moon/moon.puck` source tiles, with cold-bake timing recorded on the RTX 4070 and RTX 2060.
- **Touches:** `WorldPlacementStamper`, `SdfSampledLattice`, `SdfDualContouring`, `SdfMeshPathBake`.
- **After:** bake-and-residency 12.

### 7. Rebuild construction tool on aims and delete legacy C# `build.*` tool
- **Delivers:** Construction moves onto `worlds/standard/editor.puck` aims (`aimPlace`, `aimMove`, `aimRemove`) with socket rest, mount, dig effects, refused preview tint, and Puck state cells, then deletes `WorldEditorCommandModule.Construction.cs`, `WorldEditorCommandModule.Pending.cs`, `WorldEditorEditQueue`, `WorldBuildTargets`, construction state in `WorldEditorSeats`, and the construction code in `WorldFramePresenter.Editor.cs`.
- **Done when:** Local and remote tests in `worlds/debug/labs/construction.puck` place modules on sockets/grids, dig and fill terrain, show refused tints and non-rigid placement ghosts cleanly, reject conflicting cross-seat undos, preserve exact replay hashes under `--reproduce`, and leave 0 remaining `build.*` verbs.
- **Touches:** `worlds/standard/editor.puck`, `worlds/standard/construction.puck`, `worlds/standard/contexts/construction.puck`, `worlds/debug/labs/construction.puck`, `WorldEditorCommandModule`, `WorldEditorEditQueue`, `WorldBuildTargets`, `WorldEditorSeats`, `WorldFramePresenter`.
- **After:** none.

### 8. Certified height-grid terrain producer unified with `WorldFieldsSection` and `SdfHeightField`
- **Delivers:** Source tiles certified single-crossing by `SdfFieldEvaluator.ChartSlopeBounds` publish displaced 2D height grids with hole masks unified with `WorldFieldsSection` and `SdfHeightField` (`SdfMeshDisplaced` path), deleting `SdfHeightField`'s baked column mesh while keeping analytic contact and exact height-grid cut/fill volume sums.
- **Done when:** Certified tiles on `worlds/debug/labs/highland.puck` and `worlds/moon/moon.puck` match contoured surface error on both Direct3D 12 and Vulkan with exact cut/fill volume conservation, 0 seam cracks beside uncertified contoured tiles, and reduced `worlds/moon/moon.puck` cold-bake time on the RTX 4070.
- **Touches:** `SdfFieldEvaluator`, `SdfMeshPathBake`, `SdfHeightField`, `SdfSheetDisplacement`, `WorldFieldsSection`, `WorldPlacementStamper`.
- **After:** 6, system-unification 2, system-unification 3.

### 9. Dirty-page lattice edit cache and certified interval cut/fill volumes
- **Delivers:** Hard cut/fill terrain edits update only overlapped pages in `SdfSampledLattice` keyed by ordered edit content (landing only when matched A/B/B/A runs beat narrowed whole-tile installs), and rules read exact interval-subdivision cut/fill volumes on general SDF edits.
- **Done when:** Matched A/B/B/A construction-lab runs on the RTX 4070 improve edit-to-first-presented-frame time over the narrowed whole-tile baseline with 0 seam errors and stale-job suppression across undo/restore, and interval-volume laws verify exact lower/upper bounds on cuts and fills.
- **Touches:** `SdfSampledLattice`, `SdfMeshPathBake`, `SdfFieldEvaluator`, `WorldSolidField`, `WorldRuleHost`.
- **After:** 7, bake-and-residency 11, system-unification 2, system-unification 3.

## Stream 3: Moving and player-placed portals

### 10. Latched moving door frames, relative velocity sweep, and open-door broadphase
- **Delivers:** Moving, state-bound, and `WorldPlacementAttach`-carried portals latch current and previous frames once per tick (removing the validator refusal on attached portals and fixing the defect where `WorldFaceCatalog` caches state-bound doors at their boot pose), sweep bodies in the door's moving frame carrying door-relative velocity, and query the body broadphase per open door instead of scanning all bodies against all doors.
- **Done when:** Server laws prove rule-posed, state-bound, and carrier-attached doors cross at updated frames, moving-door sweeps at three speeds cross once without tunneling and impart door velocity, carrier+door self-crossings are excluded, and closed door pools skip body scans.
- **Touches:** `WorldFaceCatalog`, `WorldFaceRegion`, `WorldBoundaryScan`, `WorldPlacementAttach`, `WorldDefinitionValidator`, `WorldBody`.
- **After:** none.

### 11. Arbitrary-orientation portal pairs and multi-door segment query walk
- **Delivers:** `WorldFrameIsometry` and `WorldBody.CrossInPlace` lift `PreservesWorldUp` on portals while re-splitting velocity and easing body attitude and view up after arbitrary crossings, and `WorldPopulation`'s composed contact/sight field walks bounded segment hops (`doors`) across open portals for contact, `$los`, directed surface queries, and tethers.
- **Done when:** A `puck test` world drops a body from a floor portal onto a wall portal: after the crossing its horizontal speed equals its fall speed before it within 1% *(proposed)*, its up and its camera's up come within 1° *(proposed)* of the destination's up inside 30 ticks *(proposed)*, and no tick turns either by more than 15° *(proposed)*. A ray, a `$los` query and a tether cross open portals up to the authored hop bound (`doors`) and stop at a closed door or gate, each asserted in the same world.
- **Touches:** `WorldFrameIsometry`, `WorldBody`, `WorldPopulation`, `IContactField`, `WorldSolidField`.
- **After:** 10.

### 12. `casts` rows, surface-fit placement, `pose` at cast, and solid surface traits
- **Delivers:** Authors declare `casts` rows (reading seat pointer rays or body facings, bounded by `doors` and optional rectangle fit), read `cast(...)` rule facts (hit, point, normal, distance, owning placement, fit with edge slide and overlap rejection), execute `pose` at a cast frame, and attach surface trait lists with world defaults onto `WorldSolid`.
- **Done when:** Fixed-point server tests place doors onto flat permitted panels via casts, slide partially hanging rectangles inside bounds, refuse invalid traits or overlapping open doors, and satisfy rule-work cost accounting.
- **Touches:** `WorldPointerRayCapture`, `IContactField`, `WorldSolid`, `WorldRuleHost`, `WorldCommand`.
- **After:** 11.

### 13. Standard door module, 5-station gallery portal room, straddling images, and navigation edges
- **Delivers:** `worlds/standard/doors.puck` provides the door pool, pair, socket, aim cast, and placing rules; the gallery painting wing adds the 5-station probe room; straddling bodies generate on-demand far-side physics/ledge contact images across moving glass; and `NavigationRuntime` exposes dynamic route edges through open door pairs.
- **Done when:** All 5 gallery probe stations (trait walls, multi-door corner beam, floor-to-wall catapult, moving panel crate toss, facing mirrors) pass in headless/live checks, straddling crates step cleanly across ledges inside open portals, and navigation routes update as doors open and close.
- **Touches:** `worlds/standard/doors.puck`, `worlds/gallery/`, `WorldPopulation`, `WorldAdjacencyContactField`, `NavigationRuntime`.
- **After:** 12.

### 14. Opener-bound moving doors, cross-world sockets/leases, and dynamic destination opening
- **Delivers:** Moving pooled doors support opener/party `WorldPortalGate` predicates, `linkPortal` offer/accept rules pose and lease sockets owned independently by each authority (tested single-process, two-process, and Azure), and the final step allows opening onto an authorized world address carried in identity facts while refusing unauthorized targets by name.
- **Done when:** Two-process and Azure lease tests survive source and destination restarts cleanly within lease deadlines, opener-only party gates admit/block travellers as authored, and unauthorized identity addresses refuse by name.
- **Touches:** `WorldPortalGate`, `WorldTransferEscrow`, `WorldRuleHost`, `WorldPeerHost`, `WorldAdmissionDoor`.
- **After:** 13.

### 15. Feet inside session scenes
- **Delivers:** Every session screen and portal drawing bodies invokes `WorldSessionSceneEmitter.QueryField` so `WorldSessionStampSource.Field` plants feet on slopes just like local scenes, with probe cost reported by `world.budget`.
- **Done when:** A character walking across a slope viewed inside an unseated portal and a session screen plants both feet identically to its home world on RTX 4070 captures, and `world.budget` reports per-scene probe cost.
- **Touches:** `WorldSessionSceneEmitter`, `WorldSessionStampSource`, `WorldFramePresenter`.
- **After:** none.

### 16. Static gallery portal routing, `portal.return`, federated library entries, reflected mirror crossing, and routed straddle clips
- **Delivers:** Level 3 gallery portals route to standalone labs through `worlds/gallery/portal-library.puck` with lab way-back frames and restored endless fall / linked pair; `portal.return [all]` returns travellers across machines via carried origin routes; `WorldFaceRoutes.Entries` expands dynamic federated hub members; `WorldFrameIsometry.MapVector`/`WorldBody.CrossInPlace` fix reflected mirror arrivals (confirmed defect); and `WorldPortalStraddle` derives per-route straddle clips instead of skipping routed faces (confirmed defect).
- **Done when:** Crossing from the world-link lab to the moon and running `portal.return` returns to the lab door, federated hub joins appear in portal panels on follow adoption, mirror crossings preserve reflected orientation, and a body straddling a routed portal is clipped on both sides on every tick it straddles, so no tick shows it whole on either side (asserted per tick in a `puck test` world).
- **Touches:** `worlds/gallery/portal-library.puck`, `worlds/debug/labs/portals.puck`, `WorldFaceRoutes`, `WorldFrameIsometry`, `WorldBody`, `WorldPortalStraddle`.
- **After:** none.

### 17. Combat yard portal sentries and player-placed moon portal
- **Delivers:** Gallery combat yard sentries sight and fire projectiles redirected through door pairs, and (once moon content receives owner go-ahead) a player places one portal on the valley floor and aims its counterpart onto the astronomical moon surface under cross-gravity rules where missing visitor socket grants refuse by name.
- **Done when:** In a `puck test` world a sentry sights a target only through a door pair and its projectile reaches the target through that pair (the hit asserted); a valley-to-moon player portal transfers a body, which takes the moon's gravity on the tick it arrives; and an ungranted moon refuses the second portal by name.
- **Touches:** `worlds/gallery/`, `worlds/moon/`, `worlds/standard/doors.puck`, `WorldPortalGate`.
- **After:** 14.

---

[Engine manual](../README.md) · [Bake and residency](bake-and-residency.md)
