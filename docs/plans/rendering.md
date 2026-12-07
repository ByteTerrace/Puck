# Rendering

Remaining rendering packages, colour-conversion remainders, sky vocabulary, wallpaper-fold bounds and deferred hardware observations. Settled design lives in [rendering decisions](../decisions/rendering.md) and [the frame handbook](../rendering/sdf/handbook/frame-rendering.md).

## The RTX 2060's frame

Measure the prewarmed player build on the RTX 2060 at 1920×1080 (`table=rtx2060`, both backends, local and hosted authority) over the gallery benchmark route, reading `world.device-profile`, `world.quality`, `world.iteration`, `host.frames`, `world.gpu-timing`, `world.rates`, `host.memory` and a `gc-verbose` trace. Check: the reading names the device, size, backend, topology and the table it ran, and the Direct3D 12 boot shades through its prepared kernels with no shader compiler on the machine (`PreparedShaderBindings`), not through the interpreter. Then attribute and cut the passes the reading names:

1. **Views pass:** capture register count, spills, occupancy and light walk alongside `surface` on the 2060, and read how many tiles the high tier's quarter rate takes (`views-bins`' `no-program-quarter` and `program-quarter` rows, [frame budget](frame-budget.md#the-views-pass-shades-still-tiles-at-quarter-rate)).
2. **Resolve pass:** capture before changing; only build a compact render-resolution views-epilogue record (read via a 12×12 shared tile) if the capture shows live registers / per-output-pixel memory ops as the limiter rather than bandwidth. Check: the capture names the limiter; then the same route reads fewer loads for each output pixel and the resolve pass is no slower, with the history identity and motion vectors unchanged.
3. **Shadows:** verify `world.residency` shadow GPU time stays under 2 ms/frame and `shadow-<entry>.static`/`.live` redraw only on light turn, cell cross or motion. Check, on the 4070 then the 2060: whole redraws (`shadow-<entry>.static`) come only at the light's turn tolerance, cell crossings and static changes, and rectangle redraws (`.live`) only while something moves; a body walking under the far entry casts a shadow that keeps up at the authored rate; a sliced redraw shows no partly drawn layer in motion; secondary views draw no shadow pass.

## Open packages

- **P14 — SDF pass package:** keep read-only package mesh caches separate from per-version writable install caches; fix scaled-primitive true-distance evaluation so non-uniformly scaled cutters do not fray surfaces ([decision](../decisions/engine-design.md#a-scaled-primitive-keeps-its-authored-surface-at-a-true-distance); [the design](#a-true-distance-under-a-non-uniform-scale) below); cells the lattice cannot resolve follow [the contour rule](#the-contour-rule-for-cells-the-lattice-cannot-resolve); complete remaining bake quality, glass and routed-world checks in [open items](open-items.md#bake-detail).
- **Colour conversion remainder:**
  - *Incident exposure meter:* carry arriving light (`sdfLocalAdaptationGain`'s `incoming`) from views to an authored incident-metering mode (image metering stays neutral default) so snow and rock under the same sun settle within 0.1 EV. Check: a view filled with the glacier's snow and one filled with the wall's rock under the same sun settle on one EV within a tenth of a stop, and the snow reads above sRGB 230 in both while the rock keeps its own value.
  - *Enforce image-encoding joins:* add nits scale and applied exposure to `ImageColorEncoding` and refuse mismatched joins between linear-light windows and working-image consumers by name. Check: a document whose display screen films a `Window`-projection session is refused.
  - *Decode remaining constants:* decode working-image sky `disc`/`panorama` sources and display-referred constants (the preview tint, unbound screen glass and curvature ink in `passes/sdf-light-stage.hlsli`; the editor grid's colours in `shade/sdf-grid.hlsli`).
  - *Verify across all view paths:* 18% grey card reads 118 ±3 codes across single, split, filmed screen, pane, bloomed and window views.
- **P15 — Temporal reconstruction:** scale jitter period (`SdfWorldPackage.TemporalPeriod`) with squared render-scale ratio (~14 at 0.75) instead of fixed 8 (check: at 0.75 a pan across thin geometry shows no more shimmer than at full scale, and the history weight a pixel saturates at follows the period); emit an ink lock bit from views ([ink](ink.md); check: a moving ink line holds its width without crawl); pair with [temporal packet](open-items.md#temporal-shimmer-and-cadence-flicker).
- **P18 — Sky and atmosphere:**
  - *Celestial bodies (`render.sky.bodies`):* discs, crescents and rings bound to named lights and illuminated by other bodies; delete sun-specific fallbacks (`WorldRenderSkyLayer.Disc`, `SdfSkyDisc.Light`, `worldSunDirection`, `SdfSunDirection`, `DefaultSunDirection`) once migrated. Check: two moving bodies light one another and their named lights cast the expected cascade shadows in the debug world, with stable identities through a reorder.
  - *Infinity views:* verify `sky-portal` rotation-only projection and angular-rect rendering, enforce the infinity-view admission cap with named refusal and `world.budget` visibility, and verify live external sources against capture fill.
- **P19 — Wallpaper-fold neighbour bounds:** extend `SdfWallpaperFold` beyond the 4 continuous groups (`PMM`, `P4M`, `P3M1`, `P6M`) to all 17 groups by storing tight neighbour-content tile boxes in a side table and certifying CPU queries and bake lattices across cell walls and sector seams. Done when all seventeen groups accept off-centre prototypes, CPU distance and region-query results agree with explicit neighbouring copies, and bake samples and contours stay correct across cell walls and sector seams, on both backends in the debug gallery.
- **P20 — Visibility observations:** isolate the 1-code lit difference between frustum and occlusion culling; observe VRR at 60+ Hz (`world.target vrr`, `world.rates`); make `WorldViewGraphHost.Rates` rate camera views filmed onto in-world screens by their glass size as session views already do.
- **P21 — A program's gloss before views:** the reflection pass and the rate survey read a material's glossiest envelope, bounded over its program, instead of its row ([the design](#p21-a-programs-gloss-reaches-the-passes-before-views)).
- **P22 — Light in the air:** one function lights a point in the air through its lights' shadows, for particles and every sample of a bounded medium ([the design](#p22-light-arriving-at-a-point-in-the-air)).
- **P23 — Generated particles:** a streak spreads a drop's light over its path; the tiers set the particle budget and the particle light's scale; a drip line turns and lands under its cover ([the design](#p23-generated-particles)).
- **P24 — Rain shelter:** a depth entry along the rain's way replaces the ground window for landing, a surface's shelter, drips and the listener ([the design](#p24-rain-shelter-along-the-way-the-rain-falls)).
## P14: bake quality

### The contour rule for cells the lattice cannot resolve

This is gap 7 of [the engine gaps](open-items.md#the-engine-gaps),
and [the bake detail packet](open-items.md#bake-detail) holds the exhibits and
groups that wait on it.

**A feature thinner than a bake
cell is lost or faceted.** The count is in: `puck mesh audit --cpu` prints
each failing shape's defect class (vertex off the surface at a crease,
sliver beside a crease, face narrower than the cell, or thin tip stopping
short) and whether its cell was flagged for finer sampling
(`SdfSampledLattice.Refine`). The failing cells of the blend exhibits and
nearly all of the Moth's were flagged and measured, so the fix is the
contour rule, not a trigger (`SdfContour.Weld`, `SdfMeshMaterialCut.Boundary`,
`SdfMeshPathBake.FactorOf` and `SdfMeshPathBake.ThinSplit` handle near-crease
welding, crease material boundaries, floor refinement and broad thin sheets).
Still open, each read in the exhibit's own vertices: the junction
where a groove's lips meet a box edge (`shape-groove-union`) and where a
rounded rim fades into a sharp edge (`shape-smooth-subtraction`), where the
field check moves solved vertices up to half a cell or refuses a kinked one;
the Moth's shin blades; and closed thin sheets (the lawn's blades,
the swallow's streamers), whose rims fold against a field the closing
deliberately thickens. A crossing whose gradient blends two faces
contributing no plane, and a sub-cell face closing to one crease, are the
steps left for those.

The Moth's boots are the worst case of the second: two faces that meet at a
shallow angle, so the air between them thins below the fine cell along a line.
The heel housing sits in the clearance pocket off the pocket's axis
(`bootJetClearance` and `heelHousing` in `legs-c.puck` share the nozzle's 14°
turn but are placed apart in creation Z, which puts their axes 2.9 mm apart),
so the 2 mm clearance closes to nothing round each end of the stadium. A
minimal world reproduces it: a block cut by a stadium pocket, with a stadium
housing unioned into it 2.9 mm off the pocket's axis, turned off the lattice
axes as the boot's is, and, more mildly, a ball resting on a slab. The contour
now keeps such a gap manifold and closes it where the lattice catches it on a
face diagonal ([mesh bake](../rendering/sdf/handbook/sampled-fields.md#the-mesh-bake-samples-what-it-hashed)),
and places a cell's vertex at the line fitted to the two walls that close in
it (`ClosingPoint`). A gap whose intersection lies beyond the cell gets a
line on the midplane of the gap. The CPU audit reports crossings covered
only by the discarded air surface as `closed`.
What remains of the case:
- The remaining reversals are measured on both the unturned and turned wedge
  and on the boots. The weld holds the closing-line vertices as it holds the
  vertices of a crease.
- Closing in the lattice, as `SdfSampledLattice.CloseSheets` closes a thin
  sheet, was measured and does not help: the closing line still contours as
  teeth, because the crossings beside it keep the field's planes, and a ball
  on a slab regresses to uncovered crossings and non-manifold edges.
- *Whole-world stored-mesh audit check:* audit every stored mesh of the
  world at the tier each group was stored at on both backends (fixing the
  tier-0 audit gap the packet records). Count groups the audit cannot judge
  (glyphs and sampled regions) and unsampled groups apart from passed
  groups. Require no defect class worse than before, zero wrongly facing
  triangles on the fourteen blend exhibits, every audited group non-empty,
  `open` and `uncovered` no higher than before, blend seams and the Moth's
  rim captured in motion from failing sides, and cold-bake time reported
  beside each fix. State the audit's blind spot: it samples around the
  output mesh box, so vanished parts are caught only by authored-bounds
  deviation ([virtual geometry](virtual-geometry.md#one-error-budget-along-one-chain), step 3).
  The fourteen exhibits are not enough because the rule reaches every
  bake: an earlier attempt that narrowed the lattice along one axis was
  worse over the whole world, and an empty or missing patch also lowers
  the wrongly-facing count. Whether the rule holds where a surface folds
  or a feature disappears is evidence Puck produces itself: no source
  covers those, or two creases in one cell (Ju and others chose their
  singular-value cut-off by experiment, which says nothing for or against
  dropping a blended gradient's plane; Schaefer and others note a manifold
  criterion "may still contain intersecting polygons"). Not checked: that
  the refinement takes the finest split that fits and is never skipped
  silently (a reviewer's reading).

### A true distance under a non-uniform scale

This is the design for [gap 11](open-items.md#the-engine-gaps), revised after its adversarial review: what the
gap is in the code, the two exhibits and the reading each fails, the contract
a solve answers to, the solve for each primitive, why its interval holds the
distance, where it stops, the build order with a check for each step, and
where each of the review's findings is closed.

**What the gap is.** `SdfSolidGeometry.AppendScaledPrimitive` spells a scale
into a primitive's own dimensions wherever a closed form exists. A cone or
torus whose X and Z scales differ, and a round cone under any uneven scale,
have none and fall to its last arm, a `Scale` instruction over the unit
shape. A capsule whose X and Z scales differ elongates the exponent-2 gauge of
`SdfSolidGeometry.CapsuleRadii` along its segment
([the decision](../decisions/engine-design.md#a-scaled-primitive-keeps-its-authored-surface-at-a-true-distance)). That instruction evaluates `f(p / s) * min(s)`
(`SdfProgramBuilder.Scale`): zero on the authored surface, and between
`min(s) / max(s)` and one times the distance everywhere else
(`SdfProgram.InstanceDistanceGain`). The fixed-point evaluator refuses it for
contact.

A stretched sphere or ellipsoid is in the same position. It lowers to the
exponent-2 superellipsoid gauge, `(|p / r| - 1) * min(r)`, which is a bound
with the same gain: the gallery's `shape-ellipsoid-xyz` reads
`distance=bound gain=0.366`. The lake's bowl is one (`terrainBasin`, radii 46,
17 and 46 m, so a gain of 0.37). The ellipsoid is therefore the first solve
here, and the capsule and the round cone are built from it.

**The two effects, measured.** Two exhibits end the gallery's stretched row.
Each presses a capsule, a cone and a torus, scaled apart in X and Z, half way
into a slab's face. `puck creation shape` reads the three as bounds with gains
0.313, 0.25 and 0.471.

| Effect | Exhibit | Reading that fails | The same reading with exact cutters |
|---|---|---|---|
| The distances a smooth blend reads away from the surface | `shape-stretch-smooth`, cut at a 0.04 m radius | The fillet bends the slab's face out to 96 to 128 mm from the capsule's rim, 104 to 160 mm from the cone's and 40 to 85 mm from the torus's, where the author wrote 40 mm all round. `puck mesh audit --cpu` reads `field slope deficit` over the threshold on 4177 of 76778 triangles, with 10 folds and 3 flipped triangles | Deficit over the threshold on none, no fold, no flip |
| Defects in a hard cut's contour | `shape-stretch-cut` | `puck mesh audit --cpu` reads 6 folds, 1 flipped triangle and 1263 of 45817 faces flagged for turning from the field's gradient, its worst clusters all along the three rims, and the deficit over the threshold on 8358 triangles | No fold, no flip, 300 of 19476 faces flagged |

The fillet's reach is the true distance from the rim at which the cutter's
field reads the blend radius, computed from the kernel's formulas and a
brute-force closest point in double precision. The control column is the same
exhibit with each cutter's X and Z made equal, so every cutter takes an exact
lowering: its rims are other curves, so it shows what an exact cutter leaves,
not what these cutters will read. In both, 99 in 100 of the hard cut's
vertices lie within half a millimetre of the field's surface, which is why
the two effects are apart: a bound keeps a hard cut's surface and frays only
its rim, and moves a smooth cut's surface itself.

**What exists.** One closest-point solve serves both interpreters: the root
specified below, `FixedEllipsoidProjection` in fixed point (a side, an
interval and a scalar read from it) and `sdfEllipse2D` in
`field/sdf-ellipse.hlsli` in float, with the ellipse as its two-term caller.
`EllipseDistanceLawTests` and `EllipsoidProjectionLawTests` hold it to
double-precision references for two and three terms. It is what makes an
elliptic cylinder, a torus stretched in Y alone, a revolved ellipse and a
spheroid exact, the spheroid's contact lowering included, and
`SdfProgramBuilder.Ellipse` keeps both radii as authored. The fixed-point
root solves lengths up to 2^31 raws (32,768 m) directly and a larger shape
or point scaled down by a power of two, its interval widened by that move.

The sweep searches its curve by samples and golden-section rounds with no
bound on what it missed. The reach certificates behind the cull tables
(`SdfFieldEvaluator`) admit a `Scale` only when it is uniform. The bake
searches each crossing along its lattice edge and reads a value as a distance
only over the gradient's length (`SdfSampledLattice.PassesBetween`), which is
why a hard cut survives a bound as well as it does. Nothing projects onto a
triaxial ellipsoid, a cone or a torus.

**Options weighed.**

| Option | What it gives | Why it is or is not taken |
|---|---|---|
| Reduce each primitive to bracketed roots of one variable, each answering an interval | The distance on both sides, with an interval that holds whatever the search did | Taken. The ellipsoid's reduction is published; the cone's and the torus's are derived below and checked against brute force and the review's counterexamples |
| Newton on the surface's two parameters, with a bound afterwards | A nearby surface point quickly | The point is only an upper bound. Outside a convex shape a lower bound exists (claim 1), inside none does, so it cannot answer a cutter's inside |
| A union of exact pieces (an elliptic cylinder and two ellipsoids for the capsule) | The distance outside | Inside a union the field is the depth in one piece, which is a bound again, and a cutter is read inside |
| Divide the bound by its gradient's length | The distance to first order at the surface | It has no bound away from the surface, where a blend reads it. The bake already does this where it helps |
| Resample the shape into a sampled region | A distance as fine as its cell | Memory for each stretched shape, and exact nowhere |

Refusing such scales or changing the surface is ruled out by
[the decision](../decisions/engine-design.md#a-scaled-primitive-keeps-its-authored-surface-at-a-true-distance).

**The contract.** A solve answers three things about the point it was asked,
and consumers rely on these, not on a scalar being the distance.

- *A side.* Outside, inside or on the surface, from the shape's own implicit
  test at the query point (for an ellipsoid, `sum((p_i / e_i)^2)` against
  one). The root search never decides it. In fixed point the test is rounded
  both ways, and a test rounding cannot decide answers "on the surface".
- *An interval.* `lower <= |distance| <= upper`. The upper end is always the
  distance to a point the solve put on the surface. The lower end comes from
  the bracket (below) and is zero when the side is undecided. With several
  candidates of intervals `[L_i, U_i]` the interval is
  `[min L_i, min U_i]`. The interval is valid at every stop, including a
  stop that made no progress.
- *A scalar, with its error.* `side * upper`, and `upper - lower` as its
  error: it reads no nearer than the surface is and no farther than the
  error. It is zero only where the side is "on the surface". Two points `a`
  and `b` read scalars no more than `|a - b|` plus both errors apart. The
  scalar is not claimed 1-Lipschitz, and no proof may use it as if it were.

Who reads what:

| Consumer | Reads | Stops |
|---|---|---|
| The box rule (`TryDistanceBounds`), the certified sweep and line of sight, the cull's reach | The signed interval at the box's centre, widened by the box's half diagonal. Never the scalar | As soon as its own decision is made |
| The point walk feeding blends, offsets and the audit; the bake's kernel | The scalar. The fixed-point walk also carries the error, and the kernel does not | When the search can go no further in its format |
| `SdfProgram`'s Lipschitz and gain analyses | Nothing from the solve: the shape is charged a gain of one, and the evaluator's box rule adds the scalar's error where it bounds point answers | |

The kernel claims no certificate. It runs the same search in float to the
format's resolution, takes no early stop, and answers the `Scale` bound's
value when its arithmetic is not finite. Its agreement with the fixed-point
interval is measured by a law, which reads an error at its points and proves
nothing between them.

**The root.** For semi-axes `e` and a point with no negative coordinate, let
`m` be a least axis, `gap_i = (e_i - e_m) * (e_i + e_m)`, and
`w_i(u) = e_i * p_i / (u + gap_i)`. `F(u) = sum(w_i^2) - 1` falls strictly
for `u > 0`, the foot at `u` is `q_i = e_i * w_i`, and each `q_i` falls as
`u` rises. `u` is the multiplier measured from the least axis's pole, so no
step subtracts two like quantities.

- *Scaling.* In float every length is first multiplied by one power of two
  that puts the largest of `e` and `p` below two; fixed point keeps its
  raws. In both, the sign of `F` is read without
  squaring anything above one: a `w_i` at or above one makes it positive,
  and otherwise every square is below one.
- *The bracket.* Its lower end is `e_m * p_m`, the largest over tied least
  axes, where that `w` is one. Its upper end is `|e * p|` outside and
  `e_m^2` inside. It is halved geometrically while its ends differ by more
  than two to one and arithmetically after, so the count of halvings is
  bounded by the format's mantissa plus a few steps for its exponent range.
- *The pole.* When every least axis's coordinate is zero the lower end is
  `u = 0`. If the other terms' squares there sum to one or less, the root
  is the pole: the other coordinates come from `q_i` at `u = 0`, and
  `e_m * sqrt(1 - sum)` goes to one least axis. That is zero at equality
  (the evolute's cusp) and `e_m` at the centre. Otherwise the search starts
  from zero, where `F` is positive.
- *Certified signs.* The fixed-point search rounds each `w_i` down and up
  and takes a sign only when both agree. A sign it cannot take ends the
  search.
- *The interval from a bracket.* The true foot lies in the box between the
  feet at the bracket's two ends. `lower` is the distance from `p` to that
  box. `upper` is the distance to the foot at the bracket's middle after it
  is scaled back onto the surface, plus what rounding can leave that point
  off the surface. Outside, `lower` is also at least
  `n . (p - q)` for that surface point `q` and its outward normal `n`
  (claim 1).
- *The carrier.* At the root a foot coordinate moves at most `1 / p_i` per
  unit of `u`, and a nonzero coordinate is at least one raw, so `u` needs
  34 fractional bits to hold the foot to a quarter raw. The fixed-point
  search therefore runs `u` with 48 fractional bits in 128-bit integers and
  each ratio `w_i` with 62, from two exact 31-bit quotient steps, for lengths
  below 2^31 raws; a larger shape or point is solved scaled down by a power of
  two and its interval widened by the move (claim 9, and radii moved by at
  most `d` move the surface by at most `d`). In 16 the review's point `(0.5, 2^-16, 0)` of the
  ellipsoid `(2, 1, 3)` stalls at `[0.527, 1.014]`; in 48 it closes on
  `0.957412082`.
- *A faster step.* A Newton or secant step may replace a halving only in a
  bracket that holds one root with both end signs taken, and only when it
  lands inside. Two proposals in a row that do not halve the bracket are
  followed by a halving.
- *The stop.* The search ends when the bracket has no middle in its format,
  when a sign cannot be taken, or when a bound consumer has its answer. It
  returns the interval it holds. An interval wider than a consumer can use
  is still the answer: the `Scale` bound's own interval, `[g, g / gain]`
  for its value `g`, is intersected with it, so no stop is worse than
  today's field.

The exact lowering is taken for scales whose axis ratio the root's law covers
and whose interval the law finds no wider than a raw; a shape past that keeps
its `Scale` and `puck creation shape` keeps printing `bound`. The ratio starts
from 1024 to 1. The spheroid's ellipse takes no ratio limit: its interval
holds the distance at every stop, so an extreme ratio can widen it but never
make it wrong (the law reads it at 100 to 1).

**The solves.** Every shape here is symmetric in X and in Z, so a point is
read by its absolute X and Z, and by its absolute Y where the shape is
symmetric in Y. `s = (sx, sy, sz)` is the scale and `p` the point in the
shape's own frame. A coordinate that is exactly zero takes the branch written
for it; nothing is moved toward zero to reach one.

*The ellipsoid.* The root with three terms. Two equal radii are the ellipse
revolved at offset zero, which is the root with two terms.

*The capsule.* The scaled capsule is the segment from the origin to
`(0, 2h, 0)`, `h = sy / 4`, swept by the ellipsoid of radii
`(sx, sqrt(sx * sz), sz)` (`SdfSolidGeometry.CapsuleRadii`), and it already
lowers to that: the ellipsoid read at `p` less its nearest segment point (an
`Elongate`). With an exact ellipsoid that reading is exact on both sides. The
ellipsoid is symmetric about its equator, so outside the solid the nearest
copy along the segment is the clamped one. Inside, the Y radius is never the
least of the three, so an inside point's foot on its end's ellipsoid lies on
the point's side of the equator, on the capsule's own surface, and between the
planes the foot lies in the section. The capsule therefore needs no solve of
its own: it takes the ellipsoid's.

*The cone.* The scaled cone has its apex at `(0, sy, 0)` and its base, the
ellipse `(sx, sz)`, in the plane `y = -sy`. With `Y = p.y - sy` and
`b = 1 / (4 * sy^2)`, its side is the nappe
`x^2 / sx^2 + z^2 / sz^2 = b * Y^2`, `Y <= 0`. A foot on the nappe is
`(sx^2 * p.x / (sx^2 + k), Y / (1 - k * b), sz^2 * p.z / (sz^2 + k))`, where
`k` is a root of
`G(k) = (sx * p.x / (sx^2 + k))^2 + (sz * p.z / (sz^2 + k))^2 - b * Y^2 / (1 - k * b)^2`.
The foot's normal points out from the solid nappe exactly when `k >= 0`.

- `Y < 0`: `G` falls strictly from the pole `-min(sx, sz)^2` to the pole
  `1 / b`, and has one root between. When the coordinate of the lesser
  horizontal axis is zero and the rest of `G` is zero or less at that
  pole, the root is the pole and that coordinate comes from the nappe's
  equation.
- `Y = 0`: if `p.x` and `p.z` are zero the point is the apex. Otherwise the
  root is the pole `k = 1 / b`: the horizontal coordinates are
  `p.x * b * sx^2 / (b * sx^2 + 1)` and its twin in Z, and the height comes
  from the nappe's equation.
- `Y > 0`: if `sx^2 * p.x^2 + sz^2 * p.z^2 <= Y^2 / b` the nearest point
  of the nappe is the apex. Otherwise, with `u = 1 / k`,
  `H(u) = (sx * p.x / (1 + u * sx^2))^2 + (sz * p.z / (1 + u * sz^2))^2 - b * Y^2 / (u - b)^2`
  falls strictly over `(0, b)` and has one root.

The cone's answer, by where the point is:

- Inside the cone (inside the nappe and at or above the base): the lesser
  of the height over the base, `Y + 2 * sy`, and the distance to the
  nappe's foot.
- Inside the solid nappe and below the base: the base's answer. That is
  `-2 * sy - Y` straight down when the point is under the base and
  `(p.x, p.z)` lies in its ellipse, and otherwise the rim: the root of the
  squares of `Y + 2 * sy` and the ellipse's distance at `(p.x, p.z)`.
- Outside the solid nappe: the nappe's foot when it is at or above the
  base, or the apex. Otherwise the base's answer, by the same rule.

*The round cone.* Its surface is the ellipsoid of radii `s` below the plane
`y = sy / 2`, the ellipsoid of radii `s / 2` about `(0, sy, 0)` above
`y = 5 * sy / 4`, and between them a nappe with its apex at `(0, 2 * sy, 0)`
and `b = 1 / (3 * sy^2)`. Outside, the nappe's foot is the answer when the
point is outside the solid nappe and the foot lies between the planes.
Otherwise the answer is the nearer of the two ellipsoids' nearest points
among those that lie on their own caps. Its inside is not designed here:
step 7 owns it.

*The torus.* The unit torus has a major radius of one and a tube of ratio
`r = 0.4`. Each half of the tube, outer and inner, is measured from its own
equator by `t` in `[0, 1]`, the tangent of half the angle from that equator:
`sin a = 2 * t / (1 + t^2)`, and `cos a = (1 - t^2) / (1 + t^2)` on the outer
half and its negative on the inner. The top is `t = 1` on both. A latitude is
the ellipse `(1 + r * cos a) * (sx, sz)` at the height `sy * r * sin a`, and
`D(t)` is the distance from `p` to it: the root of the squares of the
height's difference and the ellipse's distance at `(p.x, p.z)`. `D` is a
distance to the surface at every `t`, and it changes by at most
`2 * r * max(s)` per unit of `t`.

For `p.y > 0` let `m = sy * (p.y / sin a - sy * r)`,
`A = sx * (1 + r * cos a) + m * cos a / sx`, and `B` the same with `sz`. A
foot at that latitude has an azimuth `f` with `p.x = A * cos f` and
`p.z = B * sin f`, so its `t` is a root of
`G = (p.x / A)^2 + (p.z / B)^2 - 1` where `A` and `B` are positive, or a
zero of `A` or `B` where that coordinate of `p` is zero. `m` is the foot's
signed reach along its normal: zero or more outside, below zero inside.

- *Outside, `p.y > 0`.* Feet have `m >= 0`, which is
  `sin a <= p.y / (sy * r)`: every `t` when `p.y >= sy * r`, and otherwise
  `t` up to `t_m` on each half. The search runs on the outer half when
  `(p.x / sx)^2 + (p.z / sz)^2 >= 1` and on the inner half when not. On the
  outer half `A` and `B` are positive and `G` rises with `t` from below
  zero at the equator to zero or more at the half's end. On the inner half
  `G` is zero or less at the half's end and rises as `t` falls, and any
  `t` at which `A` or `B` is not positive counts as past the root,
  whatever the point's coordinates. One root or one such edge lies between.
  The answer is `D` over the final bracket: `[D - 2 * r * max(s) * w, D]`
  for `D` at its middle and its width `w`.
- *Outside, `p.y = 0`.* `D` at the outer equator when
  `(p.x / sx)^2 + (p.z / sz)^2 >= 1`, and at the inner equator when not.
- *Inside.* Feet have `m < 0`: `t` from `t_m` to one on each half, with
  `m = -sy^2 * r` and `t_m = 0` when `p.y` is zero. Each half is cut where
  the derivative of `A` or of `B` changes sign, which is at
  `sin a = cbrt(sy * p.y / (r * (sy^2 - sx^2)))` for `A` when `sy > sx` and
  that is below one, and likewise for `B`. On a piece `A` and `B` are each
  monotone, so their end values bound them, padded for the cut's own
  rounding. A piece on which `A` or `B` is nowhere positive holds no foot.
  Otherwise `(p.x / A)^2` lies between its value at the larger end of `A`
  and its value at the smaller, which is unbounded when the smaller end is
  not positive, and likewise for `B`. A piece whose bounds keep `G` off
  zero holds no foot. Any other piece is halved, widest first, until it is
  as narrow as its consumer needs, until its whole range of `G` is inside
  the rounding of its bounds, or until the budget of pieces is spent. Each
  piece left answers `[D - 2 * r * max(s) * w, D]`, and one whose range
  could not be decided is cut into equal parts for its `D` alone. When
  `p.y` is zero, `D` at both equators is a candidate too. The depth's
  interval is the least lower end and the least upper end over all of
  them.
- *Inside, `sy` no more than `sx` and `sz`.* `A` and `B` are positive and
  rise toward the outer equator over the whole arc, so `G` has one root
  and a plain bracket finds it, unless `A` and `B` are both constant
  (`p.y = 0`, with `p` on the one horizontal axis whose scale equals `sy`).
  Then `G` is constant; when it is zero every latitude is a foot at one
  distance, which `D` at any `t` reads.

**Why the interval holds the distance.** Each claim is used where a solve
names a region, drops a candidate or bounds a piece.

1. *A convex shape, outside.* For a convex solid `K`, a point `p` outside
   it, any point `q` of its surface and the outward unit normal `n` of a
   plane that supports `K` at `q`, `n . (p - q) <= distance <= |p - q|`.
   `q` is the nearest point exactly when `p - q` is `n` times a multiplier
   that is zero or more. A foot whose normal points the other way is a
   point of the surface and no more: for the nappe that is `k < 0`, a point
   inside the solid nappe. The lower end converges with the foot only at a
   smooth foot; at the cone's rim and apex the answers are closed forms and
   take no support plane. The capsule, the cone, the round cone and the
   ellipsoid are convex. So is the torus's hull, whose flat faces are
   ellipses' disks, so outside it with
   `(p.x / sx)^2 + (p.z / sz)^2 >= 1` the hull's nearest point is on the
   torus's outer half.
2. *An intersection, inside.* A ball about `p` lies in an intersection of
   sets when it lies in each, so the depth in the intersection is the least
   of the depths. The cone is its base's half-space cut by the solid nappe.
3. *The octant.* A shape symmetric in a coordinate has a nearest point whose
   coordinate has the point's sign or is zero: reflecting a point of the
   surface to that side brings it no farther. A foot on the wrong side of a
   coordinate the point is strictly off is therefore never the nearest,
   which is why a negative `A` or `B` is inadmissible. Where the point's
   coordinate is zero, its nearest latitude is a limit of such feet (the
   distance is continuous in the point), so it has `A` and `B` zero or
   more.
4. *One root, where the search looks.* Each term of `F` falls strictly in
   `u`, so `F` has one root over `u > 0`, and the pole branch covers the
   case where it has none. `G` and `H` fall strictly over their intervals
   by the same argument on their terms. Eberly's "Distance from a Point to
   an Ellipse, an Ellipsoid, or a Hyperellipsoid" gives the ellipsoid's
   root, bracket and zero branches, and Hart's "Distance to an Ellipsoid"
   (Graphics Gems IV) the same equation; neither was fetched for this
   design, and the engine's ellipse follows the first. The nappe's `G` and
   `H` and their poles are derived here.
5. *The capsule's regions.* Outside and under `y = 0`, the nearest point
   cannot lie on the cylinder, whose normals are level, nor on the upper
   cap, whose normals rise, so it is on the lower cap, where it is the
   ellipsoid's own nearest point by claim 3. Inside and under `y = 0`, a
   segment to the cylinder or to the upper cap leaves the ellipsoid first,
   and the ellipsoid's nearest point is on the lower cap. Between the planes
   and outside, the caps' normals point away, so the foot is on the
   cylinder at the point's own height.
6. *The far foot.* Between the planes and inside, the nearest point of a cap
   is on its equator, which the cylinder's depth already covers, or at a
   local minimum on its open half. Those are roots of `F` over `0 < v < V`,
   an interval that is empty unless `sy` is under `sx` and `sz`. `F` is
   convex there. With one root, it rises through it in `t` and is the
   minimum. With two, a root is a local minimum exactly where `F` rises in
   `t` (the bordered Hessian's determinant is the product of the three
   denominators' signs times the derivative), which is the root nearer
   `v = 0`; from the other, a saddle, the distance falls to the equator.
   Only that two-root case uses the saddle, and a search that cannot tell
   it from none uses the candidate's lower bound instead.
7. *The torus, outside.* The normal at a surface point is the unit torus's
   normal through the inverse scale, so a foot's point is
   `S u + m * S^-1 v` for the unit point `u` and its unit normal `v`, which
   gives `m`, `A` and `B`. The derivative of `A` in `c = cos a` is
   `r * (sx^2 - sy^2) / sx + sy * p.y / (sx * (1 - c^2)^1.5)`. Where `m`
   is not negative its second term is at least `sy^2 * r / sx`, so the
   derivative is at least `r * sx`, and `B` likewise. `1 / A^2` falls as
   `A` rises only while `A` is positive, so `G` falls strictly in `c` on
   the part of the feasible arc where `A` and `B` are positive, which is an
   interval running from the outer end, and claim 3 leaves no foot beyond
   it. The squared equation has roots beyond it, which are not feet in the
   point's octant.
8. *The torus, inside.* Every foot whose coordinates keep the point's signs
   is at a latitude in a piece the enumeration keeps: the derivative above
   is even in `c` and rises with its size, so it changes sign at most once
   on each half, the pieces are monotone, and bounds that become unbounded
   across a zero of `A` or `B` discard nothing that holds a root or such a
   zero. The nearest point's latitude is therefore in some piece left, and
   over a piece of width `w` the distance to any latitude in it is within
   `2 * r * max(s) * w` of `D` at its middle. Nothing here counts the
   feet: five occur, the nearest need not be first or last, and a foot may
   touch zero without crossing it.
9. *A nearby point.* The distance is 1-Lipschitz in the point. An
   implementation that evaluates at `p'` in place of `p` widens its
   interval by `|p' - p|`, the Euclidean length of the whole move, and
   keeps the side of `p`. This is not used to reach a zero branch.

**Steps, each with its check.** The invariant is that a primitive
`SdfSolidGeometry.AppendScaledPrimitive` lowers to an exact shape answers,
in both interpreters, a side from its own implicit test and an interval that
holds the distance to its authored surface. Two things enforce it. That
method is the one door a scaled primitive is lowered through
(`ShapeEmission.Emit` is its one caller for creations), and after step 8 no
arm of it reaches a `Scale` with unequal components inside the admitted
ratios. And the fixed-point solve returns the interval as its only result
type, so a consumer cannot read a scalar without its error. The guarantee
stops at the kernel, whose float answer has a measured error and no proof;
at what is not a scaled primitive (a superellipsoid past exponent 2 stays a
gauge, warps, flares and field ops stay bounds, a sweep and a path certify
no gain); at scales past the admitted ratios; and at a C# caller that writes
`SdfProgramBuilder.Scale` itself.

1. The record is corrected, and the exhibits and this design exist.
2. The spheroid's bake cost. A spheroid lowers to the ellipse revolved at
   offset zero (`SdfSolidGeometry`), so the bowl's samples each run a root;
   the lead's window reads the valley sector's bake work before and after
   that lowering.
3. A device law for the one ellipse root both interpreters share
   (`FixedEllipsoidProjection`, `sdfEllipse2D`): it reads the float kernel
   against the fixed-point interval, at the review's float radii (`2^20` and
   `2^-13` m) among its points.
4. The triaxial ellipsoid takes the root, and the gauge is left to exponents
   past 2. Check: `shape-sphere-xyz` and `shape-ellipsoid-xyz` read
   `distance=exact`, and the two interpreters agree over a lattice within
   the law's error.
5. The capsule, which lowers to the elongated gauge (`contact=admitted`),
   follows step 4 through its elongation. Check: `shape-capsule-xz` reads
   `distance=exact` once step 4 lands, and the law reads its interior near each
   end's equator.
6. The cone, then the torus, each with the same law and the same two reads.
   The cone's law covers points under the base, at the apex's height and
   on its planes. The torus's covers `sy` above `sx` or `sz`, `p.y` at
   zero and one raw from it, points on its planes, and the review's
   five-foot and touching-foot points.
7. The round cone. Its first task is the inside: the capsule's claims 5 and
   6 with each cap ending at its tangent plane instead of its equator,
   proved and run against brute force and against points on its axis.
   Until then it keeps its bound and `puck creation shape` says so.
8. `AppendScaledPrimitive` loses its `Scale` arm for unequal components
   inside the admitted ratios, and `SdfSolidGeometry.DilationGain` its
   stretched case. Check: `puck creation shape` over the stretched row
   prints `bound` for `shape-superellipsoid-xyz` alone.
9. The exhibits and the cost. `puck mesh audit --cpu` reads no triangle over
   the slope deficit's threshold, no fold and no flip on
   `shape-stretch-cut` and `shape-stretch-smooth`, and the smooth cut's
   fillet reaches 40 mm from each rim. Then, in the lead's window: the same
   audit over the stored bakes on both backends, captures of both exhibits
   and of the lake's bowl, and the field work on the bake's `done` line
   before and after. That work decides whether a program of hard unions
   alone may keep a bound, which would need its own proof that nothing in
   it reads a distance.

Each new shape is an instruction-set change with every partner in one change
([the checklist](../../.claude/skills/rendering/SKILL.md#changing-the-instruction-set)):
the kernel, the fixed-point evaluator with its bounds and reach rules, the
shading cost row beside the ellipse's (`SdfShadeCost`), and the contact
lowering, which reads the same shape.

**What a second review should attack.**

- The contract's table: whether any consumer of a point answer in
  `SdfFieldEvaluator` or the bake treats it as 1-Lipschitz in a way the
  scalar's error breaks.
- The root's carrier: the `1 / p_i` bound away from the root, and the count
  of fractional bits under the admitted ratios.
- Claim 8's cuts in the tangent parameter and their padding, and the bound
  `2 * r * max(s)` on `D`.
- The cone's regions at their seams: the nappe at the base's rim, and a
  point on the nappe below the base.
- The round cone's rule for choosing a cap, which is argued from convexity
  and checked at one point.
- The far foot's candidate lower bound when its search stalls.

## P21: a program's gloss reaches the passes before views

**The gap.** Two passes decide from a material's palette row how glossy its pixels are, before views runs the row's
shade program: the reflection pass picks the pixels that trace a mirror ray (`sdfReflectSurfaceAt` in
`passes/sdf-world-views-reflections.comp.hlsl`), and the rate survey keeps a narrow lobe at full rate
(`sdfViewsRateSurveyBegin` in `passes/sdf-views-rate.hlsli`). A row of roughness 0.9 whose program writes 0.1 traces no
mirror ray and may shade at quarter rate, so its glint is lost twice. The standard's `rainWetted` works round it by
putting the wet film's gloss on the row and restoring the dry values in its program, so the rate survey takes the
pools (roughness 0.07) for a 0.3 film and the reflection pass traces dry stone as if it were wet.

**The question.** How glossy can a pixel of a material be, before its program runs?

**What answers it today.** The palette row (`sdfMaterialLoad`), read by both passes. `SdfShadeDemand` is a program's
conservative envelope for the surface pass's shadow query (its wrap and normal tilt, folded into the row's wrap by
`SdfShadeDemand.Cosine`), so the pattern exists for another output. `SdfSpatialProgram.BoundStep` already bounds every
shade op over `FixedInterval`, for the placement tier.

**The design.** Each material row carries its envelope's glossiest point: the least roughness and the greatest
specular, metal and coat its row and program can produce, in the row's free vector 23. The host bounds the program's
surface phase once a material, over intervals: an input the program reads is its whole range, a parameter or a
`material.*` input the row's own value, and each op takes its interval rule from the one table the spatial tier uses,
which moves to a shared home both call. The reflection pass and the rate survey read the envelope instead of the row.
The reflection pass traces at the envelope's roughness; views, which knows the roughness its program wrote, takes the
screen's share in the ratio of the two glossinesses (`sdfReflectGlossy` of each), which is at most one since the
envelope is the glossier. `rainWetted` carries the row's dry values.

**Neutral default and authored surface.** A row without a program has its own values as its envelope, so nothing
changes for it. Nothing new is authored: the program's own expressions are bounded.

**Budget.** No GPU work: the passes read a row they already read. The bound costs the host one walk of the program's
values a material upload.

**Done when.** In the waystation, `world.counters gpu pass sdf.world$views-reflections` counts rays on the yard's pools
and none on the dry ground under the porch, `world.view.pick` on a pool reads the program's roughness, the cobbles
view still shows the lanterns' long reflections, and a lab row of roughness 0.9 whose program writes 0.1 mirrors what
stands over it. The envelope's limit is stated where it is built: a row whose program can write a mirror anywhere
traces at the mirror's lobe everywhere, so a wet film beside a pool reflects a little sharper than its own roughness.

## P22: light arriving at a point in the air

**The gap.** Light that reaches a point in the air is not shadowed. A particle takes the sky overhead, each
directional light and each point light of its light-grid cell, none shadowed (`sdfParticleIncident` in
`passes/sdf-particles.comp.hlsl`), so a lantern behind the hut lights the rain in front of it and the moon lights the
drips under the porch. A bounded medium takes one light sample at its centre (`SdfVolumeLight.Stage` reads the
irradiance volume there; `sdfVolumeIncoming` in `shade/shade-volumes.hlsli` only blends its up, down and side rows by
height), so a cloud about a lamp draws as a uniformly lit ball and no point light falls off inside it.

**The question.** What light arrives at a point in the air, through what stands between it and each light?

**What answers it today.** For a surface, the light stage's inputs (`SdfLightInputs` in `shade/sdf-light.hlsli`): a
directional light's visibility from its cascades where they hold the point and the probes past them; a ranged light's
from the share of the probes about the point that see it (`sdfMeshLightVisibility`, for a traced light) and the
analytic occluders (`sdfOccludersShadow`). Point lights have no shadow maps anywhere. For the air, three partial
answers: `sdfParticleIncident`, unshadowed; `SdfVolumeLight`, one irradiance sample a medium; `sdfAirBodies`, the
directional lights scaled by a medium's open-sky share.

**The design.** One function answers it for any point in the air, `sdfAirIncident(position, ray, anisotropy)` in a
frame header the composite's set binds: the sky's radiance by the irradiance volume's sky visibility at the point; each
directional light by its cascades at the point (a volumetric tap: a point has no receiver plane, so it compares its
own depth) and the probes past the cascades; each ranged light of the point's light-grid cell by its probe share at
the point and the occluders; and the volume's indirect light there. Each term by the air's phase (`sdfAirPhase`). The
particle pass calls it at a streak's middle in place of `sdfParticleIncident`, and a bounded medium's march calls it at
its samples (every sample, or every few with the light held between, by the medium's `steps`), replacing
`SdfVolumeLight`'s centre rows. The composite's set gains the cascade images and the probe tables it reads, and the
cascade helpers leave the surface stage (`passes/sdf-surface-stage.hlsli`, which needs a face normal for each) for a
header both include.

**Neutral default and authored surface.** None new: the lights' own `shadows` flags and the medium's `steps` decide.

**Budget.** Particles: one cascade tap and one probe read a particle, about 0.1 ms in the waystation's downpour. A
medium: its steps times the lights of its cells; the lab's lantern glow volumes are measured before and after.

**Done when.** In the waystation, a capture from behind the hut shows the rain dark where the hut hides the lantern,
the drips under the porch are dark where the porch hides the moon, and a lantern's glow falls off from the lamp
outward (`world.view.pick` reads its luminance at two radii); `world.gpu-timing` reads `composite` before and after.

## P23: generated particles

**The gaps.**

- *A streak is lit as a rod of water.* Each texel a streak covers adds its emitter's whole scatter of the light there,
  weighted by its width's share of the texel, so a streak's light grows with its length (its speed times the
  exposure). A drop's fixed light spreads over the path it covers: a texel holds it for the drop's width over the
  path's length of the exposure (Garg and Nayar's streak opacity, about 2 % for the standard's rain). The rain's
  brightness is therefore set by `scatter` alone, at about fifty times what its drops return.
- *The particle light's grid is half the output's* (`frame/sdf-particle-light.hlsli`), so a streak is at least two
  output pixels wide.
- *The quality tiers set no particle budget.* Every view takes up to `SdfParticleEmitter.MaxParticles`
  (`WorldEnvironmentResolve` shares it out), whatever its device.
- *A drip line is an axis-aligned box in an open ground column.* An anchored emitter's cell does not turn, so an edge
  across the axes takes a box as wide as its diagonal; and a particle born under the highest surface of its column is
  culled (`sdfParticleEmitted`'s `world.y < over` test runs for anchored emitters too), so a drip closer to its lip
  than a column is never drawn.

**The questions.** How much of a drop's light does a texel it crosses hold? How fine is the particle light, and how
many particles may a view draw, on each device? Which way does a drip line run, and where does a drop born under a
cover land?

**What answers them today.** The streak walk (`sdfParticleStreak`) sets the share; `SdfSkyRecorder.ParticleLightBytes`
fixes the grid at half; the quality tiers (`WorldQualityPreset`, the tables in `worlds/standard/quality.puck`) set every
other per-device cost; the anchored cell is the emitter's `extent` about `at`, in world axes.

**The design.**
- The streak walk spreads the drop's light over its path: each step adds the light times the drop's projected width
  over the streak's projected length, so a streak's whole light is a disc of its width, and a streak seen end-on
  (looking up into the rain) is a bright point. `scatter` becomes what a drop returns of the light that reaches it,
  and the standard authors its rain again by it, its density and its phase.
- The tiers carry a particle budget (the share-out's total) and the particle light's scale (one texel an output pixel,
  or one a 2×2 block), as `WorldQualityPreset` fields the standard's tables set and `world.quality` writes; the 2^18
  ceiling stays the kernel's.
- An anchored emitter takes a turn (`yaw`, degrees about the world's up), so its cell lies along its edge, and lands
  on whatever its view shows below its lip ([P24](#p24-rain-shelter-along-the-way-the-rain-falls)'s landing).

**Neutral defaults and authored surface.** An emitter's defaults stay a white unlit disc of one unit, and `yaw`
defaults to 0. A tier that names no particle fields draws at the kernel's ceiling at half scale.

**Budget.** The drop's share costs one multiply a step. A full-scale grid is four times the buffer (about 50 MiB at
1920×1080) and its atomics; the high tier on the 4070 and the Steam Machine is measured before it takes it.

**Done when.** The waystation's streaks read as faint lines away from the lanterns and bright beside them at the
standard's retuned values (captures of the lantern and overview views); `world.quality low` draws the low tier's
budget (the particle total in `world.counters`); a drip line along a diagonal edge drops from the whole lip and not
beside it.

## P24: rain shelter along the way the rain falls

**The gaps.** The ground window (`WorldGroundWindow`, `WorldGroundHeights`, `frame/sdf-ground-lattice.hlsli`) answers
what stands over a point for the rain, and its shape limits every reader:

- It holds one height a column, the highest. Nothing blows in under an overhang from its open side, a floor under a
  roof is never rained on however the wind leans, and a drop born under a roof (a drip) has no ground to land on.
- It holds the static field only (the presentation query field), so a body, a cart or a moving platform shelters
  nothing.
- It follows the first view's eye (`WorldFramePresenter` passes `m_frameViews[0]`), so a second view far from it reads
  open ground everywhere.
- A landing particle walks its path back through at most eight columns (`sdfParticleShadowed`), so thin cover farther
  upwind is missed, and a burst is thrown as if the surface faced up.
- A speaker cannot read the cover over the listener, so the rain's hiss is as loud under the porch as in the yard;
  only an authored bed at a typed centre and radius (`rainfallPatter`) knows where a roof is.

**The questions.** Two, which the ground window answered together. Is a point open to the sky along the way the rain
falls? And where does a falling thing first meet a surface?

**What answers them today.** The ground window answers both, for the rain (static, one height, the first view). The
world's shadow solution (`SdfWorldShadows`) answers the first for each shadowing directional light: depth layers drawn
along the light's way over a box about each view's anchor, from the meshes the frame draws, kept by rectangles where a
caster moves, and read by every view. Each view's own visibility records (the surface pass's ray distance and normal a
pixel) answer the second for everything the view shows, which is every landing anyone can see. The map's top-down
picture keeps `WorldGroundHeights`: a map asks for the ground's height, not for shelter.

**The design.**
- *Cover* is a depth entry of the world's shadow solution drawn along a landing emitter's transport direction rather
  than a light's, over a box about each view's anchor as wide as the emitter's cell. It holds everything the frame
  draws, moving casters included, and follows every view. A falling particle in its shadow is not drawn. A shade
  program's `surface.overhead` becomes `surface.sheltered` (0 open to 1 covered), the entry's filtered visibility at
  the surface point, so slanted rain wets under an eave exactly as far as it falls. The listener's shelter is the
  share of the entry's texels about the listener that are covered, read back once a frame, which a speaker's gain binds
  as `listener.sheltered`.
- *Landing* reads the view's depth: a particle whose closed form stands behind the surface its pixel shows walks back
  along its path in screen space to where it crossed in front of it, which gives the time since it landed (the burst's
  age, as today's closed form) and the place; the burst leaves along that pixel's normal from its visibility record.
  An anchored emitter (a drip) takes no cover test, since it comes from under its eave, and lands the same way on
  whatever its view shows below its lip. A landing no view can see throws no burst anyone could see.

The ground window and its sampled-table section are deleted with their last reader; the map producer keeps
`WorldGroundHeights`.

**Neutral default and authored surface.** No landing emitter, no entry: nothing is drawn and `surface.sheltered`
reads open. `render.ground` gives way to the emitter's own `lands { texels }` (the cover entry's resolution over its
cell).

**Budget.** A still world draws a cover entry once; a walking body costs the rectangles its shelter sweeps, as a
shadow does. One 512² depth layer a view's anchor (1 MiB). Landing costs a particle a few depth reads where today it
reads up to eight ground columns. The readback is one value a frame.

**Done when.** In the waystation, a leaning downpour wets a strip under the porch's open side and the floor deeper in
stays dry (`world.view.pick` reads the wetness at both); a body standing in the open leaves a dry shadow at its feet;
the eaves' drips land on the cobbles under the lip; the hiss drops under the porch (`audio.mix.render` beside the
yard's); a second view across the yard reads its own shelter.

## Deferred to the end

Hardware-, display- and OS-only observations run once at qualification on both backends:

- **P1a:** windowed boot without a usable GPU driver exits 2 cleanly with render-root teardown.
- **P1b:** reference AMD devices and driver-initiated removal/recovery with peak device-local memory and timing.
- **P10 / sky / GI:** RTX 2060 player-build worst frame <16.7 ms at 1080p high.
- **P12b-4:** real camera feeding a screen on both backends.
- **P13b-4:** real Windows passthrough click into an editor and focus-return chord.
- **P15:** Steam Deck worst frame <22.2 ms at native resolution and high quality.
- **P16:** HDR swapchain colour space, ramp past SDR white, unclipped HDR desktop capture, UI at paper white; later: HDR calibration, Steam Deck OLED Linux HDR, PipeWire DMA-BUF and V4L2 producers.

---

[Plans](README.md) · [Frame budget](frame-budget.md) · [Decisions](../decisions/rendering.md)
