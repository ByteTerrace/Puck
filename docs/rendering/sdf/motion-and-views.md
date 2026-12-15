# Motion and views

Puck draws a strict line between where objects exist in the simulation and how cameras or screens display them. Gameplay advances deterministically in fixed-point math, whereas camera poses, smoothing springs, temporal reprojection history, and nested in-world views live strictly on the floating-point presentation side.

This guide shows how pose anchors keep cameras independent of simulation identities, how projection matrices and compute rays share one exact mathematical convention, how portals, mirrors, and security monitors execute as render-graph instances on shared world residencies, and how diegetic screens filter textures and CRT patterns without hardware pixel-quad derivatives.

## Anchors name poses instead of holding references

Every frame, a camera needs to know where its subject sits. Handing the camera a direct reference to a player object and reading its position each tick falls apart whenever identities change: a companion despawns, a creation rebuilds during live editing, or an on-screen character belongs to a hosted guest emulator rather than a native entity.

Puck avoids tight coupling by sending **only the resolved pose** across the simulation boundary. An `SdfAnchor` is an immutable snapshot of position, orientation, and optional uniform frame scale, carrying no pointer back to whatever produced it:

```csharp
public readonly record struct SdfAnchor(
    Vector3 Position,
    Quaternion Orientation,
    float Scale = 1f) {
    public float FrameScale => ((Scale > 0f) ? Scale : 1f);
}
```

Instead of holding entity pointers, consumers store a stable integer anchor identifier and look up its current pose every frame through `ISdfAnchorSource`:

```csharp
bool TryResolveAnchor(int anchorId, out SdfAnchor anchor);
```

In `Puck.World.Client`, `WorldClient` acts as the main anchor source, mapping each entity slot to that entity's interpolated render pose. Anchored cameras add their own source through `WorldAnchorPoses`, sharing the exact same pose resolver used by lights, speakers, overlays, and primary window cameras. Every presentation consumer therefore sees the identical position, facing, and frame scale drawn on that frame.

When a subject despawns or goes inactive, `TryResolveAnchor` simply returns `false`. Each consumer chooses its own fallback—holding its last pose, parking the camera, or skipping rendering—without inspecting entity lifecycles.

> [!IMPORTANT]
> **The presentation-only rule:** Puck derives anchors only *after* simulation finishes updating object positions, and only presentation systems read them. Anchors never feed back into simulation state, which lets cameras, audio, and lights use standard floating-point math without threatening fixed-point determinism.

## Camera programs

Each frame, a camera rig answers a single geometric question: given a subject's anchor, where is the camera eye, where does it look, and what vertical field of view does it use?

```csharp
(Vector3 Eye, Vector3 Target, float FovRadians) Resolve(in SdfAnchor anchor);
```

A camera rig holds no internal clock of its own. Time-varying behavior comes from two host-driven inputs:

- **Bound or keyed operands**, supplied by the host from the presented tick of the framed world.
- **Spring-eased boom dynamics**, stepped by `WorldNamedCameraFramer` according to the program's declared `clock`:
  - `World` (the default) reads the world's presentation clock via `WorldSessionMirror.PresentationSecondsAt`. Pausing the world freezes the camera, and a local view stays synchronized with a portal looking into the same world.
  - `Wall` reads process wall time, designed for cameras outside simulation time such as menus and authoring editors.

Worlds define cameras declaratively using `puck.camera.program.v1` programs composed of operations, subjects, and state bindings. `WorldCameraRigCompiler` compiles each program into an `SdfCameraProgramRig`—the engine's single `ISdfCameraRig` implementation—and `SdfCameraProgramEvaluator` evaluates it every frame. Ready-made rigs live in `worlds/standard/camera.puck`, including `chaseCamera`, `ridingCamera`, `groupCamera`, `overviewCamera`, and `lookCamera`. Worlds select rigs by state keys, override standard IDs, or supply custom programs without writing C# camera classes.

### World axes versus subject axes

Deciding how a chase offset rotates defines what "up" means to the viewer:

- **World-axis offsets** stay upright relative to world `+Y`, ideal for characters walking across flat floors.
- **Subject-rotated offsets** rotate with the subject's orientation, essential on planetoids or climbable walls where local gravity diverges from world down and a world-axis offset would invert the camera beneath the character's feet.

Callers needing simple spherical orbit math without a full camera program can use `OrbitRig.Offset`, along with `OrbitRig.DefaultFieldOfViewRadians` for the standard 55° vertical field of view shared by diegetic lenses.

## Camera matrices share the rays' convention

Puck turns 3D scenes into pixels through two complementary mechanisms: the mesh rasterizer projects triangles with 4×4 matrices, while compute passes (`surface`, `views`, `sky`, `composite`, and pointer picking) construct explicit per-pixel rays from the camera basis. Both paths must agree down to sub-pixel jitter and off-axis portal shear; even minor disagreement causes rasterized geometry, shading, temporal reprojection, and picking to drift apart.

`ViewProjection` in `src/Puck.Abstractions/Cameras/ViewProjection.cs` derives all projection matrices directly from the same `CameraSnapshot` and frustum offset that HLSL compute shaders consume through `worldView()` and `cameraRayDirection()` in `src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-viewport.hlsli`.

| Convention | Specification | Engineering reason |
|---|---|---|
| **Matrix layout** | Row-vector (`p * M`) | Aligns directly with `System.Numerics.Matrix4x4`. |
| **Coordinate spaces** | Right-handed world space; view space looks down `-Z` (`+X` right, `+Y` up) | Preserves one right-handed basis across math, rasterization, and shading. |
| **Depth projection** | Reversed-Z, infinite far plane: $z_{\text{ndc}} = \text{near} / d_{\text{forward}}$ | Maps the near plane to `1.0` and infinity toward `0.0`, placing dense IEEE 754 floating-point precision far from the camera to eliminate distant Z-fighting. |
| **Screen coordinates** | NDC `+Y` up in `[-1, 1]`; UV origin top-left (`+Y` down) | Matches Direct3D 12 and Vulkan viewport layouts through one `ViewProjection.NdcOf` mapping. |
| **Near plane** | `CameraSnapshot.Near`, floored to `SdfWorldPackage.MinimumNear` (`0.02`) for surface clipping | Starts portal rays cleanly at the glass aperture while keeping reversed-Z division strictly positive for rasterization. |
| **Inverse transform** | Analytically built `ClipToWorld` | Eliminates numerical error from general 4×4 matrix inversion during unprojection. |

### From pixel center to ray and matrix

Given a camera basis $(\mathbf{R}, \mathbf{U}, \mathbf{F})$, aspect ratio $a$, vertical half-FOV tangent $t = \tan(\theta / 2)$, and optional tangent-space off-axis shear $\mathbf{o} = (o_x, o_y)$ from `CameraSnapshot.FrustumOffset`, the unnormalized ray through normalized device coordinate $(x, y)$ is:

$$\mathbf{d}(x, y) = \mathbf{F} + (x \cdot a \cdot t)\,\mathbf{R} + (y \cdot t)\,\mathbf{U} + (o_x\,\mathbf{R} + o_y\,\mathbf{U})$$

Both `CameraSnapshot.RayThrough` on the CPU and `cameraRayDirection` in HLSL evaluate this sum in the same order, adding the off-axis shear as a trailing term only when nonzero. Because floating-point addition is not associative, leaving that trailing branch untaken for symmetric cameras guarantees bit-identical rays.

`ViewProjection.Create` folds the identical frustum shear and sub-pixel jitter into `ViewToClip`, guaranteeing that any point along the ray projects back onto the exact pixel center in clip space:

- `ViewProjection.Jitter` holds the ray offset in NDC (`+Y` up).
- The GPU pass block stores `jitter` in render pixels (`+Y` down), and `worldView()` converts it into tangent-space lens coordinates before `cameraRayDirection` runs.
- `ViewProjection.RayParameter` converts a reversed-Z depth sample back into Euclidean ray distance matching visibility records:

$$r = \frac{\text{near}}{\text{depth}} \cdot \left\|\left(\frac{x + j_x}{s_x} + o_x,\; \frac{y + j_y}{s_y} + o_y,\; 1\right)\right\|$$

### Temporal jitter, motion history, and settling

Standard single-sample rendering evaluates exact pixel centers. When temporal reconstruction or a converging capture (`converge: N`) is active, `SdfTemporalHistory.Sample` cycles through an eight-position centered Halton $(2, 3)$ pattern defined by `SdfWorldPackage.TemporalPeriod`, placing index `0` at `(0, 0)`.

Accurate per-pixel motion vectors for temporal reconstruction (covered in [SDF frame rendering](frame-rendering.md)) depend on strict continuity rules across frames:

- **Missing history:** A view without a valid previous frame feeds its current matrices as previous matrices so pixels report zero motion instead of garbage streaks.
- **Owner changes and teleports:** Whenever a transform slot changes owner, reuses an index, or teleports, `SdfMovedTransforms.Commit` reseats its previous pose to match its current pose. Fresh program uploads seed every dynamic slot the same way.
- **Draw identity:** Mesh motion tracks `SdfMeshDraw.Identity` rather than buffer position, so reordering draw arrays reseats cleanly while live placement edits maintain smooth velocity.
- **Render-grid isolation:** Previous camera history always records `RenderGraphPackageRecording.RenderWidth` and `RenderHeight`—never a shadow pass's target size—even when the view runs below native output resolution.

Each view maintains an `SdfTemporalEpoch` tracking binding revision, camera cut revision, output dimensions, render-scale ceiling, sampling flags, debug mode, parked unread count, held-tile rate policy, and light scale. Changing any epoch input—or detecting that another view of the same residency advanced previous transform tables past this view's last rendered poses—resets `SdfTemporalHistory` on the CPU with zero GPU buffer reallocations.

When a scene stops changing, Puck's cadence gate lets a view **stand** (reuse its last completed image) through `SdfTemporalHistory.Stands` once a fresh render would receive identical temporal inputs:

- **Non-temporal views** stand once their jitter returns to the standing render, and once `motion` debug views settle previous poses to zero.
- **Temporal views** render `SdfWorldPackage.ConvergedRenders` (`9` frames) after a history reset—one full eight-phase window plus an extra frame so every phase holds reflections from a prior frame. Motion restricted to visible draws, shadows, or lights settles in `SdfTemporalHistory.MovedRenders` (`2` frames). If movement repeats within `SdfTemporalHistory.RecurringSeconds` (`1.0` s), the view keeps rendering continuously rather than standing between steps so the GPU does not drop its boost clocks.
- **Converging captures (`converge: N`)** freeze presentation time, animations, and camera followers at the armed tick for up to 256 samples, advancing only the sample index via `RenderGraphConvergence.Samples` so frames reading unready images retry without wasting a sample index.

Active captures hold their residency's frame through `SdfWorldResidency.HoldsFrame`. Under `world.debug-view motion`, an upload with no moved poses leaves previous transform tables untouched (`SdfWorldTables.HoldsFrame`) while `SdfTemporalHistory` re-renders against the last completed frame's previous view—preserving real motion vectors for moving captures while paused scenes read zero.

## Views are render-graph instances

In Puck, a primary display camera, a diegetic television, a security monitor, a creation preview easel, a HUD picture-in-picture box, a mirror, and a portal into another world all share one architectural primitive: every view is a **`RenderGraphInstance`** managed by `WorldViewInstances`. A screen surface simply binds its shader input to a **source instance** (such as a hosted guest console or image producer) or a **view instance** (`sdf.world`) filming a scene.

```mermaid
flowchart TD
    ResA["World A residency (meshes, shadows, tables)"]
    ResB["World B residency (meshes, shadows, tables)"]
    Src["Source instance (emulator or image producer)"]

    Main["Main display view (sdf.world)"]
    Cam["Camera view (sdf.world)"]
    Mirror["Mirror view (sdf.world, self route)"]
    Portal["Portal window view (session)"]

    ResA --> Main
    ResA --> Cam
    ResA --> Mirror
    ResB --> Portal

    Cam -.->|"Current frame"| Main
    Portal -.->|"Current frame"| Main
    Mirror -.->|"Current frame"| Main
    Src -.->|"Current frame"| Main
    Cam -.->|"Previous frame (breaks cycles)"| Cam
```

### Camera views, portal windows, mirrors, and nesting

| View kind | Naming and residency | Rendering behavior |
|---|---|---|
| **Camera view** | Named by camera registration; shares the world's `SdfWorldResidency`. | Filmed after the world's own views via `WorldScreenBinder.FilmViews`, sharing the program, transforms, clock, and tables without ambient occlusion or soft shadows. Contributes no light of its own, holds its last pose if an anchor drops, and renders at native scale unless overridden by `world.render-scale <camera>` or `views.quality`. |
| **Session view (portal window)** | `session$<screen>...` or `routed$<digest>$<screen>...`; shares destination residency when receiving the full scene. | Under `projection: window`, `WorldWindowFrustumFit` maps the viewer's eye and the visible glass rectangle from `WorldPortalVisibility.Window` through the portal pair's isometry into an `SdfAsymmetricFrustum`. Off-axis shear travels in `CameraSnapshot.FrustumOffset`, and `CameraSnapshot.Near` sits on the mapped glass pushed forward by `WorldWindowFrustumFit.GlassClearance` (`0.01` m) so the camera never clips destination walls or shows the return glass. Draws edge-to-edge as `SdfScreenFace.Opening` at destination luminance for seamless parallax. |
| **Mirror view** | Self-routed window on the same residency. | `WorldWindowFrustumFit.TryFitWindow` with `reflects` enabled reflects the viewer eye and visible glass rectangle across the glass plane, fits a standard right-handed camera, and flips the sampled horizontal window. Because camera handedness never inverts inside the renderer, triangle winding and back-face culling need no special cases. |
| **Nested views** | Recursive `session$...` and `<level>$camera$<camera>` views up to `views.nestingDepth`. | Each nested window fits to the eye of the view above it, stopping cleanly at `views.nestingDepth` (default `3`, maximum `8` per `RenderGraphInstanceSet.DefaultNestingDepth` and `MaxNestingDepth`). Screens past that depth display their session `fallback` color. Multiple portals into the same world share one residency and bind screen outputs through `ISdfScreenSources.ReadOf`. |

### Demand-driven scheduling, extent quantization, and arrival warming

The render-graph scheduler avoids wasting GPU time on invisible or oversized secondary views:

- **Visibility culling and demand:** Each view renders at most once per frame no matter how many screens display it, and only while demanded by a visible screen, HUD frame, sky layer, or probe export. `WorldPortalVisibility.Sees` tests the full screen slab widened by `WorldPortalVisibility.Margin` (`0.1`) against the consumer frustum with no back-face cull, since every slab face samples the texture. Under `world.rates views`, tiny glasses falling into a zero-refresh band hold their seeded image after rendering once; settled captures ignore rate holds so every reachable view renders fresh.
- **Extent quantization and hysteresis:** Portal windows author no hardcoded resolution. `WorldPortalVisibility.Coverage` computes how much of the consumer viewport the visible glass covers, and `RenderGraphExtent.Quantize` rounds up into `16` steps per power-of-two octave (`RenderGraphExtent.StepsPerOctave`). Because changing target dimensions rebuilds the view's render graph asynchronously while the existing graph keeps presenting, extents grow immediately when a portal approaches, but shrink only once coverage drops to or below `RenderGraphExtent.ShrinkThreshold` (`0.875`) of the allocated size.
- **Reclaiming parked memory:** Any view left unrendered for `WorldViewGraphHost.ParkedShrinkFrames` (`120` frames) while holding at least `ParkedShrinkPixels` (`512 × 512`) triggers `WorldViewGraphHost.ReserveShrinks` to render briefly at `WorldViewGraphHost.ParkedExtentShare` (`1/16` per axis). Installing that miniature graph frees full-size render targets while keeping a valid thumbnail ready for room emission and the first frame the portal returns to view.
- **Approaching a window.** The sight walk can request preparation and uploads for a hidden or held window. A visible screen can film a newly registered camera on its first turn. After placement, `WorldViewGraphHost.SealCapture` refreshes access and roots. `RenderGraphRuntime` prepares newly reached readers until no capture adds a reader, including sky screens that publish while a replacement graph is pending. A withheld route shows the authored fallback.
- **Skipped captures.** Session timelines seek to the mirror's presentation time. Gait takes the accumulated path between samples, including out-and-back travel. A camera returning from an absence meters anew. Holding a visible window between scheduled refreshes preserves adaptation.
- **Completed evidence.** Portal visibility reads only completed depth results for the same camera binding and slab. A new binding starts with unknown visibility. Camera and lighting jobs check their binding or publication again at completion. When a delivery span ends, late sky and opening copies cannot install, and the next lighting settle withdraws its contribution to probes.
- **Window crops.** `WorldWindowFrustumFit.TryFitWindow` fits the union of visible seat slivers to a grid of 256 steps across the glass. A shared window uses the first viewer in its own world. Seats routed to another authority contribute neither coverage nor pixel density. The rendered camera travels with its crop. Picks invert that mapping, including a mirror's reversal, and start at the fitted near plane. The opening's measured radiance applies to the corresponding patch of glass.
- **Nested quality.** `WorldRenderSettings.NestedRowIndex` compares the quantized height with quantized row thresholds. The extent shrink band also governs quality reductions. Probe changes ease from the held camera light. If a larger graph exceeds the memory budget, the installed graph continues presenting.
- **Standing feeds.** With the cadence gate enabled, a named camera can hold a settled image across scheduled turns. A new upload, an exposure change or a lighting update wakes its readers. Uploaded sources use the scheduler's cadence decision and the exact publication sampled by the reader.

Note that `WorldPortalStraddle` currently clips and mirrors straddling dynamic bodies only across single-destination portals, skipping faces that carry `Routes`.

### The self-reference rule

When two security monitors film each other—or a camera looks directly at its own monitor—evaluating both outputs in the same frame creates a cyclic graph dependency. Reading a render target while it is still being written causes either a scheduler deadlock or corrupted frames.

Puck eliminates every intra-frame cycle with one universal rule: **the main display view reads every screen view from the current frame, whereas any secondary view filming a world reads every other view—itself included—from its previous completed frame (`PreviousFrame`).**

```text
Main world renders -> screen for View A -> View A from THIS frame
View A renders     -> screen for View A -> View A from PREVIOUS frame
View A renders     -> screen for View B -> View B from PREVIOUS frame
```

When View A sees itself on a monitor, it samples its completed image from the prior frame. Facing mirrors therefore show one frame of latency per bounce, and mutually observing cameras never deadlock.

> [!TIP]
> **Picking through portals and screens:** When a pointer ray hits a screen showing a view, `RenderGraphHitWalk` deterministically maps the hit coordinate through that view's last-rendered camera in fixed point via `SourceMapping.MapRay` and continues casting into the destination world—recursing up to `RenderGraphInstanceSet.NestingDepth` until it reaches a solid surface (`RenderGraphHitPath.Surface`), a producer's pixels, or the depth cap.

## View transitions move regions and switch content

A `ViewLayout` maps integer slot indices to `ViewBinding` entries pairing a `ViewId` with a screen-space `NormalizedRect`. Whenever the layout changes—for example, pulling back from a fullscreen hosted console into a room camera looking at that console on a desk—`ViewTransition` animates smoothly from the starting layout to the target layout.

`ViewTransition` follows two deliberate design choices:

- **Continuous region motion with a crisp midpoint cut:** Each slot's `NormalizedRect` interpolates smoothly over `durationSeconds` through the chosen easing curve, while its `ViewId` switches cleanly at eased progress `0.5`. Puck avoids pixel-by-pixel alpha cross-fades between unrelated render sources because arbitrary views cannot dissolve cleanly without extra full-screen compositing passes. Continuous box motion with a clean midpoint cut reads naturally like an editorial camera move.
- **Index-based pairing and center-point padding:** Slot `N` of the starting layout always pairs with slot `N` of the destination layout regardless of `ViewId`; keep a view at the same slot index in both layouts to make it persist across the move. If one layout has fewer slots, the shorter side pads missing slots with zero-area rectangles centered on their counterparts so entering regions grow from their centers and leaving regions collapse smoothly away.

## Diegetic screens and analytic screen filtering

An in-world display touches **two completely separate engine seams**. Keeping them distinct prevents most screen-binding and layout bugs.

| Dimension | Pane (layout seam) | Screen source (shading seam) |
|---|---|---|
| **Question answered** | *Where on the final output window does this 2D image sit?* | *What does this 3D surface display, and what light does it cast into the room?* |
| **Engine mechanism** | A `views.graphs` instance bound to a layout slot and placed over the frame by the root graph's `place` pass. | A program-declared `ScreenSlab` surface sampling a bound render-graph instance via `SdfScreenFace` (`Display`, `Opening`, or `Emitter`). |
| **Inside the 3D SDF world?** | No—runs its own 2D composition outside the SDF viewport passes. | Yes—shaded in 3D space with optional `SdfScreenTreatment` (CRT scanlines, RGB stripes, vignette, grazing glint, rounded corners) or raw edge-to-edge portal glass (`Opening`). |
| **Room lighting** | None. | Average color of the bound image injects colored area light into the room (see [Lighting and shading](lighting-and-shading.md)). |
| **Unbound fallback** | Slot is absent or unused. | `SdfWorldTables.SetScreenBound` marks the slot unbound; the surface shades as dark, faintly sun-lit powered-off glass. |

A render-graph instance is the **producer** at one end of a wire, and a `ScreenSlab` is the **consumer** at the other—they are never one combined object.

> [!WARNING]
> Never treat a 3D `ScreenSlab` as if it requires a 2D layout **pane** to show an image, and never treat a 2D **pane** as if it needs a `ScreenSlab` material. A booted guest console sitting on a desk is always a `ScreenSlab` sampling the guest's render-graph instance, never an overlay pane pasted over the room.

### Screen sampling and CRT anti-Moiré filtering

Traditional fragment shaders execute pixels in 2×2 quads so hardware can compute implicit screen-space texture derivatives (`ddx`, `ddy`, `fwidth`). Puck's `views` shading pass executes in **compute shaders** over binned 8×8 tiles where no implicit 2×2 quads exist—and even emulated quad derivatives can differ subtly across triangle edges between Direct3D 12 and Vulkan.

Instead of relying on hardware derivatives, Puck computes an **explicit analytic pixel footprint** at every surface hit:

$$\text{footprintDiameter} = \text{pixelFootprint} \cdot t, \qquad \text{pixelFootprint} = \frac{2 \tan(\text{fov}_y / 2)}{\text{extent}_y}$$

This world-space pixel diameter depends only on camera projection and hit distance $t$, so projecting it through the screen face's mapping and any fitted portal rectangle (`screenWindows`) yields the exact same source-texel footprint on both Direct3D 12 and Vulkan. `src/Puck.SdfVm/Assets/Shaders/Sdf/shade/sdf-environment.hlsli` uses that footprint across three filtering safeguards:

| Mechanism | Shader function | Problem solved and exact behavior |
|---|---|---|
| **Texel-edge antialiasing (`Nearest`)** | `sampleScreenSource` | Pixel-art consoles look blurry under plain bilinear filtering, yet raw point sampling causes thin 1-texel lines to break into dashes or crawl during slow camera motion. For `SDF_FILTER_NEAREST` sources, Puck keeps every texel flat across its interior and blends smoothly across the pixel's projected footprint width only along texel borders via the linear sampler. `SDF_FILTER_LINEAR` sources read explicitly at mip `0` clamped to `ScreenMappingData.sampleClamp`. |
| **Wave-uniform descriptor indexing** | `sampleScreenSource` | Both Direct3D 12 and Vulkan require descriptor array indices (`screenSources[]`) to be dynamically uniform across a shader wave. When one compute tile touches multiple screens, `sampleScreenSource` loops with `WaveActiveMin` bounded by `WaveGetLaneCount()`, retiring lanes matching the current minimum screen index each pass while keeping every lane inside the loop—avoiding driver-specific waterfall miscompilations. |
| **CRT anti-Moiré pattern fade** | `sdfScreenPatternGain` | Fine CRT scanlines and RGB phosphor stripes beat violently against the display pixel grid as a screen recedes, creating shimmering Moiré bands under temporal jitter. `sdfScreenPatternGain` scales stripe and scanline strength by $1 - \operatorname{smoothstep}(0.25, 0.5, \text{footprintTexels})$, fading patterns smoothly from full strength when a source row spans 4 pixels down to zero at 2 pixels. |

On display faces with rounded bezels or softened edges, `sampleScreenSurface` also excludes the jittered border band (and one footprint inside it) from the screen's reactive `picture` mask. That protection keeps rounded display corners accumulating clean temporal history instead of flickering against background geometry.

> [!NOTE]
> `sampleScreenSource` currently samples diegetic screen textures at mip level `0` (`SampleLevel(..., uv, 0)`). While texel-edge antialiasing stabilizes magnified and near-1:1 pixel-art screens and `sdfScreenPatternGain` eliminates CRT Moiré, strongly minified screen textures do not yet perform ray-differential mip selection. See [Techniques and tradeoffs](techniques-and-tradeoffs.md) for current applicability.

## Related resources

- [SDF frame rendering](frame-rendering.md) — temporal reconstruction, visibility records, pass cadence, and render-scale tiers.
- [Lighting and shading](lighting-and-shading.md) — screen area emission, CRT materials, and glass optical transport.
- [Queries and determinism](queries-and-determinism.md) — why simulation queries stay isolated from floating-point presentation anchors.
- [Text and glyphs](text-and-glyphs.md) — analytic footprint coverage for `ScreenSlab` glyph decals and surface text.
- [Building in play](../../plans/building-in-play.md) — modeling authoring, construction in play, and moving/cross-world portals.
- Source files: `src/Puck.SdfVm/SdfAnchor.cs`, `src/Puck.Abstractions/Cameras/ViewProjection.cs`, `src/Puck.SdfVm/Views/SdfCameraRig.cs`, `src/Puck.SdfVm/Views/ViewTransition.cs`, `src/Puck.SdfVm/SdfTemporalHistory.cs`, `src/Puck.World.Client/Sources/WorldViewInstances.cs`, `src/Puck.World.Client/WorldWindowFrustumFit.cs`, `src/Puck.World.Client/WorldPortalVisibility.cs`, and `src/Puck.SdfVm/Assets/Shaders/Sdf/shade/sdf-environment.hlsli`.
