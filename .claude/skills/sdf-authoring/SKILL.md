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
| Repeated ribs, fins or teeth | A bounded domain fold. A centered repeat produces an odd count along the repeated axis. |
| Seam following two solids | Groove or pipe blending. Inspect the composition scope before adding a separate cutter. |
| Stripe, lettering or animated surface wear | Palette paints and weathering. Use a render lane for live wear. Geometric erosion reads its lane at bake time. |

- A strong `flare` with `bulge` near one end can punch holes in the bake: `bulge: 0.8` holed where `0.6` baked whole. The validator accepts it, so look at a capture after raising either value.
- A symmetry plane satisfies `dot(p, normal) = -offset`. For a +Y normal and a plane at y = 0.99, use `offset: -0.99`.
- A sweep's quadratic curve passes `(a + 2*b + c)/4` at its middle: to sag by d from the endpoint midpoint, move `b` by 2d.

[Authoring scenes](../../../docs/rendering/sdf/handbook/authoring-scenes.md) and the [`.puck` language reference](../../../docs/reference/dsl.md) hold the document forms.

## Scope and motion

- A shape-local fold or relief needs the scope that owns its sample. When a creation-wide carve or blend already takes the containing scope, check the panel, trim and cells admission before combining them. Use an explicit group when the cut should affect only one collection of shapes.
- A shape parent carries its animated delta. A rest pose or scale edit needs separate edits to children's authored poses. Shapes sharing a motion owner can share a bake. Carving between separately moving owners needs the moving-blend path and its supported scope.
- Contact and render paths admit different details. Check the contact result for sweeps, trims, relief or a render-only fold before using a visual boundary for gameplay.
- Inspect each stamp's scopes and work. Moving a shape between detail tiers does not by itself reduce the admitted program size.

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
