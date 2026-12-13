# Techniques and tradeoffs

A graphics architecture is defined as much by the appealing ideas it refuses as by the pipelines it ships. Every technique in Puck's SDF engine must honor three constraints simultaneously: the analytic instruction stream stays authoritative, fixed-point CPU queries stay deterministic, and Direct3D 12 and Vulkan uphold one portable render contract.

Part 1 maps every major SDF technique family to its current applicability across the engine. Part 2 records the engineering rationale, active replacement, and concrete revisit criteria for every rejected or narrowly scoped approach.

## Part 1: Technique applicability map

| Current applicability | Meaning |
|---|---|
| **Required** | Active correctness invariant enforced by validators, builders, or evaluators |
| **Shipped** | Implemented and running in the current engine |
| **Open** | Known quality or optimization opportunity not yet scheduled or implemented |
| **Rejected** | Excluded from the engine or restricted to a separate tier |

### Field correctness and evaluation

| Technique | Current applicability | Summary | Reference |
|---|---|---|---|
| Fold-safe step bounds | **Required** | Discontinuous domain folds enforce conservative step bounds on every CPU marcher | [Lipschitz and field correctness](lipschitz-and-field-correctness.md) |
| Per-composition chamfer bound | **Required** | Chamfer Lipschitz factors compose per blend; a per-program or per-chain factor is unsound | [Lipschitz and field correctness](lipschitz-and-field-correctness.md) |
| Conservative non-convergence on CPU verbs | **Required** | Exhausted marches fail safely: obstruction queries return hit; surface queries return not found | [Lipschitz and field correctness](lipschitz-and-field-correctness.md) |
| Step scale on every marcher over the stream | **Required** | Even rigid-only op subsets require `stepScale` because chamfer blends overestimate true distance | [Lipschitz and field correctness](lipschitz-and-field-correctness.md) |
| Iteration budget derived from step scale | **Required** | Step budgets scale inversely with `stepScale` so clamped marches preserve their intended reach | [Lipschitz and field correctness](lipschitz-and-field-correctness.md) |
| Bound-preserving procedural noise (`NoiseDisplace`) | **Shipped** | Deterministic integer-hash lattice fBm with quintic-slope derivative bound folded into `SdfProgram.StepScale` | [Lipschitz and field correctness](lipschitz-and-field-correctness.md) |
| Sampled distance fields (`SampledRegion` / `SdfSampledField`) | **Shipped** | Bounded 3D voxel caches for data-driven surfaces and dense carves using $\sqrt{3}$ Lipschitz scaling | [Mesh baking and residency](mesh-baking-and-residency.md); [Bounds and level of detail](bounds-and-lod.md) |
| Cell-local field evaluation behind hierarchical positions | **Rejected** | World-space query seams must rebase coordinates or refuse the query | [Lipschitz and field correctness](lipschitz-and-field-correctness.md) |
| Global voxel or clipmap representation | **Rejected** | Cannot replace the authoritative analytic stream or serve fixed-point physics cleanly | [Global voxel or clipmap representation](#global-voxel-or-clipmap-representation) |
| Unbounded procedural displacement | **Rejected** | Breaks finite instance bounds and Lipschitz step scales | [Unbounded procedural displacement](#unbounded-procedural-displacement) |

### Bounds, ownership, and validation

| Technique | Current applicability | Summary | Reference |
|---|---|---|---|
| Disjoint instance ownership partition | **Required** | Overlapping instance slices are refused at admission; first-match resolve stays defense in depth | [Bounds and level of detail](bounds-and-lod.md) |
| Unified `SdfSolidGeometry.EffectiveScale` rule | **Required** | Bound analyzers, validators, and emitters share one scale clamp so cull spheres match geometry | [Bounds and level of detail](bounds-and-lod.md) |
| Closed-form domain-fold copy budgets | **Required** | Repeat, jitter, and polar copy counts are checked in $O(1)$ `Int128` math before allocation | [Bounds and level of detail](bounds-and-lod.md) |
| Degenerate profile bounds sized to Q48.16 | **Required** | Sliver dimensions that divide by zero in fixed point are refused across builders and validators | [Materials and primitives](materials-and-primitives.md) |
| Finiteness of packed operand lanes | **Required** | Enforced at packed program admission, skipping only lanes carrying reinterpreted integer bits | [Materials and primitives](materials-and-primitives.md) |
| Screen material sentinel bounds | **Required** | Validated on both CPU admission and GPU decode prior to indexing screen tables | [Materials and primitives](materials-and-primitives.md) |
| Per-segment bounds for scopes and non-`Union` blends | **Open** | Plain `Union` chains earn per-segment spheres; placed creations crossing scopes or blends remain open | [Bounds and level of detail](bounds-and-lod.md) |
| Non-orthogonal screen and text frames | **Rejected** | Refused at every admission boundary accepting a surface frame | [Materials and primitives](materials-and-primitives.md) |
| Negative authored scale as mirroring | **Rejected** | Refused by `CreationCanonicalizer` in favor of the `symmetry` (`SymmetryPlane`) domain op | [Negative authored scale as a mirroring spelling](#negative-authored-scale-as-a-mirroring-spelling) |

### Meshing, visibility, lighting, and text

| Technique | Current applicability | Summary | Reference |
|---|---|---|---|
| Forward-mode dual bake gradients and interpolated vertex normals | **Shipped** | Mesh baking evaluates analytic dual gradients (with local tetrahedral fallback) at sign-change corners and interpolates vertex normals in `surface` | [Mesh baking and residency](mesh-baking-and-residency.md) |
| Single-sample raster coverage with temporal reconstruction | **Shipped** | Binary mesh raster coverage antialiased via an 8-phase Halton $(2, 3)$ per-view history (`world.temporal`) | [SDF frame rendering](frame-rendering.md) |
| Material blending at smooth seams | **Open** | Mesh baking currently point-samples each quad's strict winning material | [Materials and primitives](materials-and-primitives.md) |
| Screen-space obscurance AO and bilateral filter | **Shipped** | Depth-pyramid spiral AO with 4×4 ordered dither, shared light cells, and 4×4 plane-aware filter | [Lighting and shading](lighting-and-shading.md) |
| Analytic occlusion proxies (`SdfOccluder`) | **Shipped** | Proxy spheres, capsules, and boxes attenuating ambient, indirect, and local light | [Lighting and shading](lighting-and-shading.md) |
| Cascaded PCF soft shadows with block acceleration | **Shipped** | World-anchored near/far/distant cascades, exit layers, glass optical depth, and 32×32 block bounds | [Lighting and shading](lighting-and-shading.md) |
| Multi-level irradiance volume (hardware `RayQuery` + SW BVH + CPU) | **Shipped** | Traces baked static meshes via `BLAS`/`TLAS` `RayQuery` with GPU software BVH and CPU reference fallbacks | [Lighting and shading](lighting-and-shading.md); [Hardware ray tracing](#hardware-ray-tracing-primary-visibility-versus-background-probe-tracing) |
| Hardware ray tracing for primary SDF visibility | **Rejected** | Primary views rasterize baked meshes; hardware RT serves background irradiance probes only | [Hardware ray tracing](#hardware-ray-tracing-primary-visibility-versus-background-probe-tracing) |
| Per-tile instruction pruning and march scheduling | **Rejected** | Not a GPU frame path; region-local pruning applies only to CPU queries and mesh baking | [Per-tile instruction pruning and march scheduling](#per-tile-instruction-pruning-and-march-scheduling) |
| MTSDF alpha channel for marchable glyphs | **Shipped** | Exact outline-derived distance channel for 3D extruded or carved lettering (`ManagedFontAtlasGenerator`) | [Text and glyphs](text-and-glyphs.md) |
| Glyph decals and spatially indexed surface text | **Shipped** | Material-level reading text rendered with analytic footprint-width median-SDF coverage | [Text and glyphs](text-and-glyphs.md) |
| Analytic footprint filtering for screens and CRT treatments | **Shipped** | Explicit pixel-footprint projection with `Nearest` texel-edge AA and CRT anti-Moiré fade, zero `ddx`/`ddy` | [Motion and views](motion-and-views.md) |
| Ray-differential mip filtering for minified screen textures | **Open** | Screen sampling currently reads mip level `0`; ray-differential mip selection is unscheduled | [Motion and views](motion-and-views.md) |
| Coverage rasterizers as marchable geometry | **Rejected** | Pixel coverage is not a conservative distance field; limited to decals, surface text, and overlays | [Coverage rasterizers as marchable geometry](#coverage-rasterizers-as-marchable-geometry) |
| Runtime chamfer distance transform | **Rejected** | Introduces directional metric error and loses exact glyph curves | [Runtime chamfer distance transform](#runtime-chamfer-distance-transform) |
| Backend-specific scheduling or shader features | **Rejected** | Shared render contracts require Direct3D 12 and Vulkan parity with portable fallbacks | [Backend-specific scheduling or shader features](#backend-specific-scheduling-or-shader-features) |

## Part 2: Architectural verdicts and revisit criteria

### Global voxel or clipmap representation

**Verdict:** Rejected as an authoritative replacement for the analytic SDF program.

Uniform world voxel grids evaluate in constant time, which makes them tempting for large environments. However, replacing the analytic stream with global voxels introduces world-wide streaming and eviction complexity, quantizes crisp CSG bevels and sharp edges to fixed grid cells, and cannot back deterministic fixed-point physics queries cleanly. Puck instead keeps the analytic instruction stream authoritative and supports bounded `SampledRegion` and `SdfSampledField` caches (scaled by $1/\sqrt{3}$) for height fields and dense subtractive carve sets.

**Revisit when:** A new content category demands vast, continuous volumetric data that cannot be represented analytically or partitioned into bounded regions.

### Hardware ray tracing: primary visibility versus background probe tracing

**Verdict:** Rejected for primary frame visibility; **shipped** for background irradiance probe tracing.

Primary visibility and indirect lighting solve very different problems in Puck:

- **Primary visibility (rejected):** Live views rasterize baked meshes into a visibility buffer rather than ray-tracing an analytic SDF hierarchy per pixel. Only diagnostic field views (such as `world.debug-view proximity` and slicing planes) evaluate the analytic field per pixel over tile-culled `SdfFieldEntries`. CPU queries and background mesh baking continue to evaluate the analytic stream directly through `SdfFieldEvaluator`'s certified bounds and region tapes.
- **Background irradiance probe tracing (shipped):** `SdfMeshIrradiance` and `SdfMeshProbeGpuWork` trace static baked triangle meshes on the GPU to update the multi-level irradiance volume. On capable adapters, Puck builds compacted per-geometry `BLAS` (shared across residencies by `SdfMeshTraceBottoms`) and per-scene `TLAS` structures on both Direct3D 12 (`DirectXGpuAccelerationStructures`, Raytracing Tier 1.1) and Vulkan (`VulkanGpuAccelerationStructures`, `VK_KHR_acceleration_structure` and `VK_KHR_ray_query`) and traces inline via `RayQuery::TraceRayInline` in `src/Puck.SdfVm/Assets/Shaders/Sdf/shade/sdf-probe-trace.hlsli`. Devices without ray queries—or sessions disabling them—run an equivalent two-level GPU software BVH backed by a deterministic CPU reference path.

**Revisit when:** Primary views require per-pixel analytic field tracing again, or profiling proves a dedicated analytic acceleration hierarchy outperforms `SdfFieldEvaluator`'s reach certificates during CPU queries or mesh baking.

### Per-tile instruction pruning and march scheduling

**Verdict:** Not a GPU frame-rendering path.

Screen-space tile instruction lists and per-tile sphere-tracing worklists speed up pixel-marched SDF engines, but Puck's production shading passes never sphere-trace the SDF per pixel. Only diagnostic field overlays walk the analytic field on screen. Region-local pruning remains completely valid for 3D CPU queries and background mesh baking so long as it preserves exact Q48.16 fixed-point answers and certified interval bounds.

**Revisit when:** A production frame view reintroduces per-pixel analytic sphere tracing.

### Coverage rasterizers as marchable geometry

**Verdict:** Rejected.

2D coverage rasterizers produce clean antialiased UI and typography, making it tempting to extrude coverage alpha masks into 3D SDF shapes. Mathematically, pixel coverage is not a conservative signed distance field: its gradient vanishes everywhere away from the silhouette and spikes abruptly across a single pixel at the edge, breaking sphere-tracing step bounds, dual contouring, and CSG offsets. Coverage belongs strictly to glyph decals, surface text, and 2D overlays.

**Revisit when:** Never for conservative signed distance fields; coverage and distance represent fundamentally different mathematical quantities.

### Negative authored scale as a mirroring spelling

**Verdict:** Rejected at document validation (`CreationCanonicalizer`).

Permitting negative per-axis scale values such as `[-1, 1, 1]` to flip shapes fails on two fronts. First, it duplicates and weakens Puck's explicit mirroring operator: the `symmetry` domain op (`SymmetryPlane`) mirrors across any arbitrary plane as an exact isometry and expands to rigid copies paired with `SdfProgramBuilder.MirrorX`, keeping asymmetric physics colliders aligned with rendered shapes. Second, every solid-primitive emitter and reach analyzer reads scale magnitudes through `SdfSolidGeometry.EffectiveScale`, so a negative sign changes zero emitted geometry while risking collapsed bounds if fed into a zero-seeded reach calculation.

**Revisit when:** Signed scale receives a distinct emitted geometric meaning that `SymmetryPlane` cannot express, implemented uniformly across emission, bound analysis, and contact compilation.

### Runtime chamfer distance transform

**Verdict:** Rejected.

Generating approximate distance fields at runtime by running integer chamfer masks (such as 3-4 or 5-7-11 passes) over rasterized bitmaps introduces directional metric distortion—diagonal distances disagree with axis-aligned distances—requiring an extra global Lipschitz penalty on every ray march while discarding exact curve geometry. Puck instead generates exact outline-derived MSDF and MTSDF atlases directly from TrueType quadratic and CFF/CFF2 cubic curves in `ManagedFontAtlasGenerator`, and renders dense reading text directly at shade time.

**Revisit when:** A dynamic raster-only source cannot use outline evaluation or decal shading and supplies a proven conservative Lipschitz bound.

### Unbounded procedural displacement

**Verdict:** Rejected.

Adding arbitrary procedural noise to an SDF breaks both sphere tracing and spatial culling: unbounded noise derivatives prevent computing a safe Lipschitz `StepScale`, and unbounded amplitudes prevent computing finite bounding spheres, causing ray oversteps, holes, and unsound physics contact sweeps. Puck admits procedural relief only when its hash, amplitude, derivative bound, and cross-platform determinism are explicit—exemplified by `NoiseDisplace`, whose quintic-slope derivative bound folds directly into `SdfProgram.StepScale` and whose amplitude widens instance reach.

**Revisit when:** A proposed noise basis provides a closed-form amplitude ceiling, a proven per-octave derivative bound, and bit-deterministic evaluation across platforms.

### Backend-specific scheduling or shader features

**Verdict:** Rejected for the shared render contract.

Puck treats [Direct3D 12](../directx.md) and [Vulkan](../vulkan.md) as co-equal production backends. Shipping an observable rendering feature tied to one API, vendor-private shader extensions, or implicit hardware behavior fragments verification and breaks cross-platform worlds. Hardware accelerations belong behind a shared abstraction with a portable fallback—just as `IGpuAccelerationStructures` pairs D3D12 Tier 1.1 and Vulkan `VK_KHR_ray_query` with a portable compute-shader BVH and a CPU reference path.

**Revisit when:** Never for the shared render contract; optional hardware accelerations must always preserve backend parity and a portable reference path.

## Related resources

- [Rendering programme](../../plans/rendering.md) and [Open items](../../plans/open-items.md) — active rendering roadmap and open engineering work.
- [Lipschitz and field correctness](lipschitz-and-field-correctness.md) — marching safety, chamfer recurrences, and bounded `NoiseDisplace`.
- [Bounds and level of detail](bounds-and-lod.md) — instance bounds, unified scale rules, and closed-form fold budgets.
- [Text and glyphs](text-and-glyphs.md) — outline-derived MTSDF atlases, decals, and surface text.
- [Direct3D 12 backend](../directx.md) and [Vulkan backend](../vulkan.md) — backend parity and hardware acceleration substrates.
