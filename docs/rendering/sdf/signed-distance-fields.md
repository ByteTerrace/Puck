# Signed distance fields

In traditional 3D engines, a shape is a bag of triangles. In Puck, a shape is a math function: give it any point in 3D space, and it tells you how far you are from the nearest surface—and whether you are standing inside or outside it. That function is a **signed distance field** (**SDF**).

Puck builds entire worlds by composing these functions into a compact instruction stream called an `SdfProgram`. The GPU interprets that stream on demand to contour cached meshes for every view, while the CPU evaluates the exact same stream in fixed-point math for deterministic physics and gameplay queries.

This chapter introduces the core math behind signed distance fields, shows how sphere tracing finds surfaces, explains why Puck interprets scene programs instead of compiling per-scene shaders, and maps the complete pipeline from authored instructions to pixels on screen.

## A field tells you how far you are from a surface

Pick any point $\mathbf{p} = (x, y, z)$ in 3D space and ask one question: *how far is the nearest surface?* If you can answer that question everywhere in space—with a sign attached—you have a signed distance field:

- **Positive ($d > 0$):** the point is outside the solid, at distance $d$ from the nearest surface.
- **Zero ($d = 0$):** the point lies directly on the surface.
- **Negative ($d < 0$):** the point is inside the solid, at depth $|d|$ beneath the surface.

You do not need to store vertices, triangle indices, or UV coordinates to define the shape. The surface exists implicitly wherever the function crosses zero (the **zero level set**).

For a sphere of radius $r$ centered at the origin, the entire shape is a single line of math:

$$
d(\mathbf{p}) = \|\mathbf{p}\| - r
$$

Stand far away and the formula returns a large positive number. Stand on the sphere's skin and $\|\mathbf{p}\| = r$, so it returns `0`. Stand at the center and it returns `-r`. One expression describes a mathematically smooth sphere at every zoom level, with no polygon count to budget and no mesh asset to load.

## Compose a whole world as one function

A single sphere is a textbook toy. Signed distance fields scale to whole worlds because two distance fields $a(\mathbf{p})$ and $b(\mathbf{p})$ combine with elementary operations from **constructive solid geometry (CSG)**:

| Operation | Formula | Effect |
| --- | --- | --- |
| **Union** | $\min(a, b)$ | Keeps whichever shape is closer; merges both solids into one. |
| **Subtraction** | $\max(a, -b)$ | Carves solid $b$ out of solid $a$ (negating $b$ flips inside and outside). |
| **Intersection** | $\max(a, b)$ | Keeps only the volume where *both* $a$ and $b$ are inside ($\le 0$). |

Because the output of each combinator is another signed distance field (or a conservative lower bound on distance, covered in [SDF program model](program-model.md)), you can feed that output straight into the next combinator. Floors, walls, rounded pedestals, carved doorways, and tiled colonnades build up like formulas in a spreadsheet.

Deforming a shape is just as direct. Instead of pushing thousands of mesh vertices around, you transform or fold the query point $\mathbf{p}$ *before* evaluating the shape formula. Translating $\mathbf{p}$ moves the shape; twisting $\mathbf{p}$ twists the shape; repeating $\mathbf{p}$ across a grid turns one column into a whole colonnade.

In Puck, the authoritative world is never a triangle mesh. The distance program remains the single source of truth for as long as the world exists. When the renderer needs triangles to draw on screen, it contours the field into cached meshes ([the bake](mesh-baking-and-residency.md#the-bake)) and rebuilds only the groups affected when the field changes.

## Sphere tracing walks a ray to the surface

Unlike a ray-triangle intersection test, a distance field does not hand you a hit point in one formula. It only tells you the radius of an **empty sphere** around your current point that is guaranteed to contain no surface.

If you march a ray forward by that reported distance, you cannot skip through a surface—because the nearest surface in *any* direction is at least that far away. Repeating that step is called **sphere tracing**:

```text
ray origin •───d0───▶ ●───d1──▶●──d2─▶●─▶◍  (hit: distance ≈ 0)
           step by d0  step by d1  step by d2

Each distance d_i is a guaranteed safe radius around the current point:
the ray leaps across open air and slows down automatically near surfaces.
```

A sphere-tracing march stops in one of two ways:

1. **Surface hit:** the field value drops below a small acceptance threshold.
2. **Budget exhaustion:** the ray runs out of its configured step limit.

> [!IMPORTANT]
> Running out of steps does **not** prove the ray escaped into empty sky. A ray grazing parallel to a wall can take dozens of tiny steps without hitting or leaving. Puck treats budget exhaustion conservatively so gameplay checks never turn an unproven march into a false "clear" answer.

For exact Euclidean distances, the field changes by at most 1 unit per unit of travel (it is **1-Lipschitz**), so stepping by the raw field value is always safe. Operations that warp space or add surface relief can steepen the field's slope, making raw values overestimate true clearance. Puck analyzes each program once at build time and bakes conservative local clamps plus a root `StepScale` so a march never overshoots and tunnels through thin walls.

How Puck uses sphere tracing splits cleanly between CPU and GPU:

- **CPU queries march the field.** Deterministic gameplay checks—raycasts, swept spheres, ground height, and line of sight—walk the live program in fixed-point arithmetic on the CPU.
- **GPU views rasterize baked meshes.** Frame views do **not** sphere-trace per pixel. Instead, the GPU samples the field on 3D lattices during a bake and contours those samples into triangle meshes ([the bake](mesh-baking-and-residency.md#the-bake)). Once a scene settles, every view rasterizes triangles, so per-pixel frame cost scales with screen resolution and lighting rather than instruction count—and the GPU evaluates the SDF program only when geometry changes.

## Why Puck interprets a program instead of compiling a shader

Most real-time SDF engines compile a dedicated shader for every scene: an authoring tool translates a node graph into HLSL or GLSL source code, invokes a shader compiler, and binds a custom GPU pipeline for that specific arrangement of shapes. Editing the scene means recompiling shaders.

Puck takes the opposite approach. A scene is a flat bytecode buffer (`SdfProgram`) of instructions such as `ResetPoint`, `Translate`, `Sphere`, and `ShapeBlend`, and the GPU runs **one fixed compute interpreter** (`mapCore`) that loops over that buffer. The shader binaries never change when content changes; only the scene data does.

| Architecture goal | Per-scene compiled shader | Puck's bytecode interpreter |
| --- | --- | --- |
| **Content representation** | Generated HLSL/GLSL code | Pure data (`SdfProgram` word buffer) that you can save, hash, diff, and stream without a shader compiler |
| **Live editing** | Recompile shader and rebuild GPU pipeline on every structural edit | Upload updated program word runs; bake only the changed mesh groups |
| **Determinism and parity** | Separate correctness proof for every generated shader | One fixed interpreter traversal shared across backends, paired with a single fixed-point CPU twin for authoritative simulation |
| **Runtime overhead** | Constant folding and zero dispatch loop | Interpreter dispatch cost paid **only during mesh bakes** within a per-frame evaluation budget, never per screen pixel |

> [!TIP]
> Because Puck runs the interpreter only while baking pending mesh groups, you get the editing speed and data-driven guarantees of a virtual machine without paying per-pixel ray-marching cost during play.

## The rendering path: program to pixels

Every scene Puck renders—from a minimal unit test to a full populated world—flows through the same four architectural layers:

```mermaid
flowchart TD
    Author["Author layer (SdfProgramBuilder)"]
    Data["Data layer (SdfProgram packed buffers)"]
    Engine["Engine layer (SdfWorldResidency and tables)"]
    Bake["Pending bake (mask -> bake cached meshes)"]
    View["Per-view graph (mesh -> surface -> views -> display)"]
    Pixels["Presented view image (pixels)"]

    Author -->|".Build()"| Data
    Data -->|"UploadProgram()"| Engine
    Engine -->|"When bake is pending"| Bake
    Engine -->|"Every frame"| View
    Bake -->|"Cached mesh draws"| View
    View --> Pixels
```

Here is what each layer owns:

| Layer | Key types | Responsibility |
| --- | --- | --- |
| **Author** | `SdfProgramBuilder`, `ISdfSceneEmitter` | Declares point transforms, primitives, blends, field scopes, instances, and materials. |
| **Data** | `SdfProgram`, `SdfProgramDelta` | Validates the instruction stream, derives bounds and Lipschitz clamps, and packs `FieldWords` and `ShadingWords` for upload, diffing, or CPU replay. |
| **Engine** | `SdfWorldResidency`, `SdfWorldTables` | Owns GPU buffers and shadow maps; submits one shared `upload` per frame (updating tables and rendering the world's shadow cascades) before any view runs. |
| **Passes** | `SdfWorldPasses` (`sdf.world` render-graph package) | Runs `mask` and `bake` only while mesh bakes are pending, then runs `mesh → pyramid → surface → views` (plus optional `glass` and `resolve` passes) `→ sky → composite → display` to produce each view's image. |

Everything below the Author layer is fixed engine machinery: built once, tested once, and reused unchanged across every world.

## Next steps

Continue to Chapter 2, **[SDF program model](program-model.md)**, to see how Puck packs shapes, transforms, blends, field scopes, instances, and Lipschitz clamps into one flat instruction stream.

From there, the rest of Part 1 builds directly on that model:

- Chapter 3: **[Authoring SDF scenes](authoring-scenes.md)** — build your first plaza step by step with `SdfProgramBuilder` and compose live multi-emitter worlds.
- Chapter 4: **[Queries and determinism](queries-and-determinism.md)** — see how gameplay and physics query the exact same field in deterministic fixed-point math.

## Related resources

- [SDF renderer roadmap](README.md) — complete reading guide across foundations, rendering passes, and reference contracts.
- [Mesh baking and residency](mesh-baking-and-residency.md) — how Puck contours SDF programs into cached meshes and manages GPU residency.
- [SDF frame rendering](frame-rendering.md) — breakdown of the per-view visibility, shading, sky, and display passes.
- [Bounds and level of detail](bounds-and-lod.md) — what an instance bound must enclose so culling stays sound.
- [Lipschitz and field correctness](lipschitz-and-field-correctness.md) — formal theory behind conservative `StepScale` clamps.
- [SDF performance](performance.md) — how to profile per-pass GPU cost in a running world.
