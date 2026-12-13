# Bounds and level of detail

Evaluating an entire signed distance field at every 3D sample point becomes prohibitive as scenes grow. Puck accelerates both GPU mesh baking (`mapCore`) and deterministic CPU queries (`SdfFieldEvaluator`) by wrapping geometry in nested conservative bounding spheres.

A bound in Puck is strictly a **skip filter**, never a shape of its own. Skipping an instance, segment, or primitive is valid only when a mathematical lower bound guarantees that evaluating it would produce the exact same distance and winning material.

## Hierarchy of bounds

Puck tests bounds from whole objects down to individual primitives before evaluating any shape formula:

```mermaid
flowchart TD
    I["Instance bound (world or slot sphere)"]
    M["Mask selection and distance-gain skip"]
    S["Segment sphere (contiguous ResetPoint chain)"]
    P["Per-shape or rigid-leaf sphere (plain Union)"]
    E["Evaluate shape formula"]

    I --> M
    M --> S
    S --> P
    P --> E
```

| Bound level | Scope | Exact skipping condition | Key notes |
|---|---|---|---|
| **Instance bound** | Contiguous instruction slice `[First, End)` | Mask bit cleared, parked sentinel, or certified distance gain proves `gap * gain >= runningMin` | Unmaskable instances pack `SdfProgram.UnmaskableBoundRadius` and always evaluate. |
| **Segment directory sphere** | One `ResetPoint`-delimited chain (or merged co-located run in one owner) | Only rigid moves, mirrors, and uniform scales; plain `Union` shapes at local step scale `1`; one static or dynamic frame | Skips the entire chain—including dynamic quaternion rotations—when $\lVert p - \text{center} \rVert - \text{radius} \ge \text{runningMin}$. |
| **Per-shape and rigid-leaf sphere** | Single qualifying `Union` primitive inside an evaluated segment | Same similarity-transform and `Union` rules; still valid immediately after `PushField` | Tested directly before the shape formula; never bypasses transform or scope mutations. |
| **Sampled-region bound** | One `SampledRegion` 3D voxel box | Outside the box, returns exact box distance plus `boundaryFloor` | Avoids trilinear texture fetches outside the region while keeping a valid lower bound. |
| **Screen-surface frame** | One `ScreenSlab` face | None (UV parameterization only) | Defines screen texture coordinates; never culls distance-field evaluation. |

## Packed instance radii and distance gain

Each instance declared through `SdfInstanceRange` (`SdfProgramBuilder.BeginInstance`, `BeginInstanceDynamic`, and `EndInstance`) records an owned instruction slice `[First, End)`, a static or slot-tracked bounding sphere (`Center`, `Radius`), an `Active` flag, and optional bake-refinement hints (`Box`, `Parts`, `Glyphs`, `Detail`, and `Core`).

When `SdfProgram` packs the stream, `ClassifyInstances` resolves every instance into one of three packed bound forms:

| Classification | Packed radius | Evaluation behavior |
|---|---|---|
| **Active, maskable** | `(Radius + SmoothHalo + MaxScopedFieldReach) * BoundRadiusScale + BoundRadiusPadding` | Eligible for bake mask selection, whole-instance distance-gain skipping, and pure-union CPU culling. |
| **Active, unmaskable** | `SdfProgram.UnmaskableBoundRadius` (`1.0e30f`) | Always evaluated. Assigned to instances carrying unbounded geometry (`Plane`), unbounded folds, intersection-family blends, or top-level field modifiers that mutate the global accumulator. |
| **Parked (`Active = false`)** | `-1f` (`ParkedBoundRadius`) | Skipped in a single branch with no bake group while preserving its addressable instance ordinal. |

An authored instance sphere must enclose every geometric and field effect the instance can reach: authored transforms, finite domain repetitions, smooth-blend halos (including smooth-union sag), outward expansion from scoped `Onion`, `Dilate`, `Displace`, `NoiseDisplace`, and `CellDisplace`, and full `SampledRegion` boxes. Undersized bounds clip surfaces; oversized bounds remain mathematically safe at the cost of extra evaluations.

> [!IMPORTANT]
> A parked instance declares that it contributes nothing to the scene. `SdfProgram` rejects parking any instance with unmaskable influence—such as a `Plane`, a top-level `Intersection`, or a top-level `Onion`, `Dilate`, `Displace`, or `NoiseDisplace`—because dropping an operation that alters the global accumulator outside every finite sphere would silently corrupt surrounding geometry.

### Containment versus whole-instance distance rejection

Enclosing a solid inside a sphere tells a bake cell whether an instance might overlap it, but skipping an instance against a running minimum demands a stronger property: outside the sphere, the field must grow at least linearly with distance from the sphere's boundary.

`SdfProgram.InstanceDistanceGain` analyzes each active, maskable instance and certifies the largest factor $g \in (0, 1]$ such that the instance's field outside its packed influence sphere is at least $g \cdot d_{\text{sphere}}$:

- **Exact factor ($g = 1$):** Exact primitives under similarity transforms composed through union, subtraction, or intersection.
- **Reduced factor ($g < 1$):** Underestimating gauges such as `Superellipsoid`, non-uniform `Scale` transforms, and rescaled field scopes (`PopField`).
- **Uncertified ($g = 0$):** Approximate primitives (`Sweep`, `Path`), non-similarity warps, field modifiers, or optional clippers; disables whole-instance rejection so the instance is never skipped unsafely.

Inside `mapCore`, an instance with $g > 0$ skips whole via `sdfInstanceCannotWin` whenever `gap * gain >= result.distance`, where `gap` is the distance from the sample point to the packed sphere. On the CPU, `SdfFieldEvaluator` culls only pure-union instances that contain no field scopes.

## Disjoint ownership partitions and balanced field scopes

During packing, `SdfProgram` splits the instruction stream at every `ResetPoint` and at every instance `[First, End)` boundary so each segment belongs to at most one owner. The packed directory encodes ownership as a contiguous range: *"instance $i$ owns segments $[a, b)$."*

If two instance spans overlapped, the first owner would claim the shared segments while the second packed an empty range `[0, 0)` behind a live bounding sphere—causing the shared geometry to vanish whenever a bake cell masked in only the second instance. `SdfProgram` therefore rejects overlapping spans at construction (`RequireDisjointInstanceRanges`), and `SdfProgramBuilder` prevents them earlier by refusing nested instances. Deterministic first-match assignment stays in the packer only as defense in depth.

> [!NOTE]
> Field scopes (`PushField` and `PopField`) follow the exact same ownership boundary. `RequireBalancedFieldScopes` refuses any scope crossing between two instances—or between an instance and unowned world instructions—so masked evaluation can never observe an accumulator saved or restored under a different mask bit.

## Segment bounds and the unified effective-scale rule

During compilation, `SdfProgram.AnalyzeBounds` walks each segment while tracking the forward transform from local primitive space to world space:

- **Uniform scale and mirrors:** Because a uniform scale $s$ (or mirror) is a similarity transform, scaling the local bounding radius by $k \cdot s$ preserves an exact lower bound $c(p) \ge |p - C| - k \cdot s \cdot r$. Both segment and per-shape skips stay exact.
- **Non-uniform scale:** Disqualifies skip spheres (`BoundModeNone`). A non-uniformly scaled candidate evaluates $\min(s) \cdot f(S^{-1} q)$, whose distance grows at slope $\min(s)/\max(s) < 1$ along the stretched axis and eventually falls below any unit-slope sphere bound $|q - Sc| - R$, no matter how large $R$ is. Containment alone does not justify a running-minimum skip.
- **Dynamic chains:** A segment carrying one `TransformDynamic` with no prior rotation or scale stores its pre-dynamic translation as center and folds post-dynamic local offsets into radius. The shader computes `boundCenter = offset + dynPos` without rotating a quaternion, saving work on distant moving bodies.
- **Caps, folds, scopes, and merging:** `Sweep` and `Path` keep skip spheres only when accumulated uniform scale is at least `1` so the far-distance guard stays sound. Space folds, non-isometric warps, field modifiers, and scopes disqualify whole-segment skips, though `Union` primitives immediately after `PushField` still receive per-shape spheres. Consecutive skippable segments in the same owner and frame merge via `TryMergeAdjacentSegments` whenever their spheres touch or overlap. General per-segment bounds across scopes and non-`Union` blends remain an open optimization.

### One effective-scale rule

Bound analyzers and geometry emitters must read the exact same scale values. In `SdfSolidGeometry`, every per-axis authored scale magnitude is clamped up to `SdfSolidGeometry.MinimumScale` (`0.0001f`) through `SdfSolidGeometry.EffectiveScale`:

```csharp
public static Vector3 EffectiveScale(Vector3 scale) =>
    Vector3.Max(Vector3.Abs(scale), new Vector3(MinimumScale));
```

Clamping guarantees that a shape authored with a zero component still produces a valid distance field. Sharing `EffectiveScale` across emission, reach analysis, and validation prevents an analyzer from computing zero extent for geometry that the emitter gives real thickness.

## Proxy detail, domain-fold copy budgets, and sampled carve regions

### Proxy and distance-dependent detail

Simplifying distant geometry is safe only when a proxy maintains an explicit, bounded relationship to the authoritative field. Visual approximations may power far-field render tiers or secondary views, but they must never silently replace the authoritative stream used by fixed-point physics, deterministic queries, or close-range rendering. Prefer author-declared proxies with explicit geometric error bounds and data-driven transition thresholds rather than hidden shader heuristics.

### Closed-form domain-fold copy budgets

Deterministic analytic physics expands bounded domain folds into finite sets of rigid collider frames through `SdfDomainExpansion.TryExpand`, enforcing `SdfDomainExpansion.DefaultCopyBudget` (`64` copies) before allocating a single frame. Checking limits only after expansion would let a hostile repeat (such as a 3D symmetric limit of 120 expanding to $(2 \cdot 120 + 1)^3 = 13{,}997{,}521$ copies) exhaust memory inside validation.

`SdfDomainExpansion` instead evaluates each operator's branch count in closed form and checks the running product in 128-bit integer arithmetic (`Int128`), guaranteeing $O(1)$ time and memory on refusal:

| Domain operator | Closed-form branch count | Expansion rules |
|---|---|---|
| `Symmetry` | $2$ | Refuses a zero plane normal. |
| `Repeat` | $(\text{stop}_x - \text{start}_x + 1)(\text{stop}_y - \text{start}_y + 1)(\text{stop}_z - \text{start}_z + 1)$ | Requires finite, ordered whole indices (`SdfRepeatRange.IsValid` and not `IsOpen`). |
| `Jitter` | $(2 l_x + 1)(2 l_y + 1)(2 l_z + 1)$ | Requires a finite whole limit $l \in [0, 1024]$ per axis; unbounded jitter uses field-backed contact. |
| `Polar` | $\text{count} \cdot (\text{mirror} \mathbin{?} 2 : 1)$ | Sector count floored at `1`. |
| `Wallpaper` | Refused | Parity-keyed wallpaper folds have no rigid-copy expansion here. |
| `LogSphere` | Refused | Scaled shells have no rigid-copy expansion. |

Document validation enforces the upstream limits expansion cannot infer on its own: repeat endpoints must stay inside `SdfRepeatRange.OpenEnd` (`1,000,000`), and polar sector counts may not exceed `SdfProgramBuilder.MaxExactFloatSectorCount` ($2^{24} = 16{,}777{,}216$), the largest integer exact in 32-bit floating point.

### Sampled carve regions

`SampledRegion` provides a bounded, invalidatable 3D voxel cache for dense subtractive carve sets while keeping the analytic SDF program authoritative. Cached grids version against bake state (`SdfSampledSet`) and stay safe to discard or rebuild on demand.

To keep composition and marching sound without lowering the scene's global step scale, stored voxel distances are pre-scaled by $1/\sqrt{3}$ so trilinear interpolation remains 1-Lipschitz. Outside the voxel box, `sdfSampledRegion` returns the exact Euclidean distance to the box plus its conservative `boundaryFloor`, and kernels compiled without `SDF_SAMPLED_REGIONS` return `SDF_FAR_DISTANCE` so they never carve phantom holes.

## Related articles

- [Lipschitz and field correctness](lipschitz-and-field-correctness.md) — set-operation bound algebra, Lipschitz step scales, and fold safety.
- [SDF program model](program-model.md) — instruction layout, segments, scopes, and packed GPU tables.
- [Mesh baking and residency](mesh-baking-and-residency.md) — how dual contouring uses instance masks, detail floors, and sampled fields.
- [Techniques and tradeoffs](techniques-and-tradeoffs.md) — architectural rationale for scale validation and bounded caches.
