# SDF program model

An `SdfProgram` is the compact bytecode language that describes every signed distance field in Puck. When a mesh bake is pending, the GPU interpreter (`mapCore`) runs that bytecode at each 3D lattice sample; when simulation code asks a geometric question, the CPU interpreter (`SdfFieldEvaluator`) runs the exact same instruction stream in deterministic fixed-point math. The mesh bake stays on this single generic GPU interpreter (`mapCore`, driven by `SdfFieldOps` and `SdfFieldFormulas`) rather than per-creation shader compilation, because DXC compile times outweigh kernel execution savings by two orders of magnitude.

Understanding five ideas lets you read, author, and debug any SDF program:

1. **Four instruction families** transform points, measure primitives, reshape fields, and blend candidates.
2. **One running accumulator** folds the entire stream top to bottom without a runtime tree.
3. **Field scopes** temporarily isolate intersections and field edits to a single sub-object.
4. **Instances and retained segments** organize geometry into cullable units so live worlds rebuild only what changed.
5. **Lipschitz clamps and the ISA admission rule** keep marching mathematically safe and the GPU kernel fast.

## An SDF program is content, not a mesh

An `SdfProgram` packs a flat list of typed `SdfInstruction` values into a `uvec4`-aligned GPU buffer alongside its bounding volumes, instance directory, side tables (convex polygon vertices, sweep curves, path edges), and material appearance data. Evaluating the field at a point $\mathbf{p}$ means walking that instruction stream once, from top to bottom.

To avoid rebaking geometry whenever an artist tweaks a color or paint stroke, Puck splits a program's packed words into two contiguous regions:

| Packed buffer | What it stores | When it changes |
| --- | --- | --- |
| **`FieldWords`** | Instruction headers, operands, per-shape and per-segment bounding spheres, the instance directory, compiled rigid-leaf execution plans, and shape side tables | Changes only when geometry, transforms, blends, or bounds change. |
| **`ShadingWords`** | Material palette entries, layered surface paints, and authored shading programs | Changes when colors, paints, or surface properties change. |

Because geometry analysis never reads material colors or shading parameters, an appearance-only edit produces a new `SdfProgram` that shares the exact same `FieldWords` (`SdfProgram.SharesField`). The engine uploads only the shading tail and triggers zero mesh rebakes.

To avoid redundant allocations and GPU packing on CPU-only programs:

- **Program reuse and bake projections:** `SdfProgram.Of` reuses a standing program when root key, appearance outline, and bindings match; bake CPU stages project only a group's admitted subtree via `SdfProgram.Project` (`SdfFieldProjection`) for bounding and material cuts and release the projected evaluator immediately after `DecideMaterials`.
- **Lazy GPU packing:** `FieldWords` and `SdfProgram.AppearanceSection` (`ShadingWords`) pack once on first GPU read while `WorldSolidField`, placement ground, and presentation query fields fold `FieldKey` and never pack GPU words (`WorldDocumentInputs` tracks which authored rows each product depends on).

## Four kinds of instruction

Every instruction in `SdfFieldOps` belongs to one of four conceptual roles that feed into each other along the evaluation loop:

```mermaid
flowchart TD
    P["World point p"]
    PointOps["Point ops (transforms, folds, warps)"]
    Shapes["Shapes (21 primitives: solids, profiles, curves)"]
    Blends["Blends (union, subtraction, intersection, smooth)"]
    Acc["Running accumulator (distance and material)"]
    FieldOps["Field ops (Onion, Dilate, relief)"]

    P --> PointOps
    PointOps -->|"Transformed local point"| Shapes
    Shapes -->|"Candidate distance"| Blends
    Blends --> Acc
    Acc -->|"Reshapes field"| FieldOps
    FieldOps --> Acc
```

| Family | Representative instructions | What it reads and writes |
| --- | --- | --- |
| **Point ops** | Rigid and linear transforms (`Translate`, `Rotate`, `Scale`, `TransformDynamic`), folds (`Repeat`, `RepeatLimited`, `RepeatPolar`, `WallpaperFold`, `SymmetryPlane`, `Elongate`), and warps (`RotatePlane`, `DomainWarp`, `LogSphere`, `CellJitter`, `AxialProfile`, `Shear`, `GaussianPush`) | Transforms the working evaluation point (`localPosition`) and updates `distanceScale` or cell material offsets when needed. Chains compose sequentially until `ResetPoint` snaps back to world space. Never touches accumulated distance. |
| **Shapes** | 3D solids (`Box`, `Sphere`, `Capsule`, `Torus`, `Cylinder`, `Plane`, `Vesica`, `RoundCone`, `Superellipsoid`, `Polyhedron`), lifted 2D profiles (`RoundedRectangle`, `ChamferedRectangle`, `Trapezoid`, `Ellipse`, `RegularPolygon`, `Star`, `ConvexPolygon`), and structured shapes (`Sweep`, `Path`, `ScreenSlab`, `Glyph`, `SampledRegion`) | Evaluates a primitive signed distance at `localPosition`, multiplies by `distanceScale`, and produces a **candidate** distance and material ID. Always emitted through `SdfOp.ShapeBlend`. |
| **Field ops** | `Onion`, `Dilate`, `Displace`, `NoiseDisplace`, `CellDisplace`, `LaneErode` | Modifies the **already-accumulated** distance directly—shelling solids hollow ($\lvert d \rvert - \text{thickness}$), inflating or eroding surfaces (`d - radius`), or adding geometric relief. |
| **Blends** | `Union`, `Subtraction`, `Intersection`, their smooth, chamfered, round, groove, pipe, and stairs variants, `Xor`, and scoped `Morph` | Combines a shape candidate (or a closed field scope) into the running accumulator. Every `ShapeBlend` and `PopField` carries its blend operator directly on the instruction. |

The full catalogue defines 28 opcodes in `SdfFieldOps` and 21 primitive shapes in `SdfFieldShapes` (see [Materials and primitives](materials-and-primitives.md) for every shape's geometry and parameter conventions; in `puck.creation.v2`, `SdfSolidPrimitive.Polyhedron` authors the exact folded `SdfShapeType.Polyhedron` primitive directly).

## The running accumulator

Instead of building a pointer-chasing CSG expression tree at runtime, Puck's interpreter executes a straight loop with fixed registers. That design keeps GPU shader occupancy high, and it creates the single most important rule for authoring SDF programs:

> [!IMPORTANT]
> The entire program carries **one** running nearest-surface distance: the **accumulator**. `ResetPoint` resets the evaluation **point**, never the accumulator.

When you emit a sphere with `Union`, the interpreter folds it against *everything emitted before it*: $\text{acc} = \min(\text{acc}, c)$. That flat fold makes unions and cuts easy to compose in sequence, but operations that inspect or override the whole accumulator require care:

| Operation | Formula against `acc` | Scope of effect | Authoring guidance |
| --- | --- | --- | --- |
| **Union** | $\min(\text{acc}, c)$ | **Local.** Far away ($c > \text{acc}$), `min` leaves `acc` untouched. | Safe to emit anywhere. |
| **Subtraction** | $\max(\text{acc}, -c)$ | **Local.** Outside the cutter ($c > 0$), $-c$ is negative, so `max` keeps `acc` untouched. Cuts only inside its own solid. | Safe to emit anywhere after the solid it carves. |
| **Intersection** | $\max(\text{acc}, c)$ | **Global.** Outside the candidate, $c$ grows large and overrides `acc`, **erasing every earlier shape it does not overlap**—including the floor. | Emit an intersection pair **first** against an empty accumulator, or wrap it in a `PushField`/`PopField` scope. |
| **Field ops (`Onion`, `Dilate`, relief)** | Rewrites `acc` directly | **Global.** `Onion(t)` shells *everything accumulated so far* and shifts every prior surface outward by `t`. | Wrap in a `PushField`/`PopField` scope whenever the edit belongs to one part only. |
| **Xor** | Symmetric difference | **Local (deliberate exemption).** Reduces to plain union on first-hit exterior evaluation; its carved interior lies strictly inside the union hull. | Composes and culls as safely as a union member. |

> [!WARNING]
> A misplaced unscoped `Intersection` is loud—it deletes the rest of the world and leaves a lone floating fragment. A misplaced unscoped `Dilate` or `Onion` is quieter and harder to spot: it subtly fattens or hollows every earlier object in the scene. Always check accumulator-reading ops carefully during reviews.

## Field scopes isolate composition

Suppose you have already emitted a floor and several rooms, and now you want to hollow out a single vase with `Onion` or clip two boxes together with `Intersection`. Running those operations on the main accumulator would corrupt the rest of the world.

**Field scopes** solve this with a tiny fixed-depth stack right inside the flat interpreter:

- `PushField` pushes the current accumulator onto the stack and starts a fresh empty accumulator (`FarDistance`).
- Every instruction inside the scope—intersections, carves, `Onion`, `Dilate`, relief—affects only the shapes emitted inside that scope.
- `PopField` (or `PopFieldMorph` / `PushFieldStairs`) pops the saved parent accumulator and blends the finished sub-object back in as a single candidate.

```text
Plane(Union)            acc = floor
Box(Union)              acc = min(floor, room)
PushField(Union)        push acc; reset acc = FarDistance
  Sphere(Union)         acc = sphere
  Onion(0.2)            shells only the sphere
PopField()              acc = min(saved parent, hollow sphere)
Cylinder(Union)         acc = min(acc, pillar)
```

Both `SdfProgramBuilder` and the `SdfProgram` constructor enforce five structural invariants on every field scope, even for hand-assembled instruction streams:

| Scope rule | Guarantee |
| --- | --- |
| **Field-only isolation** | A scope saves and restores only the distance and material accumulator. `localPosition`, `distanceScale`, and positional material state pass through untouched so per-shape cull bounds remain valid across a push. |
| **Depth cap of 4** | Nesting cannot exceed `SdfProgramBuilder.MaxFieldScopeDepth` (`4`). That gives an outer scope to an engraved creation while inner scopes keep individual groups' cutters and field edits local. |
| **Balanced and non-empty** | Every `PushField` matches one `PopField` and contains at least one shape. An empty scope would compose `FarDistance`, which under an intersection pop would erase the parent. |
| **Single mask owner** | A scope cannot straddle the unmasked world set and an instance slice, or cross between two instances. |
| **Sound bounds and reach** | Popping a bounded scope with `Union` makes the whole scope far-neutral and cullable again. Inside a scope, bounds compose through set operations ([bounds compose through set operations](lipschitz-and-field-correctness.md#bounds-compose-through-set-operations))—for instance, intersecting an infinite lattice with a bounded box produces a bounded scope. The packer automatically inflates the instance bound by any scoped field op's outward reach (`Onion(t)` adds `t`, `Dilate(r)` adds $\lvert r \rvert$, `Displace`/`NoiseDisplace` add $\lvert \text{amplitude} \rvert$) plus any smooth-blend halo. Nested scope clamps multiply along each parent-to-child path, while sibling scopes take their maximum. |

## Material flow

Distance decides *where* a surface sits; material decides *how* it shades. Rather than maintaining a separate material tree, Puck carries the winning material ID alongside the running distance through every blend:

1. Every shape references a zero-based material ID from the program's palette (indices at or above `SdfProgramBuilder.ScreenMaterialId = 65535` form a reserved sentinel band for diegetic screen surfaces).
2. During each blend, a strict winner test updates the accumulator's winning material ID together with the distance. On an exact distance tie, the earlier (incumbent) candidate keeps its material. For cuts and intersections, the winning surface still preserves the shaped solid's transform frame slot.
3. Three point-folding ops can also shift a shape's base material ID positionally per cell or sector:

| Point-folding op | Positional material offset added |
| --- | --- |
| **`WallpaperFold`** | Cell parity (`0..1` for square groups, `0..2` for hex groups) multiplied by `materialStride`. |
| **`RepeatPolar`** | Wrapped sector index (`0..count - 1`) multiplied by `materialStride`. |
| **`CellJitter`** | Deterministic PCG3D hash in `0..materialVariants - 1`. |

`ResetPoint` clears the positional material delta just as it clears `localPosition`. Later, the shading pass ([Lighting and shading](lighting-and-shading.md)) looks up the winning material ID to evaluate PBR lighting, surface paints, weathering, glass, and screen surfaces.

## Instances and retained program segments

An instruction stream defines *what* geometry exists; **instances** slice that stream into bounded, independently cullable units (`SdfInstanceRange`), up to `SdfProgramBuilder.MaxInstances` (`65536`) per program. Instructions outside any instance form the **world set**, reserved for unbounded geometry such as infinite ground planes that every query and bake must always evaluate.

Every instance follows one of three runtime lifecycles:

| Lifecycle | How it behaves at runtime |
| --- | --- |
| **Static** | Carries a fixed world-space bounding sphere (and optional tight axis-aligned box) and bakes into cached static mesh groups ([Mesh baking and residency](mesh-baking-and-residency.md)). |
| **Dynamic** | Reads its rigid pose from a per-frame table slot via `TransformDynamic`. Moving a character or prop updates a few bytes in the dynamic-transform buffer without modifying the static program. |
| **Parked** | Represents an unused or vacated slot. An inactive instance packs a negative sentinel radius (`ParkedBoundRadius = -1`) and its vacated transform rows move to a far park position, so hidden content skips immediately instead of lingering at the origin. |

### Retained segments, stable seats, and incremental deltas

In a live world with thousands of static props and dozens of moving bodies, re-emitting and re-uploading the entire `SdfProgram` whenever one character swaps a hat would stall the frame thread. Puck avoids full rebuilds by dividing a composed scene into independently retained segments whose buffer addresses stay stable across edits:

```mermaid
flowchart TD
    Segments["SdfProgramSegments (re-emit changed only)"]
    Seats["Stable seats (6 spaces + SdfSlotSeats)"]
    Delta["SdfProgramDelta (changed words and ordinals)"]
    Upload["SdfWorldTables.UploadProgram (GPU delta)"]

    Segments --> Seats
    Seats --> Delta
    Delta --> Upload
```

| Mechanism | Key types | How it avoids whole-world rebuilds |
| --- | --- | --- |
| **Retained segments** | `ISdfSceneEmitter.EmitSegments`, `SdfProgramSegments` | Each emitter splits its output into keyed segments (such as static placements, rigid templates, and per-body registrations). On a rebuild, segments whose revisions did not change are kept as emitted; only new or modified segments run. |
| **Stable seats** | `SdfProgramSegments`, `SdfSlotSeats` | Allocates first-fit ranges for each segment across six spaces—**instance ordinals**, **material IDs**, **instruction rows**, **segment directory rows**, **field heap vectors**, and **appearance vectors**—and keeps a segment's seats fixed while its sizes hold. Dynamic transform rows come from one shared `SdfSlotSeats` space across all emitters so one owner joining, leaving, or resizing never shifts another owner's slots. |
| **Incremental deltas** | `SdfProgramDelta.Between`, `TryRunsFrom`, `TryChangesFrom` | After a seated rebuild finishes on the thread pool, computes the exact word runs that changed along with the exact instance ordinals, material IDs, and transform slots affected. |
| **Non-stalling upload** | `SdfWorldTables.UploadProgram` | Stages only the changed word runs into the GPU program region, growing the region on demand without waiting for in-flight GPU frames to drain. |

To inspect segment reuse and seat health in a running world, run `world.budget` in the console; it reports total emissions, segments emitted/kept/dropped/settled, and free seat runs.

## Lipschitz bounds keep marching safe

Sphere tracing—and certified interval sweeping—stays watertight only if the distance returned by a field never overestimates true Euclidean clearance. Think of space warps like a funhouse mirror: twisting or displacing coordinates bends straight lines, so a raw distance formula can report more empty air than actually exists and let a marching ray tunnel straight through a thin wall.

Formally, a field $f$ is **$L$-Lipschitz** if moving by distance $\Delta$ changes $f$ by at most $L \cdot \Delta$:

$$
|f(\mathbf{p}_1) - f(\mathbf{p}_2)| \le L \, \|\mathbf{p}_1 - \mathbf{p}_2\|
$$

Whenever $f$ is $L$-Lipschitz, dividing by $L$ recovers a guaranteed safe step: $f(\mathbf{p}) / L$ never exceeds true clearance. Rigid primitives and pure unions are exact ($L = 1$), while space warps (`RotatePlane`—which `Bend*` and `Twist*` emit—`DomainWarp`, `LogSphere`, `AxialProfile`, `Shear`, `GaussianPush`), surface relief ops (`Displace`, `NoiseDisplace`, `CellDisplace`), and bevel or round seams can push $L > 1$.

At program build time, `SdfProgram.AnalyzeLipschitz` proves a conservative bound automatically in two passes:

1. **Per-chain warp analysis (`AnalyzeChainLipschitz`):** Walks each `ResetPoint`-delimited chain and multiplies closed-form Jacobian operator norms for every warp on that chain—such as the exact operator norm of `RotatePlane` over the chain's reach, $\exp(w / 2)$ for `LogSphere`, and $1 + |\text{amplitude}| \cdot \max_i |\text{frequency}_i|$ (the infinity norm) for `DomainWarp`.
2. **Composition-order fold and local clamping:** Walks the stream in `mapCore`'s exact blend order, tracking the running accumulator bound across `PushField`/`PopField` and blend recurrences (for example, chamfer blends obey $L = \max(L_a, L_b, (L_a + L_b) / \sqrt{2})$ and round seams fold $\sqrt{L_a^2 + L_b^2}$).

Rather than slowing down the entire world because one prop is twisted, Puck applies the resulting $1 / L$ clamps at three levels:

| Clamp level | Where it is stored | What it protects |
| --- | --- | --- |
| **Per-shape clamp** | `SdfProgram.ShapeStepScaleAt` | Neutralizes a single warped shape chain right before it blends, keeping the rest of the world untouched. |
| **Per-scope clamp** | `PopField.Data1.y` | Rescales an entire field scope's output back to 1-Lipschitz when the scope closes. |
| **Root residual clamp** | `SdfProgram.StepScale` ($1 / L$) | Absorbs any remaining root-level factor that could not be isolated locally. |

> [!NOTE]
> **Zero tax for clean geometry:** An isometric, warp-free, chamfer-free program receives `StepScale == 1.0f` exactly—bit-identical, with no local clamps patched. Translations, rotations, reflections, `Repeat`, `RepeatLimited`, `RepeatPolar`, `WallpaperFold`, `SymmetryPlane`, `Elongate`, `Onion`, and `Dilate` are all 1-Lipschitz. Per-candidate `distanceScale` (used by `Scale` and `LogSphere`'s radial scaling) travels on its own channel and is never folded into `StepScale`.

The practical rule for authors is straightforward: **isometries are free; warps and high-frequency relief cost local or global step clamps; keep warp rates and relief slopes moderate.**

## The ISA admission rule keeps the instruction set small

During a mesh bake, the GPU interpreter runs a single `switch` statement over opcodes and primitive shapes at every lattice sample. Adding a new opcode is never free—even for scenes that never use it—because every extra `case` adds register pressure and loop weight to the hottest compute kernel on the GPU.

Puck therefore enforces one strict admission rule on its instruction set architecture (ISA):

> [!IMPORTANT]
> An op or shape earns its own opcode **only** if it cannot be composed exactly from existing vocabulary. Otherwise, it ships as a builder macro on `SdfProgramBuilder` that emits existing instructions.

| Category | Examples | Why |
| --- | --- | --- |
| **Builder macros (no extra opcode)** | `SymmetryX`, `SymmetryY`, `SymmetryZ` → `SymmetryPlane`; `BendX`, `BendY`, `BendZ`, `TwistY` → `RotatePlane`; `MirrorX` → `Scale(-1, 1, 1)` with unit distance correction | Exact compositions of existing ops; zero kernel weight added. |
| **Earned opcodes** | `Ellipse` (`SdfShapeType.Ellipse`) | Requires an exact analytic curve formula that no existing composition reproduces. |
| **One fold** | `RegularPolygon` (slot `8`), `Star` (slot `9`), `RepeatPolar` | Share the dihedral reflection fold (`SdfFieldFormulas.DihedralFold`): conditional reflections alone, no `atan2`, so every reader (contact, both gradient readers, the wide and affine readers) reads them. |

During creation canonicalization (`CreationCanonicalizer`), contiguous unreferenced runs of identical rigid hard-union copies lower automatically to a single folded shape—`RepeatLimited` (with exact integer nearest-cell quotients in `SdfFieldEvaluator`) for exact 1D/2D/3D Cartesian grids of convex axis-symmetric primitives inside their cells, and `RepeatPolar` for 180° opposite convex pairs—while smooth blends, non-uniform/non-exact steps, mixed templates, asymmetric/non-convex or overlapping copies, referenced shapes, and `N >= 3` polar rings stay unlowered so `SdfFieldEvaluator` distances remain bit-identical.

Operations and shapes are numbered densely in declaration order in `SdfFieldOps` and `SdfFieldShapes` with no reserved tombstones. Removing or renumbering an entry updates both C# and generated HLSL declarations together, verified by `puck generate shaders --check`.

## Next steps

Continue to Chapter 3, **[Authoring SDF scenes](authoring-scenes.md)**, to put this instruction model to work: build a plaza with `SdfProgramBuilder`, combine multiple emitters, project surface paints, compose runtime attachments, and add bounded volumes.

## Related resources

- [Lipschitz and field correctness](lipschitz-and-field-correctness.md) — per-op Lipschitz norms, seam profiles, and bound composition algebra.
- [Bounds and level of detail](bounds-and-lod.md) — how instance partitions and bounds interact with culling and baking.
- [Materials and primitives](materials-and-primitives.md) — full catalogue of all 21 primitives, material properties, and operand lanes.
- [Mesh baking and residency](mesh-baking-and-residency.md) — how static instances bake into cached meshes and how `SampledRegion` bricks fit into the stream.
- [Lighting and shading](lighting-and-shading.md) — how winning material IDs evaluate PBR shading, paints, glass, and lighting.
- [Bake and residency plan](../../plans/bake-and-residency.md) — remaining field-algebra, bake-throughput, and residency work.
- Source catalogues: [`src/Puck.SignedDistance/SdfFieldOps.cs`](../../../src/Puck.SignedDistance/SdfFieldOps.cs) and [`src/Puck.SignedDistance/README.md`](../../../src/Puck.SignedDistance/README.md).
