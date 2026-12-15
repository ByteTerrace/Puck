# SDF frame rendering

Raymarching a complex Signed Distance Field (SDF) at every pixel is too slow for real-time multi-view scenes with soft shadows, reflections, and global illumination. Puck solves this by separating **field evaluation** from **frame rendering**: a background pipeline asynchronously bakes SDF programs into triangle meshes, and every live view rasterizes and shades those meshes without running the SDF program per pixel.

Each world frame runs in two coordinated halves. First, the world's shared **residency** submits one upload that updates GPU scene tables, deforms skinned vertices, and refreshes shared shadow maps. Next, every view looking at that world—split-screen seats, portals, mirrors, and diegetic cameras—executes as an independent instance of the `sdf.world` render-graph package.

This guide walks through that per-view pipeline from mesh rasterization to final sRGB encoding, including resolution scaling, temporal reconstruction, antialiasing, sky and atmosphere composition, camera bloom, and asynchronous picking.

## One render pipeline

When multiple seats, portals, or in-world screens look into the same world, duplicating scene buffers or redrawing shadow maps per camera wastes both GPU time and memory. Puck avoids that waste by dividing rendering into **world-owned state** and **view-owned passes**:

- **One residency per world** owns the shared scene tables, draw records, look entries, and shadow maps, submitting a single two-deep ring upload before any view records. Background mesh baking, dual contouring, eviction floors, and sparse GPU backing live in [Mesh baking and residency](mesh-baking-and-residency.md); shared directional cascades and distant shadows live in [Lighting and shading](lighting-and-shading.md#the-shadow-cascades).
- **One `sdf.world` graph instance per view** splices the view's pass fragment into the render graph, which schedules every pass and inserts resource barriers automatically. Split-screen seats run as separate instances (`world`, `world$2`, and so on) reading the same residency, then compose onto the display through the root graph's `place` pass.

A seat's camera controls the visibility of the body it follows. When the seat crosses into another world, the destination resolves that body's transform slots after packing its own scene. The first-person view can hide the avatar while another seat or a window still sees it.

```mermaid
flowchart TD
    BG["Background GPU work (bake, landing, probes)"]
    UP["Residency upload (tables, still, pose, shadows)"]
    ENV["Shared sky map (sdf.environment)"]

    subgraph VIEW["Per-view render graph (sdf.world)"]
        V1["mesh (reversed-Z visibility raster)"]
        V2["pyramid (AO and reflection depth pyramids)"]
        V3["surface (48 B/px visibility, AO, shadows)"]
        V4["views-probes (4x4 spatial probe gathers)"]
        V5["Optional: reflections, bins, filter"]
        V6["views (material and light shading)"]
        V7["Optional: glass-clear through glass-shade"]
        V8["Optional: resolve (upscale or TAA)"]
        V9["sky (field runs on uncovered pixels)"]
        V10["composite (air, sky, particles, volumes)"]
        V11["Optional bloom -> display (tone, sRGB)"]
        V1 --> V2
        V2 --> V3
        V3 --> V4
        V4 --> V5
        V5 --> V6
        V6 --> V7
        V7 --> V8
        V8 --> V9
        V9 --> V10
        V10 --> V11
    end

    BG --> UP
    UP --> VIEW
    ENV --> V6
    ENV --> V10
```

> [!NOTE]
> Once a scene finishes baking, a settled frame evaluates zero SDF field instructions on the GPU. Only background mesh baking—and the optional diagnostic `field` pass—invoke the SDF field interpreter.

### Base passes and composable fragments

Every view starts from a 7-pass base fragment (`mesh`, `pyramid`, `surface`, `views-probes`, `views`, `sky`, `composite`). Depending on quality settings, active scene features, and whether the view targets a display, Puck composes optional pass groups onto that fragment—views that do not need a feature allocate none of its resources and pay zero GPU cost.

| Pass (`sdf.world$<name>`) | Included when | Role in the frame |
|---|---|---|
| `mesh` | Always (skipped with 0 draws) | Rasterizes visible meshes with reversed-Z depth (`D32Float`) into a 20-byte/pixel visibility target (`R32G32B32A32Float`): ray distance, draw index + 1, triangle index, and forward depth. |
| `pyramid` | Always (skipped with 0 draws) | Builds a 4-level depth pyramid for screen-space AO; when reflections are enabled, also builds an 8-level inverse-depth and plane pyramid. |
| `surface` | Always | Reconstructs 48-byte/pixel visibility records, world normals, mean curvature, dithered AO, and soft shadow visibility, plus optional tile-rate surveys. |
| `field` | Proximity debug or slicing plane | Evaluates the residency's SDF directly per tile and writes diagnostic overlay colors for `composite`. |
| `views-probes` | Always | Gathers irradiance probes once per 4×4 pixel cell, reusing prior-frame probe history and dispatching compacted gathers only for misses. |
| `views-reflections` | Temporal views with reflections | Prefilters prior-frame history color across 5 levels, surveys glossy tiles, marches 1×1 or 2×2 mirror rays through the reflection pyramid, and reconstructs reflections. |
| `views-bins`, `views-filter` | Binned views | Sorts 8×8 tiles into plain vs. program-shaded bins (omitting held tiles), builds per-tile depth-cluster light lists and occluder masks, and filters AO/shadow/edge inputs. |
| `views` | Always | Shades opaque materials, direct lights, probes, reflections, and diegetic screens into the premultiplied **lit image** (plus per-sample air and reactivity when resolving). |
| `glass-clear` → `glass-shade` | Program contains glass (5 passes) | Clears prior glass pool slots, rasterizes order-independent thickness and top-4 front faces, compacts glass tiles, runs glass probes, and shades refraction, absorption, and Fresnel highlights. Skipped automatically when no glass intersects the frustum; see [Lighting and shading](lighting-and-shading.md#glass). |
| `resolve` | Reduced scale or temporal | Reconstructs full-output lit color and surface transport from the render grid, spatially or temporally across frames. |
| `sky` | Always | Evaluates continuous sky **field runs** only where pixels (or their 1-pixel border) are not fully covered by opaque geometry. |
| `composite-survey`, `composite` | Always (tiled views add survey) | Dispatches procedural particles when live, adds atmospheric in-scatter, composites sky runs and sharp point layers, integrates bounded volumes, updates the exposure histogram, and writes linear scene light (or final output). |
| `bloom-down-*`, `bloom-up-*`, `display` | Display-bound views | Builds the optional HDR bloom pyramid, sharpens direct light, mixes optical scatter, applies `render.tone`, and encodes extended sRGB. |

### Visibility, culling, and dithered filtering

Rasterizing hidden geometry wastes vertex processing, and shading every overlapping triangle wastes ALU cycles. Puck combines GPU-driven culling with a deferred visibility buffer so every render pixel shades only its single winning surface.

Each staged draw carries a conservative bounding box (including any deformation bounds), and every raster pass skips draws outside its frustum, far distance, or light box while preserving conservative margins for jitter and filter reach. To skip geometry hidden behind walls without one-frame pop-in, the camera `mesh` pass runs **two-phase occlusion culling**:

1. **Phase 1 (previous visible set):** Draws everything visible last frame (plus unboxed skinned draws) via counted indirect draws, automatically emitting per-cluster commands for clustered meshes and folding adjacent plain draws of the same LOD level into instanced indirect commands.
2. **Depth pyramid and test:** Reduces phase 1's farthest forward depth down to 1×1 (leaving uncovered blocks open) and tests each surviving draw box against coarse blocks, then up to 4×4 refined blocks—testing rays against near box faces on wide blocks so a narrow crack beside a wall cannot admit an occluded object.
3. **Phase 2 (newly visible draws):** Emits indirect draws for boxes that passed the depth test but missed phase 1, rasterizing them over phase 1's depth target and saving the full visible set for next frame.

Shadow passes use box classification alone without two-phase entry-depth occlusion, and glass never occludes. Use `world.cull` (`occlusion`, `camera`, `frustum`, or `off`) to isolate culling savings, and `world.detail` (`auto` or `<level>`) to lock LOD levels. Because the mesh target stores `draw + 1` and `triangle` as IEEE 754 floats, a region holds at most 2²⁴ draws and a mesh holds at most 2²⁴ triangles.

After rasterization, `surface` writes **48 bytes per render pixel**: a 32-byte visibility record (ray distance, visibility identity, material, triangle index, frame slot, world normal, mean curvature, AO, and packed shadow visibility) plus 16 bytes of auxiliary data (key-light transmitted glass tint, posed-triangle barycentrics, and frame-to-frame surface motion). Mean curvature comes free from the triangle's interpolated vertex normals with no extra field or neighbor reads.

Inside each 16×16 workgroup, `surface` compacts screen-space AO (tolerance-scaled spiral taps reading the mesh target nearby and `pyramid` farther out) and percentage-closer soft shadows into wave-coherent jobs rotated across a 4×4 ordered-dither tile. Before shading, `views` (or `views-filter` in binned views) averages AO and shadow visibility across a 4×4 neighborhood while rejecting neighbors more than two pixel footprints off the pixel's tangent plane—canceling dither noise cleanly even without temporal reconstruction. Inspect those terms live with `world.debug-view ao` and `world.debug-view shadow`.

### Pass cadence and presentation update rates

A registered session of the host world keeps its read of an existing shared environment while its camera sleeps. The view remains unbound until a reader needs the camera. A sky layer entering or leaving sight changes which footprint edges the host traverses. The host reuses the graph, its index tables and the scheduler's storage across these changes. A change to a producer or to the order of its inputs still rebuilds the affected bindings.

A completely still camera—or a character walking behind your back—should not force the GPU to re-shade every pass on every display refresh. Every pass hashes its inputs into a signature, and private scratch buffers retain their prior writes across frames. While a pass's signature, extent, and retained inputs stay valid, the pass **stands**: Puck records zero dispatches and zero barriers, counters report `standing` (versus `skipped` for disabled passes), and the next active pass transitions directly from the resource's last actual state.

Changes propagate only as far down the pipeline as necessary:

- **Camera-only sky edits** (cloud drift, star twinkle, moving bounded media, or live screen sky layers) re-run only `sky` and `composite`.
- **Lighting and atmosphere edits** (fog density, light color, environment map publications) re-run from `views` onward.
- **Shadow direction changes** wake shadow cascades and `surface`; **camera movement** re-runs the whole view.

To keep unseen motion from waking unaffected cameras, each view and shadow cascade tracks a **motion scope** against its last culling volume. Moving a character behind the camera leaves the main view standing and updates a shadow cascade only if its shadow can reach a visible receiver. Use `world.cadence status` to see which inputs last woke a view, and `world.cadence off` to force full rendering during benchmarks.

For small or distant animated elements, Puck also applies **presentation-only update-rate floors** (`world.rates`) that cap visual stepping to at most **2 display pixels** per held update without altering simulation rates:

- **Body and placed-creation rigs** step full pose evaluation down to 30, 15, 10, or 5 Hz based on screen pixels per meter and measured part speed while their roots move smoothly every frame (placed creations hold completely off-screen and reduce on-screen only when authored to).
- **Nested portals and sessions** follow the display-share refresh tiers in the quality table (see [Motion and views](motion-and-views.md#views-are-render-graph-instances)).
- **Diegetic screen uploads** drop to 30 Hz at or below 1× native height on display, and 15 Hz at or below 0.5×.
- **Far shadow cascades** refresh moving casters at their authored rate (30 Hz on `high`, 15 Hz on `medium`).

All rate levers share one time-based gating rule that quantizes cleanly to fixed-refresh displays and uses a 1 ms tolerance on variable-refresh displays, staggering half of rated items by a half-period to avoid update bursts. Inspect intervals and bursts with `world.rates` and `world.counters sdf.rates`.

## What each pass costs

Understanding what scales each pass helps you choose the right optimization lever before guessing:

| Pass or workload | Primary scaling factor | Main lever |
|---|---|---|
| Background GPU work (mesh bake, landing, irradiance probes) | Background GPU budget; **zero cost** on a settled frame | Automatic budget; see [SDF performance](performance.md) |
| Shared shadows and `mesh` | Triangles surviving culling/LOD and covered fragments | `world.cull`, `world.detail`, `world.shadows` |
| `surface`, `views-probes`, `views-filter`, `views` | Render-grid pixel count, active tile rate, and per-cluster light/volume counts | `world.render-scale`, `world.tolerance`, `world.views-rate` |
| `glass` and `glass-shade` | Visible glass fragments and 8×8 render tiles touched by glass | Glass area and layer overlap |
| `sky` | Uncovered texels on the sky field grid | `world.sky-field-scale 0.5`, `world.sky-quality` |
| `resolve`, `composite`, `bloom-*`, `display` | Output pixel count | `world.bloom quality`, output extent |

Every residency and view pass automatically records command counts, upload bytes, and GPU-side work counters (`march.steps`, `texels.written`, `shade.operations`, `environment.lookups`) with zero pixel impact. Background GPU work (baking, landing, and probe tracing) is metered against real GPU timestamps so oversized background batches cannot stall presentation. For the full measurement workflow, background budgeting rules, and `world.gpu-timing` / `world.counters` / `world.residency` diagnostics, see [SDF performance](performance.md).

## Render-scale tiers and dynamic resolution

When pixel shading dominates frame time, rendering the 3D scene on a smaller internal **render grid** and reconstructing it up to the **output extent** buys immediate GPU headroom while keeping UI crisp and camera aspect ratios unchanged (cameras project in normalized viewport coordinates, so render scale alters sampling density, never framing).

Each view separates two independent sizes:

- **Render-scale ceiling.** The view derives its ceiling from `tolerance.edges` (one sample per `2 × edges` display pixels along each axis) or a named tier. The tiers are `native`, `three-quarter`, `half`, `quarter` and `eighth`. The renderer quantizes the ceiling to 16 steps per power-of-two octave.
- **Live render grid:** Bounded by the ceiling and adjustable every frame by dynamic resolution or layout-transition dips. Moving the live grid changes only dispatch counts and strides—zero buffers reallocate, no graph rebuilds, and temporal history stays intact.

| View configuration | Compiled fragment | Scratch allocation | Reconstruction |
|---|---|---|---|
| Native ceiling, non-temporal | Base native fragment | Output extent | None; `views` writes output-sized lit color directly. |
| Reduced ceiling, non-temporal | Reduced fragment | Ceiling extent | `resolve` upscales with bilinear to clamped Catmull-Rom (`world.upscale-sharpness`) and writes surface transport. |
| Any ceiling (native or reduced), temporal | Temporal fragment | Ceiling extent | `resolve` reconstructs full output color, surface transport, and temporal history across frames. |

When a view's output extent matches its display rectangle (such as a full-screen view or an even split-screen), the root graph's `place` pass copies it 1:1 without resampling.

### Sizing render targets

`SdfWorldPasses` grows the scratch allocation when the ceiling rises. When the ceiling falls, the view can run a smaller grid inside its existing buffers. It takes the smaller allocation when the device pool is over budget, when its positive limit is at most 4,608 MiB, or when the ceiling change also switches the reconstruction path. The replacement graph builds beside the active graph. Installing the new allocation restarts temporal history. A temporary change to the live grid leaves the allocation and history intact.

Sky layers use the same named resolution controls as other nested views. The layer's fitted image determines its output extent. The presenter's ceiling, live grid and sky-field scale determine the work inside that extent. A [routed far product](mesh-baking-and-residency.md#drawing-a-far-product-in-a-routed-residency) omits the live scene's glass buffers and field pass, even when a portal into the same world needs them.

### Dynamic resolution

With `world.render-scale auto` enabled, a damped controller steers each view's live render grid between its floor and ceiling inside the existing allocation. (If dynamic resolution is enabled on a non-temporal native view, Puck lowers the allocation ceiling to `three-quarter` so `resolve` is present to scale the grid.) Framing a diegetic screen temporarily forces native scale and resets the controller until you back away.

For the primary world view, the target budget is the display period minus 1/16 headroom and minus GPU time spent outside that view (uploads and secondary views). Secondary views without their own policy mirror the primary view's fractional share so an overloaded frame sheds pixels everywhere together. On each fresh GPU timestamp sample (falling back to present timing only if the device lacks timestamps):

- **Within ±10% of budget:** Hold the current grid.
- **Outside ±10%:** Step toward the area-matched scale by at most **−1/16 down** or **+1/32 up** per sample.
- **Exact dyadic hysteresis:** When the true budget sits between two adjacent quantized grids, an over-budget sample marks the finer grid so the controller settles cleanly on the cheaper one rather than oscillating, stepping back up only when an exact 106-bit area-ratio comparison predicts the finer grid fits.

Pin a fixed grid for testing with `world.render-scale [view] pin <scale>`, release it with `auto`, and inspect `load-ms`, `budget-ms`, and the active timing signal with `world.render-scale`.

## Temporal reconstruction

Real-time aliasing comes from two separate sources: **geometric coverage** at object silhouettes and **sampled-content filtering** across textured surfaces. Standard rasterization tests only each pixel's center, making coverage binary (100% surface or 100% sky), so diagonal edges stair-step and thin features pop as you move.

Puck rasterizes **one sample per render pixel** and solves both aliasing sources cleanly across the pipeline:

- **Geometric coverage** uses a centered Halton (2, 3) jitter sequence with phase zero at the pixel center. `SdfWorldPackage.TemporalPeriod` scales the jitter cycle and moving-history saturation by inverse squared render scale, giving eight samples at native resolution and fourteen at 0.75. `views` tags ink edges so resolve can preserve their authored width during motion. Temporal sampling defaults on at medium and high quality for player, operator and layout cameras. Filmed screen cameras and sessions default to off.
- **Surface filtering (`views`):** Because `views` runs in compute shaders over binned tiles, it has no hardware 2×2 pixel-quad derivatives (`ddx`/`ddy`). Instead, Puck computes an **explicit analytic pixel footprint** at every hit, $\text{footprintDiameter} = \frac{2 \tan(\text{fov}_y / 2)}{\text{extent}_y} \cdot t$, so screen texel-edge antialiasing, CRT scanline fade (fading grilles cleanly between 4 and 2 pixels per source row), and multi-channel glyph ink coverage behave identically on Direct3D 12 and Vulkan. Strongly minified diegetic screens still sample mip 0 without ray-differential mip selection (an open quality gap).

> [!NOTE]
> Temporal accumulation can antialias triangles that exist, but it cannot recover features thinner than the mesh bake's cell spacing (15 mm coarse floor, refined locally down to 5 mm or a creation's `finestDetail` down to 1 mm). If thin ribs or lettering drop out up close, inspect the bake with `puck creation stats` or `puck mesh audit` rather than adjusting resolve settings.

### Reprojection, variance clipping, and stationary windows

Before views run, the residency upload runs a quick stillness pass that tags unmoved draws with 4 stillness bits so motion readers skip unchanged transforms in one bit test. Then `resolve` reconstructs each output pixel in four steps:

1. **Gather and reproject:** Loads a 4×4 render-color apron and 3×3 surface neighborhood into group-shared memory once, weighting this frame's 3×3 render samples by a Gaussian centered on the output pixel. The nearest-depth sample in the 3×3 neighborhood reprojects back through its draw's prior pose and the prior camera (or camera rotation alone for sky). Where the footprint spans several receivers, the resolve weights atmospheric in-scatter by the covered light samples and keeps their mean across distinct stationary phases. This stops a near motion tap from replacing the fog of a distant surface along a silhouette.
2. **Reject disocclusions:** Discards reprojected history whenever the stored visibility identity disagrees or the ray distance along the output pixel's unjittered ray differs by more than **5%**, restarting cleanly from this frame's spatial filter. Inspect reprojection vectors live with `world.debug-view motion`.
3. **Variance clip moving history:** Samples moving history with 9-tap Catmull-Rom filtering and clamps it in YCoCg space to Salvi's variance box (neighborhood mean ± **1.25σ** intersected with min/max) using brightness-weighted blending ($1 / (1 + \text{exposed})$) so stale reflections cannot ghost and bright moving edges do not flicker. Diegetic screen interiors write `reactivity = 1.0` and sample along unjittered rays so pixel text stays rock-steady (while keeping screen borders non-reactive so bezels antialias smoothly).
4. **Stationary pixels** moving less than **0.05 output pixels** with no reactivity accumulate an equal-weight mean. The standard resolve kernel stores eight phase slots and two state words per output pixel. At device limits up to 4,608 MiB, the compact kernel stores four slots and two state words. For a cycle longer than these slots the last complete mean stands until every phase has contributed again. The opaque window tracks up to 31 distinct phases in any order so held tiles can catch up. Longer periods require consecutive samples.

Moving receivers count each fresh gather as one frame. The six weight bits advance in steps distributed over the live period so all phases together contribute exactly 63 units. Tap weights control spatial reconstruction within a frame. Ink limits the prior colour contribution independently to keep lines narrow. The resolve counters `history-moving` and `history-still` report saturated receivers or complete windows as steps and eligible pixels as texels. They exclude trails, reactive pixels, invalid histories, and missing or carried centre samples.

Glass combines refracted background motion, reflections and multiple layers in one pixel. Resolve keeps opaque history separate for reprojection and screen-space reflections. It writes glass to an overlay and maintains a pooled stationary [glass window](lighting-and-shading.md#glass) within 3×3 jitter reach of glass. Each tile uses 833 words in the standard layout or 449 in the compact layout.

### Variable-rate tile shading (`viewsRate`)

In binned temporal views whose tolerance permits multi-frame lag (`tolerance.lag >= 4`, default on `high`), static or smoothly moving 8×8 render tiles do not need fresh shading every frame. During `surface`, Puck surveys each tile against the previous frame's settle bits in `HistorySurface` and holds unchanged tiles—skipping AO/shadow jobs (except a 2-pixel filter margin beside active tiles), probe lookups, reflections, filtering, and shading while `resolve` carries their validated history.

Held tiles form four staggered classes of 8×8-tile blocks. Each turn shades a class and its one-tile border so the 3×3 resolve at a block edge or corner sees a complete footprint. At each jitter phase the class advances once per period. Every pixel can refresh every phase within four periods, including grids with a 14-frame period. A tile with an active wake cause or next to one shades immediately every frame.

| Cause (`world.counters gpu pass sdf.world$views-bins`) | Tile wakes every frame while |
|---|---|
| `rate-gathering` | A pixel's 8-phase window is incomplete or its light moved past `tolerance.value` (about 0.86% at 1 display level). |
| `rate-new` | A draw moved, arrived, left, changed look generation, or switched receiver under camera motion. |
| `rate-glass` | Glass lies within 3 tiles (24 render pixels), keeping refracted opaque color fresh. |
| `rate-changing` | A pixel shows a live diegetic screen or rippling opening. |
| `rate-timed` | A shading program reads the clock or a moving world lane. |
| `rate-moved` | A pixel's draw moved since the previous frame. |
| `rate-view` | Camera motion exceeds the local contrast (`detail`, default `0.125`) or specular-lobe sweep (`lobe`, default `0.25`) bounds set by `world.views-rate`. |

### History resets and convergence

Resetting temporal history allocates nothing—it simply sets the epoch sample count to `0` so frame 0 renders the exact spatial result at pixel center. Resets trigger on camera cuts, portal crossings, extent or ceiling changes, unparking an unread view, toggling non-final debug views, or changing `viewsRate` bounds.

Under `world.cadence on`, a newly reset still view renders **9 frames** (`8 + 1`, one extra frame so phase 0 receives screen-space reflections from a preceding frame) before standing. After draw-, shadow-, or light-only motion, it renders **2 frames** to settle—and if moved changes recur within 1 second, the view stays continuously active rather than entering standing cadence between motion steps, preventing GPU clock drops and missed refreshes.

## The sky once, and a composite last

Opaque surfaces shade in `views` into a **premultiplied lit image**: RGB holds shaded radiance multiplied by surface coverage and atmospheric transmittance, and alpha holds coverage (`1` on a mesh hit, `0` on sky). Deferring sky evaluation and final composition until the end keeps sky cost strictly proportional to uncovered pixels and lets smooth sky gradients evaluate on a cheaper grid while stars, discs, and distant worlds stay razor-sharp at full output resolution.

An authored sky is an open stack of up to **8 layers** combined in authored order with affine blends (`over`, `add`, `multiply`, `screen`). Puck partitions that stack into contiguous **runs** without reordering:

- **Field runs** (`gradient`, `clouds`, `aurora`, `noise`, `pattern`, `panorama`, `panel`): consecutive affine layers collapse mathematically into a single per-channel scale and offset.
- **Point layers** (`stars`, `disc`, `view`, `far`): evaluated individually at output resolution in `composite`. Infinity layers (`view` for another world, `far` for named prototypes of the current world rendered with `geometryOnly`) are secondary `sdf.world` instances sampled along the viewer's tangent plane inside the layer's cone.

Every view finishes with up to four coordinated stages:

1. **`sky`:** Evaluates field runs on the sky's own grid—either full render resolution or ceil-half (`world.sky-field-scale 1|0.5`)—only where a texel's lit footprint or its 1-pixel border has coverage below 1. Wholly covered interior regions evaluate zero sky layers.
2. **Particles (dispatched inside `composite` when live):** Completely procedural—zero persistent particle arrays. Each invocation computes closed-form position from emitter seed, index, and host-integrated drift (wrapping cleanly modulo 65,536), then accumulates streaks into a fixed-point light buffer split into **direct** and **behind-glass** channels (`SdfParticles` tier settings configure `budget` and `lightTexel`, defaulting to 2 output pixels per texel, and `sdfParticleIncident` currently illuminates streaks without cast shadow attenuation). Landing emitters trace backward across scene depth to trigger impact bursts and shelter falling rain behind roofs.
3. **`composite-survey` (on tiled views):** Classifies 8×8 output tiles into simple **ordinary** opaque tiles and **deferred** tiles requiring sky, particles, or bounded volumes, writing indirect dispatch arguments for deferred full composition.
4. **`composite`:** Adds atmospheric in-scatter, composites sky runs and point layers wherever coverage is below 1 (applying behind-glass sky tinting and local-adaptation sky peak scaling), integrates cone-culled bounded volumes per 8×8 tile, adds direct and refracted behind-glass particle light, applies exposure, updates the center-weighted log-luminance exposure histogram, and draws optional editor grids and `field` overlays last so diagnostics never skew auto-exposure.

### The atmosphere

`render.atmosphere` models three participating media between the camera and surfaces, each disabled at zero density or extinction:

- **Fog** uses uniform density or exponential height falloff above `base` over scale height `falloff`, in-scattering the environment sky (or an authored color) plus directional lights via Henyey-Greenstein phase when `anisotropy > 0`. Surface rays take the full fog density. On sky rays the density falls smoothly to zero over the last six degrees below the horizon. Haze and water attenuation continue across it.
- **Haze:** Aerial perspective over far distance, sitting in front of both surfaces and the sky.
- **Medium:** Underwater region below a horizontal surface elevation with its own extinction and in-scatter radiance. Rays crossing the water line integrate air and water segments in exact order.

Along a ray segment of length $L$ starting at height $y_0$ with vertical direction $d_y$ and $x = d_y L / \text{falloff}$, optical depth evaluates in exact closed form:

$$\tau = \text{density} \cdot e^{-(y_0 - \text{base})/\text{falloff}} \cdot L \cdot \frac{1 - e^{-x}}{x}$$

Horizontal rays ($x = 0$) use the exact series limit, total transmittance is the product across segments, and fog and haze split air in-scatter in proportion to their optical depths.

`PreparedShaderBindings` validates and loads offline-reflected Direct3D 12 shader packages without runtime shader compiler invocation on warm player builds; `ImageColorEncoding` tracks primaries, transfer, matrix, and range while nits/applied-exposure join checks and display-referred shader/grid constants (`sdf-grid.hlsli`, standby/preview tints) remain raw. Reflections test conservative program-wide `SdfShadeGloss` envelopes before per-pixel roughness pruning, and `InfinityViewFrame` renders angular-rect external `view`/`far` sky layers.

### The environment map

Re-evaluating procedural sky layers at every pixel for diffuse ambient light, specular reflections, and atmospheric fog would be far too slow. Instead, each residency maintains one shared **64×64 octahedral environment map** (two planes, 65,536 bytes total) and **9 second-order spherical-harmonic (SH) RGB coefficients** (144 bytes):

- **Plane 0 (full lighting sky):** Holds all lighting-visible layers (excluding discs) for diffuse SH projection, fog/haze in-scatter, and host readback.
- **Plane 1 (panel-free sky):** Omits lighting panels so specular reflections sample the smooth background map and evaluate angular panels analytically without octahedral aliasing.

One `sdf.environment` graph instance per residency drives four passes—`candidate` (renders changed skies to scratch), `reduce` (projects candidate SH), `publish` (copies approved candidates to the live map and live SH), and `screens` (reduces acquired screen textures). No sky ever renders on the CPU. After reading back candidate SH coefficients, the host computes the exact maximum irradiance change across all directions on the sphere:

- Changes below **1 display code (1/255)** of published sky brightness are skipped—leaving every view's lighting passes standing while small changes accumulate against the published map.
- Slowly drifting skies (such as a day cycle) throttle new candidate tests to once every **8 frames**.
- First renders, live panorama changes, and kernel reloads publish immediately.

Every `publish` copies plane 0 back to the host so the irradiance volume lights open probe rays from the exact same published sky. Track candidate decisions, skips, holds, and publications with `world.counters sdf.residency.sky`.

### Surface transport

In a reduced or temporal view, one output pixel blends multiple render samples that may sit at very different depths—for example, a pillar at 10 m covering 25% of a silhouette pixel and open sky covering 75%. Storing a single depth per output pixel breaks fog and haze at that silhouette.

Puck avoids that artifact by exploiting linearity. For sample $i$ with coverage $a_i$, shaded radiance $C_i$, atmospheric transmittance $T_i$, and in-scatter weights $W_{ik}$ for each atmospheric kind $k$ (fog, haze, medium), each in-scatter color $G_k$ depends only on ray direction. Over any reconstruction footprint with weights $w_i$:

$$\sum_i w_i \left[ a_i \left(T_i C_i + \sum_k W_{ik} G_k\right) + (1 - a_i) S \right] = \underbrace{\sum_i w_i a_i T_i C_i}_{\text{filtered lit color}} + \sum_k G_k \underbrace{\sum_i w_i a_i W_{ik}}_{\text{resolved weight}} + \left(1 - \sum_i w_i a_i\right) S$$

Because every sum is linear, `views` stores $a_i T_i C_i$ in the lit image and writes each sample's in-scatter weights plus scaled inverse distance $a_i / t_i$ into a 2-word `SampleAir` buffer. `resolve` filters and carries those weights into a 2-word per-output-pixel `Transport` buffer, and `composite` multiplies each resolved weight by $G_k$ read once from the environment map. Bounded volumes clip their surface share at the harmonic mean distance recovered from $a_i / t_i$ and their sky share at the far distance. When `resolve` copies a single unjittered render pixel whole (such as frame 0 of a native temporal epoch), it flags `Transport` with the exact ray distance so `composite` matches native output bit for bit.

## Camera bloom

Real camera lenses scatter a small fraction of bright scene light across the sensor before film or digital tone compression occurs. Applying bloom in **linear, exposed HDR space** at the view's **output resolution**—after `composite` assembles surfaces, glass, sky, atmosphere, and particles, and before `display` applies `render.tone`—makes bright emitters glow physically and guarantees dynamic render-scale changes never shift the bloom's spatial radius.

A world enables bloom with `render.bloom { scatter: 0.04, radius: 0.08 }` (a camera program's `bloom` overrides the world; default `scatter = 0`):

- **`scatter` (`0–1`):** Fraction of scene light redistributed into the optical veil.
- **`radius` (`0.001–1`):** Filter support as a fraction of the output's shorter edge.
- **`cutoff` (optional, default `0`):** When positive, softly selects exposed HDR luminance between `0.5 × cutoff` and `1.5 × cutoff`. At `0`, the blend $(1 - \text{scatter}) \cdot \text{direct} + \text{scatter} \cdot \text{veil}$ strictly conserves total HDR energy; above `0`, only selected bright light redistributes into the veil.

| Quality preset (`bloom`) | RGBA16F pyramid levels | Starting resolution | Passes recorded (`world.gpu-timing`) |
|---|---|---|---|
| `High` | 6 | 1/2 output | `bloom-down-0..5`, `bloom-up-4..0`, `display` |
| `Low` | 5 | 1/4 output | `bloom-down-0..4`, `bloom-up-3..0`, `display` |
| `Off` | 0 (no allocation) | — | `display` only |

Downsampling uses a 13-tap energy-preserving filter and upsampling uses normalized 3×3 tent filters in FP32 with cell-edge reflection so flat constants and total HDR energy survive odd extents and layout transitions without drift. Bloom holds no temporal history.

Every display-bound view ends with the **`display` pass**, executing in strict optical order:

1. **Contrast-adaptive sharpening** on direct light alone (`world.upscale-sharpness` on temporal views, never sharpening scattered bloom).
2. **Bloom mix** adding optical scatter from the finest pyramid level.
3. **Tone mapping** through `render.tone`.
4. **Screen-fidelity fade** blending smoothly back toward untouched direct light as a seat frames a diegetic screen (while `scatter` fades to zero).
5. **Extended sRGB encoding** into the working output image.

UI panes, letterboxes, portals, mirrors, sky layers, raw machine video, and diagnostic views bypass bloom—except `world.debug-view bloom`, which displays the isolated scatter. Each seat scales `scatter` independently from `0` (accessibility off) to `1`. Inspect effective settings and bypass reasons with `world.bloom` (see [Camera bloom commands](../../reference/commands.md#camera-bloom)).

> [!TIP]
> For clean A/B bloom comparisons, pin exposure with `world.exposure pin` (or `world.exposure pin <ev100>`) and pause simulation with `world.rate pause` so auto-exposure adaptation does not shift the HDR input between captures. Remember that equal linear HDR energy does not produce equal PNG pixel averages after nonlinear tone mapping.

## Presentation picking

Build tools, hover labels, and UI automation need to know which object sits under a cursor without raycasting the entire SDF on the CPU or stalling the GPU queue. Every rendered view exposes an asynchronous single-pixel picker reading directly from the `surface` pass's visibility buffer.

A pick request supplies normalized view coordinates in `[0, 1)` and schedules a **24-byte GPU copy** of that pixel's first six visibility words (ray distance, visibility identity, material, triangle index, frame slot, and packed surface normal). When surface detail is requested, the pick also captures the rendered camera and crossed bounded volumes, then resolves the draw ordinal through an immutable pick map captured at recording time:

- **One copy in flight:** While a readback is pending, pointer motion simply updates the queued target coordinate without forcing extra renders, returning one answer per GPU round trip tagged with the exact pixel sampled.
- **Hover vs. explicit requests:** Continuous hover re-samples on the next rendered frame after each answer so moving geometry under a still cursor stays accurate; explicit one-shot requests survive hover releases and graph rebuilds until claimed.
- **Automatic invalidation:** Switching views cancels pending requests; if the program, camera cut, or draw-row epoch changes before readback lands (pose-only motion preserves the map), the stale answer is discarded and re-recorded. Because picking reads the opaque visibility buffer, it selects the opaque surface behind glass.

Trigger picks from the console with `world.view.pick [<view>] [<x> <y>]`, and override the presentation pointer without moving the OS mouse or injecting simulation input via `world.view.pointer <client-x> <client-y>` (or `clear`).

## Key types and shaders

| Area | C# entry points | HLSL shaders |
|---|---|---|
| Pipeline fragments & interfaces | `SdfWorldPackage` (`Puck.Shaders.Model`), `SdfWorldPasses`, `SdfWorldPassRecorder` | `passes/sdf-mesh.{vert,frag}.hlsl`, `sdf-mesh-pyramid.comp.hlsl`, `sdf-world-surface.comp.hlsl` |
| Culling & occlusion | `SdfMeshCull`, `SdfMeshOcclusion`, `SdfMeshDetail`, `SdfMeshCullLevel` | `passes/sdf-mesh-occlusion.comp.hlsl`, `frame/sdf-mesh-selection.hlsli` |
| Probes, reflections & shading | `SdfWorldPassRecorder`, `SdfViewRecorder` | `passes/sdf-world-views-{probes,probe-gathers,reflections,bins,filter}.comp.hlsl`, `sdf-world-views*.comp.hlsl` |
| Temporal resolve & tile rate | `SdfTemporalHistory`, `SdfResolveRecorder`, `SdfTolerance`, `SdfUpdateRates` | `passes/sdf-resolve.comp.hlsl`, `passes/sdf-views-rate.hlsli`, `frame/sdf-reprojection.hlsli`, `frame/sdf-history-surface.hlsli` |
| Render scale & dynamic resolution | `WorldRenderScaleTiers`, `WorldDynamicResolution`, `WorldFramePresenter` | `Shared/reconstruction.hlsli` |
| Sky, atmosphere & composite | `SdfSkyRecorder`, `SdfWorldTables.SkyEnvironment`, `SdfSkyEnvironmentRefresh`, `SdfAtmosphere`, `SdfAir`, `SdfSurfaceTransport` | `passes/sdf-sky-runs.comp.hlsl`, `passes/sdf-sky-environment*.comp.hlsl`, `passes/sdf-particles*.comp.hlsl`, `passes/sdf-composite*.comp.hlsl`, `shade/sdf-atmosphere.hlsli`, `shade/sdf-transport.hlsli` |
| Bloom & display | `SdfOpticsRecorder`, `CameraBloom`, `WorldRenderSettings` | `passes/sdf-bloom-{down,up}.comp.hlsl`, `passes/sdf-display.comp.hlsl` |
| Presentation picking | `SdfWorldPicker`, `SdfWorldPickReadback`, `ISdfPickMap` | `frame/sdf-visibility.hlsli` |

## Related resources

- [Mesh baking and residency](mesh-baking-and-residency.md) — background GPU baking, dual contouring, LOD chains, eviction floors, sparse mapped backing, and residency uploads.
- [Lighting and shading](lighting-and-shading.md) — [shadow cascades](lighting-and-shading.md#the-shadow-cascades), [glass rendering](lighting-and-shading.md#glass), irradiance probes, and authored shading programs.
- [Motion and views](motion-and-views.md#views-are-render-graph-instances) — view composition, portals, mirrors, and nested refresh scheduling.
- [SDF performance](performance.md) — GPU timestamps, background GPU budgeting, and the pass-by-pass measurement loop.
- [Signed distance fields](signed-distance-fields.md) — field math, bounds, and SDF overview.
- [Camera bloom commands](../../reference/commands.md#camera-bloom), [loading and installing shaders](../../reference/shaders.md#loading-and-installing), and [`Puck.SdfVm` README](../../../src/Puck.SdfVm/README.md).
