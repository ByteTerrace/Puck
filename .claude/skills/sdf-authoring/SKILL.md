---
name: sdf-authoring
description: >-
  Use when authoring, modifying, or diagnosing puck.creation.v2 3D SDF creations:
  primitives, Prism profiles (Path, Convex, Polygon, Ellipse), Sweep curves,
  Superellipsoid, domain folds (symmetry, repeat, polar, wallpaper), CSG and
  seam blends, relief (cells, warps), panel/trims/detail, procedural rigs and IK
  effectors, runtime attachments and colorways, materials, paints, surface/math
  text, glass, flow, cel/ink shade programs, occlusion proxies, or bounded
  volumes. Do not use for .puck syntax and modules (use puck-dsl), engine/HLSL
  changes (use rendering), or running live captures (use world-operator).
---

# Authoring a Puck creation

## The creation frame

Author `puck.creation.v2` in engine coordinates: **+Y up, −Z forward, +X right** (`puck migrate frame` upgrades legacy v1). Text runs, face lights, and screens face local **+Z**—turn half a turn about Y to place on a creation's front.

- `SdfSolidPrimitive` / `SdfSolidGeometry` (`Puck.SignedDistance`) own unit shapes and effective scale clamps; `CreationCanonicalizer.Canonicalize` (`Puck.World.Authoring`) normalizes unit vectors (`2^-20`) and hashes canonical bytes into the creation pin (`prototypes[].hash`).
- Fine details contour no finer than `finestDetail` (default `2 mm` via `CreationDocument.FinestSpacing`, minimum `1 mm` for palm-scale fasteners/stalks; far views skip unresolvable detail). See [Authoring SDF scenes](../../../docs/rendering/sdf/authoring-scenes.md) and [Materials and primitives](../../../docs/rendering/sdf/materials-and-primitives.md).

## Choosing geometry

| Need | Use | Watch for |
|---|---|---|
| Bulk solids, bevels, ovals | `Box`, `Sphere`, `Capsule`, `Cylinder`, `Cone`, `RoundCone`, `Torus`, `Superellipsoid` | `Superellipsoid` (`exponent` 2–8, default 2) is 1-Lipschitz; `chamfer` conflicts with `rounding` on the same shape (`Box`/`Cylinder`/`Prism` only). |
| Tapered plates, emblems, curved ribbons | `Prism` + `taper` or `profile`: `RoundedRectangle`, `ChamferedRectangle`, `Polygon`, `Ellipse`, `Convex`, or curved **`Path`** | `Path` compiles fills (even/odd), variable-width `stroke`s, or polynomial `shear` up to 128 edges in `[-1, 1]^2` (`cornerRadius: 0`); `Polygon` and `Ellipse` are render-only for field contact. |
| Hair locks, cables, braided strands | `Sweep` (1–4 `strands`, `curve` `a`/`b`/`c`, `bulge`, `flare`, `twist`) | Curve coords are in creation units, so `scale` must be uniform; strong `flare` + `bulge` (>= `0.8`) can hole the bake—visually inspect captures. |
| Mirrored, gridded, tiled surfaces | `domain`: `symmetry`, `repeat`, `polar`, `wallpaper` | Keep repeated prototypes inside half their spacing on every repeated axis (`Repeat` skips neighbor cells); pass `origin` for off-center folds. |
| Panel lines, raised beads, cellular relief | `GrooveUnion`, `PipeUnion`, `cells` (`F1`, `F2MinusF1`) | Enforce `1 + amplitude * frequency * L <= 8` (`L=1` `F1`, `2` `F2MinusF1`); `cells` needs a closed solid and per-shape scope. |
| Multi-material seams, visual rivets | `panel`, `trims` (up to 4), `detail: true` | `Detail` omits shapes from all physics/solid colliders (cannot combine with `Panel`/`Trims` on one shape). |

Quick geometric traps:
- **Prism `taper` vs. `Cone`:** `taper` narrows a trapezoid top edge along its profile, never its shaft length; put a point on a shaft with a rotated `Cone`.
- **Symmetry offset sign:** Plane satisfies `dot(p, normal) = -offset` (a plane at `y = 0.99` with `+Y` normal takes `offset: -0.99`).
- **Quadratic Sweep sag:** Midpoint passes `(a + 2*b + c) / 4`; to sag by `d` from midpoint, move control `b` by `2*d`.
- **3D `Glyph` vs. backing:** Emboss proud (`Union`) or engrave (`Subtraction`), never flush coplanar (prevents Z-fighting speckles). See [Text and glyphs](../../../docs/rendering/sdf/text-and-glyphs.md).

## Scope and motion

- **Field-scope conflicts:** `panel`, `trims`, `cells`, `Dilate`, and `Onion` open a per-shape field scope (`PushField`/`PopField`); they are refused alongside `domain`, non-zero `Group`, or creation-wide `RequiresScope` (other shapes using non-`Union` blends, engraved text, or noise). Use a separate prototype when mixing incompatible scopes.
- **Contact vs. render admission:** Physics contact (`SdfFieldReading.Contact`) admits closed analytic shapes, `Convex`, `Path`, single-strand `Sweep`, `Twist`/`Bend`, and `CellDisplace`, while skipping `Detail`, `Panel`, `Trims`, `wallpaper`, `Polygon`/`Ellipse`, multi-strand `Sweep`, and render-only warps. Character looks never replace the body's collision kit.
- **Procedural rigs, IK effectors & runtime attachments:** Use `drivers`, `swings`, `slides`, `effectors` (`surface`/`body`/`state` + `plant` + `align`), `attachesTo`, `paletteAttach`, and `@<name>` `colors` (colorway-only attachments cost zero mesh bakes). Read [Rigs and attachments](references/rigs-and-attachments.md).
- **Materials, paints, glass, cel/ink & volumes:** Use shade-time `Paints` (max 32), surface/math `Text`, `Glass`, `Flow`, `worlds/standard/styles.puck`, `occlusion`, and presentation-only `volumes[]` (`flow` / `cloud`). Read [Materials and volumes](references/materials-and-volumes.md).

## Edit and inspect

```text
puck compile --validate <file>.puck
puck creation stats --world <file>.puck --prototype <id> [--choose <register>=<value>]
puck mesh audit --world <file>.puck [--choose <register>=<value>]
puck mesh preview <file>.puck --prototype <id>
```

For live iteration via [world-operator](../world-operator/SKILL.md): inspect rig poses with `body.rig`, attachment choices with `world.looks`, math text with `world.texts`, and occluders with `world.occluders`. Replace single fields live with `world.row.set creations <id> document.shapes[name=<shape>].<field> <json>`, read back with `world.row`, then wait for `world.wait residency 60` before capturing (edit source templates for permanent changes).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [puck-dsl](../puck-dsl/SKILL.md) | `.puck` grammar, `let`/`template`/`module`, and `PUCKnnn` compile errors. |
| [puck-world](../puck-world/SKILL.md) | World document sections, placements, kits, and client stamp emission. |
| [world-operator](../world-operator/SKILL.md) | Running Worlds, `puck look`, `puck motion`, and settled screenshot verification. |
| [rendering](../rendering/SKILL.md) | Field ISA, HLSL evaluation, mesh bake, and GPU shaders. |
| [physics](../physics/SKILL.md) | Body colliders, field contact admission, and motion kits. |
