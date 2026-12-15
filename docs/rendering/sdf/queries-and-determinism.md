# Queries and determinism

Rendering turns an `SdfProgram` into pixels; simulation asks that same world geometric questions—*is there solid ground under this character's feet*, *does a swept capsule hit a wall*, *is line of sight clear*. Because those answers drive gameplay state, they must produce **bit-identical** results on every machine and every run, completely independent of GPU drivers, graphics APIs, or frame rate.

This chapter explains why simulation queries stay strictly separate from the GPU renderer, introduces `IWorldQuery` and its fixed-point evaluators, unpacks the interval arithmetic, reach certificates, and region tapes that keep world-scale queries fast without giving up mathematical proof, and defines Puck's surface-normal and determinism contracts.

## Why simulation queries never read the GPU

If gameplay code read back GPU depth buffers, baked triangle meshes, or GPU ray-march results, authoritative simulation would inherit every non-deterministic quirk of real-time graphics:

- Floating-point rounding and transcendental instructions can differ in low bits across Direct3D 12, Vulkan, and GPU hardware vendors.
- Streaming residency and dynamic resolution change which meshes and detail levels exist on the GPU on any given frame.
- GPU readbacks inject asynchronous frame-latency stalls into a fixed-timestep simulation loop.

Puck eliminates those failure modes by enforcing a permanent wall between fixed-point simulation and floating-point presentation:

```mermaid
flowchart TD
    Doc["World data and SdfProgram"]
    Query["IWorldQuery and SdfFieldEvaluator"]
    CPU["Authoritative CPU sim (FixedQ4816)"]
    GPU["GPU presentation (float32 residency)"]
    Pixels["Frame passes and screen pixels"]

    Doc --> Query
    Query -->|"Bit-identical fixed-point"| CPU
    Doc --> GPU
    CPU -->|"One-way float anchors"| GPU
    GPU --> Pixels
```

The query interfaces live in `Puck.Maths` (`IWorldQuery`, `IFieldEvaluator`, `IFieldBounds`), keeping physics and gameplay completely decoupled from rendering assemblies. Every input and output uses deterministic fixed-point types (`FixedQ4816`, `FixedVector3`, `FixedPosition`), and every query call is synchronous.

## The five query verbs

`IWorldQuery` defines the five geometric questions gameplay and physics ask of a world:

```csharp
public interface IWorldQuery {
    bool Raycast(
        FixedPosition origin,
        FixedVector3 dir,
        FixedQ4816 maxDist,
        out RayHit hit);
    bool SphereCast(
        FixedPosition origin,
        FixedVector3 dir,
        FixedQ4816 radius,
        FixedQ4816 maxDist,
        out RayHit hit);
    bool Overlap(FixedPosition center, FixedQ4816 radius);
    bool TryGroundHeight(
        FixedPosition position,
        FixedQ4816 probeUp,
        FixedQ4816 probeDown,
        out FixedQ4816 groundY);
    bool LineOfSight(FixedPosition from, FixedPosition to);
}
```

| Verb | Question answered | Typical use |
| --- | --- | --- |
| **`Raycast`** | Nearest surface hit along a ray up to `maxDist`. | Hitscan checks, laser probes, sightlines. |
| **`SphereCast`** | Nearest contact for a swept sphere of `radius` up to `maxDist`. | Character capsule sweeps and clearance probes. |
| **`Overlap`** | Does a sphere at `center` intersect solid geometry? | Spawn validation, placement checks, trigger tests. |
| **`TryGroundHeight`** | Surface Y directly above or below `position` within `[−probeDown, +probeUp]`. | Ground snapping for walking bodies. |
| **`LineOfSight`** | Is the straight segment from `from` to `to` unobstructed? | AI visibility and targeting checks. |

Every direction argument is normalized internally so callers never have to pre-normalize. Every `RayHit` reports `Point`, `Distance` (for a sphere cast, the sphere center's travel distance), `Material`, and `Confidence`—and leaves `Normal` as `FixedVector3.Zero` so hits never pay for six extra field evaluations unless the caller explicitly asks `IFieldEvaluator.TryFieldGradient` at `hit.Point`.

### Fidelity versus determinism (`WorldQueryConfidence`)

Each cast hit carries a `WorldQueryConfidence` tag:

```csharp
public enum WorldQueryConfidence {
    // March could not complete a safe proof and resolved conservatively.
    Bounded = 0,
    // Live fixed-point evaluator converged onto the surface.
    Exact = 1,
}
```

> [!IMPORTANT]
> `WorldQueryConfidence` is a **fidelity** signal, not a determinism signal. Both `Exact` and `Bounded` results are bit-identical for the same inputs on the same provider.

Whenever a query cannot finish a proof—because the step budget ran out, the safe fixed-point advance shrank below one Q48.16 tick ($2^{-16}$), or a hierarchical world position left the program's representable frame—it resolves **conservatively**:

- Casts (`Raycast`, `SphereCast`) and visibility (`LineOfSight`) report an obstruction tagged `Bounded` at the last safely reached center—never a false "clear."
- `Overlap` scales the field by its Lipschitz bound (comparing `field * StepScale` against `radius`) and reports **occupied** whenever a populated program cannot represent the query point—never silently declaring an unreadable point empty.

## Live field providers and readings

Every query provider in Puck evaluates the **live SDF program** directly. Puck never maintains a separate quantized heightmap or baked collision mesh alongside the program: a second quantized artifact would break overhangs and multi-story interiors and force determinism to track which cache version a tick read.

### `SdfFieldEvaluator` and its two readings

`SdfFieldEvaluator` is a hand-written fixed-point twin of the GPU interpreter (`mapCore`) that compiles an `SdfProgram` once into `FixedQ4816` instructions. Its constructor validates the entire stream up front and **throws immediately**, naming the first unsupported instruction, rather than silently approximating part of a scene.

Which instructions and shapes it admits depends on its **`SdfFieldReading`** (`SdfFieldEvaluator.IsSupportedOp` and `IsSupportedShape`):

| Reading | Purpose | Admitted ops | Admitted shapes | Refused |
| --- | --- | --- | --- | --- |
| **`SdfFieldReading.Contact`** | Authoritative physical clearance for gameplay and physics | 18 contact ops: `ResetPoint`, `Translate`, `Rotate`, uniform `Scale` (and `MirrorX`), `RotatePlane` (twist/bend with scoped `1/L` clearance), `Elongate`, `ShapeBlend`, `Repeat`, `RepeatLimited`, `RepeatPolar` (the dihedral reflection fold), `SymmetryPlane`, `Onion`, `Dilate`, `PushField`, `PopField`, `NoiseDisplace`, `CellDisplace`, `ReliefRow`. | 20 analytic/table shapes (`Box`, `Capsule`, `Sphere`, `Torus`, `Cylinder`, `Plane`, `Vesica`, `RoundedRectangle`, `RegularPolygon`, `Star`, `RoundCone`, `Trapezoid`, `Ellipse`, `ScreenSlab`, `ChamferedRectangle`, `Superellipsoid`, `ConvexPolygon`, single-strand `Sweep`, `Path`, `Polyhedron`). `Detail`-flagged shapes are excluded. | All 9 `RenderWarpOps`, non-uniform `Scale`, multi-strand `Sweep`, `TransformDynamic`, and 2 render-only shapes (`Glyph`, `SampledRegion`). |
| **`SdfFieldReading.Render`** | Measuring the exact field the GPU draws (baked-mesh audit, CPU bake) | All 27 non-dynamic ops—adds non-uniform `Scale` (as `mapCore`'s min-axis lower bound), multi-strand `Sweep`, and all 9 `RenderWarpOps` (`WallpaperFold`, `LogSphere`, `CellJitter`, `Displace`, `DomainWarp`, `AxialProfile`, `Shear`, `GaussianPush`, `LaneErode`). | **All 22 shapes**—adds `Glyph` (using the bound `FontAtlasImageData` and optional `glyphCell` stroke widening) and `SampledRegion`. | `TransformDynamic` only (the mesh audit bakes each dynamic slot's pose into `Translate`/`Rotate` before evaluating a group). |

Under `Render`, bounds, reach certificates, and region drops enclose every packed single-precision float parameter via `FixedInterval.Enclosing`. That guarantees mesh-bake skip decisions hold for the exact float field the GPU kernels sample—not only for the nearest Q48.16 raw values.

### Banded grids and safe sphere advances

Two helper layers wrap `SdfFieldEvaluator` to turn raw field evaluation into fast, safe queries:

- **`FieldWorldQuery`** implements `IWorldQuery`'s deterministic ray, sphere, ground, overlap, and line-of-sight marches over any `IFieldEvaluator`.
- **`SdfDistanceGrid` and `SdfBandedFieldEvaluator`** speed up open-air queries without sacrificing contact accuracy. `SdfDistanceGrid` lazily caches exact evaluator samples at cell corners in 8×8×8 blocks. Because an $L$-Lipschitz field cannot drop faster than $L$ per unit distance, subtracting a precomputed cell half-diagonal `Slack` from the nearest corner gives a guaranteed lower bound anywhere inside that cell. `SdfBandedFieldEvaluator` returns that cheap bound in open air and delegates straight to the exact `SdfFieldEvaluator` as soon as the bound enters `Band` (`ContactReach + Slack`), so every actual contact or overlap runs on the exact field.

> [!NOTE]
> **Sphere-cast advance formula:** Because `StepScale` ($1 / L$, conservatively floored via `FixedDirectedRounding.TryFloorFromDouble`) converts a raw field reading into a lower bound on Euclidean clearance, the safe advance for a sphere of radius $r$ is `field * StepScale - radius`—**never** `(field - radius) * StepScale`.

## Certified bounds over a region

Point-sampled ray marching has a classic blind spot at high speeds: if you sample a moving sphere only at the start and end of a big jump, it can tunnel straight through a thin wall sitting between the two samples.

**Interval arithmetic** closes that gap by proving facts about an entire 3D box at once. Instead of evaluating the program at a single point $\mathbf{p}$, `SdfFieldEvaluator.TryDistanceBounds(lower, upper, out FixedInterval distance)` evaluates the same compiled stream over an axis-aligned box $[\text{lower}, \text{upper}]$ using outward-rounded fixed-point intervals:

- Every fixed-point operation produces an interval guaranteed to enclose the exact answer for every point in the box.
- Whenever a primitive or blend branches, the interval evaluator visits **every** reachable branch and takes the union of their hulls. A branch whose test compares a computed value that has overflowed answers `FixedInterval.Entire`.
- The sphere, box, capsule, torus, cylinder, plane, vesica, round cone, rounded and chamfered rectangles, regular polygon, star, polyhedra, every blend, and the folds, warps and field edits `Repeat`, `RepeatLimited`, `RepeatPolar`, `SymmetryPlane`, `RotatePlane`, `AxialProfile`, `Onion` and `Dilate` read an interval lowering generated from that formula in `SdfFieldFormulas`, so changing a formula changes its bound. A hand-written rule remains only where the formula uses a step the lowering cannot enclose (a power, a noise, the ellipse's root, a side table) or where the lowering would read one operand twice and enclose more loosely (`Elongate` and the trapezoid profile).
- A helper the formulas mark with `MarkBoxRule` is lowered by both box readers to a rule of the evaluator's own (its name with `Box` appended), which falls back on the helper's generated lowering. The reflection folds use three: a mirror fold `q − n·(2·max(q·n, 0))` takes its exact linear image over the box (`FixedAffineForms.Mirror` over forms), widened by the point fold's own roundings, where the step-by-step lowering would read `q` twice and widen about threefold per mirror; a dihedral mirror's angle `k·π/count`, a value of the instruction alone, is the point reader's own wherever `k` and `count` each hold one value, so the mirrors stand still over a box; and a whole fold (dihedral or icosahedral) meets its interval lowering with its affine lowering over the box, seeded and read back inside the rule, which carries a chain of mirrors as one turn where intervals hull the box at every mirror.
- For two iterative or non-polynomial shapes, the evaluator uses sound geometric enclosures instead of mirroring point loops: `Superellipsoid` (when $e \ne 2$) raises clamped `[0, 1]` ratios through `FixedInterval.Pow` (with the largest axis contributing exactly `1`), and `Sweep` bounds its curve search between the distance to the curve's control hull minus maximum radius/margin and the distance to the curve's start point.
- Capsule, trapezoid, and polygon segment projections share `FixedInterval.SegmentParameter`, evaluating the same single-rounding point kernel at extremal corners so millimeter-short segments never divide by a zero-containing interval and huge segments never overflow.

### Affine arithmetic tightens rotated boxes

Standard interval arithmetic suffers from the **dependency problem**. Imagine rotating a square by 45° and wrapping the resulting diamond in a new axis-aligned bounding box: the box grows much wider than the original square. Similarly, subtracting two correlated blend operands widens a plain interval by the sum of both widths, even when their variations cancel.

Passing **`SdfBoundsReading.Affine`** to `TryDistanceBounds` carries a `FixedAffineForm` (`Puck.Maths`) alongside each step's interval, generated automatically from the shared `SdfFieldFormulas`. The box's three axes become shared noise symbols, so rotated boxes stay tight and correlated blend terms cancel cleanly. At every step, the evaluator intersects ("meets") the affine range with the plain interval bound—guaranteeing the affine reading is always just as sound and never wider. (Warps built from trigonometry or exponentials, noise ops, and non-formula shapes fall back to fresh interval noise. The shear, which selects coordinates by axis, keeps its affine form. Regional evaluators always use plain interval bounds.)

### Overflow safety and the evaluator's `Frame`

If any intermediate interval exceeds the Q48.16 integer range, it widens to `FixedInterval.Entire`, and every later interval op propagates `Entire`. That turns interval bounds into an automatic **overflow proof**: whenever a box returns a bounded interval, no intermediate step inside that box can wrap.

At construction time, `SdfFieldEvaluator` runs one binary search to determine **`Frame`**—the widest power-of-two cube around the origin over which the entire program stays bounded:

- Inside `Frame`, no point evaluation can wrap. Typical worlds reach $2^{60}$ raws or wider; programs containing squared-distance terms like `Trapezoid` stop nearer $2^{39}$ raws (a few million world units).
- Outside `Frame`, both `TryDistance` and `TryDistanceBounds` refuse cleanly instead of wrapping into corrupt distances.

### Reach certificates make skips bit-exact

Walking every instruction in a large world on every point or box query would be far too slow. `SdfFieldEvaluator` skips distant instances and shape chains using **reach certificates** (`SdfFieldEvaluator.Certificates.cs`) derived strictly from the compiled fixed-point stream—never from floating-point bounds. Because each certificate proves mathematically that a skipped subtree cannot beat or blend with the running answer, every skip produces the **exact same bits** (distance, material, gradient, and interval) as walking the full stream.

| Certificate layer | What it proves and how |
| --- | --- |
| **Transform chains** | `Translate` centers accumulate in `double` precision so large coordinates like $2^{24} + 1$ match the fixed-point walk instead of float rounding. `Rotate` accounts for quantized quaternion norm drift ($\lVert M - \hat{R} \rVert \le 2 \lvert 1 - \lVert \tilde{q} \rVert^2 \rvert$) plus kernel rounding; exact half-turns preserve axis-aligned boxes tightly instead of tripling box width. Uniform `Scale` divides and scales downstream gains; folds and non-uniform scales leave a chain uncertified (always walked). |
| **Shape certificates** | Eight primitives (`Sphere`, `Box`, `ScreenSlab`, `Cylinder`, `Torus`, `Capsule`, `Trapezoid`, `Sweep`) carry distance-like local certificates supporting both point and box skips. `Superellipsoid` carries a **point-only field-gain certificate** (`Boxed = false`, no interval skip): using single-rounding `FusedArithmetic.MultiplyDivide` for $\lvert p \rvert \cdot s / r$, its local field satisfies $v \ge g \lVert \mathbf{p} \rVert - (s + E)/F$ with $g = (s / r_{\max}) / \sqrt{3}$, proven directly against the numeric kernel inside `Frame`. Uncertified shapes stay always walked. |
| **Walk skips and priming** | Evaluators skip hard-union instances (including single-level union scopes, accounting for smooth-union slack $k/4$ and clipped operand bounds) and individual `ResetPoint` chains whose certificates clear the running answer plus blend identity margins. When every top-level compose is a hard union, **nearest-instance priming** evaluates the closest instance first so farther instances skip immediately while preserving exact tie-break material order. |

Process-wide counters `SdfFieldEvaluator.PointWork` and `SdfBoundsCache.ProcessWork` record visited instructions alongside prepass ranking counts so reduced instruction visits never hide ranking overhead.

### Certified sweeps and line of sight

Two certified queries build directly on `IFieldBounds` to prove motion and visibility without blind spots:

| Certified query | How it works | Outcomes and guarantees |
| --- | --- | --- |
| **`TryCertifiedSweep`** (`ICertifiedSweepQuery`, `CertifiedFieldSweep`) | Advances a sphere along a displacement by conservative advancement: each step scales certified clearance by `StepScale`, then proves the swept sub-segment clear with one `TryDistanceBounds` box expanded by `radius`. `FieldBoundsUnion` combines two `IFieldBounds` sources so a body sweeps clear of an SDF program and a field lattice together. | Returns a `UnitInterval32` travel fraction on the $2^{-32}$ grid plus `Clear`, `Contact` (when the start sphere is not proved clear or clearance drops to `contactTolerance`, preventing infinite Zeno creeping), or `Exhausted` (budget spent or box left `Frame`). |
| **`TryCertifiedLineOfSight`** | Subdivides a segment depth-first on the Q16 grid until every piece's box is proved strictly positive, a midpoint box is proved strictly negative, or the budget ends. | Returns `Clear`, `Blocked`, or `Undecided`. No segment needs more than `CertifiedLineOfSightMaximumBoundsQueries` ($2 \cdot (2^{17} - 1)$) queries. |

Both queries obey a **monotonic prefix property**: running with a smaller budget executes the exact prefix of running with a larger one.

### Contact on a relieved or blended solid

One field serves both graphics and physics. When a solid placement uses geometric relief (`NoiseDisplace`/`CellDisplace`) or smooth/carving blends, `WorldColliderSet.ReliefCollider` compiles a fixed-point field collider directly from the creation's contact program while plain primitives retain their fast analytic colliders. Moving bodies sweep against it via `CertifiedFieldSweep` (`WorldSolidField`, capped at `FixedFieldContactSolver.DefaultSweepBoundsQueryBudget` box queries per sweep), and grounding and slope checks read the field's exact gradient so walkable slopes match what players see on screen.

## Region tapes accelerate world-scale queries

In a populated world with roughly 1,900 instances and 1,500+ instructions, recomputing per-instance skip decisions from scratch on every point sample dominates CPU cost. A regional evaluator (`SdfFieldEvaluator.IndexesRegions`) amortizes those decisions across 3D cubes called **region tapes** (`SdfFieldEvaluator.Regions.cs`).

When a query enters a cube of space, the evaluator runs one box walk over that cube (padded by $2^{-5}$ units on every face) and records a compact **tape** of only the instruction ranges that can possibly affect any point inside it. Each child records from its parent's tape. Root cubes are 16 units across and subdivide until the edge reaches 2 units or the tape has at most 32 instructions. For repeated render point queries a cube with more than 128 instructions can subdivide further, down to an edge of 0.125 units. Box bounds and authoritative queries retain the 2-unit minimum.

Recording applies three mathematically bit-preserving reductions:

1. **Certificate clearance:** drops any instance or chain whose point certificate clears the box's accumulator upper bound everywhere in the cube (retaining one extra raw past a nearest-instance primer to preserve tie-break material order).
2. **Inert joins:** drops any union or smooth-union join whose enclosed candidate interval lies strictly past the accumulator's upper bound plus its blend identity margin—reaching uncertified shapes and folds such as `Repeat`.
3. **Root take-over truncation:** when a chain's first active join at root scope depth lies strictly below both the accumulator's lower bound and `FarDistance` by the blend margin, every earlier instruction in the stream can no longer affect the answer and is dropped cleanly.

Because none of these reductions relies on floating-point tolerances or point heuristics, walking a region tape returns the **exact same distance and material, to the bit**, as walking the full program. Consecutive samples along a march carry a `RegionCursor` pointing at the current leaf cube so repeated samples skip hash lookups.

| Mode / call | Recording policy | Why |
| --- | --- | --- |
| **Presentation fields (`recordsRegions: false`)** | Marks a cube on the first point touch and records its tape on the second touch. | Scattered one-off presentation probes allocate zero tapes. |
| **Authoritative simulation (`recordsRegions: true`)** | Records every touched cube eagerly on the first point touch (used by per-collider fields). | Work counts and tape paths depend strictly on the program and query alone. |
| **Regional box queries (`TryDistanceBounds`)** | Splits the query box along region faces at the smallest cube edge at least twice the box's widest side, records each touched cube directly (ignoring lazy point marks), and returns the hull of the parts. | Guarantees checkpoints and replays compute the exact same interval. |

Inspect region and bounds traffic live with `world.counters sdf.regions` and `world.counters sdf.bounds`.

### Fast presentation normals with the wide SIMD reader

Because every region tape is padded by $2^{-5}$ units (`0.03125`) beyond its cube faces, all six central-difference gradient taps (`±0.01`) around any point inside the cube fall inside the **same** tape.

`SdfFieldEvaluator.TrySurfaceNormal` takes advantage of that guarantee using the **wide SIMD reader** (`SdfFieldEvaluator.Wide.cs`), which evaluates the shared `SdfFieldFormulas` in double precision across hardware `Vector<double>` lanes—processing multiple gradient taps per walk (with certificate-based chain skips over the taps' bounding box) instead of six separate scalar point walks.

> [!NOTE]
> `TrySurfaceNormal` is **presentation-only**. Its output is a single-precision `Vector3` for shading and diagnostics—never a gameplay or contact input. Whenever a point's cube is unrecorded, its tape contains an op without a wide lowering, or the point lies within one step of `Frame`, it falls back transparently to fixed-point `TryFieldGradient`. Monitor wide walks and fallbacks with `world.counters sdf.wide`.

Puck's region tapes enforce a stricter contract than approximate CSG pruning methods in recent graphics literature—such as [Barbier et al., *Lipschitz Pruning* (2025)](https://wbrbr.org/publications/LipschitzPruning/), [Hubert-Brierre et al., *Accelerating Signed Distance Functions* (2025)](https://perso.liris.cnrs.fr/eric.galin/Articles/2025-lod.pdf), and [*Witnessed Boolean Contracts*](https://arxiv.org/abs/2610.39650). Proxy nodes that alter off-surface distances while preserving only the zero level set do not satisfy Puck's requirement for bit-exact distances, materials, gradients, and sound interval enclosures over rounded fixed-point arithmetic.

## What determinism means in Puck

Puck's determinism contract fits in one sentence:

> **Simulation state is a pure function of world data, tick count, and per-tick input snapshots at a fixed code version.**

Given identical world data, inputs, and tick count, authoritative simulation produces bit-identical state regardless of attached GPU backend or wall-clock timing. Presentation—pixels, eased cameras, float anchors, and artistic shading—lives cleanly outside that bit-identical contract.

That boundary is permanent: anything feeding back into gameplay stays in `FixedQ4816`, `FixedVector3`, and `FixedPosition` with zero wall-clock reads and zero unseeded randomness, while presentation anchors ([Motion and views](motion-and-views.md)) convert decided fixed-point poses to `float` once at publication and never feed back into simulation.

Keep **the contract** and **test gates** distinct: the contract is the invariant that must always hold, while golden hashes, replay comparisons, and law tests (`SdfFieldBoundsLawTests`, `SdfCertifiedQueryLawTests`, `SdfFieldEvaluatorCullLawTests`, `SdfFieldEvaluatorRegionLawTests`, `SdfFieldOverflowLawTests`, `SdfFieldEvaluatorWideLawTests`) are the evidence proving it holds today. When an intentional physics or authoring improvement changes behavior, update the evidence rather than distorting the design to preserve an old hash.

## Surface normals and field gradients

Alongside `IWorldQuery`, `Puck.Maths` exposes `IFieldEvaluator` for direct distance and gradient queries:

```csharp
public interface IFieldEvaluator {
    FieldEvaluatorCapabilities Capabilities { get; }
    bool TryDistance(
        FixedPosition position,
        out FixedQ4816 distance,
        out int material);
    bool TryFieldGradient(
        FixedPosition position,
        out FixedVector3 gradient);
    bool TryFieldGradient(
        FixedPosition position,
        FixedQ4816 epsilon,
        out FixedVector3 gradient);
}
```

`TryFieldGradient` returns the unit direction of steepest distance *increase*—pointing straight outward from the nearest surface. It first walks the point's tape once in forward mode (`SdfFieldEvaluator.TryGradient`): each formula through its fixed-point dual (the star and regular polygon among them) and each hand-written shape (convex polygon, path, glyph, sampled region) through its own dual (`SdfFieldEvaluator.EscapeDuals.cs`), so a crease answers the face the point reads, and no shape reads a stencil. Where the walk meets an operation it cannot differentiate, the gradient is a **six-tap central difference** of the whole field (`±epsilon` along X, Y, and Z; default `epsilon = 0.01` world units).

Why six taps instead of the classic four-tap tetrahedron stencil for that fallback? A tetrahedron matches central differences only where a field is locally flat. Along a box edge or smooth-blend seam, a tetrahedron aliases surface curvature into a spurious sideways component, causing contact solvers to turn straight movement into persistent sideways drift along walls. With six-tap central differences:

- On purely affine chains (`ResetPoint`, `Translate`, and a symmetric primitive), mid-face normals have **exact zero** tangential error.
- Behind a `Rotate` (where quantized fixed-point quaternions round opposite taps independently), residual tangential error stays around $10^{-3}$ of the unit normal—imperceptible in play and orders of magnitude cleaner than tetrahedron aliasing.

> [!IMPORTANT]
> **Surface gradients are geometry, never gravity.** `IFieldEvaluator` has no concept of "planet," "up," or "down"—it reports only which way a surface faces. Gravity is authored independently of world geometry (uniform acceleration, mass attractors, surface-gravity point sources, or local volumes) and solved by `WorldGravityField`. A system that specifically wants surface-hugging forces (such as a magnetic crawler or repulsor) queries `TryFieldGradient` explicitly and decides how to apply it.

## Next steps

You have completed Part 1 (Foundations and authoring). Continue to Part 2 with Chapter 5, **[Mesh baking and residency](mesh-baking-and-residency.md)**, to see how the GPU turns the exact same `SdfProgram` into cached triangle meshes, manages LOD tiers and GPU residency, and compares baked mesh normals with CPU gradients.

## Related resources

- [Mesh baking and residency](mesh-baking-and-residency.md) — dual contouring, how baked mesh normals compare with CPU fixed-point gradients, and sparse GPU residency.
- [Lipschitz and field correctness](lipschitz-and-field-correctness.md) — step-scale bounds, seam profiles, and query seams.
- [Motion and views](motion-and-views.md) — how decided fixed-point poses publish one-way float anchors to cameras.
- Source files:
  - [`src/Puck.Maths/FixedPoint/IWorldQuery.cs`](../../../src/Puck.Maths/FixedPoint/IWorldQuery.cs)
  - [`src/Puck.Maths/FixedPoint/IFieldEvaluator.cs`](../../../src/Puck.Maths/FixedPoint/IFieldEvaluator.cs)
  - [`src/Puck.Maths/FixedPoint/IFieldBounds.cs`](../../../src/Puck.Maths/FixedPoint/IFieldBounds.cs)
  - [`src/Puck.SignedDistance/Queries/SdfFieldEvaluator.cs`](../../../src/Puck.SignedDistance/Queries/SdfFieldEvaluator.cs)
  - [`src/Puck.SignedDistance/Queries/SdfDistanceGrid.cs`](../../../src/Puck.SignedDistance/Queries/SdfDistanceGrid.cs)
  - [`src/Puck.SignedDistance/Queries/SdfBandedFieldEvaluator.cs`](../../../src/Puck.SignedDistance/Queries/SdfBandedFieldEvaluator.cs)
