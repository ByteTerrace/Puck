# Rendering and water work list

This finite work list consolidates the remaining unbuilt rendering work (RTX 2060 qualification, colour conversion, temporal scaling, celestial sky bodies, wallpaper-fold neighbor bounds, gloss pre-filtering, shadowed air lighting, contour-rule bake quality, and exact non-uniform scale distance) and the caldera water-feature work (depth-over-bed shading, multi-media crossings, moving relief operands with source tiles, GPU presentation particles, sampled-field flow layers, and full-arc lab validation). Items are ordered for landing within four streams with explicit cross-stream dependencies by item number. An item's number is its name: a landed item's section goes, and the rest keep theirs. Delete this file when the last item lands.

## Settled

- **Co-equal backends and prewarmed 2060 player builds.** Direct3D 12 and Vulkan share one visual and qualification contract; hardware targets are the RTX 4070 (2560x1440 at 60 FPS), the RTX 2060 warm prewarmed player build (1920x1080 at 60 FPS), and the Steam Machine (1920x1080 at 60 FPS).
- **Exact non-uniform scale contract.** Every primitive lowered by `SdfSolidGeometry.AppendScaledPrimitive` returns a side (`In`/`Out`/boundary from its own implicit test), a verified distance bracket `[lower, upper]`, and `side * upper` (`upper - lower` error) via 1D bracketed root solves sharing fixed-point (`FixedEllipsoidProjection`) and HLSL kernels without refusing scales or replacing shapes by voxel resampling. Each new shape updates `SdfShapeType`, both interpreters, `SdfShadeCost`, and contact lowerings together.
- **Moving cutters as operands on tiled surfaces.** A moving cutter enters its target group as a quantized pose operand (`CreationMotion.OperandShapes`) clipped by its reach box on `WorldPlacementStamper.SourceTilesOf` rather than via state rebuilds, skinning, or mesh splicing; solid operand contact reads only deterministic authority state rows (never presentation-driven motion).
- **Fixed-capacity GPU particle pool (`W3`).** Colliding splash particles step once per simulation/presented step at a fixed rate in `Puck.SdfVm` using seeds hashed deterministically (`sdfPcg3d`), colliding against baked SDF lattice bricks rather than camera depth, splitting draws per fragment by `sdfGlassFrontDistanceOf`, and trading step budget out of `impactSpray`.
- **Hydrology arc rules and water look targets.** The melt glacier follows $(1 - t/T)^3$ over three hours of simulated time (`water.speed 60` for captured acceptance runs), the lake rests at its outlet sill while the falls dry within 15 simulated minutes after `T`, the confined aquifer fills by `3T/4` and backs the river to homeostasis, the river flows in a carved channel, engine gaps land before look tuning against `docs/game/art/caldera-water-pack/`, and captures validate `worlds/debug/water-arc.puck` and seven standard operator views across five stages.

## What exists

- `PreparedShaderBindings`, `worlds/standard/quality.puck`, `SdfWorldShadows`, `sdfLocalAdaptationGain`, `ImageColorEncoding`, `SdfViewExposures`, `SdfWorldPackage.TemporalPeriod` (scaled with render resolution), `InfinityViewFrame`, `SdfWallpaperFold` (4 continuous groups `Pmm`, `P4M`, `P3M1`, `P6M`), `SdfShadeGloss`, `SdfParticles` (`budget`/`lightTexel`), `ClosingPoint`, `SdfMeshAudit` (`ClosedCrossings`), and `FixedEllipsoidProjection` / `sdfEllipse2D` (`IsSpheroid` lowering) are built.
- `SdfGlass`, `sdfGlassLitAt`, `sdfGlassThicknessAt` (path-length only), single-solid submerged `winding == 1` scattering/absorption in `sdf-glass-stage.hlsli`, `SdfFlow`, `sdfApplyFlow`, `sdfGlassFrontDistanceOf`, `FieldLattice.StepFlow` directional `m_flowFlux` rows, operand geometry (`CreationMotion.OperandShapes`, `SdfInstanceRange.Operands`, `SdfMeshGeometryBuilder.AppendOperands`, `SdfMeshPathBake.Revisit` currently gated at `OperandSettleFrames = 6`), `worlds/standard/water.puck` templates, and `worlds/debug/water-arc.puck` / `water-chain-tests.puck` exist; no hydrology lab file exists in `worlds/debug/labs/` yet.

## Stream 1: Rendering passes, colour, sky, and air lighting

### 1. RTX 2060 prewarmed player frame bar and shadow-update qualification

Cold RTX 4070 debug shadow updates average 2.347 ms over 3,079 updates on Direct3D 12 and 1.909 ms over 3,688 on Vulkan, with maxima of 37.388 and 42.904 ms. Measure warm shadows per frame (<2 ms on both cards), check static redraws, live dirty rectangles and secondary-view reuse, and profile `views` and `surface` occupancy and spills on a prewarmed RTX 2060 high-quality 1080p gallery run with worst frame <16.7 ms and zero runtime shader compiles on each backend.

- **Touches:** `PreparedShaderBindings`, `worlds/standard/quality.puck`, `SdfWorldShadows`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-resolve.comp.hlsl`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-world-views.comp.hlsl`.
- **After:** none.

### 2. Incident exposure metering, `ImageColorEncoding` join enforcement, and display-constant decoding
- **Delivers:** `sdfLocalAdaptationGain` feeds an authored incident-metering mode so sun-lit snow and rock settle together; `ImageColorEncoding` adds nits scale and applied exposure and refuses linear-light `Window` sessions wired to working-image display screens; working-image sky `disc`/`panorama` sources and display-referred shader/grid constants (`screenStandby`, `curvatureInkColor`, `previewTint`, `sdf-grid.hlsli` colors) decode properly; and 18% grey cards are qualified across all view topologies.
- **Done when:** Glacier snow and canyon wall rock under the same sun settle within 0.1 EV (snow above sRGB 230), display screens filming `Window`-projection sessions fail validation by name, and an 18% grey card reads 118 +/- 3 codes across single, split, filmed-screen, pane, bloomed, and window views.
- **Touches:** `ImageColorEncoding`, `WorldDefinitionValidator`, `SdfFrameBlock`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-light-stage.hlsli`, `src/Puck.SdfVm/Assets/Shaders/Sdf/shade/sdf-grid.hlsli`, `src/Puck.SdfVm/Assets/Shaders/Sdf/sky/`.
- **After:** none.

### 3. Verify temporal reconstruction and ink on the RTX 2060

On the RTX 2060 (Vulkan, 1920×1080, `ea892fd500`), matched forecourt stills from one pose change 846,907 pixels by more than four luma levels over 16 presented frames at native with temporal on (period 8) and 837,819 at 0.75 (period 14), against 1,675 with temporal off, with a peak mean change of 2.09 and 2.14 against 0.108. In `world.counters gpu pass sdf.world$resolve`, moving history saturates at most 41.1% (native) and 38.5% (0.75) of eligible texels and falls to 6.0% and 24.8% later in the pan, and native with temporal on ghosts along thin wall stripes in motion. The RTX 4070 ink probe with distinct-phase accumulation shows 0–1 changed pixels at 0.75, 0–3 at native on and zero at native off across 15 pairs. The 0.75 scaling matches native; the defect is convergence. Done when a still at both scales changes no more than twice the temporal-off control's pixel count by more than four luma levels, moving history saturates over its period, and moving ink keeps its authored width without ghosting. A matched run sets the pose with `body.pose` and then `player.camera.reset`, because `body.pose` keeps the camera's orbit, and avoids held controls such as `player.look.recenter` on stdin, which latch down.

### 4. Celestial sky bodies (`render.sky.bodies`) and infinity-view external verification
- **Delivers:** Authored `render.sky.bodies` simulates discs, crescents, and rings bound to named lights illuminating one another while deleting legacy fallbacks (`WorldRenderSkyLayer.Disc`, `SdfSkyDisc.Light`, `SdfLights.DefaultSunDirection`), and `InfinityViewFrame` qualifies live external sources against capture fills.
- **Done when:** Two moving debug-world celestial bodies mutually illuminate each other and cast cascade shadows with reorder-stable identities, legacy sun fallbacks are removed, and each external-source infinity view's capture stays within 2% mean per-channel difference of its reference capture fill.
- **Touches:** `WorldRenderSky`, `WorldRenderSkyLayer`, `SdfSkyDisc`, `SdfLights`, `InfinityViewFrame`.
- **After:** none.

### 5. Wallpaper-fold neighbor bounds across all 17 crystallographic groups
- **Delivers:** `SdfWallpaperFold` extends beyond the 4 continuous mirror groups (`Pmm`, `P4M`, `P3M1`, `P6M`) to all 17 wallpaper groups via tight side-table neighbor tile bounds certified for both CPU queries and GPU mesh baking across cell walls and sector seams.
- **Done when:** All 17 wallpaper groups accept off-center prototypes, CPU distance and box queries match explicit neighboring copies identically, and `worlds/gallery/` debug exhibits bake without open edges or cracks across cell walls and sector seams on Direct3D 12 and Vulkan.
- **Touches:** `SdfWallpaperFold`, `SdfWallpaperGroup`, `SdfFieldFormulas`, `SdfProgram`, `SdfFieldEvaluator`.
- **After:** none.

### 6. Per-pixel gloss roughness before the reflection pass
- **Delivers:** The reflection pass reads per-pixel roughness written during the surface phase instead of filtering only by program-wide `SdfShadeGloss` (`sdfMaterialEnvelope`), avoiding reflection ray launches under dry shaded pixels sharing a potentially wet material program.
- **Done when:** In the waystation capture, `world.counters gpu pass sdf.world$views-reflections` reports zero reflection rays traced beneath the dry porch while wet pools keep their reflections identically.
- **Touches:** `SdfShadeGloss`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-world-surface.comp.hlsl`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-views-reflections-stage.hlsli`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-world-views-reflections-tiles.comp.hlsl`.
- **After:** none.

### 7. Unified shadowed air lighting (`sdfAirIncident`) and particle/drip checks
- **Delivers:** One shared `sdfAirIncident` helper combines sky probe visibility, volumetric directional shadow-cascade taps, probe-weighted ranged lights, analytic occluders, and irradiance indirect light across both `sdf-particles.comp.hlsl` (replacing unshadowed `sdfParticleIncident`) and bounded media (`SdfVolumeLight`, `shade-volumes.hlsli`); particle lights are qualified at `lightTexel: 1` where frame budgets fit, alongside a diagonal drip-line check.
- **Done when:** Waystation captures show rain hidden behind a lantern's hut wall and porch drips darkened under roof cover while lantern glow falls off smoothly (`world.view.pick` luminance checks at two radii), composite GPU timing stays within budget, and a diagonal lab lip emits drips evenly along the entire edge (and RTX 4070 / Steam Machine `lightTexel: 1` timings confirm clean 1-pixel streaks where affordable).
- **Touches:** `SdfWorldPackage`, `SdfFrameBlock`, `SdfVolumeLight`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-particles.comp.hlsl`, `src/Puck.SdfVm/Assets/Shaders/Sdf/shade/shade-volumes.hlsli`, `src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-shadow-cascade.hlsli`.
- **After:** none.

### 8. Visibility culling parity and end-of-programme hardware/OS qualifications
- **Delivers:** Resolves the confirmed 1-code lit difference between frustum and GPU occlusion culling; records VRR behavior above 60 Hz (`world.target vrr`); and qualifies GPU-less windowed boot exit 2, AMD TDR/driver-removal recovery, real camera screen feeds on Direct3D 12 and Vulkan, Windows passthrough pointer clicks into captured editors, and HDR swapchain calibration/capture output.
- **Done when:** Occlusion and frustum culling agree to 0 code differences, VRR pacing above 60 Hz holds clean cadence on RTX 4070, and all five hardware/OS qualification suites pass on Direct3D 12 and Vulkan.
- **Touches:** `SdfMeshOcclusion`, `VulkanRenderer`, `SdfOpticsRecorder`, `WorldPointerRayCapture`.
- **After:** 1.

## Stream 2: Bake quality and exact non-uniform scale distance

### 9. Package/install cache split, sub-cell contour fixes, and whole-world stored-mesh audit

The package and install caches are separate, and both RTX 4070 audits cover 1,390 groups with 28 unstored, 29 empty and no missing extent. Direct3D 12 passes all 14 blends, Vulkan has one `shape-blend-xor` flip (`361e357e`, tier 11), boots have three and four flips respectively and shins and pods have zero, leaving zero reversals on blends, no new flips on rims or wedges, full authored extents and unchanged or improved cold timing to verify.

- **Touches:** `SdfMeshStore`, `SdfSampledLattice`, `SdfDualContouring`, `SdfMeshPathBake`, `SdfMeshAudit`, `MeshCommand`.
- **After:** none.

### 10. Exact non-uniform scale distance for triaxial ellipsoid and capsule
- **Delivers:** Adds a device law matching HLSL `sdfEllipse2D` to `FixedEllipsoidProjection` across extreme radii (`2^-13` to `2^20` m), adds an exact 3D triaxial ellipsoid `SdfShapeType` with bracketed 1D root evaluation (with error intervals in `SdfFieldEvaluator` and costs in `SdfShadeCost`), and lowers non-uniformly scaled capsules through the triaxial ellipsoid elongation.
- **Done when:** Cross-backend laws prove fixed-point brackets enclose HLSL scalars at tested radii across 1024:1 axis ratios, `puck creation shape` reports exact distance for `shape-sphere-xyz`, `shape-ellipsoid-xyz`, and `shape-capsule-xz`, and interior/pole cases match double-precision references within declared error.
- **Touches:** `SdfShapeType`, `SdfSolidGeometry`, `SdfFieldFormulas`, `SdfFieldEvaluator`, `SdfShadeCost`, `FixedEllipsoidProjection`, `src/Puck.SdfVm/Assets/Shaders/Sdf/field/sdf-ellipse.hlsli`.
- **After:** none.

### 11. Exact non-uniform scale distance for cone, torus, and round cone, retiring `Scale` fallback
- **Delivers:** Extends exact bracketed root intervals across CPU/HLSL for non-uniformly scaled cones, toruses (monotone arc splitting on inside pieces), and round cones (including cap interior bounds), removes stretched arms from `SdfSolidGeometry.AppendScaledPrimitive` (`Scale`) and `DilationGain` inside admitted ratios, and audits `shape-stretch-cut` and `shape-stretch-smooth`.
- **Done when:** Laws cover all cone seams, torus five-foot points, and round-cone axes; `puck creation shape` prints `bound` only for superellipsoids past exponent 2; and `puck mesh audit` on stored bakes over both backends reports 0 slope-deficit violations, 0 folds, and 0 flips on `shape-stretch-cut` and `shape-stretch-smooth` with 40 mm smooth fillets.
- **Touches:** `SdfSolidGeometry`, `SdfFieldFormulas`, `SdfFieldEvaluator`, `SdfShadeCost`, `worlds/gallery/shapes.puck`.
- **After:** 10.

## Stream 3: Water engine gaps and moving cutters

### 12. Depth-over-bed water shading and multi-media submerged waterline crossing
- **Delivers:** Isolates grazing/overhead bed visibility causes, adds depth-over-bed shading input beside path-length `sdfGlassThicknessAt` so shallows show stones while deep pools darken, and handles multi-media submerged eye intersections (`winding > 1`) plus clean waterline exit refraction without popping.
- **Done when:** Gallery/lab captures across overhead, low-angle, submerged two-media, and continuous waterline-crossing cameras show clear stones over shallow beds, deeper absorption in deep pockets, and zero boundary pop at the waterline on both Direct3D 12 and Vulkan.
- **Touches:** `SdfGlass`, `src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-glass.hlsli`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-glass-stage.hlsli`.
- **After:** none.

### 13. Relief with moving operands, pooled root-surface tiles, and reach-clipped operand keys
- **Delivers:** Allows `noise` relief on operand owners (`CreationMotionPlan` and `PUCK030` validator checks narrowed); tiles `WorldPlacementStamper.EmitRootSurface` alongside static `SourceTilesOf`; clips `SdfMeshGeometryBuilder.AppendOperands` hashing by each operand's reach box plus contour tap padding so untouched tiles retain cached keys; and removes the `OperandSettleFrames = 6` hold where continuous cutters need step-by-step updates.
- **Done when:** Relieved cutter probes validate with 0 `PUCK030` errors and draw relief on cut faces, two out-of-reach operand poses hash identical tile keys and mesh bytes, moving-cutter bakes plan only intersected tiles with 0 `puck mesh audit` seam/open defects, and Direct3D 12 / Vulkan re-carve latency meets step budgets at `water.speed 60`.
- **Touches:** `CreationMotionPlan`, `WorldDefinitionValidator`, `WorldPlacementStamper`, `SdfMeshGeometryBuilder`, `SdfMeshPathBake`, `SdfInstanceRange`.
- **After:** none.

### 14. Contact for state-posed operands and lane-erosion/morph frame-input replans
- **Delivers:** Authority ticks sample pure state-driven operand poses in fixed point into `WorldSnapshot` (`WorldColliderSet.RefreshAttached`, `CreationStampEmitter.EmitContact`) so solid cut openings collide cleanly and reproducibly, and `SdfMeshPathBake.Revisit` tracks lane-erosion and morph lane changes (`SdfOp.LaneErode`, `AppendLanes`) without full program rebuilds.
- **Done when:** A solid rock door probe allows `body.where` passage once opened by state write while refusing sweeps at the closed position reproducibly under `puck test --reproduce`, and live state-lane erosion updates baked geometry without recompiling `SdfProgram`.
- **Touches:** `CreationStampEmitter`, `WorldColliderSet`, `WorldSnapshot`, `SdfMeshPathBake`, `SdfMeshGeometryBuilder`.
- **After:** 13.

### 15. GPU presentation particle pool with SDF brick collision and glass front-face split (`W3`)
- **Delivers:** Adds a fixed-capacity GPU compute particle pool in `Puck.SdfVm` stepped before `views` using deterministic `sdfPcg3d` seeds, authoring emitters (`impactSplash`), colliding against SDF lattice bricks (`sdfSampledRegion`), drawing instanced quads indirectly split per fragment around `sdfGlassFrontDistanceOf`, and taking step budget from `impactSpray`.
- **Done when:** In plunge-basin presented bursts no splash drop ends below a basin step's surface (the pool's positions read back against the step field), drops behind a water surface draw refracted (the glass split's per-fragment count is non-zero), `gpu.draws` records one indirect draw, `world.counters gpu` records one compute step, and spray and splash together cost no more than the baseline cloud volume (item 18's bar).
- **Touches:** `SdfPaintShape`, `SdfWorldTables`, `GpuRegion`, `SdfParticles`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-particles.comp.hlsl`, `worlds/standard/water.puck`.
- **After:** 7, 12.

### 16. Sampled field-row flow source in `SdfFlow` (`W2`)
- **Delivers:** Connects `SdfFlow` / `shade-flow.hlsli` to read flow vectors from `FieldLattice.StepFlow`'s derived `m_flowFlux` / `field` lattice rows published into `sdfFrameSampled`, keeping flow strictly deterministic from simulation state and tick.
- **Done when:** The flow vectors `SdfFlow` reads at the river's bridge piers equal the `world.fields` flux rows at those cells (a test reads both), and the river carries no authored comb shape.
- **Touches:** `SdfFlow`, `SdfFrameSampled`, `FieldLattice`, `src/Puck.SdfVm/Assets/Shaders/Sdf/shade/shade-flow.hlsli`.
- **After:** none.

## Stream 4: Caldera water feature lab and full-arc acceptance

### 17. Glacier retreat cutter, water materials, and hydrology lab scenes
- **Delivers:** Builds standard snow/rain/water/ice materials against `docs/game/art/caldera-water-pack/`, converts `glacierMass` (`worlds/standard/water.puck`) from whole-shape `sizeBy` to a retreat-front cut over tiled ice, rebuilds the caldera hydrology lab (`worlds/debug/labs/`, carrying glacial melt, falls, river channel, plunge basin, readable dual-layer reservoir chamber, aquifer, evaporation, and rain), and validates the full hydrology probe chain (`water-arc.puck`).
- **Done when:** `puck test` on the full hydrology arc scenario agrees across `--reproduce` runs on all 12 milestone probes (`glacierAt`, `fallsAt`, `lakeAt`, `aquiferAt`, `riverAt`, `poolAt`, `totalAt`), and `world.counters` shows glacier re-carves confined to retreat-front tiles.
- **Touches:** `worlds/standard/water.puck`, `worlds/debug/water-arc.puck`, `worlds/debug/water-chain-tests.puck`, `worlds/debug/labs/`, `docs/game/art/caldera-water-pack/README.md`.
- **After:** 12, 13, 15, 16, bake-and-residency 8.

### 18. Full-arc water tour, visual acceptance, and pass-count/frame-bar budget
- **Delivers:** Executes `puck sweep --tour` across all five hydrology stages (`water.speed 60` under pinned exposure and `world.lockstep on`, Direct3D 12 across all 5 stages and Vulkan on stages 1 and 5, plus 8-frame presented bursts on moving water) and verifies every water pass counter and frame bar.
- **Done when:** On both the RTX 4070 and RTX 2060 at highest quality, worst presented frame <= 16.67 ms (60 FPS), the owner accepts every stage view's capture against `docs/game/art/caldera-water-pack/`, every presented burst's stream and falls pixels change from frame to frame, and water counts satisfy glass draws <= 8, glass texels <= 2x image, water mesh vertices <= 150,000, and combined spray+splash cost <= baseline cloud volume cost.
- **Touches:** `worlds/debug/labs/`, `SweepCommand`, `worlds/standard/water.puck`.
- **After:** 1, 17.

### 19. Image quality in motion and visible artifacts
- **Delivers:** The gallery, meadow and forecourt hold up to an ordinary viewer, still and moving: polished floors reflect without blocky white patches; ink draws only edges of visible surfaces; bright backgrounds leave no stepped halo around a silhouette; temporal history converges on a still view and leaves no ghost in motion; the avatar's shadow follows its shape without stripes; detail switches do not pop; metal reads as metal from every side; and the sky meets the ground without a hard band.
- **Done when:** On the RTX 4070 (Direct3D 12 and Vulkan), presented bursts of a walk, a run, a turn and a stop at the forecourt, meadow, painting wing and lift show none of these defects when each frame is viewed at full size and at 4x crops, with before and after pairs for the owner; a still view changes at most twice the temporal-off control's pixels by more than four luma levels over 16 presented frames; and no fix lowers a quality level.
- **Touches:** `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-resolve.comp.hlsl`, the `views-reflections`, `views-filter`, `surface` and composite passes, `SdfWorldShadows`, `SdfMeshPathBake`, `worlds/gallery/`.
- **After:** none.

### 20. RTX 4070 gallery frame bar
- **Delivers:** The `gallery` route holds its device's frame bar through structural pass work (specialize, cull, bound or split a kernel), with frame-thread hitches found and fixed at their source.
- **Done when:** On the RTX 4070 windowed at 2560x1440, `world.quality high`, the worst presented frame on the `gallery` route is <= 16.67 ms on Direct3D 12 and Vulkan, with a per-pass table of GPU milliseconds before and after and no visible quality loss against item 19's captures.
- **Touches:** `SdfWorldPasses`, `SdfWorldShadows`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/`, `worlds/standard/quality.puck`.
- **After:** none.

---

[Engine manual](../README.md) · [Bake and residency](bake-and-residency.md) · [Building in play](building-in-play.md) · [System unification](system-unification.md)
