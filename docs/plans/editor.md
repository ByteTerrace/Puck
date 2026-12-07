# Editor

In-world editing tools inside `Puck.World`: edits are grant-checked, journaled document mutations; selection, gizmos, camera, grid and measurements are per-seat presentation state; feel and bindings live in `worlds/standard/editor.puck`.

## Open packages

- **E1 follow-ups (from [modeling authoring](modeling-authoring.md)):** accept `.puck` expressions with units in `world.row.set`/`world.row.step` instead of raw JSON, and add `world.flip` over `CreationMirror`.
- **E2 — Selection & highlight (remainder):** add a segment-writing line primitive on `OverlayFrameBuilder` (`Editor` channel); add per-seat `world.select` (`pointer`, `id`, `add`, `toggle`, `clear`, `prototype`, `box`) and `world.selection` surviving reload and filling inspector `selection=`; draw oriented bounds/pivot highlight plus views-pass selection outline/tint; default editing verbs to active selection (and extend to creation shapes alongside placements).
- **E3 — Duplicate, delete, copy/paste, rename & measure:** bind `world.undo`/`world.redo` on a standard page; add atomic batch `world.duplicate`, `world.delete`, `world.copy`/`world.paste` (minting `GeneratedName` when unnamed), `world.rename` (rewriting all referencing rows so generated copies can save via E11), and two-hit `world.measure` with labelled overlay segment.
- **E4 — Debug views everywhere:** add next/previous stepping on `world.debug-view`; propagate debug mode to all session and routed residencies (`WorldScreenBinder.Device.Views.cs`/`Routed.cs`); add bindable `world.screen-lights`; add `lighting`, `albedo` and `shadow` modes in `DebugViewModes` + `frame/sdf-debug-modes.hlsli` / `debug/sdf-debug-views.hlsli`.
- **E6 — Explain & problems:** extend `WorldExplainPick` with renderer-backed visibility, light, shadow, probe and material contributions (naming the authored field or reporting `unavailable` — no CPU lighting duplicate); unify `world.problems`, pins, annotations (`AnnotationWriter`) and `world.goto <placement>`.
- **E7 — Gizmos & pointer dragging:** draw translate/rotate/uniform-scale gizmos via E2's line primitive with screen-space hit-testing, constrained ray-axis/plane drags, the snapped presentation ghost a drag shows (the seat preview `world.hold` draws: `WorldRigidAssets.SetPreviews`, landed by `WorldEditorPlacing`), single-mutation commit on release, right-click/Escape cancel, and gamepad drag; extend to creation shapes and named anchors (S5).
- **E8 — Editor camera:** implement the build-mode view-override camera (orbit, pan, dolly, fly, frame selection, pointer pivot, `ViewTransition` exit, `world.camera`, `world.view.camera`) reading the already-authored `editor.camera` feel in `worlds/standard/editor.puck` without moving any simulated body. Until it exists a seat building in third person without a pointer aims through the middle of its view, which passes through its own body: the landing, the preview and the cursor ring stand behind the body and are hidden by it (first person, or a pointer over the view, aims clear).
- **Placing follow-ups:** a preview for a creation the rigid catalog cannot copy (an animated or inhabited one, an authored mesh); a preview in a world the seat edits across an adjacency (it shows its grid there and no preview); a preview under one opacity is a screen-door, which shimmers under the temporal resolve (the standard authors a solid tinted one).
- **E12 — Shape gallery gaps:** add E2 placement-selection isolation; diagnose why GPU `world.slice` clips far-field distance ~0.13 m from `shape-capsule-xz` on D3D12 and verify on Vulkan; render live sampled slice plane in-world (no per-pixel field walk).
- **E13 — Carving & sampled bake:** grown into a feature of play, [construction](construction.md), which holds its design and order.
- **Time-travel remainder:** support checkpointing live coupled machine links, tape ordinary console machine operations while recording, and pin `content.insert` reads so re-driven tapes stay deterministic if folders change.

---

[Plans](README.md) · [Modeling authoring](modeling-authoring.md) · [Iteration](iteration.md) · [Open items](open-items.md#in-world-editing)
