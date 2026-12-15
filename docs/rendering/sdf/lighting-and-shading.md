# Lighting and shading

Once the mesh raster pass turns baked signed distance field (SDF) geometry into visible triangles, Puck still needs to decide how much direct light reaches each surface, where shadows fall, how indirect light bounces through rooms, how glass bends and tints what lies behind it, and how real-world brightness maps onto your display. All of that work happens in the **shading epilogue**—a sequence of GPU compute and glass passes that run identically on Direct3D 12 and Vulkan.

Puck never evaluates an SDF during shading. Every stage in this chapter reads baked mesh triangles, world-anchored shadow cascades, GPU-traced irradiance probes, or closed-form analytic proxies. Almost every lighting term can be toggled live at runtime without rebuilding geometry or touching simulation state.

> [!IMPORTANT]
> Everything in lighting and shading is **presentation-only floating-point arithmetic**. Shadow cascades, ambient occlusion, indirect bounce, glass refraction, exposure adaptation, and stylization never feed back into deterministic simulation state.

```mermaid
flowchart TD
    Mesh["Mesh raster (1-sample visibility and depth)"]
    Cascades["Shadow cascades (near, far, distant, cover)"]
    Surface["Surface pass (visibility, SSAO, shadows)"]
    Probes["Irradiance volume (3-level probe lattice)"]
    Filter["Views filter and tile light clustering"]
    Screens["Screen emission (4x4 reduction to nits)"]
    Occluders["Analytic occluders (spheres, capsules, boxes)"]
    Views["Views shading (materials, lights, SSR, ink)"]
    Glass["Glass passes (glass-clear to glass-shade)"]
    Resolve["Sky and temporal resolve (TAA history)"]
    Composite["Composite (air, particles, volumes, EV100)"]
    Display["Display pass (bloom, tone curve, sRGB)"]

    Mesh --> Surface
    Cascades --> Surface
    Surface --> Filter
    Probes --> Filter
    Probes --> Views
    Screens --> Views
    Screens --> Probes
    Occluders --> Views
    Filter --> Views
    Views --> Glass
    Occluders --> Glass
    Probes --> Glass
    Glass --> Resolve
    Resolve --> Composite
    Composite --> Display
```

## Why shading reads a visibility buffer

In classic forward rendering, a pixel shader runs for every triangle fragment that passes the depth test—even when a nearer triangle overwrites that pixel microseconds later. When shading includes multi-tap soft shadows, area lights, and global illumination lookups, lighting hidden fragments wastes huge amounts of GPU time.

Puck prevents overdraw waste with a **visibility buffer** ([Frame rendering](frame-rendering.md#one-render-pipeline)). The raster pass answers one narrow question per pixel: *which baked triangle is closest to the camera?* Downstream compute passes then shade only the winning pixel:

1. **Visibility reconstruction (`surface`):** Reads the 1-sample mesh target and writes a **48-byte visibility record** per render pixel containing ray distance, object and material identity, triangle index, dynamic frame slot, interpolated world normal (or geometric face normal), mean curvature, screen-space ambient occlusion, cascade shadow visibility, transmitted glass tint, and surface motion.
2. **Surface shading (`views`):** Reads each pixel's visibility record once, evaluates material layers or authored shade programs, walks the lights reaching that pixel, gathers indirect bounce and reflections, and outputs premultiplied scene luminance in physical units.

Because the mesh pass rasterizes one sample per render pixel, coverage is binary—either a triangle hit or sky—and silhouette antialiasing runs downstream in temporal reconstruction. Broad sky fill comes from a shared **64×64 octahedral environment map** projected into **second-order spherical harmonics** (9 RGB coefficients), paired with a panel-free reflection plane and analytic sky panels. Mean curvature for edge weathering, cavity darkening, and curvature ink is computed straight from the visibility record by differentiating interpolated vertex normals across each baked triangle in world units, preserving the authored outward normal sign so ridges stay positive and crevices stay negative.

## The shadow cascades

Directional light sources such as the sun illuminate an entire world, so one shadow map stretched across a kilometer would turn nearby shadows into blocky staircases. Worse, if a shadow map follows the camera's rotation or slides smoothly across world space as you walk, shadow texels drift across static geometry and produce distracting shimmering known as **shadow swimming**.

Puck avoids shadow swimming by owning shadows at the **world residency** level—drawing them once per frame before any view runs—and anchoring every cascade to **world space** rather than camera orientation. Each eye-centered cascade snaps its center to a world grid one-eighth of its reach across and aligns its projection plane to whole shadow texels. Rotating the camera moves nothing, and walking shifts a cascade only when you cross a grid cell boundary. Views standing in the same near cell share one **anchor** (up to 8 anchors per world; additional views read their nearest anchor).

The two brightest emitting directional lights automatically claim the primary and secondary shadow roles. Puck organizes up to five orthographic depth entries into one indexed cascade set:

| Entry | Role | Default reach | Casters and update behavior |
|---|---|---|---|
| **Near** | Primary light | `16 m` (`render.shadowCoverage.near`) | Eye-anchored; cached with dirty-rectangle motion updates. |
| **Far** | Primary light | `120 m` (capped by far distance) | Eye-anchored; cached and updated at `farShadows.hertz` (30 Hz at `high`, 15 Hz at `medium`). |
| **Second** | Secondary light | `40 m` | Eye-anchored; cached with dirty-rectangle updates. |
| **Distant** | Primary light (optional) | Authored (`render.distantShadows`, `1200 m` standard) | Single world anchor; static casters only; sliced multi-frame redraws. |
| **Cover** | Shelter (non-light) | Landing particle field cell | Eye-anchored along precipitation velocity (including glass); drives `surface.sheltered` and audio shelter. |

The device table sets the full cascade side through `shadowTexels`. The default is 2,048 texels and the RTX 2060 profile requests 1,024. Each view takes the full side, half or a quarter according to its shadow resolution. Every light entry rasterizes reversed linear depth into an **entry layer** for the nearest front faces and an **exit layer** for the nearest back faces leaving closed solids. A reduction pass computes block bounds for the pair.

### Fitting shadow layers to the device budget

Before creating layers, `SdfResidencySelector.FitShadowLayers` prices all active anchors together. Each near, far and secondary entry needs a depth pair, block bounds and any glass extinction and color planes. A cover map needs a pair and bounds. All anchors share one distant map. The reservation also includes the two largest pairs a sliced redraw can borrow while readers still use the previous maps.

The memory account considers the requested side, half that side and a quarter of it. A map at least 256 texels wide stays at or above 256, and a smaller request keeps its size. The same step applies to every active map in the residency. The renderer snaps the cameras again at the chosen texel size, preserving light roles and coverage. Stepping back up requires twice the extra room the finer maps would consume.

In `world.residency`, `layer-rung` reports the selected step from 0 to 2, `layer-peak` reports its reserved bytes and `bytes` counts allocated layers including spares. An unused entry on a live anchor gives back its layers after 16 uploads without a reader. This also covers a secondary light going out or precipitation ending while the main shadows remain visible.

Redrawing every cascade every frame would waste vertex bandwidth in steady scenes. An entry redraws whole only when its anchor crosses a grid cell, its resolution changes, or its light turns past its angular tolerance (an authored `turnDegrees`, or 25% of soft penumbra width plus one texel). Whole redraws slice cleanly across frames under a 4-million-vertex per-upload budget using at most two spare layer pairs, swapping atomically when the final slice lands so no view ever reads a half-drawn shadow map. Between whole redraws, moving casters that shift more than **1 shadow texel** queue their old and new footprints. Puck merges these into at most **4 dirty rectangles** and culls against each rectangle’s width and height independently. When a shared map switches between local and neutral casters, only casters unique to the local audience need a refresh. An unbounded caster still forces a whole refresh.

### The distant shadow map

To cast long architectural and terrain shadows across valleys or cities without stealing texels from the near and far cascades, a world or quality preset can enable a dedicated **distant shadow map** (`render.distantShadows`) with its own power-of-two resolution from `256` to `4096` texels per side (halved per step down in shadow quality).

The distant map draws **static casters only**—ignoring moving bodies, skinned meshes, and LOD tier swaps—selecting the coarsest mesh LOD matching its texel width. Whole redraws spread across at least the authored `frames` count into a spare layer pair. Between whole redraws, only actual static geometry additions, removals, or edits enqueue dirty rectangles through `GpuChangedRows`, `SdfWorldTables.StaticCasterChanged`, and `SdfWorldTables.NoteMotion` (falling back to a sliced whole redraw if expected rectangle work exceeds 2 million vertices).

## Soft shadows: cascades and a penumbra filter

Real lights such as the sun subtend a nonzero angle in the sky, so shadows look razor-sharp where an object meets the floor and soften smoothly as the distance between caster and receiver grows—a **penumbra**. Evaluating a wide soft-shadow filter at every pixel is expensive, yet most pixels on screen sit comfortably in full sunlight or deep inside an interior shadow.

### Block-bounds acceleration and shared cells

A naive per-tile min/max depth bound fails on sloped ground under an angled sun because terrain depth changes across a tile faster than a caster rises above it. After updating any cascade layer, Puck runs a compute pass over the modified **32×32 texel blocks** that fits a **least-squares depth plane** per layer (entry and exit), computes min/max depth residuals across the block plus a **15-texel apron** (matching the 14-texel maximum filter radius), and flags whether translucent glass overlaps the apron.

Inside `surface`, Puck evaluates shadows and ambient occlusion using **shared light cells** (`1×1`, `2×2`, or `4×4` render pixels derived from display tolerance). Each cell elects a representative pixel from the current jitter phase. Neighbors on the same plane with matching normals reuse its answer. Pixels across silhouettes or sharp creases get individual jobs, compacted by kind onto fresh GPU wave boundaries. The block’s residual bounds and the difference between its slope and the receiver’s slope can prove that all four corners of the receiver’s bilinear footprint fall on the same side of the plane test. Only ambiguous cases need the four depth reads. The 32×32 block bounds also classify each job.

- **Fast-path `Lit`:** Every caster within filter reach sits strictly behind the receiver's plane and no glass extinction overlaps the apron.
- **Fast-path `Umbra`:** Every caster within reach sits strictly in front of the receiver's plane (past clearance) inside the light's penumbra cone.
- **`Filter`:** Only boundary receivers proceed to blocker search and penumbra filtering, clamped to the tightest filter radius proven by the block's farthest caster.

Because both fast paths prove the exact result the filter taps would return, block classification cuts GPU cost without changing a single bit of the image.

### Contact-hardening PCSS, anti-leak rules, and wrapped layers

Unresolved edge jobs run **percentage-closer soft shadows (PCSS)** on the same GPU lane:

1. **Blocker search** samples a rotated golden spiral (`4`–`32` taps, governed by display tolerance) issuing 2×2 `GatherRed` depth quads four at a time. Multiplying the light's angular half-slope ($\tan(\text{angularRadius})$) by the **harmonic mean** of blocker gaps sizes the penumbra—weighting blockers inside the light's cone 16× higher than out-of-cone blockers so distant overhangs never blow out tight contact shadows. After each batch the search bounds the remaining weight by one per tap. If the widest possible penumbra still fits the contact floor or the one-texel spline, the search ends.
2. **Adaptive filtering:** When the penumbra is narrower than 1 shadow texel, Puck evaluates a 4×4 **cubic B-spline** so tight contact edges never stair-step along the texel grid; wider penumbrae (`2`–`14` texels) sample bilinear `GatherRed` quads along the rotated spiral, blending smoothly between `1` and `2` texels.
3. **Plane- and normal-aware denoising** rotates the blocker and filter disks across a 4×4 ordered-dither tile. The eight pattern steps repeat from the start of each jitter period, keeping the depth pyramid and the surface samples in phase. Downstream, `views-filter` averages shadow visibility across a plane-aware 4×4 window, rejecting neighbors whose normals turn past 60° or that skipped that shadow role so unqueried backfaces never bleed bright fringes across creases.

Three geometric safeguards prevent shadow acne, light leaks, and terminator artifacts:

- **Triangle-plane comparison:** Rather than comparing a wide filter disk against one receiver depth—which causes slanted floors and curved limbs to self-shadow—every tap compares against the **hit triangle's geometric plane** extrapolated to that tap's texel center (offset by a 2 cm constant bias and 1.5 texels along the geometric normal). Within 1.5 texels of the receiver, a caster must also rise at least 2.5 texels toward the light per lateral texel so wall bases do not darken sunlit floors in front of them.
- **Overhead ceiling separation:** Extrapolating a wall's plane beneath an overhanging ceiling would pierce the ceiling and leak sunlight indoors. Before classifying or filtering, Puck samples the receiver's own 2×2 shadow texels; whenever an external caster already sits closer to the light than the near allowance, plane extrapolation and slope clearance fade smoothly to zero.
- **Two-layer cascades for wrapped materials:** Standard diffuse light stops at $\mathbf{n} \cdot \mathbf{l} = 0$, but wrapped materials such as skin or foliage receive light past the terminator down to `-wrap`. Because an object's own lit front stands between its back side and the sun, lit-side triangles compare against the **entry depth** layer while wrapped back-side triangles compare against the **exit layer** (front faces culled on closed solids). An object in open sunlight stays smoothly wrapped while a roof or wall still casts a full shadow over both sides:

```text
Sun rays ---> [ Roof ]       (blocks BOTH entry and exit layers)
                 |
                 v
Sun rays ---> ( Lit face )  --> Entry depth tests front receivers
              ( Back face ) --> Exit layer tests wrapped back faces
```

For materials driven by authored shade programs, the host evaluates conservative interval bounds ahead of time so the surface pass knows the maximum wrap and normal tilt the program can write.

### Optical glass shadows, coverage fallback, and slot handoffs

Translucent glass integrates directly into the same cascades through an optional per-texel **optical depth buffer**: `glass.shadowDensity` attenuates sunlight exponentially via neutral Beer–Lambert extinction ($e^{-\text{density} \cdot d}$), and `glass.castsColor` adds per-channel RGB absorption so stained glass projects colored shadows onto floors for the primary key light.

Every shadow role writes a **coverage** weight that tapers smoothly to zero at the outer border of its farthest cascade. Wherever coverage drops below `1`—past all cascades, on glass, or in views without cascades—`views` blends seamlessly into the **irradiance volume's directional visibility** so distant interiors never glow with false sunlight. Directional lights outside the two shadow slots shade unshadowed (modulated by ambient occlusion). During a shadow-slot handoff, the outgoing light eases its shadow deficit smoothly toward zero while the incoming light shades unshadowed until it claims the slot.

> [!TIP]
> Run `world.debug-view shadow` to inspect the key light's visibility directly: lit-side surfaces read **grey** (amber where probes answer past cascades), wrapped back-side surfaces queried against the exit layer read **violet**, and unqueried back-facing surfaces read **dark blue**. Run `world.counters gpu pass sdf.world$surface` to see how many jobs took the `lit` and `umbra` fast paths versus `opaque-filter` and `optical-filter`.

## Ambient occlusion: screen-space obscurance

Direct shadows only block individual lights. Recessed corners, crevices under furniture, and narrow seams between walls look naturally darker because surrounding geometry blocks ambient light arriving from the sky hemisphere. Tracing true hemispherical rays at every pixel is costly, so Puck approximates fine local crevice darkening in screen space inside the `surface` pass:

- **Golden-spiral depth-pyramid search:** Around each hit, Puck marches a rotated golden spiral over a disk of $\min(\text{radius}, \text{distanceShare} \cdot t)$—`0.75 m` or one-quarter of hit distance in the standard preset, capped at `128` pixels. Sample counts scale from `2` to `32` taps based on display tolerance (`32` at standard `high`, `8` at twice that tolerance, `5` at `low`) and issue in batches of four. Taps within 16 pixels read the full-resolution mesh target; farther taps read coarser levels of the 4-level **depth pyramid** to stay cache-friendly.
- **Tangent-plane lifting:** Each tap reconstructs its 3D surface point, lifts it by two pixel footprints, and accumulates elevation cosine above the receiver's tangent plane past a `0.1` bias with smooth quadratic falloff to zero at the disk edge. Points on the receiver's own plane never self-occlude, and foreground objects farther away than the search radius never paint dark halos.
- **Exponential visibility and bilateral filtering:** Mean obscurance maps smoothly to visibility via $\exp(-\text{strength} \cdot \text{occlusion} / N)$. Just like shadows, AO shares work across each light cell, rotates on the 4×4 dither pattern across 8 temporal frames, and passes through `views-filter`'s plane-aware 4×4 bilateral window so flat surfaces show zero screen-locked grain even with temporal reconstruction off.

Two rules keep screen-space ambient occlusion (SSAO) artifact-free: it multiplies **only** into ambient, indirect, and reflected environment light (never direct directional lights, and relaxed slightly toward `1` on wrapped materials), and it reads only the current view's depth pyramid—so off-screen or hidden objects cannot occlude in screen space. Inspect raw obscurance with `world.debug-view ao`, and measure its pass cost with `world.ao off`.

## Analytic occlusion: proxy spheres, capsules and boxes

Because SSAO cannot see off-screen objects and the irradiance volume only traces static meshes, moving characters and dynamic props need a lightweight, view-independent way to ground themselves on floors and cast soft shadows under nearby lamps.

Any creation authoring an `occlusion` block emits a compact **80-byte analytic occluder**: a sphere, capsule, or oriented box automatically fitted to its rest bounds—or, for characters and rigid bodies, directly taken from a single sphere, capsule, or box physics collider so the proxy never pokes below a character's feet. Every frame, Puck transforms active proxies by the same anchor poses that drive their meshes and packs up to **128** nearest occluders into the shared occluder table, culled per view frustum and narrowed per 8×8 tile just like lights.

In both `views` and `glass-shade`, each proxy evaluates two exact closed-form terms:

- **Hemispherical ambient occlusion:** Computes the cosine-weighted solid angle blocked by the sphere (with horizon clipping), capsule, or oriented box, fading smoothly to zero at `reach` and multiplying into ambient, indirect, and reflected environment light. A box takes each face across its plane over a band of the receiver's pixel footprint, so a floor under a box resting on it reads half that face rather than flipping between all and none per pixel.
- **Ranged-light soft shadows:** Casts smooth analytical soft shadows toward point, spot, line, screen, and emitter-face lights, widening the penumbra by the wider of the light's angular half-slope and the proxy's `softness`. **Directional lights are never touched**, since shadow cascades handle them.

Moving bodies automatically exclude their own dynamic transform slots so a character never self-occludes. Static creations do not exclude themselves—a box proxy matches exterior faces cleanly while spheres or capsules subtly shade interior recesses.

| Parameter | Default | Meaning |
|---|---|---|
| `strength` | `1` | Share of ambient, indirect, and reflected light removed (`0`–`1`). |
| `shadow` | `strength` | Share of ranged-light visibility removed when fully occluded (`0`–`1`). |
| `reach` | Bounding radius | Distance beyond the solid's bounding sphere where ambient occlusion reaches zero. |
| `softness` | `0` | Minimum penumbra half-slope against zero-radius point and spot lights. |
| `shape` | `Auto` | Fitted primitive (`Auto`, `Sphere`, `Capsule`, or `Box`); ignored when a body uses its collider. |

The standard library provides tuned `bodyOcclusion` and `propOcclusion` presets in [`worlds/standard/occlusion.puck`](../../../worlds/standard/occlusion.puck). Run `world.occluders` to inspect the live packed table and verify no dynamic body stacks duplicate proxies.

## Unified lights and PBR shading

Scenes mix sunlight, spotlights, neon tubes, glowing monitors, and stylistic rim highlights. Rather than branching across separate shading loops for each source type, Puck packs every active light into a single structured buffer of **64-byte light records** and evaluates all of them through one shared shading function:

| `SdfLightKind` | Value | Photometric weight and falloff | Shadow and bounce source |
|---|---|---|---|
| `Directional` | `0` | Illuminance / π (lux / π); infinite reach. | Primary/secondary shadow cascades or probe visibility; unslotted lights use SSAO. |
| `Rim` | `1` | View-dependent silhouette glow (nits): $w \cdot c \cdot (1 - \max(\mathbf{n} \cdot -\mathbf{v}, 0))^p$. | View-only stylization; no shadow or bounce. |
| `Point` (and spot) | `2` | Intensity / π (cd / π); windowed inverse square $\text{saturate}(1 - (d/r)^4)^2 / \max(d, 0.05)^2$ plus smooth squared spot cone. | Static lights traced by probes + analytic occluders; moving lights use analytic occluders only. |
| `Occluder` | `3` | Weight `0`; reserves an authored row whose proxy lives in the occluder table. | Lights nothing directly. |
| `Line` (tube) | `4` | Intensity per metre / π; exact segment vector irradiance (Karis) + nearest-point specular normalization + range window. | Static tubes traced at midpoint for probe occlusion and bounce; moving tubes use analytic occluders. |
| `Face` (screen/emitter) | `5` | Area / π; front-hemisphere disc irradiance $E = L A \cos\theta / (d^2 + A/\pi)$ reading live nits from screen emission. | Static faces traced at center for probe occlusion (no bounce); moving faces use analytic occluders. |

Every authored light also carries a bindable nonnegative `bounce` gain (default `1`) that scales its diffuse contribution into the irradiance volume without changing direct shading. Setting `bounce: 0` gives crisp direct lighting with zero indirect bleed.

### Range cutoff, three-stage culling, and energy conservation

Because inverse-square falloff never reaches zero on its own, Puck assigns each ranged light an exact cutoff radius `r`: the distance where a white surface facing the light receives `1/256` of display white at the world's darkest adapted exposure. The quartic window $(1 - (d/r)^4)^2$ eases radiance smoothly to zero at `r` with no visible ring.

Three progressive culling stages keep per-pixel light walks lean:

1. **Per-view selection:** The host builds directional and ranged bitmasks (for the first 128 lights; lights beyond 128 walk directly), discarding fixtures outside the frustum or below cutoff.
2. **8×8 depth-clustered tile lists:** In scenes with many fixtures, `views-filter` splits each 8×8 tile's depth span at its midpoint into a **near box** and a **far box** and queries the spatial light grid to emit tight per-tile light lists.
3. **Indirect floor and probe occlusion:** Any ranged light adding less than `1/128` of the indirect light already illuminating a pixel fades smoothly out, and any static light marked 100% occluded by every probe blended in a tile drops out before the loop—so fixtures behind solid walls never enter the room's light walk.

Shading threads walk tile light lists **wave-uniformly**, loading each 64-byte light record once per GPU wave rather than diverging per lane. Finally, Puck combines diffuse and specular lighting with **energy conservation**: it computes the specular layer's directional albedo (`specularAlbedo`) and multiplies all diffuse terms—direct lights, indirect bounce, sky harmonics, and authored fill—by `1 - specularAlbedo`. Raising `specular` naturally trades diffuse reflection for glossy reflection instead of adding light out of nowhere.

## The mesh path's irradiance volume

Direct shadows tell you whether a surface sees the sun, but real interiors stay readable because sunlight bounces off floors, colored walls tint ceilings, and open doorways let sky light spill indoors. Because Puck never ray-marches the SDF during shading, it captures multi-bounce indirect lighting in a **3-level nested irradiance probe volume** traced asynchronously against the baked static opaque meshes.

### Nested toroidal probe grids

Each level places probes at the centers of a camera-centered 3D grid using **toroidal addressing**: world cell coordinates wrap modulo grid dimensions and stamp their signed cell coordinates into each slot. As the camera moves, only newly entering border slices overwrite slots; existing interior probes stay cached, and shaders reject any slot whose tag does not match the requested cell.

| Level | Grid dimensions (`High` / `Medium`) | Cell spacing | Approximate span | Sheet tagging |
|---|---|---|---|---|
| **Finest (Level 0)** | `48×16×48` / `32×12×32` | `1 m` (`High`) / `2 m` (`Medium`) | `48×16×48 m` / `64×24×64 m` | Off (fine taps resolve slabs directly) |
| **Middle (Level 1)** | `32×24×32` (both) | `4 m` cubic (`4×2×4 m` standard) | `128×96×128 m` (`128×48×128 m` standard) | On (walls/slabs `< 2 m` tagged) |
| **Far (Level 2)** | `32×12×32` (both) | `32 m` cubic | `1,024×384×1,024 m` | On |

In the standard package, the `4×2×4 m` middle spacing guarantees at least one horizontal probe plane inside every storey `2.4 m` or taller, and the finest window leads the camera's gaze via `render.indirect.window.lookAhead` (a quarter of its width).

```text
┌───────────────── Far level (32 m, ~1 km reach) ──────────────────┐
│      ┌─────── Middle level (4x2x4 m, storey-aligned) ──────┐     │
│      │     ┌── Finest level (1 m High / 2 m Medium) ──┐    │     │
│      │     │           Camera (+ lookAhead)           │    │     │
│      │     └──────────────────────────────────────────┘    │     │
│      └─────────────────────────────────────────────────────┘     │
└──────────────────────────────────────────────────────────────────┘
```

### GPU ray tracing, decoupled relighting, and leak prevention

Puck builds an incremental two-level bounding volume hierarchy (BVH) over static opaque meshes (picking each mesh's coarsest LOD within `0.05 m` error and excluding dynamic bodies and glass). On GPU devices, background probe work traces and relights asynchronously using **hardware ray queries** (`world.rays on`) or an identical software BVH compute path; a CPU reference path runs when no GPU probe service is attached.

`SdfWorldTables.TraceCasters` tracks static scene changes by source row, including mesh arrivals that leave host transforms untouched. Each row maps to a run of zero or more pieces in the installed trace scene. A build reuses unchanged placements and compares just the affected runs. Equal copies cancel one at a time across rows, so reordering draws or retiering a draw that still traces the same floor leaves its probes valid. The remaining old and new boxes bound the retrace. Installation advances the journal cursor. Discarding a build leaves its changes pending.

Each probe cleanly separates **geometry tracing** from **relighting**:

1. **Geometry trace (once per static edit):** Casts **144 closest-hit rays** on a 12×12 octahedral grid. If more than 25% of rays hit back faces or any hit lies within `0.1 m`, deterministic placement nudges the probe into open space—marking probes trapped wholly inside solids invalid so shading skips them. The same 144 hits fill a compact 12×12 octahedral surface map (distance, normal, curvature); coarse levels flag hits with less than `2 m` of solid thickness behind them as **thin sheets** so metre-wide coarse taps cannot bleed across partitions.
2. **Zero-retrace relighting:** Moving the sun, toggling a lamp, or editing material colors traces **zero** geometry rays. Relighting shades the cached hit buffer against current directional lights, traced static point/spot/line lights (with `bounce` gains), grouped emissive material patches, portal openings, sky radiance along miss rays, and multi-bounce **feedback** from surrounding probes, jittering 36 rays per sweep with low-discrepancy offsets to suppress aliasing.
3. **Probe storage:** Each probe stores two 6-axis ambient cubes—**sky-light radiance** (preserving directional horizon color through low windows) and **bounced surface radiance**—plus a separate list of up to **16 nearest traced lights** compacted into per-probe occluded-light masks (lights past 16 evaluate unoccluded).

The selector supplies rendered and anticipated eyes to the volume. A world without an observer can defer its first allocation. `world.wait residency` includes trace scene builds, device publication, the first visible light and required relights. Later history sweeps can continue after that wait returns.

The selector groups matching static casters, materials, lights, sky, openings and probe settings. One producer considers the group's observers and publishes the irradiance table and light masks. A follower binds that publication through its own tables, checking its delivery latch again after parallel frame preparation. A change to the lighting inputs or loss of the producer ends the sharing. `world.residency` names the producer under `lighting-follower` and reports local hit storage under `trace-hits-device-bytes`. Once the follower's previous work has drained, its local hit storage is zero.

Both GPU trace paths place probes against the exported triangle hierarchy. The trace returns hit records, a clearance trial and the surface map with its curvature and sheet classification. The diagnostic reader asks the same device for hits and visibility. The CPU implementation supplies the reference for device tests and headless measurements. A second device can still require the CPU export hierarchy after the first device releases it.

Each lighting hold reserves its instance prefix and each device reserves the union of the worlds' trace geometries. Acceleration structures stay charged through compaction and retirement. `probe-scenes` distinguishes faulted exports from canceled uploads. The cache repacks sparse hit and lighting blocks in bounded slices, retaining old blocks for readers in earlier epochs. Compare `probe-cache-blocks` with `probe-cache-live` for payload overhead. `probe-cache-packed` counts migrated rows.

Naively interpolating the eight probes around a pixel bleeds light through walls. During shading, `views-probes` gathers probe weights once per 4×4 pixel cell (reusing previous-frame history when geometry and windows hold steady, and dispatching misses into a dedicated compacted gather kernel) using four anti-leak rules:

- **Normal bias and tangent fade:** Receivers offset `0.05 m` along their geometric normal and weight probes smoothly from zero at the tangent plane to one at half a cell in front (keeping only a tiny `0.05` behind-plane fallback on the finest level).
- **Angular patch reconstruction:** Four octahedral taps reconstruct compatible local surface patches and measure signed plane gaps (`0.02 m` fade) instead of radial distances, keeping curved and grazing surfaces smoothly lit.
- **Level-appropriate blocking:** Coarse levels close smoothly on thick solids between 50% and 75% blocked tap coverage while sealing tagged **thin sheets** completely by 12.5% coverage; the finest level closes linearly from 0% to 100% so furniture never projects hard wedges across floors.
- **Strict finest-first hierarchy:** Receivers query finest-first and never allow a coarser level to answer inside a finer window where wide taps could pierce thin walls. Unmeasured points fall back to the view's **camera sample** rather than black or unoccluded daylight.

### Specular reflections: SSR backed by probes

Glossy surfaces combine **screen-space reflections (SSR)** with the irradiance volume. On temporal views with `world.reflections on`, `views-reflections` traces mirror rays per light cell through an 8-level depth pyramid against previous-frame history color, skipping surfaces whose roughness or specular energy cannot visibly move the pixel past display tolerance. Wherever a screen ray misses—or SSR is off—shading falls back to the irradiance volume's directional reflection split: open sky rays sample the prefiltered sky environment map, while occluded directions reflect the room's bounced wall radiance so indoor mirrors reflect walls instead of the outdoor sky.

Because the BVH reuses unchanged mesh geometries and caches probes by cell, editing one static prop retraces only probes whose boxes or ray hits intersect that prop. Continuous lighting changes pace cleanly under `render.indirect.budget` (`relightPerFrame`, `tracePerFrame`, and target `age`), printing `[sdf.mesh-gi] behind` if relight age lags instead of stalling frames. Optional `render.indirect.lightingGrid` snapping (`directionDegrees`, `radiance`, `openings`) lets moving sunlight reuse probe captures inside each grid cell while direct lighting stays continuous.

> [!NOTE]
> **Known irradiance limits:** Dynamic bodies receive indirect light but do not cast bounce into static probes; moving lights and display screens cast no bounced light; drifting sky clouds update direct sky color immediately but enter bounce on relight sweeps; and probe occlusion resolves walls and doorways at probe-spacing resolution rather than thin plinth silhouettes.

## Indirect light controls

Worlds choose a boot tier via `render.indirect.tier` (`Medium` by default; `off` and `high` are explicit), and `world.indirect [off|medium|high]` switches tiers live. In [`worlds/standard/quality.puck`](../../../worlds/standard/quality.puck), `low` and `medium` select `Medium` while `high` selects `High`. Even when set to `off`, Puck keeps the `Medium` probe volume running in the background—probes are still needed to occlude static fixtures, block outdoor sky reflections indoors, and shadow directional light past cascades—while zeroing indirect diffuse intensity and substituting each material's authored `fill` term so disabling indirect light never brightens a dark interior.

Setting `render.indirect.bounces: 0` disables multi-bounce feedback; any positive or omitted value lets light converge across relight sweeps. Authors also gate or scale five independent source categories under `render.indirect.sources` (each a bindable `[0, 1]` gain, default `1`):

| Authoring key | Bit flag | What it controls |
|---|---|---|
| `lights` | `Direct` (`1`) | First-bounce diffuse reflection from directional, point, spot, and line lights. |
| `feedback` | `Feedback` (`2`) | Multi-bounce light reflected from earlier probe sweeps. |
| `emission` | `Emission` (`4`) | Light emitted by static emissive material patches. |
| `sky` | `Sky` (`8`) | Physical sky radiance arriving through open probe rays (disabling falls back to harmonic ambient). |
| `screens` | `Screens` (`16`) | Indirect light entering through portal openings and cross-world windows. |

Changing a source gain relights cached probe hits without tracing geometry. Receiver-side controls under `render.indirect.apply`—bindable `intensity`, `tint`, and `contact` (scaling SSAO attenuation from `0` to `1`)—take effect immediately on shaded pixels with zero relight work. Per-material `bleed` tints light a surface bounces into the volume, and `receive` scales how much volume light it absorbs.

## Screen emission

In Puck, arcade monitors, status displays, emitter faces, and cross-world portals are **diegetic surfaces** whose live GPU images genuinely illuminate the rooms around them.

The residency's screen emission pass reduces each admitted GPU screen image over a deterministic **4×4 grid of cells** into one pixel-weighted linear RGB mean in nits, stored in a shared **2 KiB buffer** (128 screen slots × 16 bytes) read by every view in the residency:

- **What emits:** Independent media sources, emitter faces (reducing their material paints and surface text), and cross-world views emit light. Same-world camera feeds emit zero to prevent infinite self-feedback loops, and missing or unrendered nested views write zero instead of borrowing stale frames.
- **Displays as pictures and area lights:** A bound display is purely self-emissive—unaffected by room shadows—emitting `WorldScreen.Luminance` nits at picture value `1` (default `1`, max `10,000`), optionally blended toward display white by `WorldScreen.Adaptation` (so at `adaptation: 1`, a monitor reads equally bright at noon and midnight; `emissiveAdaptation` on materials follows the same law). Assigning a `screenMaterials` preset such as `crt` in [`worlds/standard/skin.puck`](../../../worlds/standard/skin.puck) adds cosine scanlines, RGB subpixel triads (fading smoothly out below two screen pixels per source pixel to avoid moiré), vignette, rim glint, and rounded corners. Framing a screen raises `ScreenFidelity` toward `1`, fading CRT treatments, bloom, and tone mapping so you read crisp source pixels directly. During temporal resolve, display interiors mark reactivity `1` and sample along the **unjittered ray** so fast-moving sprites never ghost, while bezels stay non-reactive for crisp antialiased edges. As a room light, each resident display appends a `Face` light casting front-hemisphere disc irradiance:

$$E = \frac{L \cdot A \cdot \cos\theta}{d^2 + A / \pi}$$

- **Openings (portals and windows):** Unlike emissive displays, an opening shows light arriving from another space and casts **no direct area light**, keeping tile light-walk cost flat regardless of portal count. Instead, the residency reads back the screen reduction mean and injects each static opening face into the irradiance volume as an emitting patch (relighting only when brightness crosses a `lightingGrid.openings` step). Two worlds facing each other through portals exchange light smoothly across frames with zero stalls.

## Photometric units and exposure

Arbitrary light intensities like `intensity = 3.5` break down as soon as a player walks from a 100,000-lux sunlit courtyard into a 50-lux candlelit room. Puck shades every surface in **real-world photometric units**:

| Quantity | Unit | Stored in Puck as |
|---|---|---|
| Surface and sky radiance, emission, displays, probes | **Nits** (cd/m²) | Linear Rec. 709 RGB in nits. |
| Directional light strength | **Lux** (lm/m²) | `Weight = lux / π`, so albedo multiplies directly. |
| Point or spot light strength | **Candela** (or lumens via 4π / cone solid angle) | `Weight = candela / π`. |
| Line light strength | **Candela per metre** | `Weight = (cd/m) / π`. |
| Color temperature | **Kelvin** (`1,000 K`–`40,000 K`) | Unit-luminance Rec. 709 RGB along the Planckian locus. |

### Half-float band scaling and EV100 conversion

Standard 16-bit half-float buffers top out at `65,504`, so raw nits spanning starlight (`EV100 = -6`) to sunlit snow or a star's surface (`EV100 = 30`) would underflow or overflow. Puck prevents both by multiplying luminance stored in `views`, `glass`, and `resolve` by a power-of-two scale held within **4 stops** of the current exposure (clamping extreme glints at `65,000`). The `composite` pass divides that scale back out before applying the ISO 12232 exposure multiplier:

$$\text{Exposure}(\text{EV}_{100}) = \frac{1}{1.2 \cdot 2^{\text{EV}_{100}}}$$

The `1.2` saturation headroom maps luminance $1.2 \cdot 2^{\text{EV}_{100}}$ to linear display white (`1.0`) before the `display` pass applies camera bloom (`world.bloom`), `render.tone`, and display color encoding.

### Automatic histogram metering and local adaptation

Under `render.exposure.mode: Auto`, each view meters its **own rendered image**:

1. **Log-luminance histogram:** `composite` bins exposed pixels into **128 logarithmic bins** spanning **16 stops** (`-12` to `+4` stops around display white), center-weighted by $1 - \text{center} \cdot r^2$ and spread across 16 atomic slices to avoid contention.
2. **Trimmed geometric mean:** On completion, the host averages the histogram between the authored `low` and `high` percentiles—ignoring pitch-black corners and tiny sun glints—to compute target exposure $\text{EV}_{100} = \log_2(L \cdot 100 / 12.5) - \text{compensation}$ (ISO 2720), clamped to `[minimum, maximum]`.
3. **Dead band and easing:** Exposure holds still while the target stays within `band` stops of its settled value, preventing subtle breathing while walking through evenly lit rooms, and eases smoothly over `adaptation` seconds once it leaves the band. Camera cuts wait for a fresh post-cut histogram before adapting (`SdfViewExposures` clears on a cut and holds until the new histogram arrives).

Because human eyes adapt across dark rooms and bright windows far better than one global shutter, setting `render.exposure.local > 0` enables **per-surface local adaptation**: `views` compares incoming light at each surface (direct diffuse plus indirect irradiance, independent of albedo) against the view's metered reference luminance at `localReflectance` (`0.18` default, `0.4` standard), shifting each surface `local` share toward its own exposure within `localRange` stops (`±6`). Dim ceilings lift and bright outdoor patches compress while dark paint stays dark, and the host algebraically removes local-adaptation feedback from histogram readbacks so global metering still settles cleanly. In parallel, `composite` scales a display view's sky share so its brightest texel stays within `1.0` instead of clipping to solid white through indoor windows.

Separately, Puck maintains a **camera sample** of the irradiance volume at each view's eye to drive atmospheric sky visibility (starting at `0` before the first sample lands so indoor fog never flashes daylight) and fallback lighting. Cross-world window views publish partially exposed luminance via `windowAdaptation` (`0.75` standard), and the viewing camera applies the remaining share of its own exposure for natural indoor-to-outdoor contrast. Inspect exposure live with `world.exposure`, and lock it for lighting comparisons with `world.exposure pin <ev100>` (or `world.exposure pin off`).

## Glass

Transparent media—windowpanes, bottles, and pools of water—cannot be shaded inside a single opaque pass: view rays cross multiple overlapping surfaces, refract via Snell's law, absorb color exponentially with travel distance (Beer–Lambert), scatter light inside murky media, and still reflect the room at grazing angles (Fresnel). Any palette material declaring a `glass` block bakes into its own mesh group—excluded from opaque visibility and irradiance probe tracing—and renders after opaque shading.

| `SdfGlass` property | Range / default | Visual effect |
|---|---|---|
| `color` (albedo) and `depth` | `[0, 1]` tint; `depth > 0` | Sets Beer–Lambert absorption $-\ln(\text{tint}) / \text{depth}$; doubling thickness doubles optical depth. |
| `ior` | `1.0`–`4.0` (`1.5` glass, `1.49` acrylic) | Controls Snell refraction bending and normal Fresnel reflectance $((n-1)/(n+1))^2$ (`0.04` for window glass). |
| `roughness` | `[0, 1]` | Controls background frost blur width and specular reflection roughness. |
| `scatter` and `scattering` | `[0, 1]` color; `≥ 0` coeff. | Blends $1 - e^{-\text{scattering} \cdot d}$ of surface-lit scatter color over transmitted light—clear in shallows, opaque at depth. |
| `contactReach` and `contactCoverage` | `0`–`1000 m`; `[0, 1]` | Raises the material's `flow` coverage wherever opaque geometry behind the glass lies within `contactReach` (shoreline foam or wet margins). |
| `shadowDensity` and `castsColor` | `≥ 0`; `0` default | Casts neutral Beer–Lambert shadows (`shadowDensity`) and/or RGB-tinted shadows (`castsColor × absorption`) into shadow cascades. |

> [!WARNING]
> Keep glass shapes in glass-only groups. Mixing glass into an opaque pooled group is refused by document validation and falls back to opaque shading using the tint as albedo.

### Glass after the opaque image

Views of any program containing glass append five passes immediately after `views`. If no glass draw intersects the view frustum, all five passes skip cleanly with zero GPU work:

| Pass | Role |
|---|---|
| `glass-clear` | Zeroes only the glass pool slots listed on the previous frame, preserving each tile's prior slot ID, and resets tile masks and counters. |
| `glass` | Rasterizes all glass faces (front and back, no color/depth attachment) into claimed tile slots: accumulates 64-bit integer signed path thickness, RGB optical depth, winding, material key, and nearest back face, and inserts visible front faces into a deterministic sorted layer list. |
| `glass-tiles` | Compacts marked 8×8 tiles in tile order, writes indirect dispatch arguments for probes, reflections and shading, and resolves each listed pixel's nearest front interface once. |
| `glass-probes` | Runs the shared 4×4 spatial probe lookup and compacted gather at each nearest glass interface using pooled probe history. |
| `glass-shade` | When reflections are enabled, a 32-lane group traces two listed tiles from their nearest pane faces, with 16 lanes per tile. An odd final tile uses the first half of its group. The shading dispatch takes one listed tile per group and shades up to **4** front interfaces nearest-first—Snell refraction, Beer–Lambert absorption, scattering, contact foam, flow normals, Fresnel reflections, tiled lights, analytic occluders, and optional shade programs—writing `GlassImage`, sky tint filter, and refraction words for behind-glass particles. |

To guarantee completely **order-independent transparency**, `glass` integrates signed path intervals in 64-bit fixed-point integers: back faces add ray distance (clipped at the opaque hit) and front faces subtract it, canceling origins cleanly. If the camera starts submerged inside a closed solid, back faces outnumber front faces and the starting medium applies ahead of the first visible surface. Each visible front face enters the pixel's sorted **4-layer list** via 64-bit atomic max packing an inverted distance code, draw index, and triangle index, producing bit-identical results regardless of triangle raster order.

Inside `glass-shade`, adaptive frost blur scales from a single depth-tested bilinear sample (below one pixel) up to the tolerance-governed budget (at most 16 taps), testing each tap against the glass plane so foreground silhouettes never bleed through panes. Parallel far interfaces sharing the nearest face's shade program and roughness reuse its lighting directly, and opaque painted/leaded pixels skip inner layers and frost taps.

Because glass rarely covers an entire screen, glass sums, images, and probe records allocate from a dynamic **glass tile pool** sized to twice the visible glass tile bound in steps of 1/64 of the render grid. The pool grows immediately via an asynchronous graph rebuild whenever glass exceeds half capacity (omitting unslotted tiles for a frame or two rather than stalling) and **holds its allocated capacity without shrinking** while the view has glass, so looking away from a window and back never triggers a rebuild. Under temporal reconstruction, `resolve` keeps opaque history completely pure and averages stationary glass footprints inside a pooled 8-phase stationary glass window.

- **Glass boundaries:** At most 4 nearest front interfaces shade reflections, refraction, scattering, and emission (deeper faces still absorb through total optical depth); `sdfGlassThicknessAt` traces view-ray path length rather than vertical depth over the bed; inside a submerged closed solid (`winding == 1`), `sdf-glass-stage.hlsli` applies interior scattering and absorption (with overlapping submerged media `winding > 1` dropping interior scattering); colored glass shadows (`castsColor`) apply only to the key light's cascades; sky behind glass is tinted rather than refracted or frosted; glass uses probe shadowing rather than cascades or SSAO; and presentation picking reads the opaque surface behind glass. Exit refraction for submerged cameras and glass inside the irradiance volume remain open items.

- **Surface `flow` and `flowBend`:** A material's `flow` layer implements dual-phase Vlachos advection over a seamless 4096-second periodic clock, cross-fading two half-cycle-offset noise layers along tangential `velocity` (in `Object` or `World` frame, with optional local region overrides) to tilt shading normals and reveal foam or streaks. Authoritative `FieldLattice.StepFlow` computes oriented per-cell flow fluxes (`m_flowFlux`), while sampling those rows in `SdfFlow` via `sdfFrameSampled` remains unbuilt. Mesh templates like grass tufts can opt into `behavior.flowBend` so the per-frame pose pass samples world flow once at each copy's root and bends upper vertices laterally with zero per-vertex flow work. Four live world lanes (`lane`, `coverageLane`, `yawLane`, `scaleLane`) modulate speed, bend/coverage, wind direction, and frequency dynamically (see the [meadow lab](../../../worlds/debug/labs/scatter-flow.puck)).
- **Bounded volumes:** Creations can declare up to **64** active presentation-only participating media—`flow` plumes/jets and `cloud` density boxes—ray-marched per 8×8 tile inside `composite` and clipped cleanly to opaque surface depth so media never bleed through walls. Each march step blends density-ramp emission, Beer–Lambert extinction, Henyey–Greenstein phase scattering, directional air lights, and scene irradiance sampled at the volume's center. Inspect counts with `world.budget`.

## Shading switches

Puck separates **physical shading math** from **art direction**. Instead of hardcoding a cartoon or painterly look in engine shaders, stylized looks live in authored per-material **shade programs** that sit cleanly atop the linear photometric pipeline—with live runtime switches to compare stylized frames against continuous PBR shading at any moment.

### Cel shading

Cel shading pairs an authored `cel` shade program ([`worlds/standard/shading.puck`](../../../worlds/standard/shading.puck))—whose `light` and `compose` phases band illumination—with an optional `ink` phase ([`worlds/standard/ink.puck`](../../../worlds/standard/ink.puck)) and a lightweight `styled` flag on the material row. The helper library [`worlds/standard/styles.puck`](../../../worlds/standard/styles.puck) attaches these cleanly after existing surface programs so weathered stone or terrain keeps its surface detail underneath:

```text
import "../standard/styles"

palette [
  celMaterial(
    { color: "#C9A27E", roughness: 0.6, wrap: 0.35 },
    celStyle
  )
]
```

Use `celMaterial` for cel bands with ink outlines, `celHatched` for shadow cross-hatching, and `celPaint` for unlined cel bands. Worlds that style every material set `render.shade` and `render.styled`, while individual rows opt out with `styled: continuousStyle`. Conditional shade list entries compile out completely when unused (as `rainWetted` in [`worlds/standard/rainfall.puck`](../../../worlds/standard/rainfall.puck) does), and `styleSelect` swaps compiled looks live from simulation state cells with zero mesh rebaking.

Inside the standard `cel` template, four parameters shape the artistic look:

- **Terminator and shadow mode (`threshold`, `softness`, `bands`, `combined`):** Quantizes diffuse cosines into crisp steps. By default (`combined: 0`, `celStyle`), shadow visibility multiplies *after* banding so soft cascade penumbrae and colored glass shadows survive; setting `combined: 1` (`celHardStyle`) bands cosine times visibility together so cast shadows snap to hard graphic edges.
- **Painted shade (`restore`, `bleed`, `shadowTint`, `form`):** Lifts the shadowed side slightly (`restore`), limits indirect hue bleed (`bleed`), tints shadows cleanly (`shadowTint`), and retains subtle lit-side falloff (`form`) so shaded volumes stay sculptural.
- **Bounded specular discs (`specularSize`):** Turns GGX highlights into clean graphic discs tapered by roughness, curvature, and normal turn so narrow bevels never shimmer.
- **Single display tone curve:** Output stays in linear scene light, so rim lights, reflections, atmosphere, and `render.tone` apply once identically beside unstyled neighbors.

Run `world.styled on|off|toggle` to toggle all styled materials back to continuous uninked shading while keeping surface programs intact, or `world.shade programs|layers` to isolate custom shade programs from bare material layers.

### Ink outlines and curvature shading

Outlines and hatching execute in a shade program's fourth phase, `ink { }`, blending `ink.under` toward an authored `color` by `coverage`. Whenever any active program reads edge channels, `views-filter` runs a surface-confined edge search inside the same workgroup that filters shadows—at **zero cost** in worlds with no ink programs:

| Stamp member | What it measures |
|---|---|
| `edge.depth` / `edge.depthGap` | Distance in **display pixels** to the nearest occlusion silhouette owned by this surface, plus overhang clearance for smooth tapering. |
| `edge.crease` / `edge.creaseCosine` | Display pixels to the nearest same-depth fold turning more than 30°, plus the cosine across that fold. |
| `edge.object` | Display pixels to the nearest same-depth boundary between distinct objects (uniting chunks of one group while separating placements). |
| `edge.material` | Display pixels to the nearest material seam on the same surface. |

Because widths measure in display pixels and searches never cross occlusions or object boundaries, line weights stay uniform across render scales and through portals, and uninked neighbors never draw lines. Non-geometric strokes such as shadow cross-hatching flow through the `line` channel from `light` and `compose` into `ink`, and interior pixels with no nearby edge or `ink.line` skip the ink phase completely. Ink runs in linear scene light *before* TAA and fog, so outlines antialias smoothly and fade naturally into distance haze.

On **unstyled** materials, Puck's built-in **curvature shading** uses the surface pass's baked-normal divergence to add subtle crevice darkening, ridge highlights, and curvature ink calibrated against exposed incoming illumination so dark rooms never show glowing outlines.

### Diagnosing a lighting issue

Because exposure, shadows, indirect bounce, and stylization interact in one image, debug lighting from the outside in:

1. **Freeze exposure first:** Run `world.exposure pin <ev100>` so auto-exposure does not brighten the room when you toggle shadows or lights.
2. **Isolate internal buffers:** Cycle `world.debug-view shadow` (check grey vs. violet/blue exit layers), `world.debug-view ao`, and `world.debug-view indirect`.
3. **Audit probes and proxies:** Inspect the eight probes around a point with `world.probe <x> <y> <z> [<nx> <ny> <nz>]`, and check `world.occluders` for duplicate dynamic proxies.
4. **Verify pacing and cost:** Read `world.budget`, `world.residency`, and `world.counters sdf.mesh-gi` to confirm relight age and shadow updates are keeping pace, and `world.counters gpu pass sdf.world$surface` or `sdf.world$glass-tiles` for per-pass work.

## Key types, shaders, and console commands

| Subsystem | C# types | HLSL shaders / includes | Console commands |
|---|---|---|---|
| **Visibility, SSAO, and shadow filtering** | `SdfSurfaceQuality`, `SdfWorldPassRecorder` | `passes/sdf-world-surface.comp.hlsl`, `passes/sdf-surface-stage.hlsli`, `passes/sdf-views-filter.hlsli` | `world.ao [on\|off]`, `world.debug-view ao\|shadow\|normals`, `world.counters gpu pass sdf.world$surface` |
| **Shadow cascades and distant map** | `SdfMeshShadowCascades`, `SdfWorldShadows`, `SdfDistantShadows`, `SdfShadowCoverage`, `SdfShadowResolution` | `passes/sdf-mesh-shadow.vert.hlsl`, `passes/sdf-mesh-shadow-glass.frag.hlsl`, `passes/sdf-shadow-blocks.comp.hlsl`, `frame/sdf-shadow-optical.hlsli` | `world.shadows [off\|low\|medium\|high]`, `world.rates shadow-far\|shadow-distant on\|off`, `world.residency` |
| **Analytic occluders** | `SdfOccluder`, `SdfOccluders`, `WorldCreationOccluders` | `frame/sdf-occluders.hlsli` | `world.occluders` |
| **Unified lights and PBR** | `SdfLight`, `SdfLights`, `SdfLightSelection`, `SdfLightGrid` | `shade/sdf-light.hlsli`, `passes/sdf-light-stage.hlsli`, `passes/sdf-views-lights.hlsli` | `world.counters gpu` (`gpu.lights.visited`, `gpu.lights.faces`) |
| **Irradiance volume and SSR** | `SdfMeshIrradiance`, `SdfMeshIrradianceProbe`, `SdfMeshProbeGpuWork`, `SdfIndirectSources` | `passes/sdf-probe-*.comp.hlsl`, `passes/sdf-world-views-probes.comp.hlsl`, `passes/sdf-world-views-reflections*.comp.hlsl`, `shade/sdf-mesh-irradiance.hlsli` | `world.indirect [off\|medium\|high]`, `world.rays [on\|off]`, `world.reflections [on\|off]`, `world.probe <x> <y> <z>`, `world.counters sdf.mesh-gi` |
| **Screen emission and CRT** | `SdfScreenEmission`, `SdfWorldTables.ScreenEmission`, `SdfWorldTables.OpeningLights` | `passes/sdf-screen-emission.comp.hlsl`, `passes/sdf-light-stage.hlsli` | `world.debug-view visibility` |
| **Photometry, exposure, and bloom** | `SdfPhotometry`, `SdfExposure`, `SdfViewExposures` | `passes/sdf-composite.comp.hlsl`, `passes/sdf-bloom-*.comp.hlsl`, `passes/sdf-display.comp.hlsl` | `world.exposure [pin [<ev100>\|off]]`, `world.bloom [on\|off\|auto\|toggle]`, `world.debug-view bloom` |
| **Glass, flow, and volumes** | `SdfGlass`, `SdfGlassPool`, `SdfFlow`, `SdfVolume`, `SdfVolumeLight` | `passes/sdf-mesh-glass.frag.hlsl`, `passes/sdf-glass-*.comp.hlsl`, `passes/sdf-glass-stage.hlsli`, `shade/shade-flow.hlsli`, `shade/shade-volumes.hlsli` | `world.counters gpu pass sdf.world$glass-tiles`, `world.budget` |
| **Cel, ink, and stylization** | `SdfShadeStyle`, `SdfShadeProgram` | `shade/sdf-style.hlsli`, `passes/sdf-views-filter.hlsli` | `world.styled [on\|off\|toggle]`, `world.shade [programs\|layers]` |

## Related resources

- [SDF frame rendering](frame-rendering.md) — full render-graph pass schedule, dynamic resolution, temporal resolve, sky runs, and camera bloom.
- [Mesh baking and residency](mesh-baking-and-residency.md) — how SDF programs bake into watertight meshes with analytical vertex normals and stream into VRAM.
- [Motion and views](motion-and-views.md) — multi-view cameras, split screen, portals, and presentation update rates.
- [Performance](performance.md) — GPU timestamps, counters, occupancy, and profiling workflows.
- [Authoring scenes](authoring-scenes.md) — writing `.puck` creations, materials, lights, and shade programs.
- [Techniques and tradeoffs](techniques-and-tradeoffs.md) — engineering rationale, tolerances, and rejected alternatives across the SDF renderer.
- [Console commands reference](../../reference/commands.md) — complete syntax for world render levers and diagnostics.
