# SDF renderer

Most real-time 3D engines treat polygon meshes as the source of truth: an artist exports triangles, and the engine loads and draws those triangles forever. Puck flips that model around. Its worlds are described as **signed distance fields (SDFs)**—compact mathematical programs that answer, for any point in 3D space, how far you are from the nearest surface.

From that single packed scene program, Puck drives two distinct paths:

- **Real-time rendering (`Puck.SdfVm`)**: Background GPU jobs sample the field and contour it into cached triangle meshes via dual contouring. Every camera view then rasterizes those meshes into a visibility buffer and shades the visible pixels—giving you data-driven procedural geometry without paying per-pixel raymarching costs.
- **Deterministic queries (`Puck.SignedDistance`)**: The CPU evaluates the exact same instruction stream in fixed-point math for physics contact, raycasts, placement, and line-of-sight probes, keeping gameplay simulation identical across every machine and GPU vendor.

```mermaid
flowchart TD
    Author["Authored creations and worlds (.puck / JSON)"]
    Program["Packed SDF program (Puck.SignedDistance)"]
    Cpu["Fixed-point CPU evaluator (physics and queries)"]
    Bake["Background GPU mesh bake (dual contouring)"]
    Residency["Shared GPU residency (meshes, shadows, probes)"]
    Views["Per-view graph (mesh, surface, views, sky, display)"]

    Author --> Program
    Program --> Cpu
    Program --> Bake
    Bake --> Residency
    Residency --> Views
```

## Reading roadmap

You can read Parts 1 and 2 straight through like a guided textbook—every article builds naturally on the previous one—or jump straight to any Part 3 reference page when you need an exact contract.

### Part 1: Foundations and authoring

Start here if you are new to signed distance fields or authoring worlds in Puck.

| # | Guide | What you'll learn |
|---|---|---|
| 1 | [Signed distance fields](signed-distance-fields.md) | What an SDF is, how shapes combine via CSG, how sphere tracing works, and why Puck interprets a bytecode program instead of compiling shaders. |
| 2 | [SDF program model](program-model.md) | The flat instruction stream (`SdfProgram`), four instruction kinds, running accumulator, field scopes, materials, retained program segments, and Lipschitz `StepScale`. |
| 3 | [Authoring SDF scenes](authoring-scenes.md) | Hands-on plaza tutorial with `SdfProgramBuilder`, multi-emitter composition, materials and scopes, palette paints, runtime attachments, bounded volumes, and live seats. |
| 4 | [Queries and determinism](queries-and-determinism.md) | Why gameplay never trusts GPU pixels, `IWorldQuery` and its five verbs, exact fixed-point evaluation, certified interval bounds, region tapes, and single-walk normals. |

### Part 2: From fields to pixels

Read these chapters to understand how Puck turns a distance program into real-time frames, lights it, renders multiple views, and stays fast.

| # | Guide | What you'll learn |
|---|---|---|
| 5 | [Mesh baking and residency](mesh-baking-and-residency.md) | Dual contouring, how bake and CPU gradients work, two-round region cells, LOD tiers and eviction, sparse virtual GPU backing, sampled 3D fields, terrain tiles, and per-frame uploads. |
| 6 | [SDF frame rendering](frame-rendering.md) | Shared residencies vs. per-view render graphs, visibility buffers, two-phase occlusion culling, pass cadence, render scale, temporal antialiasing, sky and atmosphere, camera bloom, and picking. |
| 7 | [Lighting and shading](lighting-and-shading.md) | World-anchored soft shadow cascades, screen-space and analytic occlusion, GPU-traced irradiance volumes and reflections, unified lights, screen emission, optical glass, EV100 exposure, and cel/ink styling. |
| 8 | [Motion and views](motion-and-views.md) | Presentation anchors, camera ray matrices, multi-view render graphs for seats/portals/mirrors, view transitions, and diegetic screens with analytic screen filtering. |
| 9 | [SDF performance](performance.md) | The GPU measurement loop, background work budgeting, diagnosing the four bottleneck classes, shader occupancy tradeoffs, and clean benchmarking practices. |

### Part 3: Reference contracts and engineering tradeoffs

Focused specifications for contributors implementing primitives, text, bounds, or new rendering techniques.

| Guide | What it specifies |
|---|---|
| [Bounds and level of detail](bounds-and-lod.md) | Packed instance radii, ownership partitions, the unified effective-scale rule, domain-fold copy budgets, and sampled carve regions. |
| [Lipschitz and field correctness](lipschitz-and-field-correctness.md) | The marching safety contract, three-tier Lipschitz clamping, blend seam profiles, discontinuous folds, set-operation bound algebra, and bounded procedural noise. |
| [Materials and primitives](materials-and-primitives.md) | Material composition, all 21 primitives, curved path profiles, frame orthogonality, reinterpreted operand lanes, and material identifier bands. |
| [Text and glyphs](text-and-glyphs.md) | MSDF/MTSDF glyph atlases, 3D marchable lettering and stroke rules, glyph decals, spatially indexed surface text, math formulas, and deterministic layout. |
| [Techniques and tradeoffs](techniques-and-tradeoffs.md) | Applicability table (`Required`, `Shipped`, `Open`, `Rejected`) and the engineering rationale behind ideas Puck intentionally leaves out. |

## Core boundaries

Every guide in this section rests on three invariants:

1. **The instruction stream is authoritative; meshes are caches.** Baked meshes, sampled 3D regions, shadow maps, and irradiance probes are derived presentation caches that rebuild automatically whenever the program changes.
2. **Presentation stays separate from simulation.** GPU floating-point output never feeds back into authoritative game state; simulation queries run on the CPU's fixed-point evaluator.
3. **Conservative bounds protect both paths.** Every shape, scope, blend, and fold errs on the safe side so CPU sphere tracing never pierces walls and GPU bakes never skip live geometry.

## Related documentation

- [Rendering overview](../README.md) — how the SDF renderer fits with shared shader pipelines and the GPU backends.
- [Direct3D 12 backend](../directx.md) and [Vulkan backend](../vulkan.md) — the low-level GPU substrates.
- [`Puck.SdfVm` README](../../../src/Puck.SdfVm/README.md) — runtime assembly, captures, and host-facing APIs.
- [`Puck.SignedDistance` README](../../../src/Puck.SignedDistance/README.md) — instruction catalogue, primitives, and fixed-point evaluation.
- [`Puck.Shaders` README](../../../src/Puck.Shaders/README.md) — shader manifests, render graphs, and descriptor bindings.
- [Rendering and water work list](../../plans/rendering-and-water.md) — planned rendering and water work beyond the current implementation.
