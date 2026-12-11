---
name: sdf-authoring
description: "Authors Puck SDF creations with primitives, profiles, blends, folds, rigs, materials and paints. Diagnoses shape scopes, contact refusals, and bake cost with creation stats. Grammar: puck-dsl."
---

# Authoring a Puck creation

## The creation frame

A creation's frame is up +Y, forward −Z and right +X. Follow `CreationDocument`, `ShapeDocument` and the creation vocabulary in `Puck.World.Transpiler` for admitted fields. Follow `CreationStampEmitter` and the contact builder for the limits. [Materials and primitives](../../../docs/rendering/sdf/reference/materials-and-primitives.md)

## Choosing geometry

| Shape or effect | Start with |
|---|---|
| Tapered slab, outline or fin | A profiled `Prism` and its taper. |
| Cable, horn or curved strand | A `Sweep` with a quadratic curve and uniform scale. Check contact separately. |
| Repeated ribs, fins or teeth | A `repeat` domain fold with inclusive integer `start` and `stop` per axis. The symmetric range `[-n, n]` makes `2n + 1` copies. Each copy is drawn only inside its own cell, so the shape must fit within half a spacing of its cell's centre on every axis with more than one cell; the validator refuses one that crosses a wall. Name the shape's position as the `origin` to centre the cells on it. |
| Seam following two solids | Groove or pipe blending. Inspect the composition scope before adding a separate cutter. |
| Stripe, lettering or animated surface wear | Palette paints and weathering. Use a render lane for live wear. Geometric erosion reads its lane at bake time. |

- A strong `flare` with `bulge` near one end can punch holes in the bake: `bulge: 0.8` holed where `0.6` baked whole. The validator accepts it, so look at a capture after raising either value.
- A `Prism`'s `taper` narrows its profile (a trapezoid's top edge), never its length: a point on the end of a shaft is a `Cone` (which runs along its own Y), turned as the shaft is.
- A palette paint with a `parent` is placed from that shape's middle, in its frame. One with none sits in the frame of the moving part it falls on, so a paint placed in the creation's frame on a rigged creation draws nothing: name the plate it rides.
- A symmetry plane satisfies `dot(p, normal) = -offset`. For a +Y normal and a plane at y = 0.99, use `offset: -0.99`.
- A sweep's quadratic curve passes `(a + 2*b + c)/4` at its middle: to sag by d from the endpoint midpoint, move `b` by 2d.
- A creation's small round or thin features bake no finer than its `finestDetail`, 2 mm when it authors none (`CreationDocument.FinestSpacing`). A palm-sized creation seen at palm scale authors 1 mm, the least, so a rivet or a stalk a few millimetres across contours round; a view too far to resolve the spacing never bakes it.

[Authoring scenes](../../../docs/rendering/sdf/handbook/authoring-scenes.md) and the [`.puck` language reference](../../../docs/reference/dsl.md) hold the document forms.

## Scope and motion

- A shape-local fold or relief needs the scope that owns its sample. When a creation-wide carve or blend already takes the containing scope, check the panel, trim and cells admission before combining them. Use an explicit group when the cut should affect only one collection of shapes.
- A shape parent carries its animated delta. A rest pose or scale edit needs separate edits to children's authored poses. Shapes sharing a motion owner can share a bake. Carving between separately moving owners needs the moving-blend path and its supported scope.
- Contact and render paths admit different details. Check the contact result for sweeps, trims, relief or a render-only fold before using a visual boundary for gameplay.
- Inspect each stamp's scopes and work. Moving a shape between detail tiers does not by itself reduce the admitted program size.

## Attachments

A look builds a body's creation at runtime from a base and the attachment rows (`attachesTo`) its `attachments` choices pick from body registers. `CreationAttachments.Compose` is the one composer, `CreationCanonicalizer.Validate(document, onto)` judges an attachment composed onto its base, `WorldDefinitionValidator.ValidateLookAttachments` proves every combination, `WorldPrototype.Compose` caches a composition by its inputs' hashes. The authority resolves each body's cases in `WorldPopulation.WearBody` beside its look selection and delivers them as `EntitySnapshot.Wears`; `WorldBodyStampCensus` (and the seam border, `WorldAdjacencySceneEmitter`) read them through `IWorldStampSource.Wears`, compose on a worker through `WorldLookCompositions` and hand the result to the form path. An attachment carries only shapes, drivers, volumes, frames and `paletteAttach`; it defines only slots its base marks `open`. Inspect one composition with `puck creation stats --prototype <base> --choose <register>=<value>`. [Attachments](../../../docs/rendering/sdf/handbook/authoring-scenes.md#attachments-compose-a-creation-at-runtime)

## Volumes

A creation's `volumes` are any number of bounded media: emissive `flow` media and `cloud` density volumes, lit by the scene. They are presentation only, with no field and no collider. `VolumeDocument` holds each field's meaning and default, and `CreationCanonicalizer.ValidateVolumes` refuses by name every value outside the table below, so a shipped creation never reaches the shader with a value it would clamp silently.

Every placement's and body's volumes are candidates for one frame's volume table of `SdfProgramBuilder.MaxVolumes` entries (`SdfWorldTables.HeldVolumesOf`). A volume whose `intensityLane` reads zero or below takes no entry, so smoke gated by damage and a flash gated by firing cost nothing until they show. When more are live than the table holds, it keeps the ones the views see nearest, a holder ranked as though nearer (`SdfMeshDemand.HeldShare`) so a crowd does not trade entries frame by frame, and the rest are not drawn. `world.budget` prints `volumes held/entries (idle, dropped)`.

A flow runs from its box's +Y face toward −Y (`SdfVolume`): turn the box so −Y points where the flame or smoke goes, and put its centre half the `axis` out from the mouth. A flow turned the other way runs back into the part it leaves and shows nothing.

| Field | Admitted | When absent |
|---|---|---|
| `kind` | `"flow"` or `"cloud"` | required |
| `position`, `rotation`, `halfExtent` | finite; `halfExtent` positive on every axis | required |
| `ramp` | 1 to 4 `{ density, color }` stops, density strictly increasing in [0, 1], color `#RRGGBB` | required |
| `parent` | the `name` of a shape in the same creation; the volume rides that shape's live frame, and its `position` and `rotation` are in that shape's frame (about its rest position) | the creation root |
| `axis` | > 0; flow only | 2 × `halfExtent.y` |
| `width` | > 0; a flow's radius at the mouth, a cloud's noise-cell size | `halfExtent.x` |
| `spread` | ≥ 0; flow only: the far end's radius as a share of `width` (0 tapers to a point, 1 a straight column, above 1 a widening cone) | 0 |
| `fade` | ≥ 0; flow only: density falls by the remaining axial share to this power (0 holds, 1 linear) | 1 |
| `noiseScale` | > 0; flow only: the noise-cell size, so a narrow jet stays continuous | `width` |
| `noiseDepth` | [0, 1]; flow only: the share of the density the noise modulates; below 1 the axis at the mouth reaches density 1, so the ramp's top stop draws a core | 1 |
| `speed` | finite; advection in creation units per second | `VolumeDocument.DefaultSpeed` |
| `seed` | uint | 0 |
| `steps` | `SdfVolume.MinSteps` to `SdfVolume.MaxSteps` | `VolumeDocument.DefaultSteps` |
| `intensity` | ≥ 0; nits per unit of path the ramp's colour emits at full density | `VolumeDocument.DefaultIntensity` |
| `extinction` | ≥ 0 | `VolumeDocument.DefaultExtinction` |
| `scatter` | [0, 1]; the share of extinction that scatters scene light toward the eye (0 shows only emission) | `SdfVolume.DefaultScatter` |
| `phase` | strictly between −1 and 1; the anisotropy of the scattered light | 0, alike every way |
| `pulseAmplitude` | [0, 1] | 0 |
| `pulseFrequency` | ≥ 0 | 0 |
| `intensityLane` | a render lane below `SdfLanes.Count`; its value scales the medium, and at zero or below the medium is not there | none: a gain of one |
| `enabled` | bool; a disabled volume is omitted from emission | true |
| `coverage` | [0, 1]; cloud only | 0.55 |
| `softness` | within `VolumeDocument.SoftnessDomain`; cloud only | 0.18 |

## Edit and inspect

Run `puck creation stats --world <file>.puck --prototype <id>` to inspect emitted shapes, scopes, contact and bake work. Run `puck compile --validate <file>.puck` for document admission. Use `puck mesh preview` for standalone geometry.

In a live run, `world.row.set creations <id> document.shapes[name=<shape>].<field> <json>` replaces the whole field. Read it back with `world.row`, then wait for completion and residency before capturing. For a generated row edit, change the template or loop in source so the change survives reload. [World run procedures](../puck-world/references/running.md)

## Route adjacent work

| Skill | For |
|---|---|
| [puck-dsl](../puck-dsl/SKILL.md) | Grammar, modules and compile diagnostics. |
| [puck-world](../puck-world/SKILL.md) | Placement, live edits and authoring sections. |
| [rendering](../rendering/SKILL.md) | Field ISA, shader behavior and mesh bake. |
| [physics](../physics/SKILL.md) | Contact providers and collision semantics. |
