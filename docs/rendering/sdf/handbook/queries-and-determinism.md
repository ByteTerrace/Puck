# Queries and determinism

Simulation code asks an SDF world questions such as "what's beneath my feet"
and "can I see that" through one query interface. Puck supplies two
implementations with different confidence levels: the deterministic evaluator
for exact simulation and the bounded path for conservative answers. The
determinism contract separates those results from presentation checks, and a
field gradient supplies geometric surface normals, never gravity.

## Why a world needs a query interface

A world renderer's job is to turn a program into pixels. A simulation's job
is different: it needs to ask the world questions no pixel answers—is
there ground under this point, is that line of sight blocked, did this ray
hit anything. Reaching into the renderer for these answers would mean
simulation logic depends on GPU state, on float math that is allowed to
differ by a few bits between backends, and on whatever the render happens
to have resident that frame. None of that is acceptable for code that has to
produce the *same* answer on every machine, every time.

`IWorldQuery` is the seam that keeps those worlds apart. It is declared in
`Puck.Maths`, so a provider and a consumer can sit in sibling libraries that
never reference each other, and it is fully
fixed-point (`FixedQ4816`/`FixedVector3`/`FixedPosition`) end to end, and every
method is synchronous—both implementations that exist today are cheap
enough per call that no async plumbing is warranted.

## The five verbs

```csharp
public interface IWorldQuery {
    QueryCapabilities Capabilities { get; }

    bool Raycast(FixedPosition origin, FixedVector3 dir, FixedQ4816 maxDist, out RayHit hit);
    bool SphereCast(FixedPosition origin, FixedVector3 dir, FixedQ4816 radius, FixedQ4816 maxDist, out RayHit hit);
    bool Overlap(FixedPosition center, FixedQ4816 radius);
    bool TryGroundHeight(FixedPosition position, FixedQ4816 probeUp, FixedQ4816 probeDown, out FixedQ4816 groundY);
    bool LineOfSight(FixedPosition from, FixedPosition to);
}
```

- **`Raycast`**—the nearest hit along a ray, out to a max distance.
- **`SphereCast`**—the same question for a swept sphere instead of an
  infinitely thin ray (a character capsule probe, not just a hitscan).
- **`Overlap`**—does a sphere at this point intersect anything blocked?
  A placement/spawn/selection check, not a cast—it answers "is this spot
  free" without needing a direction.
- **`TryGroundHeight`**—the ground level directly above or below a point,
  searched within a bounded probe window. This is what a walking character
  snaps its feet to every tick.
- **`LineOfSight`**—is a straight line between two points unobstructed?
  The building block for "can this unit see that unit."

Every direction argument is normalized internally, so a caller never has to
remember to do it. `Capabilities`—a small struct of booleans
(`HasHeightfield`/`HasBlocked`/`HasOccupancy`)—is meant to be checked once
at startup, not per call: a provider that lacks a layer degrades gracefully
(a raycast without an occupancy grid falls back to the flat heightfield)
rather than throwing per query. A layer counts as present only when it
carries content—an allocated but entirely empty layer reports absent, so
"present" really does mean "this one can answer."

Every answer is tagged with a `WorldQueryConfidence`:

```csharp
public enum WorldQueryConfidence {
    Bounded = 0,  // a conservative baked answer, or a live march that could not complete a safe proof
    Exact = 1,    // a live evaluator whose query converged against the actual program
}
```

This is a **fidelity** signal, not a determinism one—both confidence
levels are bit-identical for the same inputs on the same provider. What
they answer is "how much should the caller trust the precision of this
particular number." An RTS unit snapping to the ground can live with
`Bounded`; a competitive hitscan probably wants `Exact`.

## Two providers, two philosophies

**`BakedWorldQuery`** wraps a `WorldQueryArtifact`—a heightfield plus a
blocked-cell bitmap, baked once, ahead of time, from float-authored
rectangles. The baking discipline is the same one the walk-grid system
uses: every rectangle edge snaps to a raw fixed-point value exactly once,
and every per-cell decision after that is pure integer arithmetic—the
float-to-fixed conversion happens at the edges of authoring, never inside
the per-tick query path. This provider is cheap, coarse by construction (a
cell's answer is only as precise as the cell), and never sub-cell-exact —
hence `Bounded`.

Coarse is not the same as sloppy, and the difference is worth being precise
about. `Bounded` means *quantized and conservatively dilated*, not
*approximate*: a cast enumerates every cell its swept volume can reach and
intersects the segment with that cell's box analytically, so "clear" means
no cell in the artifact can be reached—never that no probe happened to
land on one. Where the answer is deliberately loose it is loose in the safe
direction: a swept sphere is tested against each cell box dilated by the
radius on each axis, which contains the true rounded-rectangle sweep, so
contact can be reported slightly early at a box corner but never late.
`Overlap` uses the exact clamp-to-solid test and is the tighter of the two.
The two layers also resolve Y differently, because they carry different
information: a blocked cell is authored as a footprint with no height and
so blocks at every Y, while the heightfield blocks where the query volume's
lowest point reaches its authored ground. Both layers answer every verb,
which is why an artifact carrying only one layer still answers all five.

Two contracts sit at this provider's edges rather than inside its math. The
grid's origin is a world coordinate, so every position argument is rebased
against the world origin before it reaches a cell index—the same rebase
the evaluator applies, and for the same reason: a position's raw local
offset repeats once per hierarchy cell, so reading it would answer for
whichever copy of the grid the caller happened to be standing in. And a
radius is body-scale by contract: both radius-taking verbs walk every cell
the radius reaches, so a radius wider than `MaxRadiusCells` of the
artifact's own cells is refused by name rather than paid for quietly.
Nothing here indexes occupancy hierarchically, and the refusal is how a
consumer that genuinely needs one says so.

The bake itself has a separate allocation ceiling. The default is
`WorldQueryBaker.DefaultMaxCellCount` (4,194,304 cells), enough for a 512 by 512
world-unit square at the default quarter-unit resolution and about 32.5 MiB of
retained height/blocked storage. A larger bake must pass an explicit
`maxCellCount`; either way, the dimensions are checked before either per-cell
array is allocated. The artifact also rejects any origin, dimension, and cell
size combination whose far edge would leave signed Q48.16, so later cell-edge
arithmetic stays representable.

**`SdfFieldEvaluator`** is a second, independent interpreter of the *same*
instruction stream the GPU's `mapCore` walks—not a codegen of the shader,
a deliberate hand-written twin, the same relationship the program's own
host-side bounds/Lipschitz analysis passes already have to the shader. It
walks a live `SdfProgram` directly in `FixedQ4816`, so its answers reflect
whatever the program currently is, not a stale bake—hence `Exact`.

That exactness has a price, and the price depends on the **reading** the
evaluator is constructed for (`SdfFieldReading`). Its constructor walks the
program once and throws immediately, naming the first disqualifying
instruction, if the program contains anything that reading cannot interpret in
fixed point. An evaluator that silently interpreted *part* of a program and
guessed at the rest would be worse than one that refuses outright, because
its wrong answers would look exactly like right ones.

- **`Contact`** reads physical clearance, so it is **warp-free**. It interprets
  the isometries and the ops with an exact closed-form fixed-point treatment:
  resets, translates, rotations (a baked quaternion needs no runtime sin/cos),
  uniform scales, repeats, symmetry planes, elongation, onion and dilate,
  scoped field push and pop, cell displacement and creation relief
  (`NoiseDisplace`, whose scope keeps the reading a lower bound on the drawn
  surface), plus the shape and blend core. It refuses every warp and fold the
  renderer draws that is not physical clearance, a non-uniform `Scale` (the
  interpreter's minimum-axis correction is a march bound, not distance), a
  multi-strand `Sweep`, and the dynamic-transform op, whose per-frame pose
  buffer has no seam in this interface.
- **`Render`** reads what the renderer draws, for the baked-mesh audit and the
  CPU bake. It lifts the warp refusals: it interprets a non-uniform `Scale` as
  the interpreter's minimum-axis lower bound, every strand of a `Sweep`, and
  every op in `SdfFieldEvaluator.RenderWarpOps`. It still refuses
  `TransformDynamic`. Its point walk reads each parameter as its nearest raw,
  but its bounds, certificates and region drops read each as the enclosure of
  the packed float the kernels read (`FixedInterval.Enclosing`), so a bound the
  mesh bake trusts in place of samples holds the field the kernels evaluate,
  not only the raws' field.
- **Both readings** refuse the shapes whose exact cores need runtime
  trigonometry or texture sampling: regular polygon and star (`atan2`), glyph
  (a texture sample) and a sampled field, whose values travel beside the program
  rather than in it. They admit the rest, including the ellipse and a
  `Path`, which reads the program's own compiled edge table.

`SdfFieldEvaluator.IsSupportedOp` and `IsSupportedShape` are the single
definition of what each reading admits.

A sim binds only `IWorldQuery` itself; nothing downstream needs to know or care
which provider answered.

A third reading sits between the two. `SdfDistanceGrid` keeps the live
evaluator's exact values at the corners of world-space cells, and because the
field cannot change faster than its Lipschitz bound, the nearest corner's value
less a slack is a lower bound anywhere in the cell. `SdfBandedFieldEvaluator`
answers the exact evaluator wherever that bound falls inside a band a body can
touch, and the bound everywhere else—so a sample in open air costs one corner
read instead of a walk over every solid, while a contact, a hit, or an overlap
is decided on the exact field.

One subtlety matters for sphere queries against a live program. `StepScale`
turns the field into a lower bound on Euclidean separation, so the safe sphere
advance is `field * StepScale - radius`, not `(field - radius) * StepScale`.
`Overlap` compares that same lower bound with the radius. When the lower bound
becomes too small to support another fixed-point step before the raw field has
converged, a cast returns a `Bounded` obstruction. It does not continue through
an unproven gap and later claim the sweep was clear. For the same reason,
`Overlap` reports occupied when a populated program cannot rebase an extreme
hierarchical position into Q48.16; failure to represent a sample is not proof
that a placement is clear.

## Certified bounds over a region

A sampled query answers about the points it sampled. `SdfFieldEvaluator` also
answers about a whole region, by proof. `TryDistanceBounds` takes a box and
returns a `FixedInterval` (`Puck.Maths`) that holds the field at every point of
the box. It holds both the exact field of the program's fixed-point constants
and every `TryDistance` answer there. It is a third reading of the same
compiled stream, rule for rule:
- each point step is a faithful rounding of an exact expression;
- each rule encloses that expression over the box with outward rounding;
- where the point code branches, the bounds take every branch the box reaches.

Every shape and op the point evaluator accepts has a rule. Two enclose rather
than mirror:
- A `Superellipsoid` at an exponent other than 2 raises through the interval
  power `FixedInterval.Pow`. Its ratios are clamped to [0, 1], and the largest
  axis's power is exactly one, so the sum is taken as at least one.
- A `Sweep` finds its closest parameter by a sample-and-refine search a box
  cannot follow, so its rule holds every parameter the search could pick. The
  lower bound is the distance to the curve's whole hull less the largest
  radius and the margin. The upper bound is the distance to the curve's start,
  the search's first candidate, which it leaves only for a nearer point. That
  is sound and loose: a sweep's bounds are wide, never wrong.

A shape without a rule would answer `FixedInterval.Entire`, never an
approximation, so it could only shrink the frame below.

An interval reads every use of a coordinate apart, so it widens wherever one
quantity is read twice: a rotation turns the box into the larger box that holds
it, and a blend reads its two operands' difference as wide as both. The
**affine reading** (`SdfBoundsReading.Affine`) carries, beside each step's
interval, an affine form of the same value (`FixedAffineForm`, `Puck.Maths`):
the box's three axes are symbols every form shares, so a rotated box stays a
rotated box and a blend's operands cancel where they move together. The forms
are a lowering of the field formulas (`SdfFormula`'s affine reader), not rules
of their own. Each step meets its form with its interval, so the affine reading
is certified as the interval one is and never wider. A step without an affine
rule (a shape without a formula, a render-only warp, a noise) takes its interval
as fresh noise. Under the render reading an instruction whose floats lie off the
raw grid reads its formula's enclosed overload, which takes every lane as a form
of its enclosure, so the box's symbols survive the parameters the kernels read
as floats. It costs more an instruction, and a regional evaluator answers
its interval reading whichever is asked.

No step of an evaluation leaves the carrier unseen. An interval whose exact
hull leaves the carrier is the unbounded `FixedInterval.Entire`, and every
interval operation given it answers it. So a bounded result proves that no step
overflowed. The evaluator uses that proof once, at construction, to find its
**frame** (`Frame`): the widest power-of-two cube about the origin over which
the whole program's bounds stay bounded.
- Inside the frame, every point step's value lies inside a bounded interval, so
  no point step can wrap.
- Outside it, `TryDistance` refuses the position rather than wrapping it into a
  wrong answer, and `TryDistanceBounds` refuses any box reaching past it.
- A program that overflows everywhere (dilated by the carrier's whole range,
  say) has a negative frame and answers nowhere.
- Typical programs reach 2⁶⁰ raws or more. A trapezoid's squared distance
  leaves the carrier near 2³⁹ raws, so its frame is a few million units.
  Polygon and sweep comparisons keep full-width raw squares; their bounds
  use full-width lengths and impose no carrier-rounded squared-distance limit.

Capsule, trapezoid and polygon projections share
`FixedInterval.SegmentParameter`: its two extreme corners call the same
one-rounding point kernel as the evaluator. A squared length narrowed to an
interval first can contain zero for a millimetre segment, or overflow for a
large one, even though the clamped parameter fits. The shared hull avoids
both and keeps the zero segment's parameter exactly zero. Capsule packing
also carries the true float reciprocal below a centimetre, so the rendered
projection follows the same segment.

Every point answer therefore lies inside its box's bounds, or both refuse. Every
instruction joins the proof, so adding an instruction to a program can only
shrink its frame.

A query pays only for what can move its answer. Both walks, `TryDistance` at a
point and `TryDistanceBounds` over a box, skip only what they can prove leaves
their answer exactly as walking every instruction would: the same distance,
material and gradient at a point, the same interval over a box, so a certified
sweep reads the same bounds and reaches the same outcome.

The proofs are reach certificates (`SdfFieldEvaluator.Certificates.cs`), built
once from the compiled fixed-point stream, never from the float program or an
instance's declared bound. Each shape gets one by following its chain from its
reset the way the walks evaluate it:
- A quantized rotation is not an isometry. Its linear map contracts or dilates a
  point by up to twice the quaternion's distance from unit length, in
  proportion to the point's distance from the rotation's origin, so a
  certificate's gain falls below one by that much, and the kernel's rounding
  adds a few raws. A unit sphere a hundred thousand units out behind a
  45-degree turn answers about 0.15 nearer than its exact sphere, and the
  certificate allows for it.
- Centres come from the compiled translations in double, so a translation of
  2²⁴ then 1 lands where the fixed-point walk puts it, not where a float sum
  would.
- A uniform scale divides with rounding and scales every later candidate; a
  fold, a non-uniform scale or any other point op leaves the chain without a
  certificate.
- Sphere, Box, ScreenSlab, Cylinder, Torus, Capsule and Trapezoid have local
  distance-like certificates. Superellipsoid has a point-only field-gain
  certificate; an uncovered shape leaves its chain and instance always walked.

A point certificate bounds the candidate below by its gain times the distance
to its centre, less a radius. A box certificate bounds the candidate
interval's lower end the same way, less a multiple of the box's half-diagonal
for each rotation that turned the box (the interval rotation encloses the
turned box in an axis-aligned one), and bounds the interval's width.

The superellipsoid has a **point-only field certificate**. It is not a
Euclidean distance-to-enclosing-sphere bound. Let F be raw One, s the smallest
positive compiled radius raw and rmax the largest. Each scaled-ratio coordinate
q is the exact |p|·s/r rounded once to nearest (`FusedArithmetic.MultiplyDivide`),
so it differs from its ideal raw value by at most half a raw, and the
certificate's outward E is one raw at every radius. Rounding the product
|p|·s to the carrier first would cost F/(2r) raws, a millimetre at a
centimetre radius, and make the field read further from its own surface than
the true distance. No arbitrary dimension ceiling is imposed; nonpositive
compiled radii or an unrepresentable certificate simply leave the primitive
walked.

For the admitted exponent interval, the maximum q/m is exactly One and its
power is exactly One. Component powers stay in [0,One]; their sum is in
[One,3One], whose positive root stays at least One in the actual numeric
kernel. These are sign/range facts about `FixedQ4816.PowMagnitude`,
`Log2Wide`, `PowExponentQ56` and `Exp2Q56`, not an assumption of approximate
power monotonicity: the wide logarithm is nonnegative at these root bases;
balanced negative fractions retain their positive integer-part margin; the
exponential has positive coefficients/table and a mantissa below its signed
carrier limit. A numeric-kernel change must preserve those facts or update the
certificate proof. At exponent two, the full-width nearest-rounded,
saturating vector norm is also at least its largest integral component.
The centre arm gives -s. Thus the computed primitive is at least max(q)-s,
giving the local bound, with p and v in metres:

```text
g = (s/rmax)/sqrt(3)
v >= g*|p| - (s+E)/F
```

This also bounds the zero-level body's extents, but it does not replace the
primitive's exact value with geometric distance. The theorem applies only
inside the evaluator's frame, whose uncullable interval walk proves every
ratio and final product fits the carrier. The new certificate has `Boxed=false`;
no interval skip is granted by this point proof.

`LocalCertificate.PointGain` defaults to one for distance-like fields. Through
a transform chain, local gain g scales both the final gain and the point's
transform-error allowance:

```text
Gain = g*(1-PointB)/Scale * PointScaleLow
Radius = (g*(PointA+PointB*|localCentre|)+localRadius+PointSlack)
         * PointScaleHigh + 0.5/F
```

The existing outward conversion then rounds the gain down and radius/inverse
gain up. `Reach.TryOf` requires a nonzero representable gain and inverse before
converting; that is a certificate representation restriction, not field
admission. `Reach.Least` clamps before multiplying when required >= twice its
limit: gain<=2 implies inverse>=2^31, and below that threshold the product is
under2^125. Large smooth margins therefore cannot wrap into a false clearance.
The existing strict union and scope/segment rules retain distance/material
ties and instruction order.

The walks skip:
- An **instance** that joins the answer by hard union: its shapes compose by
  union outside a scope, and each scope is one level deep and pops by union.
  A point walk skips it when its lowering members' certificates clear the
  running answer: inside a scope a union is the lesser operand, a smooth union
  at least that less k/4, and a subtraction or intersection at least the
  accumulated operand, so the lowering members, less the scope's slack and
  scaled by its pop, bound the instance. A clipped scope is bounded by its
  operands, never by the smaller solid it clips to: intersecting two long,
  perpendicular boxes makes a small cube, but the maximum of the two box
  distances still underestimates distance to the cube at a diagonal point. A
  box walk skips it when the lower end of every interval it can join reaches
  the running upper end, which leaves the running interval bitwise. The
  interval blends inside a scope read their operands more than once, so a
  scoped instance's box certificate also carries what its blends can lose: a
  lower bound and a width bound followed blend by blend when the program is
  built.
- A **chain** of shapes from a `ResetPoint` to the next one or an instance
  boundary, when its certificate clears the running answer, inside a scope the
  scope's. A union at or above the answer is not taken; a smooth union at least
  its radius plus k·2⁻¹⁵ plus 16 raws above it rounds h to exactly one in either
  walk and returns the answer bitwise; a subtraction whose negated candidate
  lies at or below the answer is not taken. So a chain clears with its largest
  smooth margin, and against the answer's negation too when it carves.
- When every compose outside a scope is a hard union, the answer is the least
  of the instances' own answers. The first instance the running answer cannot
  skip first walks the nearest instance on its own; its answer joins where that
  instance stands, and every instance whose certificate exceeds it (for a
  point, strictly, which keeps an earlier equal candidate's material) is
  skipped.

A box near one
object of many walks a fraction of the program; the overloads taking
`instructionsWalked` report the instructions each walk visited, and
`SdfFieldEvaluator.PointWork` and `SdfBoundsCache.ProcessWork` count them
process-wide. Their prepass-bound counters separately count every cheap instance
rank, including point-only ranks in the box walk, so fewer visited instructions
does not hide added ranking work. Construction counters report cumulative logical
payload created for nullable shape-reach analysis and retained instance/member/
segment/index arrays; scratch counters report reach-array creations and element
payload at their actual allocation doors. These exclude array headers, list
capacity and other analysis/rotation buffers. They are neither live ownership
nor physical/process memory and do not introduce a second memory account.
A rotation reads each coordinate once per axis:
the exact rotation is linear in the point, so its enclosure is that matrix over
the box, widened by the four raws the point code's two rounded stages can miss
it by, and met with the step-by-step enclosure. The matrix assumes neither
stage wraps, and a stage can leave the carrier while the rotated point stays
inside it, so the two meet only where the step-by-step enclosure is bounded,
which proves both stages representable; where it is not, the rotation is
unbounded and the frame stops short of it. A half turn, which the creation
emitter writes, then bounds a box as tightly as the unrotated program bounds the
box's image, where the step-by-step enclosure alone triples its width.

Two certified queries are built on it:
- **`TryCertifiedSweep`** moves a sphere along a displacement by conservative
  advancement. Each step is the certified clearance times the field's step
  scale (the inverse of its Lipschitz bound), and the step's whole segment is
  then proved clear by one bounds query over its box expanded by the radius,
  with a positive lower field bound throughout. The centre's field alone cannot
  prove a sphere clear when the field's gradient exceeds one. A sphere swept
  this way never passes through a surface, however thin the surface or however
  long the step. A step that only
  samples the field at its ends tunnels through such a surface.
  The fraction it returns is a `UnitInterval32` on the 2⁻³² grid it advances
  on, never rounded coarser, so two sweeps of one displacement compare by how
  far each proved.
  If the initial sphere cannot be proved clear, the result is `Contact` at zero
  travel with the original centre. A box whose bounds are unbounded (it reaches
  past the frame) proves nothing, so the sweep stops `Exhausted` there, never
  `Clear` and never `Contact`.
  A positive contact tolerance ends the sweep in `Contact` once the proved
  clearance is that small. Conservative advancement nears a face ever more
  slowly, so without one a body pressed against a wall spends its whole budget
  on the last sliver every tick.
- **`TryCertifiedLineOfSight`** splits a segment into boxes until each is proved
  clear, or a point of it is proved inside. Anything it cannot prove within its
  budget is `Undecided`, and so is a segment reaching past the frame.

Both take a bounds-query budget and report the queries they spent, each one
walk of the program over one box, so a caller counts its cost. A run under a
smaller budget is a prefix of the run under a larger one. A cut-short sweep keeps
the ground it proved, and a cut-short line of sight is `Undecided`. A line of
sight also has a ceiling whatever its budget,
`CertifiedLineOfSightMaximumBoundsQueries` (2·(2¹⁷ − 1)). The segment splits
on the Q16 grid of its own length, so no piece lies deeper than sixteen
halvings, and each costs at most two queries.

The sweep is written once, as `CertifiedFieldSweep`, over the `IFieldBounds`
seam in `Puck.Maths`: a step scale and a bounds query over a box.
`SdfFieldEvaluator` implements it, and so can any field that encloses its own
answers over a box. `FieldBoundsUnion` encloses the lesser of two fields and
refuses a box either part refuses, so a body is swept clear of a program and a
field lattice at once. The seam's `ICertifiedSweepQuery`, `CertifiedSweep` and
`CertifiedSweepOutcome` are what a consumer, such as the physics contact solver,
reads.

`SdfFieldBoundsLawTests` sweeps every op, shape and blend's point answers
through boxes against the bounds, and holds the bounds interpreter's rule sets
to the point interpreter's. `SdfCertifiedQueryLawTests` holds the sweep to a
thin wall at speeds up to 100,000 units a step, with the fixed-step stepper as
the red leg, and holds a contact tolerance to ending the approach in a few
queries just off the face, and a large clearance times a large step scale to
proposing the whole step. `SdfFieldEvaluatorCullLawTests`, `SdfFieldEvaluatorScopedCullLawTests`
and `SdfFieldEvaluatorCullBoundaryLawTests` hold every point answer, material
and gradient, and every box's bounds bit for bit, to a cull-off reference (the
same instructions with no instance declared and every chain opened by a zero
elongation, which keeps no certificate) across scoped, smooth, carved, clipped
and tied instances, a quantized turn far out, a translation sum past a float's
precision, a certified sweep reading a turned shape's loose interval, and
random fields of turned, scaled and mirrored shapes.
`SdfFieldOverflowLawTests` sweeps programs whose constants and
positions reach the carrier's ends, and holds every point answer inside its
bounds or both refusing.

### Contact on a relieved or blended solid

One field serves drawing and contact. A solid placement whose creation carries
relief, or whose shapes meet by a smooth or carving blend, compiles a field
collider whose surface is the creation's fixed-point program (its contact
shapes, their blends and any relief over their union), not its primitives
(`WorldColliderSet.ReliefCollider`). `WorldColliderSet` keeps its grid and
bounds cull, everything else stays analytic, and there is no world-wide switch
to field contact. A body advances by the certified field bound: the solid
field's solvers carry a `CertifiedFieldSweep` over the contact bounds, spending
at most `FixedFieldContactSolver.DefaultSweepBoundsQueryBudget` bound queries
(`WorldSolidField`). Grounding and the slope test read the field's normal, so
the walkable slope is the drawn slope.

### Region tapes

A point query's skips are decided again at every sample, over the whole
program. For a program the size of a world that deciding is the cost: the
debug world's presentation field ranks about 1,900 instances and visits about
1,500 instructions a sample, to find the hundred or two that matter.

An evaluator constructed regional (`SdfFieldEvaluator.IndexesRegions`) decides
once per region instead. It keeps, for each cube of the world a point query
has touched, a tape: the ranges of the instruction stream a walk at any point
of the cube has to read. Cubes are 16 units on a side at the root and halve to
2 units, each recorded over its parent's tape, and a cube whose tape is short
stops dividing. A point walk reads the tape of the cube its point lies in and
still makes its own skips at its own point.

A tape is the record of one box walk over the cube. The walk carries the
interval that encloses the accumulator of every point walk in the cube, as any
bounds query does, and drops three things against it:

- **What a certificate clears everywhere in the cube.** The point walk's own
  skip, asked at the cube's nearest point to the certificate's centre against
  the interval's upper end. Where the primer orders the walk, its clearance is
  held one raw past the primer's upper end, because an instance it skips may
  stand before the primer in the stream, where an equal candidate would keep
  its own material.
- **An inert join.** The candidate the walk enclosed over the cube stands at
  or past the accumulator's upper end for a union, and past it by the smooth
  union's identity margin for a smooth union, so the join leaves every point's
  distance and material as they were. This needs no certificate, so it reaches
  the shapes and folds that carry none: a repeat's copies are enclosed by the
  fold's own interval rule. A chain whose joins are all inert goes whole, its
  point ops with it. In a chain that goes on to a join that is not inert, the
  inert joins before that one go singly and the chain's point ops stay.
- **Everything before a take-over.** The first two are skips at a chain's own
  place in the stream, so they keep every chain that stands before the nearest
  geometry in stream order. The third applies at a chain's first join that is
  not inert, at the root's scope depth. A walk that entered the stream at that
  chain's `ResetPoint` reaches the join holding the far seed every walk starts
  from, because the chain's earlier joins are already dropped. Where the
  candidate stands below both the accumulator's lower end and the far seed by
  the blend's margin, that walk and the whole stream's leave the join with the
  candidate and its material, so everything before the chain goes. A program
  emitted in rows needs this: beside one shape of a grid of a thousand, it is
  the difference between reading a few shapes and reading a few dozen. The
  rule stops at that first join. A chain that has already joined by another
  blend (an exclusive or does not order its operands), edited the field or
  crossed a scope holds something a walk from its `ResetPoint` does not, and
  a tape always keeps a scope's push with its pop.

Each drop leaves every point walk in the cube with the distance and material
it had, so a regional evaluator answers what a plain one answers, to the bit.
Nothing is dropped on a tolerance or on a value at one point, and a tape keeps
the stream's order. `SdfFieldEvaluatorRegionLawTests` holds the two evaluators
to each other on a fold across its seam, tied candidates, a staircase of
smooth unions, relieved scopes and carves, a chain that joins by another blend
or pops a scope before a join that would take over, and on the raws either
side of every region face.

Regions are immutable once published, so queries on any thread share them. A
region of the presentation field is recorded by the second point query that reaches it: the first only
marks it and reads the region around it (the whole stream, for a root cube), so
queries scattered over a world record nothing and cost what a plain query
costs. The index holds a bounded number of marks and regions and drops them
all when it reaches its limit. `world.counters sdf.regions` reads regions recorded, the
instructions the recording walks visited, the instructions the tapes hold and
the drops. Regions pay for a program large enough that walking all of it is
what a query costs; the presentation field and the server's per-collider
fields are regional.

A box query reads the same tapes (`SdfFieldEvaluator.TryDistanceBounds` on a
regional evaluator). The box is cut along the faces of the regions it meets,
at the least region edge that is at least twice the box's widest side, so it
meets at most two regions an axis. Each part is walked over its own region's
tape, as a child region's recording walks its parent's, and the answer is the
hull of the parts. A part lies inside its region's cube, where the tape
answers what the whole stream answers at every point, so the hull encloses
every point answer in the box. It is as certain an enclosure as a plain
evaluator's and usually a tighter one, since each part is a smaller box, but
it is not the same interval. A box wider than half a root region, and a
program too short to divide a region, are walked over the whole stream.

A box's interval depends on the tape it was walked over, where a point's
answer does not. So a box query never reads the marks: it records every
region on the way to the one it reads, and its interval is a function of the
program and the box alone, whatever queries came before and whenever the
index last dropped its regions. Contact reads these intervals, so two runs of
a world, or a run restored from a checkpoint with a cold index, agree. An
evaluator the simulation reads is built to record on its point queries too
(`recordsRegions`, as the per-collider fields are), so the tape a point reads
is also a function of the program and the point alone: its answers would
repeat even if a tape ever dropped something it should have kept, and its
work counts repeat between runs. A marking evaluator's point work counts
under `sdf.point.marked`, apart from the counts runs are compared on.
`SdfFieldEvaluatorRegionLawTests` holds a box's interval to the whole
stream's point answers across it, and to the interval an untouched index
gives, for boxes inside one region, across region faces of every edge and
across the origin.

A body on a relieved creation proves its capsule clear with a few such boxes
a tick, so their cost follows the shapes beside the body and not the size of
the creation. `world.counters sdf.bounds` reads the boxes asked, the walks
made and the instructions they visited.

### A surface normal in one walk

A tape is recorded over its cube and 2⁻⁵ units either side, so it answers
every point within that pad of the cube. That is what lets
`SdfFieldEvaluator.TrySurfaceNormal` read the six central taps of a gradient
as one walk of the tape of the point's cube, in place of six point walks. The
walk is the wide reader: the stream read in double precision at several
points at once, one point a lane of a hardware vector, with none of the point
walk's skips.

The wide reader is the third lowering of the shared formulas
(`SdfFieldFormulas`), after the fixed-point C# and the kernels' HLSL, so it
states no shape, blend or op again. What a formula calls that is not a formula
(a shape with a hand-written reader, the lattice noises) it reads a lane at a
time through the fixed-point reader. It reads distances alone and answers a
float vector, for presentation: nothing decides a hit, a contact or a
material on it, and a march's samples stay fixed point. A double holds every
fixed-point operand exactly, but the two readers round differently, so a wide
answer is held to the fixed one by an angle (`SdfFieldEvaluatorWideLawTests`),
never by bits. Where the wide reader cannot answer (the point's cube is not
recorded yet, its tape holds an op with no formula, the point stands within a
step of the frame) the fixed-point gradient does. `world.counters sdf.wide`
reads the walks, the instructions they visited and those refusals.

Pruning research has different preservation contracts.
[Barbier et al., Lipschitz Pruning (2025)](https://wbrbr.org/publications/LipschitzPruning/)
construct region-local reductions of primitive CSG trees.
[Hubert-Brierre et al., Accelerating Signed Distance Functions (2025)](https://perso.liris.cnrs.fr/eric.galin/Articles/2025-lod.pdf)
also consider proxy nodes that change field values away from the surface while
preserving conservative or Lipschitz properties. Those proxies do not satisfy
this evaluator's exact point/material/gradient and interval contract merely by
preserving a zero surface. Extend the existing certificate machinery against its
actual rounded arithmetic before introducing another field representation.
The preprint
[Witnessed Boolean Contracts](https://arxiv.org/abs/2610.39650)
examines why sign/value closeness alone does not guarantee gradient-projected
witness stability. It is a research lead, not a replacement for Puck's numerical
proofs or an adopted query algorithm.

## What determinism means here

Puck's determinism contract is a single sentence: **simulation state is a pure
function of data plus tick plus inputs, at a fixed code version.** Given the
same world document, the same sequence of per-tick input snapshots, and the same
tick count, the simulation produces bit-identical state regardless of which
presentation backend is attached or how long the wall clock takes. Presentation
(pixels, eased cameras, artistic float work) is outside the bit-identical
contract.

That contract only constrains one side of the engine. **Simulation state is
fixed-point; presentation is float, and always has been.** The distinction
is not "old code is fixed, new code is float"—it is a permanent boundary.
Anything that decides what happens in the world—physics, gameplay
outcomes, anything a query like `TryGroundHeight` feeds back into a
decision—must be `FixedQ4816`/`FixedVector3`/`FixedPosition`, with no
wall-clock reads and no unseeded randomness. Anything that only decides how
something is *shown*—a camera's eased transition, an anchor's published
position, a shading tweak—was never required to be fixed-point,
because nothing reads it back into a decision. An anchor
([Motion and views](motion-and-views.md)) is exactly
this: it is *produced from* an already-decided fixed-point pose, converted
to float once at the moment of publishing, and its only consumers are
camera math. The float never has anywhere to leak back into simulation
state, so it never threatens the contract.

**The contract and the gates are not the same thing.** The contract is what must
always be true. The gates—hash comparisons and golden replays—are the evidence that it currently *is* true, and
evidence gets re-measured, not treated as sacred. A design is never watered
down just to keep a gate green; if a change legitimately alters measured
behavior, the gate's expectation gets re-captured against the new reality,
not the other way around. This is why the query system's own verification
instrument—the drift check that compares the evaluator's answers against
an independent GPU render and against the baked provider—is a *measured*
tolerance, frozen at what it actually observed, rather than an aspirational
number tightened until something breaks.

The evaluator's own guarantee is itself evidence of the contract rather than a
substitute for it: three independently constructed evaluators over the same
program and the same points hash bit-identical. That is what "deterministic"
cashes out to at the code level—not "close enough," but the same bits,
every time, by construction.

## Surface normals and field gradients

`IWorldQuery` answers geometric questions about a world. A narrower,
separate interface—declared in `Puck.Maths`, so a field's producer and its
consumers can sit in sibling libraries that never reference each other —
answers a question one level more abstract, the distance to the nearest surface
and which way it lies:

```csharp
public interface IFieldEvaluator {
    FieldEvaluatorCapabilities Capabilities { get; }
    bool TryDistance(FixedPosition position, out FixedQ4816 distance, out int material);
    bool TryFieldGradient(FixedPosition position, out FixedVector3 gradient);
    bool TryFieldGradient(FixedPosition position, FixedQ4816 epsilon, out FixedVector3 gradient);
}
```

`TryDistance` is the field itself: the signed distance to the nearest
surface, negative inside geometry. `TryFieldGradient` is that field's
gradient—the unit-length direction of steepest distance *increase*,
i.e., straight away from the nearest surface. `SdfFieldEvaluator` estimates
it with a six-tap central difference over `TryDistance`—one ± pair per
world axis. It replaced the original four-tap tetrahedron probe, which is
equivalent only where the field is locally linear: at an edge or blend seam
the tetrahedron aliases curvature into a spurious tangential component (its
fingerprint is a normal with two exactly-equal components), and the contact
solver consuming that normal converted commanded planar momentum into a
deterministic tangential drift along walls. Central differences are exact
about a mirror-symmetric probe point only when every transform between the
probe and the shape is exactly affine in fixed point—a reset and a
translate, nothing that rotates or scales the point first—so a mid-face
normal on that kind of geometry carries no off-axis component. A rotation in
the chain makes the two probe taps round independently (a quantized
quaternion is not bit-exact), leaving a residual tangential component of
about a thousandth of the normalized gradient—some 400 times smaller than
the tetrahedron's edge aliasing, small enough to be imperceptible during
play, and exactly zero on geometry that is not rotated.

The gradient is the whole primitive. The engine stops there on purpose —
nothing on this interface, or in its implementation, knows what a "planet"
or "down" or "gravity" is. The field only ever answers "which way is the
surface closer" and "which way is it farther": a geometric surface normal and a
clearance, which contact support and orientation read.

Gravity is not derived from this gradient. A world authors acceleration
independently of geometry (a uniform acceleration, placement-plus-mass
attractors, a point source by its surface gravity, or bounded local areas), and
the server solves it through `WorldGravityField`; the
[reference game design](../../../game/design.md#project-shape-rulings) states
the ruling. A consumer that wants field-following behavior, a repulsor or a
wall-hugging walker for example, reads the gradient itself and decides what it
means, the same way it would for any other geometric query.

---

## Related resources

- [.claude/skills/rendering/SKILL.md](../../../../.claude/skills/rendering/SKILL.md)
  —the `SdfFieldEvaluator` sync-pair entry (excluded-ops reconciliation,
  measured tolerances) and the "Composition, anchors, views, and queries"
  section's query provider summary.
- [AGENTS.md](../../../../AGENTS.md)—the determinism contract (core rule 4).
- Source: `src/Puck.Maths/FixedPoint/IWorldQuery.cs`,
  `src/Puck.Maths/FixedPoint/IFieldEvaluator.cs`,
  `src/Puck.SignedDistance/Queries/SdfFieldEvaluator.cs`,
  `src/Puck.SignedDistance/Queries/BakedWorldQuery.cs`.
