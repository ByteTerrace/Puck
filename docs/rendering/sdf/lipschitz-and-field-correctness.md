# Lipschitz and field correctness

Sphere tracing—and every conservative spatial query built on a signed distance field—depends on a single mathematical promise: the field value at a point $p$ must never overestimate the true distance to the nearest surface. Equivalently, the field $f$ must be **Lipschitz continuous** with some known constant $L \ge 1$:

$$|f(p) - f(q)| \le L \, \|p - q\| \quad \text{for all points } p, q$$

An exact Euclidean signed distance field is **1-Lipschitz** ($L = 1$), so a ray can safely jump forward by $f(p)$ without skipping past a surface. When an operation bends, twists, displaces, or combines gradients—such as a twist warp, procedural surface relief, or chamfer join—the slope $L$ rises above $1$. Advancing by raw $f(p)$ then risks **tunneling** straight through thin walls. Dividing by $L$ restores a guaranteed safe step of at most $f(p) / L$.

Puck calculates exact, conservative Lipschitz bounds statically from the instruction stream in `SdfProgram.AnalyzeLipschitz`, enforces every operand's mathematical domain at admission time, and applies matching step-scale rules on both the GPU and the deterministic CPU evaluator.

## Marching contract

For any field with Lipschitz bound $L \ge 1$, the safe marching scale is at most $1 / L$. Rigid transforms (translations, rotations, mirrors) and exact primitive bodies preserve $L = 1$. Warps, reliefs, and non-idempotent blends raise $L$, and host-side analysis (`SdfProgram.Lipschitz.cs`) agrees with HLSL evaluation (`field/sdf-map.hlsli`) on every instruction's effect.

Slowing down an entire scene just because one carved pillar carries a twist or procedural noise would waste marching iterations everywhere else. Instead, Puck isolates Lipschitz clamping across three tiers so local slope spikes stay local whenever possible:

```mermaid
flowchart TD
    C["Shape chain (Lipschitz factor L)"]
    S["Per-shape clamp (1 / L before hard blend)"]
    F["Field scope clamp (PopField Data1.y)"]
    R["Root residual StepScale (1 / max(L_root, 1))"]

    C --> S
    S --> F
    F --> R
```

| Tier | Where it is baked | When it applies | Effect |
|---|---|---|---|
| **Per-shape clamp** | `SdfProgram.ShapeStepScaleAt` (`shapeStepScale` in `mapCore`) | A `ShapeBlend` whose chain factor $L > 1$ has no downstream soft blend or field edit reading its magnitude (`FindMagnitudeReaders`) | Multiplies that shape's candidate by $1 / L$ before its hard composition, restoring a 1-Lipschitz candidate with zero global cost. |
| **Per-scope clamp** | `PopField.Data1.y` (`0` when $L_{\text{scope}} \le 1$) | Every `PopField` closing a field scope whose internal bound $L_{\text{scope}} > 1$ | Multiplies the scope's result by $1 / L_{\text{scope}}$ on pop. Positive scaling preserves the zero surface while making the popped field 1-Lipschitz, keeping scoped warps and relief completely local. |
| **Residual program `stepScale`** | `SdfProgram.StepScale` ($1 / \max(L_{\text{root}}, 1)$) | Any root-level warp, relief, or composition not absorbed by a local clamp | Applied by every CPU query marcher (`SdfFieldMarch`), certified sweep (`CertifiedFieldSweep`), and GPU edge-root reach proof (`sdfEdgeRootStart`). The mesh bake's `mapCore` samples with per-shape and per-scope clamps already active. |

> [!TIP]
> `SdfProgram.AnalyzeStepScaleBinder` reports the single root-level instruction contributing the largest residual factor whenever `StepScale < 1`. Wrapping a warped or relief-bearing object inside a field scope (`PushField` / `PopField`) confines its rescale to `PopField.Data1.y` and keeps the rest of the program at `StepScale = 1`. Keep in mind that a field scope carries its own evaluation overhead—a scoped segment cannot take the whole-segment skip sphere and is not rigid-planned. Every primitive body is natively 1-Lipschitz, including ellipsoids and superellipsoids via the exact gauge $(|p/r| - 1) \cdot \min(r)$, so primitives never need a scope for step safety alone.

Every consumer must distinguish scaled field distance from raw world-space length and apply the query or shader contract's conversion before comparing against hit thresholds or clearances.

## Composition bounds

A blend's Lipschitz bound is a property of the **composition** of its two operands, not of each operand's transform chain in isolation. Even when both input shapes are exact 1-Lipschitz solids, a blend whose formula adds or combines gradients from both operands can produce a steeper slope than either input alone.

`SdfBlendLipschitzAction` partitions every blend into one of three slope classes:

| Slope class | Blends | Composed Lipschitz bound $L$ | Behavior under chaining |
|---|---|---|---|
| **Convex pair** | Hard min/max, smooth minimums (quadratic, cubic, circular), stairs, lerp/morph | $\max(L_a, L_b)$ | Idempotent and order-free; chaining never increases $L$ past the steepest operand. |
| **Unit vector** | Round fillet, groove, pipe, tube | $\sqrt{L_a^2 + L_b^2}$ (`hypot(La, Lb)`) | $N$ round seams chained in one scope reach $\sqrt{N + 1}$. Scope each joint so its `PopField` rescale keeps growth local. |
| **Chamfer diagonal** | Chamfer joins, V-section guides | $\max\!\left(L_a,\; L_b,\; \dfrac{L_a + L_b}{\sqrt{2}}\right)$ | Non-idempotent; grows with every chamfer composition toward the fixed point $L = 1 + \sqrt{2} \approx 2.41421$. |

### Why chamfers require a per-composition recurrence

A chamfer blend introduces a 45° bevel plane $(a \pm b \pm r)/\sqrt{2}$ whose gradient is $(\nabla a \pm \nabla b)/\sqrt{2}$. When you chain chamfers over unit-gradient inputs ($L_a = L_b = 1$), each new chamfer feeds the already-amplified accumulator back into the bevel plane. Applying a naive one-shot factor of $\sqrt{2}$ per chain or per program understates the true bound by up to:

$$\frac{1 + \sqrt{2}}{\sqrt{2}} \approx 1.70711\times$$

That underestimate is large enough to tunnel straight through thin geometry: three chamfer-unioned slabs carved down to a plate a few hundredths of a meter thick appear as a hole at a one-shot $1/\sqrt{2}$ scale, yet resolve reliably at $1 / 1.70711$.

`AnalyzeLipschitz` therefore walks the stream in `mapCore`'s exact composition order using a running accumulator bound that enforces two invariants:

1. **Zero-gradient seed** — Both `mapCore` and `SdfFieldEvaluator` initialize the running accumulator to the constant `SDF_FAR_DISTANCE`, whose gradient is zero ($L = 0$). The first chamfer composition is therefore the identity ($\max(0, L_b, L_b/\sqrt{2}) = L_b$), and two chamfers reach exactly $\sqrt{2}$. Growth past $\sqrt{2}$ begins at the third chamfer.
2. **Continuous across `ResetPoint`** — One accumulator spans every `ResetPoint` inside a scope. Splitting an instruction stream into segments does not reset chamfer growth, and a chamfer `PopField` folds against the parent accumulator through the same recurrence rather than applying a global multiplier.

## Blends: a role read through a seam profile

An SDF engine needs dozens of binary operators—hard, smooth, chamfered, filleted, grooved, piped, stepped, guided—across union, intersection, and subtraction. Hand-writing separate distance, interval, derivative, culling, and bound formulas for every combination invites subtle mismatches between GPU rendering and CPU physics.

Puck eliminates that duplication by defining every `SdfBlendOp` as a single cell in `SdfFieldFormulas.BlendCells`: a **role** read through a **seam profile**. The source generator `SdfFieldCatalogueGenerator` emits the `SdfBlendOp` enum alongside every fixed-point, interval, dual-number, and HLSL dispatch arm from that single table, and `SdfFieldBlends` derives every culling, bound, and step-scale rule directly from the cell's profile and role.

### Roles and polarity frames

A **role** is simply a pair of signs $(\sigma_a, \sigma_b)$ that flips either operand's inside/outside polarity before and after applying a union profile:

- **Union**: $(+, +)$
- **Intersection**: $(-, -)$
- **Subtraction**: $(-, +)$

Given a seam profile's union formula $H(x, y)$, a role evaluates $x = \sigma_a \cdot a$ and $y = \sigma_b \cdot b$, then returns $\sigma_a \cdot H(x, y)$. Subtraction is therefore $-H(-a, b)$—the exact union profile evaluated through the subject's complement.

### Seam profile kinds

Each profile writes $H$ once in `SdfFieldFormulas` over its radius $r$ (plus a step count for stairs):

| Profile kind | Geometric behavior | Supported roles |
|---|---|---|
| **Join** | Fills concave corners ($H \le \min(x, y)$): hard, quadratic smooth, cubic smooth, circular smooth, round fillet, chamfer, and stairs. Union fills the corner; intersection and subtraction round or bevel the cut edge. | Union, intersection, subtraction |
| **Seam feature** | Starts from the role's hard join and cuts a round channel (**groove**) or lays a circular bead (**pipe**) along $\lVert (a, b) \rVert = r$. Because a groove always cuts and a pipe always raises regardless of role, its form incorporates the role's outer sign. | Union, intersection, subtraction |
| **Guide** | Reads the candidate strictly as an unsigned guide surface via $\lvert b \rvert$, raising a square or 45° rib of size $r$ on union and carving it on subtraction. | Union, subtraction (no intersection role) |
| **Single-role compositions** | `Xor` and the **tube** ($\lVert (a, b) \rVert - r$, the seam alone) carry one role each; **morph** is a `PopField`-only interpolation driven by a runtime slot weight. | Single role |

### Profile declarations and derived facets

Every seam profile declares five mathematical facts in multiples of $r$, and `BlendCellLawTests` verifies every declaration against the field's own readers at the tightest admitted fixed-point values:

- **Slope class** (`SdfBlendLipschitzAction`) — convex pair, unit vector, or chamfer diagonal.
- **Seam reach** (`SdfSeamReach`) — the region where $H(x, y) = x$ bit-for-bit (preserving $x$'s gradient and material): wherever $y \ge \max(x + \alpha r,\; \gamma r,\; \beta r - x)$.
- **Lower and upper envelopes** — $H \ge \min(x, y) - D \cdot r$ and $H \ge \min(\min(x, y),\; \max(x, y) - R \cdot r)$; in the complement frame, either $H \le x$ exactly or $H \le \max(x, R' \cdot r - y)$.
- **Depth and halo** — the maximum drop $\min(x, y) - H$ where $H \ge 0$, and how far past the candidate's surface the composed solid can differ from the hard role.
- **Monotonicity and rounding allowance** — whether the exact formula rises with both operands and falls with $r$, plus its Q48.16 rounding allowance (`AllowanceRaws`).

From those declarations alone, `SdfFieldBlends` derives every runtime decision:

- **Material winner** — strict comparison rule (nearer, farther, cut, guide section, tube candidate, or morph weight). Only a union winner passes its dynamic frame slot forward (`HandsSlot`).
- **Chain guard (`GuardOf`)** — exact threshold past which skipping a shape leaves distance, gradient, and material bit-identical (union's reach, subtraction's mirrored margins, and none for intersection, where a far candidate wins).
- **Lower bound (`LoweringOf`)** — consumed by instance certificates and distance-gain analysis.
- **Growth and halo (`GrowthScaleOf`, `HaloScaleOf`)** — controls how far instance bounds expand around soft blends.
- **Interval evaluation** — outward-rounded interval evaluation, intersected for monotone profiles with exact point evaluations at the two extremal box corners widened by twice the rounding allowance.

### Smooth minimum kernels

All three smooth minimum joins share one unified band formulation over $h = 1 - \min(|a - b|, k) / k$, with radius floored at $k \ge$ `SdfProgram.SmoothRadiusMin` (`0.0001f`):

$$H(a, b) = \min(a, b) - k \cdot w(h)$$

| Smooth kind | Kernel $w(h)$ | Maximum depth at $a = b$ ($h = 1$) |
|---|---|---|
| **Quadratic** | $\dfrac{h^2}{4}$ | $\dfrac{k}{4}$ |
| **Cubic** | $\dfrac{h^3}{6}$ | $\dfrac{k}{6}$ |
| **Circular** | $\dfrac{1}{2}\!\left(1 + h - \sqrt{1 + 2h - h^2}\right)$ (written cancellation-free) | $k\!\left(1 - \dfrac{1}{\sqrt{2}}\right)$ |

Outside the blend band ($|a - b| \ge k$), $h = 0$ and the formula returns $\min(a, b)$ to the raw bit, requiring no reach margin past $k$. Because every kernel's derivative weights $(1 - w', w')$ form a convex pair with $w' \le \tfrac{1}{2}$ and the subtracted term is non-negative, a smooth union never exceeds $\min(a, b)$ and a smooth intersection or subtraction never drops below its subject.

> [!WARNING]
> Unlike the smooth minimums, **chamfer** and **round fillet** unions sag without bound deep inside both overlapping operands. Consequently, a scope holding a chamfer or round union certifies no lower envelope (`SdfBlendLoweringKind.None`) and cannot be instance-culled by distance gain.

## Query seams

Authoritative CPU queries (`SdfFieldEvaluator`, `SdfFieldMarch`, and `CertifiedFieldSweep`) walk the exact same instruction stream in deterministic **Q48.16 fixed point** and enforce strict safety invariants at every seam where a naive implementation could silently misread the field.

The client borrows `WorldClient.StaticField` across every query and any work it forks. Reader epochs keep a replaced field alive through the final borrow, including fixed parts shared with a newer field. The evaluator stores instruction side tables in native buffers, and camera clearance uses native answer rows.

### Full world coordinates

Behind a hierarchical world position (`FixedPosition`), the evaluator always rebases and evaluates the full world coordinate. Reading only the cell-local offset would alias the field with the cell period and silently evaluate the wrong spatial copy whenever a position re-anchors past half a cell. If a point leaves the representable frame and cannot be rebased, the query refuses the sample; an authoritative obstruction verb resolves any undecidable point as occupied, never clear.

### Step scale and swept advances

Every CPU marcher over the instruction stream must apply `SdfProgram.StepScale`. Restricting a program to rigid transforms does not make raw field values safe to march: chamfer and round-seam compositions live in the blend tail, so an all-isometry program can still overestimate distance and tunnel if marched unscaled.

`SdfFieldMarch` enforces two distinct, asymmetric uses of the field reading—mixing them up breaks swept collision:

- **Accept test** — compares the **raw** clearance `fieldDistance - radius` against `HitEpsilon` (`0.001` m). Because an $L$-Lipschitz field can only overestimate distance, a raw clearance inside `HitEpsilon` proves the surface is genuinely within contact range.
- **Advance step** — multiplies the field by `stepScale` (floored via directed truncation in `ScaleDistanceDown` and clamped to at least one Q48.16 tick) *before* subtracting the sweep radius:
  $$\text{safeAdvance} = \max\!\left(\lfloor\text{fieldDistance} \cdot \text{stepScale}\rfloor,\; \text{tick}\right) - \text{radius}$$
  Scaling the clearance `(fieldDistance - radius) * stepScale` instead would also shrink `radius` by `stepScale`, overstating the empty gap whenever $L > 1$ and $r > 0$.

`Overlap` applies the same scaled lower-bound clearance test (`ScaleDistanceDown(distance, stepScale) <= radius`). On a sphere sweep, if `safeAdvance` falls to zero or below before the raw accept test fires, the march stops and reports a bounded obstruction rather than advancing across an unproven gap. Because a point cast (`radius == 0`) floors its advance at one fixed-point tick ($2^{-16}$ m, 1/66th of `HitEpsilon`), it never stalls short of the accept band even at tiny step scales.

### Scale-derived iteration budgets and exhaustion policy

Because `stepScale` shortens every step proportionally, a fixed iteration cap would silently shrink a ray's reachable range whenever a chamfer or warp lowers `stepScale`. `SdfFieldMarch.IterationsFor` derives the exact iteration budget directly from `stepScale`, preserving `BaseMarchIterations * HitEpsilon` of guaranteed reach from `BaseMarchIterations = 512`, capped at `33,792` iterations.

When a march exhausts its iteration budget—or encounters an unrepresentable point—it has **proved nothing**. Each query verb resolves `MarchOutcome.Exhausted` toward whichever side its contract can safely tolerate:

| Query verb | What a `true` answer asserts | Resolution of `Exhausted` | Why |
|---|---|---|---|
| **Obstruction verbs** (`Raycast`, `SphereCast`, `LineOfSight`) | *"Something blocks this path."* | **Hit (bounded)** / blocked | Returning "clear" on exhaustion would create false negatives in contact resolution and visibility, letting bodies or sightlines pass through solid walls. |
| **Surface verbs** (`TryGroundHeight`) | *"The terrain stands at coordinate $Y$."* | **`false` (not found)** | There is no confidence channel to qualify a returned $Y$; grounding a body on an unproved coordinate would snap it onto nonexistent geometry. |

A grazing probe running parallel to a vertical wall is the canonical discriminating test: the probe spends its iterations hugging the wall's tiny clearance and must read as **blocked** for a cast and **no ground** for a height query from the exact same march.

## Discontinuous folds

Domain folds (`Repeat`, `RepeatLimited`, `RepeatPolar`, `WallpaperFold`, `CellJitter`, `LogSphere`) map infinitely many regions of world space into a single fundamental cell so the engine evaluates only one copy of a prototype. That compression carries a hidden geometric hazard: two sample points millimeters apart can fall on opposite sides of a fold boundary. If the fold jumps discontinuously across that seam, a ray can measure a huge empty distance inside its own cell while a neighbor's solid sits right next to it, causing immediate tunneling even when every copy inside the cell is 1-Lipschitz.

### Continuous wallpaper groups

A wallpaper fold (`SdfWallpaperFold`) reduces a 2D point to its lattice cell and applies that cell's in-cell isometry. The folded distance field stays conservative if and only if the fold map $F$ is **continuous** everywhere—which happens precisely when every cell wall and every in-cell seam is a mirror reflection. Because reflections are non-expansive ($\|F(p) - F(q)\| \le \|p - q\|$), any surface point $q$ satisfies:

$$f(p) = d(F(p), S) \le \|F(p) - F(q)\| \le \|p - q\|$$

The folded field never overestimates distance: it is exact whenever the prototype sits cleanly inside its fundamental domain, and safely underestimates if the prototype crosses a mirror. By contrast, translation walls, glides, and rotation seams jump across cell boundaries and break the bound.

`SdfProgram` therefore admits only the **four kaleidoscope groups** and refuses every other wallpaper group by name (`RequireContinuousWallpaper`):

| Classification | Wallpaper groups | Admission |
|---|---|---|
| **Continuous (mirror-only)** | `Pmm`, `P4M`, `P3M1`, `P6M` | Admitted by `SdfProgram`. Verified against brute-force geometry distance and ray sweeps in `SdfWallpaperFoldLawTests`. |
| **Discontinuous (jumping seams)** | `P1`, `P2`, `Pm`, `Pg`, `Cm`, `Pmg`, `Pgg`, `Cmm`, `P4`, `P4G`, `P3`, `P31M`, `P6` | Refused by name at program construction. |

Continuity also depends on the lattice parameters audited by `SdfWallpaperFold.LimitRefusal` and `CellRefusal`:

- **Square lattice limits** must be non-negative whole numbers of cells per axis so clamping collapses outer cells onto boundary cells of the same lattice row. Fractional limits shift clamped copies off the lattice and introduce jumps.
- **Hexagonal lattice limits** must be unbounded (`SdfWallpaperFold.UnboundedLimit = 1,000,000f` on both axes) because a hex edge cell borders two interior neighbors and admits no continuous single-cell clamp. Bound a hex wallpaper by intersecting it with a finite shape inside a field scope.
- **Reciprocal cell extents** (`Data0.zw`) must match `SdfWallpaperFold.InverseCell` bit-for-bit and stay at or below `MaximumInverseCell` (`1e18f`) so lattice rounding and cell displacement never disagree.
- **Hex coordinate clamp** — the hex reduction clamps input coordinates to `MaximumHexCoordinate` (`1e19f`) before multiplying by the inverse pitch, keeping axial sums well inside float32 finite range while remaining continuous and non-expansive.

### Log-sphere, repetition, and cell jitter

- **`LogSphere`** — Maps concentric spherical shells around the local origin onto scaled copies of a prototype. Field readings on one side of a shell boundary carry no information about the other side. The mesh bake samples `LogSphere` on its lattices (where shell walls appear as sign changes handled by dual contouring), while the CPU contact evaluator refuses `LogSphere` by name.
- **Plain `Repeat` / `RepeatLimited`** — Exact only when the prototype fits inside its centered cell. An infinite `Repeat` or an open-ended `RepeatLimited` (`SdfRepeatRange.IsOpen`) creates an unbounded influence.
- **`CellJitter`** — Jittering or tumbling copies inside cells requires strict containment: `jitter / 2 + prototypeReach < min(spacing) / 2` (`CellJitterLipschitz`). Even when contained, a neighbor's displaced copy across a cell wall can lie closer than the current cell's copy, so `AnalyzeChainLipschitz` multiplies the chain by the conservative seam factor $1 + (\sqrt{3}\cdot\text{jitter} + 2 R)/\text{margin}$ and widens downstream warp reach by $\frac{\sqrt{3}}{2}\cdot\text{jitter}$.

## Bounds compose through set operations

An instance's cull bound is a sphere outside which the instance's field is at least the distance to that sphere. Some operations—such as an unbounded wallpaper fold, an infinite `Repeat`, an open `RepeatLimited`, or a `CellJitter`—affect space at every distance and have no finite bounding sphere.

Using a large sentinel number like `1e9` to represent "unbounded" breaks down under ordinary bound arithmetic: scaling by a small factor or adding margins can blur the boundary between finite and infinite geometry. Puck therefore represents unboundedness as a true state via `SdfBoundAlgebra.Unbounded` (`float.PositiveInfinity`). Adding finite margins or multiplying by positive placement scales preserves IEEE positive infinity cleanly, and only final GPU program packing converts `Unbounded` into `SdfProgram.UnmaskableBoundRadius` (`1.0e30f`).

`SdfBoundAlgebra` defines how bounds compose across set operations, shared by both `SdfProgram.HasUnmaskableInfluence` and the authoring stamper:

| Operation | Field formula | Composed bound |
|---|---|---|
| **Intersection** | $\max(a, b)$ | **Smaller** of the two bounds ($\min$). An unbounded operand imposes nothing: `Unbounded ∩ finite = finite`. (`PipeIntersection` is excluded because its bead lays solid outside its operands.) |
| **Subtraction** ($a - b$) | $\max(a, -b)$ | **Subject's bound** ($a$). Because the field is at least $a$, an unbounded cutter $b$ leaves a finite subject finite. (`PipeSubtraction` is excluded because its bead lays solid outside its subject.) |
| **Union** | $\min(a, b)$ | **Larger** of the two bounds ($\max$). One unbounded operand makes the entire union unbounded. |
| **Smooth / seam variants** | Profile-defined $H$ | Same rule, widened by the blend's outward growth or halo (`SdfBoundAlgebra.Growth` / `SmoothHalo`). A scope's compose radius scales by the scope's Lipschitz factor $L$ because the popped field joins its parent divided by $L$. |

```mermaid
flowchart TD
    L["Unbounded hex lattice (Unbounded)"]
    B["Finite box (radius R)"]
    I["Intersection inside PushField"]
    R["Scoped result (finite radius R)"]
    P["PopField into world"]

    L --> I
    B --> I
    I --> R
    R --> P
```

This algebra applies inside a field scope (`PushField` / `PopField`): intersecting an unbounded hex lattice with a box produces a bounded scope, and subtracting an infinite lattice from a box preserves the box's finite bound. At depth 0 (outside any scope), every intersection, top-level field modifier, or unbounded fold acts directly on the global accumulator and therefore makes the instance unmaskable. A `Plane` is unmaskable everywhere it appears. `SdfBoundAlgebraLawTests` samples fields beyond every packed bound to confirm the lower-bound guarantee empirically.

### Two guarantees and the world-point segment invariant

Packed instance bounds back two distinct contracts:

1. **Surface and halo containment** — Samples outside the sphere cannot hit the instance's surface or blend halo. Instance masks, the part compiler, and CPU pure-union culling rely on this guarantee.
2. **Certified distance gain** — Where `SdfProgram.InstanceDistanceGain` certifies a positive factor $g \le 1 / \text{FieldRescale}$, the field outside the packed sphere is at least $g \cdot d_{\text{sphere}}$ (absorbing smooth-union sag by widening the sphere by $\text{sag} / g$). Whole-instance skipping in `mapCore` checks this stronger certificate and never skips an instance whose gain is zero.

Every bound is measured from the **world point**. Because the spatial directory and instance mask can skip or compile any segment independently—and a skipped segment passes whatever point entered it straight through—`SdfProgram.RequireSegmentsStartAtTheWorldPoint` refuses any stream that could carry a moved point into a segment reading it without a leading `ResetPoint` (except after an unskippable shapeless world segment). `SegmentRanges` is the single definition of segment boundaries (splitting before every `ResetPoint` and at every instance's `First` and `End`, empty instances included), and `SdfOpRoles` exhaustively classifies every op as point-moving, field-moving, or lattice-opening.

## Procedural detail

Arbitrary procedural turbulence can produce unbounded slopes that destroy SDF sphere tracing. Every bound-preserving procedural relief in Puck therefore satisfies five strict requirements:

1. A deterministic integer hash or periodic basis.
2. A known output amplitude envelope.
3. A proven global derivative (slope) bound.
4. Explicit slope accounting inside `AnalyzeLipschitz`.
5. Cross-backend parity within the configured envelope.

### Shipped relief operators

| Operator | Basis | Own slope bound (in sampled frame) | Notes |
|---|---|---|---|
| `Displace` | Periodic sine product $A \sin(f_x x)\sin(f_y y)\sin(f_z z)$ | $\lvert A \rvert \cdot \max(\lvert f_x \rvert, \lvert f_y \rvert, \lvert f_z \rvert)$ | Infinity norm of frequency (up to $\sqrt{3}\times$ tighter than Euclidean norm on isotropic frequencies). |
| `NoiseDisplace` | PCG3D integer-hash fBm value noise (1–8 octaves), host-normalized to $[-1, 1]$ | $\lvert A \rvert \cdot \lVert f \rVert_\infty \cdot \dfrac{15}{4}\sqrt{3} \cdot \dfrac{\sum (\text{gain}\cdot\text{lacunarity})^k}{\sum \text{gain}^k}$ | Quintic blend derivative bound. Masked reliefs (`SdfReliefMask`) add $\lvert A \rvert \cdot \text{maskSlope}$ (`SdfNoiseDisplacement.MaskedSlope`). |
| `CellDisplace` | Exact 3D Voronoi cellular neighborhood (27 cells for `F1`/`F2MinusF1`, 125 cells for `Border`) | $A \cdot f$ (`F1`, `Border`), $2 A \cdot f$ (`F2MinusF1`) | Randomness capped per mode (`0.46` for `F1`/`Border`, `0.2` for `F2MinusF1`) so the fixed search neighborhood is always exact. |

Because a relief edits the running accumulator right where it executes, `AnalyzeLipschitz` charges its slope **additively** ($|\nabla(f + g)| \le L_f + L_g$) inside the active scope: the relief's own slope multiplied by its chain's point factor (`AnalyzeReliefPointFactors`—the reciprocal of the smallest axis of every preceding `Scale`, multiplied by each globally bounded warp's factor). Shapes appearing later in the same chain compose against the already-displaced accumulator without inheriting the relief's charge.

A creation's relief samples its stamp's scaled frame with its amplitude scaled by the stamp, making its Lipschitz charge scale-invariant and equal to `CreationNoiseDocument.StepFactor`. Placing a relief after an operation without a global continuous derivative bound (such as a jumping fold or a reach-dependent warp) is refused by name. Popping a `Union` scope keeps relief charges instance-local by taking the maximum across instances rather than summing across every stamped copy.

> [!WARNING]
> **Continuous relief invariant:** `Displace`, `NoiseDisplace`, and `CellDisplace` evaluate their continuous basis at every distance. Clamping relief to $-|A|$ outside a narrow surface band would introduce a jump discontinuity at the band edge; when the mesh bake's lattice straddles that jump, dual contouring turns the discontinuity into visible rings and speckles. Keep any step acceleration separate from the continuous field sampled by the bake.

## The instruction lane contract

Every instruction's operand lanes pack bit-for-bit into GPU words with zero runtime normalization. If a hand-crafted instruction supplied a forged derived lane—such as an overly generous octave normalization or mismatched reciprocal repeat spacing—`AnalyzeLipschitz` and the shaders would silently under-scale steps.

`SdfProgram.LaneContractOf` (`SdfProgram.LaneContract.cs`) prevents that class of bug by auditing every instruction against exhaustive switches with no default admission path. Any newly added opcode or shape is refused until it declares a contract row classifying every lane into one of five `SdfLaneContract` categories:

| Lane class | Validation rule | Examples |
|---|---|---|
| **Authored** | Checked against the builder's mathematical domain. | Dimensions, radii, octave counts (`1..8`), enum discriminants, `SdfReliefRegion.MaxMagnitude`. |
| **Derived** | Recomputed via `SdfDerivedLanes` or `SdfNoiseDisplacement` and compared **bit-for-bit**. | `Scale` distance correction (`Data0.w`), `NoiseDisplace` octave normalization (`Data1.x`), `Repeat` reciprocal spacing, `Superellipsoid` inverse radii, `RoundCone` slope/cosine. |
| **Unit** | Squared length must lie within `SdfProgram.UnitLengthTolerance` ($1/8192$) of $1$. | `Rotate` quaternion, `Plane` / `SymmetryPlane` normal, `Star` sharpness $(\cos, \sin)$ pair. Admits Q48.16 $2^{-16}$ normalization while bounding isometric stretch below $1/16{,}000$. |
| **Zero** | Must be exactly zero. | Unused header or payload lanes for the operation. |
| **Written** | Overwritten by `SdfProgram` during build regardless of caller input. | Side-table offsets (`ConvexPolygon`, `Sweep`, `Path`), `SampledRegion` handles, and `PopField.Data1.y` baked scope clamps written by `AnalyzeLipschitz`. |

`NoiseDisplace` decodes at admission into `SdfNoiseDisplacement`, validating its domains and bit-exact normalization before `AnalyzeLipschitz` ever reads its slope. The single derived lane the program door cannot recompute is a `Glyph`'s sampling correction (`Data1.w`), because it depends on atlas texels referenced only by content hash; the door validates its range $(0, 1]$ instead.

> [!TIP]
> Visual plausibility is never proof of a safe distance field. Validate every new field operation against grazing rays, fold boundaries, thin carved plates, and cross-checks with the deterministic CPU evaluator.

## Related articles

- [Bounds and level of detail](bounds-and-lod.md) — instance range ownership, parked bounds, and distance gain.
- [Mesh baking and residency](mesh-baking-and-residency.md) — how dual contouring evaluates fields and forward-mode dual gradients.
- [Materials and primitives](materials-and-primitives.md) — operand finiteness, degenerate profile admission, and primitive lane layouts.
- [Queries and determinism](queries-and-determinism.md) — fixed-point Q48.16 query semantics and certified sweeps.
- [`Puck.SignedDistance` README](../../../src/Puck.SignedDistance/README.md) — instruction catalogue, primitives, and fixed-point evaluation.
