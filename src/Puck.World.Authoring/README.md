# Puck.World.Authoring

The authored-content document families `Puck.World` embeds inline:
`puck.creation.v2` (`CreationDocument`/`CreationCanonicalizer`) and
`puck.music.v1` (`MusicDocument`), both
riding the shared `DocumentCanonicalizer` core in `Puck.Assets`—which also
owns the `puck.tune.v1`/`puck.synthesizer-patch.v1` families (`Puck.Assets.Documents`),
so the ROM forges can consume them without a world assembly.

The SM83 ROM forge is `Puck.HumbleGamingBrick.Forge` (see the `rom-forge`
skill); the AGB forge is `Puck.AdvancedGamingBrick.Forge`.

`CreationDocumentJson.Read` reads a composed creation from the caller's
UTF-8 cursor. It checks each root shape for omitted members while the row
is in the input buffer. Missing IDs follow row order and missing transforms
use the identity pose. An explicit zero or null remains explicit. The writer
uses the generated creation contract on the caller's JSON writer.

## The creation frame

Every `puck.creation.v2` position, rotation, and camera offset is authored in
the engine's own frame: right-handed, +Y up, −Z the front a creation faces
(the way a body walks and a camera looks), +X its right. A placement turns and
moves that frame and nothing converts it. A text run, a face light and a screen
face their local +Z, so one on a creation's front turns a half turn about up.
A `puck.creation.v1` document was written in the retired author frame (x and z
mirrored); validation refuses it and `puck migrate frame` converts it.

The primitive vocabulary and its dimensions belong to `Puck.SignedDistance`:
`SdfSolidPrimitive` names the shapes and `SdfSolidGeometry` is the one place
that decides a primitive's unit shape, so an authored `scale` of `(1,1,1)` is
the primitive's unit size. `CreationGeometry` keeps only the document-shaped
half—the reach a whole creation implies, shapes and text runs together.

| Primitive | Unit shape | `scale` reads as |
|---|---|---|
| Sphere | r = 1 | radius |
| Box | half-extents (1,1,1) | half-extent per axis |
| Capsule | r = 1, endpoint (0, 0.5, 0) | `x`/`z` = radius, `y` = cylindrical section length (total height = 2·radius + length) |
| Cylinder | r = 1, half-height 1 | `x`/`z` = radius, `y` = half-height |
| Cone | base r = 1, half-height 1, apex r = 0 | `x`/`z` = base radius, `y` = half-height |
| Ellipsoid | radii (1,1,1) | radius per axis |
| RoundCone | lower r = 1, upper r = 0.5, height 1 | scaled per axis |
| Torus | major 1, minor 0.4 | scaled per axis |
| Prism | XY profile extruded along Z | profile X/Y half-extents, extrusion half-depth |
| Superellipsoid | radii (1,1,1), `exponent` (default 2) | radius per axis |
| Polyhedron | circumradius 1, `polyhedron` (default `Tetrahedron`), `rounding` (default 0) | circumradius per axis (uniform is exact; non-uniform is render-only bound) |
| Sweep | a quadratic Bezier `curve` (creation-unit control points/radii, NOT a unit shape) | must be uniform; bakes onto the curve's own lengths |

A `Prism` shape's optional `taper` is its top width divided by its bottom width:
0 gives a triangle, 1 a rectangle, and omission uses 0.5. Rotate the shape to
reverse or redirect the taper. This makes tapered armor plates and roof sections
without assembling them from overlapping boxes. `dilate` adds a rounded edge;
its radius expands the authored profile rather than cutting a flat chamfer.
An optional `profile` selects `RoundedRectangle` (`cornerRadius` is a fraction
of the smaller half-extent), `Polygon` (`sides`, 3–32), `Ellipse`,
`ChamferedRectangle` (`cornerRadius` maps to a 45-degree bevel radius instead
of a fillet), or `Convex` (`vertices`, 3–32 clockwise points in local XY
inside the unit square—each coordinate in [-1, 1], the frame every profile
is scaled from and the frame the prism's cull reach covers—convex and
non-degenerate; `cornerRadius` is a fraction of the raw vertices' own
inradius; omission is sharp). Separate `rounding` adds an edge fillet within
the remaining inradius and extrusion half-depth. Omission uses `Trapezoid`.
`Path` adds bounded curved contours and variable-width strokes; see
[curved path profiles](../../docs/rendering/sdf/materials-and-primitives.md#curved-path-profiles)
for the segment vocabulary, error tolerance, budgets, and contact limitation.
Extrusion caps stay flat; corner rounding or chamfering shapes the outline,
while `dilate` rounds the depth edges too. Polygon and ellipse profiles scale
their canonical outline in X/Y; a convex profile's vertices carry their own
shape and ride the shape's scale the same way. These are existing VM
instructions (a convex profile's vertices live in a side table the packed
program's own word stream carries), not meshes or additional shader opcodes.

A shape's optional `chamfer` (Box, Cylinder, and an extruded Prism only) cuts a
flat 45-degree bevel—the edge treatment `dilate` explicitly does not—by a
world-unit radius, refused by name past `SdfSolidGeometry.MaxChamfer` and
refused by name alongside a nonzero `rounding` on the same shape. A Box emits
as an extruded `ChamferedRectangle` at the plain Box's own outer extent and
with its conventional edge fillet on top of the chamfer (so its collider and
its `chamfer: 0` limit are the plain Box), a Cylinder as a revolved one; a
Prism's chamfer instead bevels its existing profile's cap rims
(RoundedRectangle, Trapezoid, or Ellipse profiles—a Polygon or Convex
profile's lanes are already spoken for and reads a zero ceiling). A cap
chamfer never erodes the profile, so its ceiling is the profile's true
inradius and the extrude half-depth: a triangular prism admits a chamfer
where it admits no rounding.

A shape authored `type: "Superellipsoid"` generalizes `Ellipsoid` with an
`exponent` field (finite in [2, 8]; null = 2, the ellipsoid itself—an
`Ellipsoid` emits the identical instruction). Larger exponents round the solid
toward a box. The field is 1-Lipschitz for the whole admitted range, so no
ellipsoid or superellipsoid needs a march correction or a field scope, however
unevenly it is scaled.

A shape authored `type: "Polyhedron"` selects one exact convex solid of
`SdfPolyhedron` via its `polyhedron` field (default `Tetrahedron`) at unit
circumradius `1`, with optional edge `rounding` clamped to `0.9` times the
scaled inradius. Uniform scale evaluates exact distance in both rendering and
field contact; non-uniform scale rides `Scale` as a conservative render-only
bound. In `WorldColliderSet` and `WorldCollider.FromCreation`, analytic colliders
stand in with the oriented bounding box (`scale` half-extents padded by
`margin`), while field-backed contact (`WorldSolidField` / `CollidesAsField`)
evaluates exact `SdfShapeType.Polyhedron` distance.

A shape authored `type: "Sweep"` requires a `curve` (`ShapeCurveDocument`): a
quadratic Bezier `a`/`b`/`c` (each a literal `[x,y,z]` or a
`state.<row>[.<key>]` reference) swept with a radius tapering between
`radiusStart`/`radiusEnd` plus a mid-span `bulge`, optionally 1-4 `strands`
orbiting the curve at `strandOffset` and rate `twist`—the pipeline's hair locks
(one strand) and braid (three, `twist: 4`). `curve` is admitted only on, and
required on, this type; the curve's own control points and radii already carry
creation-unit dimensions, so `scale` must be uniform. Not a closed solid: no
collider, no panel/trims/flare/shear/bumps/domain. `bulge`/the radius taper/
`strandOffset` are each capped as a ratio to the authored radii, past which the
shape's field can no longer be proven conservative—the `MaxSweep*` constants
in `SdfProgramBuilder.Sweep.cs` carry the exact ratios and what they guard.

Animated and static stamps use the same profile. The deterministic field
supports trapezoids, rounded rectangles, chamfered rectangles, convex
profiles, and superellipsoids; polygon and ellipse profiles are refused for
field contact until that interpreter supports them. The analytic contact
provider retains conservative primitive bounds.
Character looks do not replace the body's authored collision kit.
Creations have no shape-count ceiling. Rigid copies share one local bake and
palette, costing one root transform and one draw each; independently moving
parts own additional slots. Panels, trims and glyphs increase field work, bake
time and resident bytes. `puck creation stats` reports that work and encoded
bytes; the running World's bake and GPU counters report actual mesh work and
residency. Skin members, GPU indices and per-pixel volumes retain explicit
representation guards; none is silently truncated.

## Canonical form and the creation pin

`CreationCanonicalizer.Canonicalize` validates a creation, normalizes it, and
serializes the result through `CreationJsonContext.Document`, the generated
metadata using `DocumentJsonOptions.Shared`'s spelling. The pin it reports
is the `ContentPin` of exactly the bytes it returns, and a world's
`prototypes[].hash`, when authored, must equal it. Canonical form is a fixed
point: canonicalizing the canonical document, its bytes read back, or the
document after it rides a world file yields the same bytes.

Normalization clamps and fills defaults, and it brings rotations and
directions (a shape's or text run's `rotation`, a panel's `face`, domain
normals and axes) to unit length. A value whose squared length lies within
2^-20 of 1 is already unit and keeps its authored bits; any other is divided
by its length in double precision and rounded once, which lands it inside that
band. Renormalizing a unit value in float would move its last bits, so the
band is what makes the form a fixed point. `CreationCanonicalFormLawTests`
holds every prototype a shipped world boots to both laws.

## Animation: drivers, waveforms, joints

A creation animates itself from three composable parts, none of which names a
creature or a vehicle in engine code.

In a world, a placed creation with drivers uses the animated stamp pool even
without timeline frames. Its root pose supplies motion signals; time and shared
state signals work without an inhabitant. Such a placement has no body facts or
body-index state key. Animated placements retain the pool's shape and registration
limits and cannot use creation noise, distribution or mirror facets.

A creation-level `drivers` list (≤ 16) declares the **driver**—a scalar signal
read off the body the creation is stamped on, times a cadence, gated by a
conjunction of condition tokens. Each driver yields a phase φ and an eased weight
w ∈ [0, 1]; w eases toward 1 while every `when` token holds and toward 0
otherwise, over 0.15 s, and a driver at rest (w = 0) stops advancing.

`blendInSeconds` and `blendOutSeconds` override that exponential time constant
independently for each driver. Both accept finite, non-negative seconds; zero
snaps on the next positive frame delta. These are time constants, not clip
durations: about 95% of a transition completes after three time constants.
For example, a quick body pose and a slower wing assembly can read the same
`Airborne` gate through separate drivers. This changes presentation only.

```json
{ "name": "stride", "signal": "planarTravel", "cadence": 8.0, "when": ["Grounded", "moving"] }
```

| `signal` | Reads | Phase |
|---|---|---|
| `planarTravel` | horizontal rendered travel, m | integrates: φ += cadence · Δ, wrapped mod 2π |
| `travel` | total rendered travel, m | integrates |
| `time` | elapsed presentation time, s | integrates |
| `speed` | total rendered speed, m/s | sets φ = cadence · value |
| `verticalSpeed` | rendered vertical speed, m/s (positive rises) | sets |
| `turnRate` | rendered yaw rate about world up, rad/s (positive turns left) | sets |
| `travelDirection` | direction of the eased planar travel off the rendered facing, rad in (−π, π]: 0 forward, π backpedal, positive to the body's left; holds its last value at rest | sets |
| `lateralAcceleration` | eased planar acceleration across the facing, m/s² (positive left; speed × turn rate in a curving run) | sets |
| `forwardAcceleration` | eased planar acceleration along the facing, m/s² (positive as a run starts, negative as it brakes) | sets |
| `state.<row>[.<key>]` | the cell's value at the frame's tick | sets |
| `driver.<name>` | the phase an earlier driver reached this frame | sets |

Drivers advance in declaration order, and a driver reads only drivers declared
before it. A `driver.<name>` driver rides another's cycle at a multiple of its
rate: a walk set and a run set of swings on one stride, or a bob at twice it,
never leave step with it.

`cadenceBy` and `weightBy` (`{ "driver": "pace", "curve": "power-suit-stride" }`) read
an earlier driver's phase through the world's `curves` row as a function: the
row's height (Z) where its X equals the phase, held at the end knots outside the
row. `cadenceBy` multiplies the cadence every frame. `weightBy`, clamped to
[0, 1], replaces 1 as the level the weight eases toward while the gate holds,
over `blendInSeconds` while the level rises and `blendOutSeconds` while it
falls. With a `speed` driver as the X, a stride on `planarTravel` whose radians
per metre fall with speed lengthens its stride as it speeds up, and a run's
swings fade in by speed. The world validator refuses a row the world does not
declare and one not drawn left to right (open, each knot further along X than
the last, each tangent toward +X). Author each knot's `tangentYaw` as
`atan(f′)` and its `curvature` as `f″/(1+f′²)^1.5` of the function it samples; a
straight segment at a slant does not compile, because its fixed-point tangents
never lie exactly along its chord.

An integrating driver charges at most `WorldGaitDrivers.MaxTravelPerFrame` of
travel per frame, so a teleport cannot spin a limb through dozens of cycles. The
direction and acceleration signals come from the body's planar velocity eased
over 0.15 s (`WorldGaitKinematics`), in its own frame for the direction, so a
stick sweep turns the direction over a few frames rather than in one.

A setting driver may name a world `dynamics` row (`"dynamics": "body-turn"`): its
phase then follows cadence × signal through that row's second-order response
(frequency, damping, initial response) instead of tracking it exactly. A part
swung against a `turnRate` follower trails a turn and overshoots a little as it
settles; a lean on an acceleration follower builds and relaxes. A
`travelDirection` follower eases the short way across the ±π seam. An
integrating driver and a `driver.<name>` driver refuse `dynamics`, and the world
validator refuses a row it does not declare.

`when` is one token or an array of tokens that must all hold (a bare string reads
as a one-token gate and canonicalizes to the array form; absent is ungated, ≤ 4
tokens). A token is:

| Token | Holds while |
|---|---|
| a `Puck.Physics.Motion.BodyFacts` name—`Grounded`, `Airborne`, `Rising`, `Falling`, `InMedium`, `AtMediumBand`, `HoldingUnwalkable`, `Unsupported`, `AffectedBy` | the simulation publishes that fact |
| `moving` | the body's eased rendered speed is above `WorldGaitDrivers.MovingSpeed` (0.05 m/s) |
| `still` | the negation of `moving` |
| `always` | unconditionally—refused alongside any other token |

`moving`/`still` are derived by the client from the rendered pose, low-passed
over the same 0.15 s the weight eases over so the gate does not flicker at the
threshold. They are why a walker gated `["Grounded", "moving"]` returns its limbs
to vertical when the body stops without the simulation publishing anything;
gated on `Grounded` alone it would hold its last stride pose instead.
`moving` with `still` is refused—the gate could never hold. A token naming
no fact is refused by the world validator, which alone sees both vocabularies,
rather than gating the driver off silently.

A shape's `swings` (≤ 8) and `slides` (≤ 4) name a driver and turn (φ, w) into
motion—the **joint**—through a **waveform**:

```json
"swings": [{ "driver": "stride", "pivot": [0.5, 1.25, 0], "axis": [1, 0, 0],
             "amplitude": 0.6, "phase": 3.14159, "wave": "sine" }]
"slides": [{ "driver": "swell", "axis": [0, 0, 1], "amplitude": 0.05, "wave": "sine" }]
```

A swing turns the shape about `axis` at `pivot` by
`amplitude · wave(φ + phase) · w`; a slide displaces it along `axis` by the same
scalar. `wave` is `sine` (the default), `constant` (1 whatever the argument, so
the facet is `amplitude · w`: a POSE the driver's gate blends in—arms raised
while climbing—rather than a cycle), `halfSine` (`max(0, sin)`—a knee or
an elbow bends one way, so it takes this and a phase that puts the lobe on the
swing-through), or `linear` (the identity on its argument—a wheel or a rotor
takes amplitude 1 so the cadence alone reads as radians per metre or per
second). Character comes from the world, not the document: a driver's `cadence` and a
facet's `amplitude`/`phase` may be a `state.<row>[.<key>]` reference to a
numeric cell (resolved by the containing world like every other document
reference—a `draw` site rolls it at boot, a console write retunes it live);
a driver's `signal` may be `state.<row>[.<key>]`, whose value at the frame's
tick IS the phase (times the cadence)—a `cycle`-trait row is a clock every
client and every replay agree on; and `wave` may be `curve:<row>`, sampling the
world's `curves` row by arc fraction (Z is the value) so the shape of a motion
is drawn, not typed. The world validator refuses a curve or signal row the world
does not declare. A shape's `parent` names an EARLIER shape whose motion carries it,
pivots included: a forearm swung at the elbow with `"parent": "upperArmLeft"`
also rides the upper arm's swing at the shoulder, and a hand parented to the
forearm rides both—the skeleton is the parent chain, and a chain resolves in
declaration order so it can never cycle.

Worked rigs, all built from the same three parts:

| Rig | Driver | Facet |
|---|---|---|
| Walker limbs | `planarTravel`, cadence 8, `when: ["Grounded", "moving"]` | swings, axis X at the shoulder (y ≈ 1.25, x ±0.5) and the hip (y ≈ 0.45, x ±0.3), amplitude 0.6, contralateral (left arm φ+π, right arm φ, left leg φ, right leg φ+π) |
| Climber limbs | `travel`, cadence 8, `when: ["HoldingUnwalkable", "moving"]` | the same joints, axis Z, amplitude 0.5, diagonal pairs (left arm φ, right arm φ+π, left leg φ+π, right leg φ) |
| Wheel | `planarTravel`, cadence = 1 / wheel radius, `when: ["moving"]` | swing, axis X at the hub, amplitude 1, `wave: linear` |
| Rotor | `time`, cadence = radians per second, `when: always` | swing, axis Y at the mast, amplitude 1, `wave: linear` |
| Fish tail | `time`, `when: ["InMedium"]` | swing, axis Y at the tail root |
| Bobbing hull | `time`, `when: ["AtMediumBand"]` | slide, axis Y |
| Breathing chest | `time`, `when: ["still"]` (an idle breath) | slide, axis Z, small amplitude |
| Hips into a diagonal | `travelDirection`, cadence 2, `when: ["Grounded", "moving"]` | swing on the root shape, axis Y, `sine`: peaks on the diagonals, zero on a pure strafe or backpedal; the chest and head counter-swing part and all of it back toward the facing |
| Stride in the plane of travel | the same driver | on each thigh, about the hip: Y `sine` (undo the hips), Y `linear` at −½ (turn to the travel direction), the stride swing, Y `linear` at +½, Y `sine` negated; a strafe abducts into a sidestep and a backpedal strides backward |
| Trailing turn | `turnRate` through an underdamped `dynamics` row | root swing, axis Y, `linear`, negative amplitude; the chest and head swing positive so the upper body leads |
| Lean into a turn or a start | `lateralAcceleration` / `forwardAcceleration` through a `dynamics` row | root swings about the ground point, axis Z and X, `linear` |
| Stride that lengthens with speed | `pace` on `speed`; `stride` on `planarTravel`, cadence 1, `cadenceBy` a falling curve of `pace` in radians per metre | the stride swings, or the drivers below |
| Walk into run | `driver.stride` drivers weighted by curves of `pace`: one rising from half to whole, one from none to whole, and a bob at cadence 2 on the second | the stride swings on the first; the lean, bent elbows and bob on the others |

Every one of these is presentation-only: the facets are read where a body-rooted
stamp's per-frame transforms are packed (`Puck.World.Client.WorldCreationInstances`) and
nowhere else, so the emitted SDF program, the analytic colliders, the compiled
solid field, and simulation state are all blind to them. A swing's `pivot` and
both facets' `axis` are in the creation's frame. A shape carrying `domain` operators admits a `parent` but never a
facet of its own: the animated pool packs its slot with the rigid delta its
parent's chain imparts to creation space (identity with no parent) and applies
the domain ops against that carried frame before the shape's own static
rest pose, so the fold plane travels with the parent—a fold rides its
parent's frame, never its own swing, and the combination with an own
`swings`/`slides`, a named `frames` entry, an effector-chain bone, or a look's
`partDynamics` follower is refused by name. Only driver/effector motion reaches
it through the chain: a `frames` pose replaces the parent's BASE pose, which is
not part of the delta chain, so a frame-posed parent moves without its fold
(exactly as it moves without any other child the frame does not itself name).
The static stamper ignores `parent` entirely—a static placement carries no
dynamic-transform buffer for a delta to ride.

## Effectors: chains, targets, planting

For a limb that must lift clear during its swing, author `plant.swingWeight: 0`.
Outside the plant window, contact influence eases out while the named driver is
active; when that driver returns to rest, surface following returns so both feet
can settle. Omission keeps continuous target following. Intermediate values in
[0, 1] retain partial contact influence during the swing. Releasing the effector's
`when` gate clears its latched world point, so a later landing acquires a fresh one.

A creation's `effectors` list (any number; `CreationRig.Effectors` holds each one's bones) corrects the
driver-posed skeleton so a named tip reaches a target. The drivers still decide the
pose; the solve bends it.

```json
"effectors": [
  { "name": "handLeft", "chain": ["upperArmLeft", "forearmLeft"], "tip": "handLeft",
    "target": { "kind": "surface", "direction": [0, 0, 1], "reach": 0.6, "standoff": 0.03 },
    "when": ["HoldingUnwalkable"], "weight": 1.0 },
  { "name": "footLeft", "chain": ["thighLeft", "shinLeft"], "tip": "bootLeft",
    "target": { "kind": "surface", "direction": [0, -1, 0], "reach": 0.5, "standoff": 0.05 },
    "when": ["Grounded"], "plant": { "driver": "stride", "window": [0.0, 3.14159] } }
]
```

`chain` names the bones root→tip. Each must DESCEND from the one before it through
`parent`, and `tip` must be the last bone or descend from it—that is what makes the
chain one limb rather than a list of shapes. A bone's **joint** is the pivot of its
first `swings` entry, its authored `joint: [x, y, z]` when it swings nothing, and its
own position when it has neither. Two bones close analytically, bending in the plane
the driver-posed limb already bends in, so the authored pose decides which way an
elbow or a knee folds; three to eight bones—a tail, a tentacle, a spider leg with a
coxa—sweep by cyclic coordinate descent, stopping early once the tip is within
`WorldEffectorSolver.ReachedTolerance`.

| `target.kind` | Reads |
|---|---|
| `surface` | marches the client's shared static-scene query field from the posed tip along `direction` (in the creation's frame, so it turns with the body) up to `reach`, and places the tip `standoff` off the hit along the surface's own normal. A miss eases the correction out. |
| `body` | another population entity's root pose (`index`) plus `offset`, rotated into THAT body's attitude—a hand on a carried crate stays on its corner as it turns. |
| `state` | a `state.<row>[.<key>]` text cell spelling a world-space `[x, y, z]`, read at the frame's tick. |

`when` is the same gate a driver takes, eased over the same
`CreationDriverDocument.WeightSeconds`, and `weight` is a constant ceiling in [0, 1] on
top of it. The eased weight blends the GOAL rather than the solved pose—at weight w
the tip is asked for a point w of the way to the target—so a released effector eases
back onto the driver-posed limb through poses the chain can hold.

`plant` is the contact latch: while the named driver's wrapped phase is inside
`window` (radians, each end in [0, 2π); a `from` past its `to` names the interval
through the phase origin), the world target is held where it was when the window
opened. A quadruped's stance, a climber's hand on a hold, and a tentacle tip gripping
while the trunk sways are one mechanism with different windows. A teleport or a reused
body slot drops every latch, exactly as it reseeds a follower.

`plant.replant: { distance, seconds, height }` is the resting latch: while the plant's
driver is at rest, the tip holds the world point it stands on, and once the point its
target resolves to drifts more than `distance` from that hold it steps there over
`seconds`, along a half-sine arc rising `height` against the probe direction. Effectors
whose plants name the same driver step one at a time, so feet turning in place or
settling into a stance after a stop take alternate steps instead of sliding. A gait that
resumes mid-step latches afresh.

`align` (in [0, 1], omitted = 0) keeps the tip's sole on the contact. The solve only
moves the tip's origin, and the tip inherits whatever turn the chain made to get it
there, so a boot planted off its rest offset tilts with its shin. With `align` the
solved tip turns about its own origin, the shortest way, until the axis that pointed
against the probe `direction` at rest (creation up for a `body` or `state` target)
lies along the surface normal at the target; the normal is latched with the plant and
turns over a replant step, and a target with no surface aligns to world up. The turn is
scaled by `align` and by the same eased weight the goal blends by, so a plant with
`swingWeight: 0` leaves the swing's own toe-off and heel lift untouched off the ground.
The tip keeps the heading the chain gave it, and its own swings are levelled with the
rest of its tilt while it is on the ground. `standoff` stays measured to the tip's
origin: with the tip aligned, the origin's rest height above the sole is exactly the
standoff that puts the whole sole on the surface.

| Rig | Chain | Target | Plant |
|---|---|---|---|
| Climber's hands | `["upperArmLeft", "forearmLeft"]`, tip the hand | `surface`, `direction: [0, 0, 1]` (the body's own front), reach 0.6, standoff the palm's thickness | one per hold, windowed on the reach driver |
| Walker's feet | `["thighLeft", "shinLeft"]`, tip the boot, `align: 1` | `surface`, `direction: [0, -1, 0]`, reach a stride's clearance, standoff the boot origin's rest height | windowed on the stride driver, contralateral halves |
| Tail | four to eight segments, tip the last | `state`, a point a rule publishes | none—a tail tracks, it does not latch |
| Spider leg | `["coxaLeft1", "femurLeft1", "tibiaLeft1", "tarsusLeft1"]` | `surface`, `direction` the body's own down, which on a ceiling points UP the world | windowed per leg on a shared gait driver |

Effectors are presentation-only on exactly the terms the swings are: the correction is
folded into each bone's own per-frame delta in `Puck.World.Client.WorldCreationInstances` and
read nowhere else. A probe `direction`, a body `offset`, and a shape's `joint` are in
the creation's frame. A bone carrying `domain` operators is refused, on the same grounds a
swing on one is.

A `surface` target probes the field built from the world's SOLID placements only—the
same evaluator the chase camera's clearance sweep reads. A presentation-only placement
(a wallpaper-folded ground texture) is not in it, and neither is any body: a limb probes
what a body could stand on, never its own geometry or the decoration over it. A world
whose solid placements carry render-only warps admits no fixed-point query at all; every
probe there misses and every effector over one eases out.

`body.rig [body]` is the read-back: per driver its phase and eased weight, per effector
its weight, whether its latch is holding (`planted=yes|no`, or `stepping` mid-step), and the world point its tip is being asked for
(`target=(x, y, z)`, or `none` when nothing resolved), and for an effector that authors
`align` the share of the tilt it took out and the contact normal it aligned to
(`align=w normal=(x, y, z)`). It reads the pool's latched
values, never a fresh advance, so a piped run can fence twice and assert a planted
target is unchanged while `body.where` moved.

## Shape domain operators

`ShapeDocument.Domain` (`ShapeDomainOp`) is a `$type`-discriminated, ordered
list mirroring `SdfProgramBuilder`'s domain-operator family, applied in
creation space—after the placement/creation frame chain, before the
shape's own translate/rotate/scale. An absent/empty list is a no-op and
keeps a creation's canonical bytes and hash unchanged.

The render path applies them as point folds. The contact paths—the analytic
collider set and the fixed-point solid field—take the rigid copies
`SdfDomainExpansion` derives instead, so contact carries every copy the fold
draws. An op with no expansion is refused by name on a solid placement.

| `$type` | Builder call | Contact |
|---|---|---|
| `symmetry` | `SymmetryPlane(normal, offset)` | 2 copies |
| `repeat` | `RepeatLimited(spacing, start, stop)`, centred on the subject's cell of the lattice laid out from `origin` | one rigid copy per cell in the inclusive `start` to `stop` range. Omit an endpoint to leave the corresponding sides open for rendering. Contact needs finite endpoints. |
| `polar` | `RepeatPolar(count, axis, mirror, materialStride)`, sandwiched between a translate to and from `origin` | `count` copies, doubled when `mirror` is set |
| `wallpaper` | `WallpaperFold(group, cell, limit, plane, materialStride)`, mirror groups only; `limit` a whole number of cells for a square group, unbounded (absent) for a hex group, which is bounded by intersecting it (a scoped placement's render bound composes through its blends, so the intersected creation is as bounded as its clipper) | none—refused on a solid placement |

`repeat`/`polar` carry an optional `origin` (creation units; null = the creation
root, unchanged behaviour)—the point their fold centres on instead of the
root, so an off-centre lattice or pivot does not saturate its cell/sector
clamp against the wrong boundary. A repeat's physical copies sit at the same
offsets from the fold regardless of `origin` (a translation's copies are
origin-invariant); a polar's pivot moves with it, and its render-bound reach
widens by twice the origin's distance from the root (`ShapeDomainOps.Reach`).
`SdfDomainExpansion` applies the same origin to the rigid copies it derives,
so a solid placement's colliders land where the render's fold does.

Copies compose across the list, capped by `SdfDomainExpansion.DefaultCopyBudget`.
Expansion is exact only for a prototype inside the fold's fundamental domain:
on a symmetry plane's positive side, inside a repeat's centre cell, between a
polar sector's walls. A prototype straddling a wall renders clipped and
collides whole.

### Canonical copy-to-fold lowering

`CreationCanonicalizer` automatically lowers maximal contiguous runs (2 to
`SdfDomainExpansion.DefaultCopyBudget` shapes) of unreferenced, identical rigid
hard-union copies into a single folded shape (`CreationCanonicalizer.Folds`) whenever
every sample's `SdfFieldEvaluator` fixed-point distance is bit-identical to the
unlowered union:

- **Linear grids (`ShapeDomainOp.Repeat` → `SdfOp.RepeatLimited`):** Complete 1D, 2D,
  or 3D axis-aligned Cartesian grids whose steps and anchor round-trip exactly in
  `FixedQ4816` (`>= 0.001 m`), sharing an identity or axis half-turn rotation on a
  convex primitive reflection-symmetric across every repeated axis (`Sphere`, `Box`,
  `Cylinder`, `Capsule`, `Ellipsoid`, `Superellipsoid`, `Cone` on X/Z, octahedral or
  icosahedral `Polyhedron`, extruded `Ellipse`/`RoundedRectangle`/`ChamferedRectangle`
  `Prism`), with each subject stamp box fitting inside its repeat cell.
- **180° opposite pairs (`ShapeDomainOp.Polar` → `SdfOp.RepeatPolar`):** Two copies at
  exact opposite offsets `±r` along the fold plane's primary axis `u` with identical
  axial/secondary coordinates, exact `FixedQ4816` midpoint, a 180° axis-turn
  relationship, a convex primitive symmetric across both plane axes `(u, v)`, and
  positive-half-space subject bounds (`low[u] >= origin[u]`).

Smooth blends, non-uniform or non-exact Q48.16 steps, mixed materials or templates,
asymmetric/non-convex primitives (such as `Cone` along Y, `Tetrahedron`, or `Torus`
in-plane), overlapping copies, referenced shapes, and higher-order polar rings
(`count >= 3`, whose Q48.16 mirror normals round differently from explicit copies) stay
unlowered as authored.

## Field ops: Dilate, Onion, and the blend radius

`ShapeDocument.Dilate`/`Onion` (an inflation radius, a shell thickness) and
`Smooth` (the blend radius against the field accumulated before the shape) are
creation units, but unlike `Rounding`/`Chamfer` they are never baked into the
primitive's own local geometry—`SdfOp.Dilate`/`Onion` act on the running
WORLD-space accumulator directly, and a `ShapeBlend` instruction's blend
radius composes the shape's already-world-scaled candidate into it, so
neither is reached by a preceding `Scale` chain op the way a baked-local
modifier is. The one shape emission (`ShapeEmission.Emit`, which static
placements and the animated pool both call) therefore multiplies them by its
frame's `FacetScale` explicitly rather than relying on the chain's own `Scale`
op. `Dilate`/
`Onion` on an otherwise scope-free shape open the same one-deep field scope a
panel would (below)—unscoped, they would inflate
or hollow every shape emitted before them in the whole program, not just this
one.

## Round seams and cellular relief

`GrooveUnion` removes a round tube along the intersection of two fields;
`PipeUnion` adds that tube to their union. Both use `smooth` as the radius
in creation units. With incoming distances a and b and h = sqrt(a²+b²),
groove is max(min(a,b), r-h), and pipe is min(min(a,b), h-r).
There is no separate groove-width field. Radius measures the tube in field
coordinates; its physical cross-section depends on the angle between surfaces.

A panel seam uses two overlapping Box shapes pitched toward each other:
give them positions [-0.6,0,0] and [0.6,0,0], scales [1,1,0.3], and Y
rotations +0.36 and -0.36 radians. The first uses Union; the second uses
`"blend": "GrooveUnion", "smooth": 0.12`. Their intersecting front faces
carry a recessed line.

A pipe-joint bead uses two Cylinder shapes of scale [0.65,1,0.65], at
[0,-0.25,0] and [0.45,0.35,0]. Rotate the second by pi/2 about Z and give
it `"blend": "PipeUnion", "smooth": 0.28`.

A shape's `cells` object adds actual surface relief:

```json
{
  "amplitude": 0.28,
  "frequency": 4,
  "mode": "F1",
  "randomness": 0.46,
  "seed": 3751
}
```

Attach this object as `cells` on a unit Sphere to produce a cellular
surface. For ridged cell boundaries, use `mode: "F2MinusF1"`,
`amplitude: 0.24`, and `randomness: 0.2`.
Frequency is cells per creation unit; amplitude is field displacement in
creation units. The emitter restores the shape's rigid frame after emitting
its geometry and before sampling the relief, including on warped shapes.
Placement scaling preserves the pattern by converting frequency inversely
and amplitude directly.

Randomness is the side length of the centered feature-position box inside
each unit lattice cell. F1 admits [0,0.46]; F2MinusF1 admits [0,0.20].
These conservative ceilings keep both nearest features inside a fixed
27-cell neighborhood. Frequency must be finite in (0,8], amplitude in [0,4],
and 1 + amplitude*frequency*L must not exceed 8, with L=1 for F1 and
L=2 for F2MinusF1. Invalid fields are refused by name.

Twist, bend, flare, shear, bumps, warp, displace and erode take a per-shape clamp when a field scope is
available. Inside a creation or group scope, the same warp stays on its own
shape chain, while the enclosing scope's clamp applies to all its siblings.
Static erosion is emitted in either scope form and reads zero-valued lanes;
live state-driven erosion requires a body's dynamic lanes.
Panels, trims, and cells require field isolation for their operation and are
refused when that scope is unavailable. This is a semantic restriction;
warps sharing a conservative bound remain valid.

`puck creation stats --world <path> --prototype <id>` lists warp-bearing
shapes and the actual global and scoped clamps for unit-scale static and
pooled rest geometry. `world.budget` reports the live global scale, count of
scoped/shared clamps, and the worst scope's scale, instruction range,
instance, and shape count. A global scale of one can coexist with strong
shared clamps; their factors are field bounds, not measured GPU cost.
`ShapePointOps` derives the shared scope decision from the point chain's emission
mask. Static and pooled emission, static bake partitioning, bounds and detail use it.
Solid contact shares twist and bend through the fixed-point field interpreter;
its rotation intervals contract with the query box using directed interval trigonometry.

Cells require a closed primitive and a per-shape field scope. Sweep,
grouped shapes, detail-only shapes,
and creations that need an outer field scope are refused; use separate
prototypes when combining these features in a scene. Authoring cells affect
render geometry; solid-placement colliders retain the base primitive.
The low-level `CellDisplace` op also has a deterministic fixed-point evaluator.

## Shape panel (second-material inset)

`ShapeDocument.Panel` (`ShapePanelDocument`) is a second-material inset face
region: an eroded copy of the same primitive, offset along a local `face`
(a direction, normalized at canonicalization; null = `+Z`; zero-length or
non-finite refused by name) and composed with its own `material`—positive
`depth` recesses it (Subtraction, the floor exactly `depth` below the plate's
face) and negative raises it proud by exactly `|depth|` (Union). `inset` and
`depth` are creation units, scaling with the placement on both emission paths
(the static stamper's own `Scale(transform.Scale)` chain op reaches them
automatically; the animated pool multiplies them by the placement scale
explicitly before resolving). `inset` erodes the copy on every local axis
(`shape scale − inset`,
floored above zero—a sharp-cornered shrink, not a rounded Minkowski erosion,
since nothing can isolate a `Dilate` field op to the copy alone inside the
shared scope below), clamped to the shape's smallest local half-extent
(`SdfSolidGeometry.HalfExtent` over X/Y/Z); `depth` clamps to `±2·h′`, `h′`
being the ERODED copy's half-extent along `face`—deeper, a recess is an
enclosed void and a raise a detached slab. `ShapePanelDocument.Resolve` is the
one derivation both paths emit from: with `h` the plate's half-extent, a recess
translates the copy by `h + h′ − depth` and a raise by `|depth| + (h − h′)`.
`CreationDocument.StampShapeCount` counts the expanded operands for bake-work reporting; it is not an admission budget.

The shape emission (`ShapeEmission.Emit`, for static placements and the animated
stamp pool alike) opens a one-deep field scope
(`SdfProgramBuilder.PushField`/`PopField`) around `[plate, panel]` so the
panel's compose bites only this shape, never a sibling occupying the same
space, and emits the copy
from its own `ResetPoint` chain rather than after the plate's shape
instruction, whose emission may leave a persistent `Scale` op behind. The
creation emitter refuses panels outside that independent-shape recipe:
a `Plane` (no meaningful face), a domain-folded
shape, a grouped shape (the pool's own group scope), and a creation whose OTHER
shapes force `CreationStampEmitter.RequiresScope` (a non-Union blend, an
engraved text run, or a noise facet)—the static path then shares one scope
across the whole creation without lowering per-shape panel copies. The VM's
second scope level lets a text-bearing moving creation isolate its complete
field while retaining existing independent group scopes; it does not add new
panel or trim authoring combinations.

Render-only, like `Domain`: `CreationStampEmitter.EmitFixed`/
`VisitFixedPrimitiveCopies` never read it, so a panelled solid placement's
collider is identical to the same shape with no panel. Verified by
`ShapePanelLawTests`.

## Shape trim (second-material band against a reference)

`ShapeDocument.Trims` (`ShapeTrimDocument[]`, at most `ShapeTrimDocument.MaxTrims`
= 4) paint a second-material band onto a shape's own surface wherever it sits
near another, EARLIER-declared shape in the same creation—`Shape` names it
by `ShapeDocument.Name`, mirroring `Parent`'s own "declared before" rule. A
Subtraction cutter riding the host's own `Group` is the common case (the
carve's own edge becomes the trim's guide); a plain plane-like Box with blend
Union works too. Only the reference's own primitive geometry (type, scale,
taper, profile, lift, rounding, chamfer) and pose are re-read—its own
blend, panel, and trims play no part, and a reference carrying `Domain` ops
or a non-zero `Group` is refused by name (its copy is re-emitted from its own
slot and authored pose alone, so a fold's images or a group's chain could not
be followed). `Width` (creation units, finite
and positive) is how far outward from the reference's own surface the band
reaches; `Material` is the band's own palette slot; `Inset` (creation units,
`[0, ShapeTrimDocument.MaxInset]`, default `0.003`) is described below.
`CreationDocument.StampShapeCount` reports each trim as 2 operands of bake work (the host's own
copy plus the reference's own copy), matching `Panel`'s own convention.

Each trim opens a scope of its own (`SdfProgramBuilder.PushField`/`PopField`)
AFTER the host's own emission—sequential per trim, never nested (a shape
carrying several trims opens and closes one scope per trim in turn). The
scope composes two candidates against the host's own already-present, plain
instance: the host's own copy, nudged narrowly CLOSER than the plain surface
by `Inset`—a real `Dilate` field op at a POSITIVE radius, exact and
isolated since nothing else has joined the scope's accumulator yet—then
the reference's own copy, its own scale grown by `Width`
(`ShapeTrimDocument.DilatedScale`, the mirror image of a panel's own eroded
scale—a sharp-cornered growth, not a rounded Minkowski dilation), composed
with blend Intersection. The scope pops via Union into the SAME accumulator
the host's own plain shape already folded into: since `max(a, b) >= a`, a
genuine EROSION of the host copy (a negative `Dilate` radius) is provably
always beaten by that already-present plain surface and would never render—
`Inset` growing the copy outward instead is what lets it win narrowly, and
only near the reference (Intersection with the reference's dilated copy does
not additionally push the candidate past the plain surface there); away from
the reference it loses by default, since `Inset` is small.

Refused by name for the same reasons `Panel` is: a shape carrying `Domain`
ops or a non-zero `Group` (both leave the trim's scope nowhere of its own to
open), and a creation whose OTHER shapes force
`CreationStampEmitter.RequiresScope`. Render-only, like `Panel`:
`CreationStampEmitter.EmitFixed`/`VisitFixedPrimitiveCopies` never read it, so
a trimmed solid placement's collider is unchanged. Verified by
`ShapeTrimLawTests`.

## Shape detail (visual-only geometry)

`ShapeDocument.Detail` (bool, null = false) marks a shape VISUAL-ONLY: it
holds no contact geometry, while the baked frame samples it like any other
shape, so a thin subtraction against a plate bakes in as a seam and a small
union carrying its own material as a rivet, painted through the bake's
point-sampled materials.

The shape emission (`ShapeEmission.Emit`) threads `Detail` into
`SdfSolidGeometry.AppendScaledPrimitive`'s emission of the shape's OWN
instruction only—never into a panel's or a trim's second copy, so `Detail`
is refused by name alongside `Panel` or `Trims` on the same shape rather than
leaving those copies' own detail visibility undescribed.
`CreationStampEmitter.EmitFixed`/`VisitFixedPrimitiveCopies` skip a detail
shape outright (no collider, not even a plain one—unlike Panel/Trims, which
emit their host shape's own collider unchanged and only skip their second
copy), and `WorldDefinitionValidator`'s solid-placement collider count does
the same. Verified by `ShapeDetailLawTests`.

## Bounded volumes (`volumes[]`)

`CreationDocument.Volumes` declares bounded participating media beside
the shapes. Each `flow` uses an oriented `halfExtent` box, with its mouth
at +Y and advection toward -Y. A `cloud` fills a smooth ellipsoidal envelope
inside that box with advected three-dimensional noise. The renderer integrates
both on sky rays and after opaque shading, clipped against opaque depth;
neither creates a collider. `enabled: false` omits a volume from emission.

A volume declares `position`, `rotation`, `halfExtent`, and a `ramp`
of one to four ascending `{ density, color }` stops. The ramp maps local
density to emission before integration. `axis`, `width`, `speed`,
`seed`, `steps`, `intensity`, `extinction`, `pulseAmplitude`, and
`pulseFrequency` control its shape, motion, and integration.
Optional `intensityLane` selects anonymous render lane 0..3; omission
uses unit gain. Zero extinction uses the transparent integration limit.

A flow is a Gaussian column along `axis`. Its radius runs linearly from
`width` at the mouth to `width × spread` at the far end: `spread` (default 0)
tapers it to a point, 1 keeps a straight column, and more widens a cone. Its
density falls by the remaining axial share raised to `fade` (default 1, falling
linearly to nothing; 0 holds it). `noiseScale` is its noise-cell size (default
`width`), so a narrow jet with larger cells stays continuous instead of breaking
into dots. `noiseDepth` (default 1) is the share of the density the noise
modulates, in [0, 1]. Below 1 the density on the axis at the mouth reaches 1,
so the ramp's top stop draws a bright core there.

For clouds, `width` is the noise-cell size, `coverage` (default 0.55) is in
[0, 1], and `softness` (default 0.18) is in (0, 1]. `axis`, `spread`, `fade`,
`noiseScale` and `noiseDepth` are flow-only; `coverage` and `softness` are cloud-only. Clouds use the ramp and a height tint
for illumination, without cloud shadows or multiple scattering. They are
bounded media, independent of the sky's two-dimensional cloud layer.

Optional `parent` names a shape frame; omission uses the creation root.
The frame and all creation-unit lengths follow placement scaling.
`CreationCanonicalizer.ValidateVolumes` refuses invalid values; it refuses no
count. Every enabled volume of every placement and body is a candidate for the
frame's volume table of `SdfProgramBuilder.MaxVolumes` entries, shared by all of
them (`SdfWorldTables.HeldVolumesOf`). A volume whose `intensityLane` reads zero
or below takes no entry. Past the table's entries, the frame keeps the live
volumes its views see nearest and does not draw the rest; `world.budget`
prints the held, idle and dropped counts. Overlapping volumes composite in
entry-distance order; their densities are not integrated as a combined medium.

## Sculpting: authoring creations in code (`Sculpting/`)

A creation may be authored in code instead of by hand—the document stays
the source of truth either way, since a sculpt only ever produces a patch
over it. `CreationBuilder` is a fluent, allocation-light builder over
`CreationDocument`: `Shape(...)` authors one shape (every `ShapeDocument`
field, including `Chamfer`/`Panel`), enforcing the topological invariant
(a `parent` must already be declared, ids are unique) at author time rather
than deferring to a final pass; `Mirror(side => ...)` runs `side` once for
`Left` (sign +1, suffix "L") then once for `Right` (sign -1, suffix "R");
`Chain(...)` authors a parent-chained bead sequence (a braid, a tail);
`AxisAngleDegrees`/`Multiply`/`Identity` build quaternions that INTERN by
value—two shapes authoring the same rotation share one instance, named by
axis letter and magnitude (`"z90"`, `"zm90"` for -90) or, for a product, by
its two operands' names joined with `-` (`"z4-z180"`); `FixedId` pins a
shape's id for a world's looks/parts to reference; `CarryRig` copies a
shape's `swings`/`slides` forward by name from an existing document (the
rig-preservation primitive every re-generation needs) and is a no-op on an
already-referenced facet, so applying it twice changes nothing the second
time.

`StateHoisting.Apply` is the generator's post-pass, generalized: every
interned rotation (or only ones two or more shapes share, by policy) becomes
a shared `Text` state cell; every scale two or more shapes share becomes one
too, its name derived from the first sharing shape's own name (trailing
digits, then a lone trailing "L"/"R", stripped); a swing's LITERAL pivot
equal to a named joint, or LITERAL amplitude equal to a named tuning value
(under a caller-supplied `(driver, shapeName) -> cell` selector), binds to
it. A value that is ALREADY a `state.<row>.<name>` reference—carried
forward by `CarryRig`—is left untouched, which is what makes hoisting
idempotent: applying a sculpt to its own settled output changes nothing.

`SculptPatch` is the world-document patch primitive: an ordered list of
`UpsertRow`/`RemoveRow` (by an id/name key—never an array index) and
`SetMember`/`RemoveMember` (a dotted path whose segments may carry ONE
`[field=value]` selector each, e.g. `looks.rows[name=default-mech].motion.poses`)
operations over a raw `JsonObject`/`JsonArray` tree. It understands JSON
only—no `Puck.World.Schema` type, since that project depends on this one
(the reverse reference would cycle)—so a sculpt builds the sections it
does not own a Schema type for (`render`, `rules`, `state`, `dynamics`,
`cameras`, `views.layouts`, a look row) as raw JSON matching the document's
own wire spelling, and its caller (the `creation.sculpt` console verb)
is the one that serializes a `CreationDocument` row
through `CreationJsonContext.Document` and validates the patched WHOLE
document through `WorldDefinitionSerialization`/`WorldDefinitionValidator`.

`ICreationSculpt` is one registered generator: `Sculpt(SculptContext)`
returns the `SculptPatch` it would apply, where `SculptContext.Document` is
the world document as it stands right now (live or on disk)—a sculpt reads
it to carry rig data forward by name; it never writes to it directly.
`CreationSculptRegistry` ships empty—a sculpt is registered by a
composition root or a test through `CreationSculptRegistry.Register`. Apply
a registered sculpt live through `creation.sculpt <name>`
(`Puck.World.Console`).

`SculptPatch.TouchedRows` groups a patch's results by row for a caller that
resubmits whole rows: a `RemoveMember` is a modification of the row it
descends into (re-upsert from the patched tree), and only a `RemoveRow` that
found its row marks it `Removed`. `UpsertRow` into an absent section creates
object intermediates and the array itself only at the final segment
(`state.world` on `{}` yields `{"state":{"world":[…]}}`). A patch fault (a
path descending through a non-object, a malformed selector) throws
`InvalidOperationException`/`FormatException`; both callers turn it into a
named refusal that writes and submits nothing. Laws: `SculptPatchLawTests`.

## Documentation

📚 [Worlds and federation](../../docs/overview.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
