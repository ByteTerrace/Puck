# Blends, folds, scopes, and the budget

## Blends

In static emission, `shapes[].blend` selects how a shape composes with
everything accumulated before it. Rigid bodies share that local geometry. In the articulated body path, ungrouped shapes
are emitted with default Union and zero smooth; put interacting shapes in
the same nonzero `group` to carry their authored blends and radii. Groups
also affect ordering and scope ownership; inspect both emission paths.

`shapes[].smooth` carries the radius for every family that takes one,
clamped to [0, 0.5]. A radius of 0 is the hard operator: the field graph admits
a zero smooth, cubic, chamfer, groove or pipe blend as its `Union`, `Intersection`
or `Subtraction` (`SdfFieldBlends.ZeroRadiusFormOf`), and every emitter decision
taken from a shape's blend (the creation-wide scope, a glass scope, a group's
bound) reads it the same way (`ShapeDocument.ComposedBlend`), so `smooth: 0`
draws, keys and bakes exactly as the hard blend does: a `ChamferUnion` at zero
does not scope the creation.

| Blend | Formula | Radius lane |
|---|---|---|
| `Union` | `min(a, b)` | — |
| `SmoothUnion` | polynomial smooth min | `smooth` |
| `Subtraction` | `max(a, −b)` | — |
| `Intersection` | `max(a, b)` — **against the whole accumulator**, not the previous shape | — |
| `Xor` | symmetric difference | — |
| `SmoothIntersection` | filleted intersection | `smooth` |
| `SmoothSubtraction` | filleted carve | `smooth` |
| `ChamferUnion` / `ChamferIntersection` / `ChamferSubtraction` | 45° bevel seam | `smooth` |
| `GrooveUnion` | `max(min(a,b), r − √(a²+b²))` — a round seam carved along the intersection curve | `smooth` |
| `PipeUnion` | `min(a, b, √(a²+b²) − r)` — a round bead along that curve | `smooth` |
| `GrooveSubtraction` | `max(a, −b, r − √(a²+b²))` | `smooth` |
| `PipeSubtraction` | `min(max(a,−b), √(a²+b²) − r)` | `smooth` |
| `CubicSmoothUnion` / `CubicSmoothIntersection` / `CubicSmoothSubtraction` | the cubic smooth min: `min(a, b) − (k/6)·h³`, `h = 1 − \|a − b\|/k` | `smooth` |

The smooth families blend over one band, where the operands lie within `smooth`
of each other. The quadratic (`SmoothUnion` and its siblings) is continuous in
slope only, so its seam's curvature steps at the band's edge and shows as a
crease under a highlight or through glass; the cubic is continuous in curvature
and sags a sixth of the radius at the seam rather than a quarter, so the same
`smooth` draws a slightly tighter fillet. Every rule this file states for a
smooth union, intersection or subtraction holds for its cubic sibling
(`SdfFieldBlends.SmoothFamilyOf`); kinds with unbounded support (exponential,
root, sigmoid) would never return the hard seam's answer exactly, which the
cull bounds and the bake's instance spheres rely on, so none is offered.

`StairsUnion`, `StairsSubtraction` and `Morph` compose only at a field-scope
pop, so a shape carrying one opens a scope of its own, inside its creation's
or group's scope too (`ShapeScope`), and composes at that pop: a stairs blend
climbs `steps` (1 to 64, default 4) over its `smooth` radius, which must be
above zero, and a morph blend takes a `morph { lane, from, to }` facet and
interpolates the field before the shape with the shape as the riding slot's
lane runs from `from` to `to` (a static placement reads the lane as zero). The
VM holds four scope levels, so a grouped shape of a text-bearing animated
creation can nest its shape scope inside the group and creation scopes. The
gallery's `shape-stairs-union`, `shape-stairs-subtraction` and `shape-morph`
show them.

A groove follows the two fields' intersection and can replace a separate cutter.
It does **not** restore panels, trims, or cells: groove and pipe blends require
the same creation-wide scope as subtraction. Both blend families are supported
by deterministic field contact; panel and trim shorthand is presentation only.

An `Intersection` annihilates every earlier non-overlapping shape, including a
ground plane, and its instance can never be culled by a sphere.

## Domain folds

`shapes[].domain` is up to four folds applied in creation space, after the
creation and placement frame and **before** the shape's own transform. A fold is
one shape drawn many times, not many shapes. In `.puck` each fold is a call in
the `domain` array, applied in order:

```puck
domain [
  symmetry(normal: [1, 0, 0])
  repeat(spacing: [0.1, 1, 1], limit: [2, 0, 0], origin: [-0.15, 0, 0])
]
```

`spacing`, `limit` and `origin` are per-axis vectors; a limit of 0 on an axis
leaves that axis unrepeated. `polar(count: 6, axis: Y)` and
`wallpaper(cell: [1, 1], group: P4M, materialStride: 1)` take the same call
form.

| `$type` | Fields | Contact geometry |
|---|---|---|
| `symmetry` | `normal`, `offset` | expands |
| `repeat` | `spacing`, `limit`, `origin` | only when `limit` is a whole number inside the copy budget; an absent limit is unbounded and does not expand |
| `polar` | `count`, `axis`, `mirror`, `materialStride`, `origin` | expands, one rigid copy per sector |
| `wallpaper` | `group` (a mirror group: PMM, P4M, P3M1 or P6M), `cell`, `limit`, `plane`, `materialStride` | **never — render only**; a solid row carrying one is refused by name |
| `jitter` | `spacing`, `amount` (peak-to-peak hashed displacement, under the least spacing), `seed`, `tumble` (0..1 of a half turn), `materialVariants`, `flavor` (White, Blue, Gaussian), `origin` | **never — render only**; a hashed copy per cell. Keep `amount / 2 + the shape's reach` under half the least spacing or the program refuses it at build |
| `logSphere` | `shellRatio` (above 1.05), `twist` (radians per shell about Z), `origin` | **never — render only**; a scaled copy per shell. Author the prototype a radius inside the shell `[1/√ratio, √ratio)` of the origin and clip the lattice with an intersection |

A wallpaper fold builds only through a group whose every cell wall and in-cell
seam is a mirror, so its field never reads past the nearest copy; the program
refuses the other thirteen groups by name. Content may cross the mirrors: the
field then reads short, which costs march steps but skips nothing. A square
group's `limit` is a whole number of cells; a hex group (P3M1, P6M) takes none,
since a hex lattice has no continuous clamp, so bound a hex wallpaper by
intersecting it with a bounding shape inside a field scope (`PushField`); the
instance's cull bound then composes through the blends (`SdfBoundAlgebra`), so
the clipped lattice is as cullable as its clipper, while the same lattice with a
shape unioned in has no bound and is never culled by radius. An absent repeat
limit is unbounded the same way. A `cell` is refused when its reciprocal exceeds 1e18.
Clip a kaleidoscope, a repeat or a jitter along its mirror planes or cell
walls (a box or a hexagonal prism whose faces are mirrors), never with a round
clip: a round wall meets some copy's face within a millimetre or two, and the
sliver between them is thinner than any bake cell, so the contour folds it into
a crease the audit reports as hundreds of turned triangles on the wall (the
gallery's hex wallpapers and clipped beads).

A fold is for repetition a view reads as one pattern (ribs, studs, a
lattice), not for clothing a form in small parts. A `jitter` lattice clipped to
a hull by an intersection cuts every copy that crosses the hull flush with it,
so the outline stays the hull's, and its copies fill the hull's whole depth. A
clump of 150 clipped leaf plates measured 343,000 triangles at its finest
level: the contour refines every thin plate, cut and crease toward the bake's
fine spacing whatever its size. Clothe a form in whole parts instead: a `for`
over points on it, each a shape posed to the surface (the standard's
`leafyClump`, `worlds/standard/foliage.puck`), in a creation of its own placed
once for each copy, so every copy draws the one baked mesh
([bake work and bytes](#bake-work-and-bytes)). A tilted flat plate still costs
its whole lattice at the finest level (the planar merge joins only faces whose
normals agree bit for bit, which a tilted face's do not), about five thousand
triangles a leaf of 0.25 by 0.4 m, and its coarser levels fall by half or so a
level, so count the parts: the triangles a view draws go with their number.

Mirror a part with a `symmetry` fold, never with a negative scale — negative
scale components are refused by name because emission reads magnitudes.

A symmetry plane satisfies `dot(p, normal) = -offset`: the shader tests
`dot(p, normal) + offset < 0`. For a +Y normal and author y = 0.99, use
`offset: -0.99`.

A bounded integer repeat spans `-limit..+limit`, giving `2*limit+1`
cells per repeated axis. A limit of 12 gives 25, not 12. Even counts need a
composition, such as two disjoint odd repeats, an odd repeat plus one endpoint,
or symmetry over a correctly positioned half-pattern. Preserve positions as
well as the count.

A polar fold centres its first sector on the folded shape's own position
about the axis (`SdfDomainOp.Polar.Subject`), so a shape authored at any angle
draws one copy per sector, as contact expands it; content wider than a sector
is still cut at the sector walls. A mirrored polar fold reflects across the
plane through the axis and the shape.

A repeat centres its middle cell on the shape's own position
(`SdfDomainOps.CentreOf`): `origin` (default the creation origin) only says
where the cell walls fall, half a spacing either side of it and every spacing
on, and the copies always sit at whole spacings from the shape, in render as
in contact. Each copy is still drawn only inside its own cell, so leave the
cell wide enough for the shape's extent on every repeated axis: a shape that
crosses its cell walls (a long diagonal in an axis-aligned lattice, a primitive
parked against a wall by its `origin`) draws as the slices of it each cell
holds. A strand set at an angle is a mirror fold whose mirrors lie along the
strands (a `wallpaper` P4M's diagonals), not a repeat of a rotated shape.
Fold origins and symmetry normals, like every other point, are in the
creation's frame.

A shape carrying folds may not also carry a swing or a slide, may not carry a
`panel`, may not be the reference of a trim, and may not be a chain bone: a fold
rides its parent's frame, never a solve or a swing of its own, and its fold
already owns the point, so a panel has no scope left to nest into.

That panel exclusion decides most budget questions, because folding repetition
and dropping panel copies are the two cheapest levers and they do not compose:
a panelled shape cannot be folded, so fold the unpanelled copies and leave the
panelled ones hand-placed.

## Panels and trims

Both are render-only detail that reuses a shape's own geometry.

`panel` is `{ inset, depth, material, face }`. It erodes a copy of the plate by
`inset`, then recesses it (positive `depth`, a subtraction) or raises it
(negative, a union) along `face`, which defaults to local +Z. `inset` may not
exceed the shape's smallest local half-extent; `|depth|` may not exceed the
eroded copy's full extent along the face.

`face` is normalized; null means +Z, and a zero-length face is refused by name.
`inset` and `depth` are creation units that the animated pool scales by the
placement. `ShapePanelDocument.Resolve` is the one derivation both emission paths
read, and the static probe reserves two chains per panelled shape
(`CreationStampEmitter.PerCopyInstanceCount`). The contact field never reads a
panel, so a panelled solid placement's collider is unchanged. A panel is refused
by name on a `Plane`. Verify with `ShapePanelLawTests`.

`trims` is up to four `{ shape, width, material, inset }`. Each re-reads an
**earlier** shape's primitive geometry and pose and lays a band of `width` along
it. The referenced shape may carry neither domain folds nor a group, because a
trim's copy could not follow either. Both the host copy and reference copy
rebuild fresh primitive/pose chains without warp operations. On a warped host
or reference, the trim can paint an unwarped ghost shell. Use unwarped shapes
for both sides when the band must follow the rendered surface.

## The three scope rules

The builder allows four levels of field scope. Creation shape and group emission
uses its shared-scope rules below; nested text, group and shape scopes fit without
flattening independent groups.

**1. A shape takes its own scope** when it carries any of `dilate`, `onion`,
`panel`, `flare`, `shear`, `bumps`, `erode`, or `cells`. Squashing a sphere or
ellipsoid never does: every ellipsoid is the 1-Lipschitz exponent-2
superellipsoid gauge, whatever its scale, a bound that never oversteps. The scope clamps that shape's Lipschitz factor onto
its own candidate. A hard field can clamp each shape at the blend. When a
smooth blend or relief reads the candidate's magnitude, its enclosing pop
owns the bound and all of the scope's members share the clamp. An unscoped
magnitude-reading field keeps a residual CPU query bound. Shorter steps can
affect convergence and the apparent hit threshold.

**2. A group takes one scope for all its members** when any member wants one.
The creation emitter does not lower `panel`, `trims`, or `cells` as grouped
members, so those combinations remain refused by name.

Static and contact emission read `group` too (`CreationStampEmitter.GroupRuns`):
an ungrouped shape composes where it stands, and a group composes at its first
member, its members in list order inside a scope of their own that unions into
the creation, so a `Subtraction` in a group carves only that group, on every
placement and in contact alike. A group whose members all hard-union takes no
scope, since its union is the same either way. `group "name" { … }` in a creation
names a group: every shape the block writes joins it unless it names its own,
and the creation numbers it above its highest numbered group
(`WorldDocumentMembers.NumberNamedGroups`). One creation with a group costs one
instance, bake group and draw where the split creations it replaces cost two,
and two encoded instructions more than their sum (the group's push and pop,
inside the creation scope a carve still opens).
Text-bearing pooled creations wrap those groups and their text in one outer
scope and one dynamic instance. Engraving therefore cuts the creation, never
another placement, and a group's cutter still affects only that group.

**3. Static emission takes a creation scope** when it has a `noise` facet, an
engraved text run, **or any shape blend outside `Union`, `SmoothUnion` and `CubicSmoothUnion`**.
The document admission rule uses that same predicate for all placements:
`panel`,
`trims`, and `cells` are refused on **every** shape in the creation.

A single `Subtraction`, groove, or pipe blend costs panels, trims, and cellular
relief throughout that creation. Keep `Union`/`SmoothUnion` and use `panel`,
use trims where admitted, or split prototypes. If already scoped, replace panel
shorthand with explicit cutters: they charge shapes, but require no extra depth.
Removing panel shorthand does not restore trims or cells while the outer
scope remains.

Warps (`flare`, `shear`, `bumps`, `erode`) accept the enclosing clamp;
`panel`, `trims`, and `cells` refuse by name when isolation is unavailable.
The silent part is admission, not inspection: `creation stats` reports
text-free static/pooled rest-pose scoped clamps, shared shape counts, and the
global step scale. `world.budget` reports the live program's scoped/shared
summary and worst clamp. Global scale 1 does not mean every scope is unit.
These are field bounds, not measured GPU timings; capture the running game to
judge appearance.

Erosion emits on both branches — the shape's own scope and the enclosing one —
so a shape inside a group or creation scope shares that pop's clamp rather than
losing the facet. What a static placement lacks is a lane to drive it: static,
animated, and attached registrations supply zero-valued lanes, so a static
erosion resolves at zero. Even on an inhabited placement erosion is baked: it
holds the lanes the bake read when the program last changed, so it cannot
follow live state ([render lanes](surface.md#render-lanes)).

## Bake work and bytes

Rigid creation copies share one local bake and palette, static placements of one prototype included: the gallery tree's canopy bakes one leafy clump for each colour family and draws it once a placement, each copy at the level of detail its own distance asks. Each live copy owns one root transform and one draw; articulated creations add only independently moving part slots. Storage grows from the live world, without a fixed registration or per-creation shape budget. Catalog geometry emits only for looks in use, with detail chosen by projected size. The actual render envelope, GPU draw/vertex counters, baked groups and resident bytes describe the cost. Scope depth is 4, screens are unbounded (a residency holds `SdfProgramBuilder.MaxScreenSurfaces` slots for the resident ones) and bounded volumes 64; representation overflow refuses explicitly.

Panels expand to two field shapes, trims add two operands each, and glyphs add one per visible character. These are bake work, reported by creation stats alongside program bytes. Actual mesh bytes are read from the running bake, never guessed from shape count.
