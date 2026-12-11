# Editor

In-world editing tools inside `Puck.World`: edits are grant-checked, journaled document mutations; selection, gizmos, camera, grid and measurements are per-seat presentation state. Build mode is a Puck program (`worlds/standard/editor.puck`) over the engine's aims, aim facts, aim edits and marks ([Puck.World's build mode](../../src/Puck.World/README.md#build-mode)).

## Open packages

- **E1 follow-ups (from [modeling authoring](modeling-authoring.md)):** accept `.puck` expressions with units in `world.row.set`/`world.row.step` instead of raw JSON, and add `world.flip` over `CreationMirror`.
- **E2 — Selection & highlight (remainder):** draw the editor's lines on the `Editor` overlay channel through the segment primitive annotations already use (`OverlayFrameBuilder.WriteDiagnosticLine`); add per-seat `world.select` (`pointer`, `id`, `add`, `toggle`, `clear`, `prototype`, `box`) and `world.selection` surviving reload and filling inspector `selection=`; draw oriented bounds/pivot highlight plus views-pass selection outline/tint; default editing verbs to active selection (and extend to creation shapes alongside placements).
- **E3 — Duplicate, delete, copy/paste, rename & measure:** add atomic batch `world.duplicate`, `world.delete`, `world.copy`/`world.paste` (minting `GeneratedName` when unnamed), `world.rename` (rewriting all referencing rows so generated copies can save via E11), and two-hit `world.measure` with labelled overlay segment.
- **E4 — Debug views everywhere:** add previous stepping on `world.debug-view` beside its `next`; propagate debug mode to all session and routed residencies (`WorldScreenBinder.Device.Views.cs`/`Routed.cs`); add bindable `world.screen-lights`; add `lighting` and `albedo` modes in `DebugViewModes` + `frame/sdf-debug-modes.hlsli` / `debug/sdf-debug-views.hlsli` (`shadow` exists).
- **E6 — Explain & problems:** extend `WorldExplainPick` with renderer-backed visibility, light, shadow, probe and material contributions (naming the authored field or reporting `unavailable` — no CPU lighting duplicate); unify `world.problems`, pins, annotations (`AnnotationWriter`) and `world.goto <placement>`.
- **E7 — Gizmos & pointer dragging:** draw translate/rotate/uniform-scale gizmos through E2's editor lines with screen-space hit-testing, constrained ray-axis/plane drags, the snapped ghost a drag shows (an aim's landing, drawn by a `marks` ghost), single-mutation commit on release, right-click/Escape cancel, and gamepad drag; extend to creation shapes and named anchors (S5).
- **E8 — Editor camera:** an orbit, pan, dolly and fly camera for building, authored as a camera program (the standard's `build-view` framing rides over the shoulder and turns with the look; it neither pans nor flies) without moving any simulated body.
- **Placing follow-ups:** a landing clears a wall by the creation's material boxes (`WorldSocketMount.AddMaterial`), which are exact for a box, sphere or ellipsoid and a cube of twice the largest extent for every other primitive, so those stand off a wall by more than their shape (tighten the boxes, which the overlap rule shares); a landing rests a creation's origin on the floor, so one authored about its centre sinks by half; a ghost for a creation the rigid catalog cannot copy (an animated or inhabited one, an authored mesh); a ghost in a world the seat sees across an adjacency (it shows its lattice there and no ghost); a ghost under one opacity is a screen-door, which shimmers under the temporal resolve (the standard authors a solid tinted one).
- **Aims:** an aim names only an analytic static solid's placement; a moving solid, a solid-field world's surface (`WorldSolidField`) and a creation with no contact (the construction lab's free-placed block modules, whose contact comes with a socket mount) name none, so they cannot be picked, taken, removed or selected. An aim cell keyed by `$body` needs a table capacity (the standard's `buildSeats`), so a world past 128 building seats needs the standard's let raised. The pad page for pick, take and select is still to build (a trigger carries no press edge, so they need a chord page, and only remove has a pad button). The build page's label does not say when the seat may not edit; its ghost does.
- **Build rules' tick cost:** the rules whose gates read an aim fact (place, pick, remove, take, nudge) are judged every tick while a seat builds, because an aim fact declares no version (`WorldRuleHost.FactVersions` keeps a rule that reads one volatile); with one building seat the lab's rules cost 0.08 ms a tick against 0.02–0.03 ms without the tool (RTX 2060 desktop, settled, quiet). Judge such a gate only when its scheduled terms move (the press), reading the aim then, so building costs the authority nothing between presses.
- **The construction tool in Puck:** moving the `build.*` verbs onto aims is [construction](construction.md)'s step 2 ("The tool moves onto aims", the owner's ruling).
- **A placement edit's cost on the authority:** one `aimPlace`, `aimRemove`, `aimMove` or `world.undo` takes the full install, and its validation runs the whole `document` partition (rules, programs and binding overlays compiled again for one moved row). Narrowing that partition is [the authoring loop's step 5](iteration/authoring-loop.md); a placements-only install kind beside `WorldInstallKind.Presentation` is the other half.
- **E12 — Shape gallery gaps:** add E2 placement-selection isolation; diagnose why GPU `world.slice` clips far-field distance ~0.13 m from `shape-capsule-xz` on D3D12 and verify on Vulkan; draw the live slice plane from a sampled slice: `world.slice.live` draws it in-world today by evaluating the field at every pixel the plane covers (the field pass, `SdfFieldView`).
- **E13 — Carving & sampled bake:** grown into a feature of play, [construction](construction.md), which holds its design and order.
- **Time-travel remainder:** support checkpointing live coupled machine links, tape ordinary console machine operations while recording, and pin `content.insert` reads so re-driven tapes stay deterministic if folders change.

## Editing on an in-world screen

The owner's direction: edit on an in-world screen and see the change hot
reload. A specialist lane takes it after edit to running's invalidation
contract, pane focus and the in-world computer's programs.

- Record the code revision in replay tapes and checkpoints
  (`Puck.Abstractions.CodeRevision`); a replay or restore across a revision
  refuses with the reason.
- A rude edit resumes: checkpoint, rebuild, boot, restore.
- An editor program on the in-world computer talking to a language server:
  `.puck` first (`puck lsp`), then C# through a Roslyn server.
- Development only: editing C# runs arbitrary code, so it needs the SDK and an
  explicit grant to the owner's seat; published builds do not hot reload.
- A seat editing the world's own document is its operator:
  [decision 3a](disclosure.md#3a-a-declaration-is-judged-inside-a-scope-its-declarer-reads-whole)
  designs an `Operate` grant in place of the console's principal kind.
- The owner's direction for the display stations: a player molds their own
  shape with basic operations, an operation a cell keyed by the display (a
  scale, a second exhibit to blend or subtract and its amount) read by the
  display's own creation, the console gaining a reach per operation
  ([the gallery's displays](../../worlds/gallery/README.md#molding-a-shape-later)).

---

[Plans](README.md) · [Modeling authoring](modeling-authoring.md) · [Iteration](iteration.md) · [Open items](open-items.md#in-world-editing)
