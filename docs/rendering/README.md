# Rendering in Puck

Puck renders interactive 3D worlds without storing traditional polygon mesh assets. Instead, every world is authored as a mathematical **signed distance field (SDF)**—a compact bytecode program that describes shapes, materials, lighting, and animated rigs as data. From that single source of truth, Puck bakes cached meshes on the GPU, renders multiple cameras and diegetic screens through a composable render graph, and presents frames over Direct3D 12 or Vulkan.

Rendering is strictly a **presentation layer**. Floating-point GPU passes, exposure adaptation, temporal antialiasing, and backend-specific optimizations never feed back into authoritative gameplay simulation. Deterministic physics, raycasts, and placement queries evaluate the exact same SDF program on the CPU using fixed-point arithmetic.

```mermaid
flowchart TD
    World["Authored world and creations (.puck / JSON)"]
    Sdf["SDF renderer (docs/rendering/sdf/)"]
    Queries["Deterministic CPU queries (Puck.SignedDistance)"]
    Graph["Shared pipelines and graphs (Puck.Shaders)"]
    D3D12["Direct3D 12 backend (Windows)"]
    Vulkan["Vulkan backend (Windows and Linux)"]
    Display["Monitor and capture output"]

    World --> Sdf
    World --> Queries
    Sdf --> Graph
    Graph --> D3D12
    Graph --> Vulkan
    D3D12 --> Display
    Vulkan --> Display
```

## Choose your starting point

Whether you are studying Puck's graphics architecture for the first time or tracking down a specific GPU detail, pick the entry point that matches your goal:

| If you want to… | Start here |
|---|---|
| **Learn how Puck renders SDF worlds from scratch** | Start with [Signed distance fields](sdf/signed-distance-fields.md), then follow the [SDF renderer guide](sdf/README.md) in order. |
| **Build scenes, creations, materials, or volumes** | Read [Authoring SDF scenes](sdf/authoring-scenes.md) and [Materials and primitives](sdf/materials-and-primitives.md). |
| **Understand the GPU frame pipeline and lighting** | Read [Mesh baking and residency](sdf/mesh-baking-and-residency.md), [SDF frame rendering](sdf/frame-rendering.md), and [Lighting and shading](sdf/lighting-and-shading.md). |
| **Write custom compute or post-process shader pipelines** | Read [Shader manifests, pipelines, and compilation](../reference/shaders.md). |
| **Work on the low-level GPU backends** | Read the [Direct3D 12 backend](directx.md) or [Vulkan backend](vulkan.md) guides. |
| **Measure frame times or diagnose a GPU bottleneck** | Read [SDF performance](sdf/performance.md). |

## Three pillars of Puck's rendering stack

1. **[The SDF renderer](sdf/README.md)** (`Puck.SignedDistance` and `Puck.SdfVm`) — Defines the scene bytecode (`SdfProgram`), bakes distance fields into cached triangle meshes asynchronously on the GPU, shades visible surfaces with soft shadows, irradiance probes, optical glass, and bloom, and provides exact fixed-point CPU queries for simulation.
2. **[Shared shader pipelines](../reference/shaders.md)** (`Puck.Shaders`) — Supplies the manifest format, render-graph planner, descriptor-group layouts, region copies, and display-encode shaders shared by the SDF renderer and authored post-process/compute packages.
3. **[GPU backends](directx.md)** (`Puck.DirectX`, `Puck.Vulkan`, and their `*.Presentation` projects) — Implement the backend-neutral GPU and presentation contracts from [Seam abstractions](../reference/abstractions.md): memory arenas, sparse virtual buffers, barriers, pipeline caches, hardware ray-query acceleration structures, swap chains, validation layers, and crash forensics.

## Related documentation

- [Engine overview](../overview.md) — how simulation, rendering, emulation, and networking fit together.
- [Project map](../project-map.md) — which `Puck.*` assembly owns each layer.
- [Seam abstractions](../reference/abstractions.md) — the backend-neutral GPU, presentation, and object-naming contracts.
- [Rendering and water work list](../plans/rendering-and-water.md) — planned rendering and water work beyond the currently shipped implementation.
