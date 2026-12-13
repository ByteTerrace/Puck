# Bake and residency work list

This finite work list consolidates the remaining unbuilt work for job-system scheduling, field-algebra authoring features, mesh-bake throughput, streaming residency and GPU/CPU memory budgets, and managed allocation churn. Items are ordered for landing within five streams with explicit cross-stream dependencies by item number; delete this file when the last item lands.

## Stream 1: Job-system remainder

### 1. Async-build wait on pool workers
- **Delivers:** A pool worker waiting in `BackgroundBuild.WaitFinished` runs runnable `JobPool` foreground and background work while an asynchronous build's `JobSteps` continuation is pending, so a one-worker pool never deadlocks.
- **Done when:** `BackgroundBuildLawTests` passes a one-worker law where a pool job starts and awaits an asynchronous `BackgroundBuild` through `JobSteps.OnJobs` and finishes within `TestLiveness.Bound`.
- **Touches:** `BackgroundBuild`, `JobPool`, `BackgroundBuildLawTests`.
- **Size:** hours.
- **After:** none.

### 2. Bounded channel parking
- **Delivers:** `JobChannel` gates submission on outstanding-result capacity credits instead of parking settled jobs without bound in `m_parked`.
- **Done when:** A law in `JobPoolLawTests` submits multiple jobs to an unread capacity-1 `JobChannel` and asserts it holds at most 1 result and 0 unbounded parked entries.
- **Touches:** `JobChannel`, `JobPool`, `JobPoolLawTests`.
- **Size:** hours.
- **After:** none.

### 3. 40-seat crossing and multi-row silo determinism laws
- **Delivers:** Parallel tick determinism tests cover a 40-seat fixture straddling a world boundary and a multi-row silo fixture across worker counts.
- **Done when:** Both laws pass in `ParallelTickDeterminismLawTests` at no pool, 2 workers, and 4 workers, matching serial crossing logs and per-tick state hashes while the silo master step tracks its longest row.
- **Touches:** `ParallelTickDeterminismLawTests`, `WorldBoundaryScan`, `WorldSiloHost`.
- **Size:** days.
- **After:** none.

### 4. Zero-allocation 200-body tick law
- **Delivers:** A regression law pins steady-state managed allocation for the 200-body tick fixture at zero bytes per tick.
- **Done when:** A law in `ParallelTickDeterminismLawTests` asserts median per-tick managed allocation equals 0 B across the 200-body fixture.
- **Touches:** `ParallelTickDeterminismLawTests`, `WorldPopulation`.
- **Size:** hours.
- **After:** none.

### 5. Clean GPU teardown past deadline
- **Delivers:** GPU teardown that expires past `GpuTeardown.Deadline` retires in-flight GPU work without logging device-after-dispose errors on Direct3D 12 or Vulkan.
- **Done when:** A teardown-deadline law (or headless mid-bake teardown run exceeding `GpuTeardown.Deadline` on both Direct3D 12 and Vulkan) exits cleanly with 0 device-after-dispose lines on stderr.
- **Touches:** `GpuTeardown`, `DirectXDeviceContext`, `VulkanLogicalDevice`, `HostLoop`.
- **Size:** hours.
- **After:** none.

## Stream 2: Field-algebra features

### 6. Polyhedra creation primitive and reflection-chamber law
- **Delivers:** Exact convex polyhedra (`SdfPolyhedron`) ship as a creation primitive (`SdfSolidPrimitive`, unit-size law, collider decision, and `puck schema`), include dice and gem-cut data in `worlds/standard/`, and carry an in-repo exactness law over every reflection group's fundamental chamber.
- **Done when:** `puck schema --check` passes, `CreationShapeLaw` unit-size tests pass for every `SdfPolyhedron` variant, and a law in `SdfFieldBoundsLawTests` proves chamber exactness across all `SdfPolyhedron` groups within 1 ULP of Q48.16.
- **Touches:** `SdfSolidPrimitive`, `SdfSolidGeometry`, `SdfPolyhedron`, `SdfProgramBuilder`, `CreationShapeLaw`, `WorldColliderSet`, `SdfFieldBoundsLawTests`, `worlds/standard/`.
- **Size:** days.
- **After:** none.

### 7. Folds from evenly spaced union copies
- **Delivers:** A canonicalizer pass lowers provably evenly spaced copies under a hard union to a single shape with a linear or polar fold (`RepeatLimited`, `RepeatPolar`).
- **Done when:** Laws covering `CreationCanonicalizer` prove evenly spaced linear and polar copy unions lower to one folded shape with bit-identical `SdfFieldEvaluator` distances, while non-uniform or smooth-blended copies remain unlowered.
- **Touches:** `CreationCanonicalizer`, `SdfDomainOp`, `SdfFieldEvaluator`.
- **Size:** days.
- **After:** none.

### 8. Vulkan bake-kernel statistics and mesh-audit device check
- **Delivers:** Hardware verification confirms `sdf-mesh-bake` meets its Vulkan register and scratch limits with slope-carrying lane erosion and masked relief taps, and confirms clean baked meshes on glacier, relieved terrain, and stretched-shape exhibits.
- **Done when:** On the RTX 4070 under Vulkan, `puck kernel-statistics --kernel sdf-mesh-bake` reports <= 96 registers, 0 B private/local memory, and 0 B shared memory; and `puck mesh audit` reports 0 open edges, 0 non-manifold edges, and 0 flipped triangles on `worlds/debug/water-arc.puck`, `worlds/debug/labs/highland.puck`, and the `stretchedRow` exhibits in `worlds/gallery/shapes.puck`.
- **Touches:** `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-mesh-bake.comp.hlsl`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-mesh-bake-stage.hlsli`, `KernelStatisticsCommand`, `MeshCommand`.
- **Size:** hours.
- **After:** none.

### 9. Queen's crown polar-fold triangle quality
- **Delivers:** The standard chess queen's polar-folded crown matches or improves on the unfolded eight-sphere crown's folded-triangle count in CPU mesh baking.
- **Done when:** `puck mesh audit --cpu` on the queen prototype in `worlds/standard/games/chess/pieces.puck` reports <= 8 folded triangles (down from 33).
- **Touches:** `SdfFieldFormulas`, `SdfDualContouring`, `worlds/standard/games/chess/pieces.puck`.
- **Size:** hours.
- **After:** none.

## Stream 3: Bake throughput

### 10. Resumable whole-run bake actions, over-bound resumable stretches, and async store writes
- **Delivers:** Whole-run bake actions (`SdfSampledLattice.Plan`, `SdfSampledLattice.RefinePlanned`, `SdfSampledLattice.RefineNear`, `SdfMeshPathBake.ChooseSurface`, `SdfContour.Finished`, `SdfMeshPathBake.DecideMaterials`, crease projection, sheet revisit, `SdfMesh` construction check, cluster sort, and checkpoint/sample reads) and over-bound resumable stretches (`SdfContourExtraction` vertex-placement setup, `SdfLatticeSteps`, `SdfMeshPathBake.BoundsDescent`, and `SdfMeshPathBake.CompleteFrom` continuations) yield within the 2 ms unit bound, finished-mesh writes (`SdfMeshLibrary.Store`, `SdfMeshStore.Write`) move onto the store's async writer, and shared-load waiters re-queue off the pool.
- **Done when:** On a cold `worlds/official/official.puck` bake on the RTX 4070, `bake-work` reports <= 1% units over bound (down from 8–9%) and `JobOwner.LongestUnit` <= 50 ms (down from 3.1 s), with bit-identical `puck mesh replay-bake` output.
- **Touches:** `SdfMeshPathBake`, `SdfSampledLattice`, `SdfContourExtraction`, `SdfDualContouring`, `SdfMeshLibrary`, `SdfMeshStore`, `SdfMeshBakeReport`.
- **Size:** days.
- **After:** none.

### 11. Coarse-level skipping in the sparse final lattice
- **Delivers:** `SdfSampledLattice.Plan` applies the sub-cell second-difference surface-crossing test at plan time to coarse region cells within half a diagonal so uncrossed cells skip refinement while thin, multi-patch, and glyph-bound cells stay dense.
- **Done when:** Laws in `Puck.SignedDistance.Tests` prove 0 missed surface crossings against dense refinement, and a cold `worlds/debug/debug.puck` bake on the RTX 4070 cuts refined fine samples by >= 25% with 0 `puck mesh audit` regressions.
- **Touches:** `SdfSampledLattice`, `SdfMeshPathBake`.
- **Size:** days.
- **After:** 10.

### 12. Graded lattice splits and surface-proportional gap transition rings
- **Delivers:** `SdfSampledLattice.Plan` serves every region at the best shared split before spending remaining `SdfSampledLattice.MaxFineSamples` budget on finer regions (gaps first), and contours gap transition rings in work proportional to crossed surface instead of rejecting splits at the flat `SdfSampledLattice.MaxGapContourCells` cap.
- **Done when:** Laws in `Puck.SignedDistance.Tests` prove a small gap reaches its requested spacing beside coarser neighbors without hitting `SdfSampledLattice.MaxGapContourCells` and produces 0 open or non-manifold edges in `puck mesh audit`.
- **Touches:** `SdfSampledLattice`, `SdfDualContouring`.
- **Size:** days.
- **After:** 11.

### 13. Certified skipping in the main bake
- **Delivers:** Per-vertex field certification from `SdfMeshPathBake.TryCertified` extends from field levels into the main bake's refinement and crossing stages, skipping GPU samples where coarser certified bounds prove the surface cannot enter.
- **Done when:** A law proves matching topology and <= 0.1 mm surface deviation against uncertified baking, and a cold `worlds/debug/debug.puck` bake on the RTX 4070 cuts total GPU bake samples by >= 15% with 0 `puck mesh audit` open or uncovered-surface errors.
- **Touches:** `SdfMeshPathBake`, `SdfSampledLattice`.
- **Size:** days.
- **After:** 11.

### 14. GPU crossing selection and dual contouring
- **Delivers:** Moves surface-row crossing selection (`Crossings` stage) and dual contouring (`Contour` stage) onto GPU compute kernels, keeping CPU `SdfDualContouring` as the `puck mesh replay-bake` oracle. Condition holds today (`crossings` + `contour` exceed 50% of bake stage CPU seconds and `worlds/debug/debug.puck` cold bake stands at 71 s vs the 60 s bar on the RTX 4070); close without implementing GPU contouring only if items 10–13 bring `puck bench startup worlds/debug --bake` to <= 60 s on both backends and `crossings` + `contour` below 50% of stage CPU seconds.
- **Done when:** `puck bench startup worlds/debug --bake` finishes in <= 60 s on the RTX 4070 on both Direct3D 12 and Vulkan, and `puck mesh audit` confirms 0 open or non-manifold edges matching the CPU oracle within 0.1 mm.
- **Touches:** `SdfMeshPathBake`, `SdfSampledLattice`, `SdfDualContouring`, `SdfKernelSet`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-mesh-bake-surface.comp.hlsl`.
- **Size:** days.
- **After:** 10, 11, 12, 13.

## Stream 4: Residency

### 15. Step 3 GPU servicing, workspace/staging reservation, and D3D12 budget-coarsening check
- **Delivers:** Process-wide bake and scene-build workspaces reserve under one workspace class sized by landing rate, `SdfResidencySelector.RegionStagingOwner` reserves staging with the flush that sizes it, and Direct3D 12 coarsens via `detail-bias` instead of refusing meshes under small device budgets.
- **Done when:** On the RTX 4070 (Direct3D 12 and Vulkan) at `world.target 10` and `world.target 5` from a cold store, `world.residency` reads `gpu-charged` over wall time >= `SdfGpuWork.GpuShare`, rising `services` and `service-jobs`, and `lease-waits=0`, `clamped=0`, `floored=0`; and stepping `host.memory budget device` down at the meadow on RTX 4070 (Direct3D 12 and Vulkan) and on the RTX 2060 warm player build settles with `over-limit=0B`, `region-refused=0`, and the lake drawn from `glacier`.
- **Touches:** `MemoryAccount`, `SdfResidencySelector`, `SdfResidencyGrant`, `SdfGpuWork`, `SdfGpuWorkBudget`, `SdfMeshRegionStore`, `SdfMeshPathBake`.
- **Size:** days.
- **After:** none.

### 16. Step 5a: Admissible floors, outward offset past the floor, and windowed/deferred floor planning
- **Delivers:** Windowed residencies plan only at their windows' demand; rungs past the floor apply an outward half-diagonal contour offset (`SdfMeshPathBake.ContourLevel`) so thin features survive; a display-tolerance coverage check (`SdfMeshTraceJudge`) promotes floors that vanish or miss coverage (with first-time `SdfMeshTraceJudge.Admits` cut below 1 s per pair); out-of-view, library-loaded, and replanned floors bake behind the demanded set; `world.residency` counts `floor not ready`, `floor bake failed`, and `floor evicted` apart and resets `resident` counts and `all-resident` stamps on device loss; and unpredicted cold cuts hold the last complete scene or authored fallback without holes.
- **Done when:** Laws verify coverage promotion, deferred out-of-view floors, separate floor counters, and device-loss reset; `SdfMeshTraceJudge.Admits` completes in <= 1 s per pair on the RTX 4070; and captures across `worlds/debug/debug.puck` stops (hero spawn, gallery plaques and glass, skinned bodies at motion extremes, valley-to-gallery walk) show 0 holes and 0 vanished thin parts.
- **Touches:** `SdfMeshPathBake`, `SdfMeshTraceJudge`, `SdfMeshLibrary`, `SdfMeshTier`, `SdfWorldResidency`.
- **Size:** days.
- **After:** 15.

### 17. Step 5b: Priority eviction across residencies, pressure rungs 4–7, and in-device relocation
- **Delivers:** Placed elastic detail evicts in `SdfResidencySelector` priority order (lowest first, letting fixed shader-pipeline replacements displace elastic bytes); `SdfWorldTables` sheds draw rows by distance and priority rather than list tail (`draws-shed`); pressure rungs 4–7 release unobserved worlds, drop observed windows to fallback (smallest display pixels first, never the occupied world), draw in occupied reach and haze (never nearer than interaction reach), and print shortfalls past device minimums; and kept meshes relocate via in-device GPU copy without host re-upload (`owed` flat, draws live).
- **Done when:** Laws verify priority eviction, fixed-over-elastic displacement, distance-ordered `draws-shed`, rungs 4–7, and zero-bus-byte relocation; and on the RTX 4070 under a lowered device budget with fixed demand, `retiers` stays flat while evictions rise, `owed` does not rise during relocation, and 0 draws drop out of the frame.
- **Touches:** `SdfResidencySelector`, `SdfMeshRegionArena`, `SdfMeshRegionStore`, `SdfWorldTables`, `SdfWorldPasses`, `SdfWorldResidency`.
- **Size:** days.
- **After:** 16.

### 18. Step 4a: Demand-driven staging, consumer minimums, and removal of hidden arrival renders
- **Delivers:** Any residency that owes work (arriving meshes, pending binding revision, or pending program/table upload) stages under the shared background budget without rendering a hidden view; consumer minimums (predicted arrival, out-of-view emitting screen, picking, lighting trace) are served ahead of pixel-share quality; `WorldViewGraphHost.ReserveArrivals` and `WorldPortalVisibility.ArrivalShare` are deleted; `WorldScreenBinder.FilmHomeViews` skips unread boot-world sessions; `world.wait residency` waits on every held residency's admitted demand and lists unloaded worlds apart; and upkeep counts quiet polls separately from trims and deferred cold shader reloads.
- **Done when:** Laws and a `worlds/gallery/gallery.puck` painting-wing run on the RTX 4070 report `owed=0`, `unbound=0`, `late-stagings=0`, 0 hidden arrival renders scheduled across out-of-sight portals, chained portals, and rate-held views, 0 added captures or filmed views from extra unread residencies or sessions, and `world.wait residency` returning cleanly once bakes finish.
- **Touches:** `SdfWorldResidency`, `SdfWorldPasses`, `WorldViewGraphHost`, `WorldPortalVisibility`, `WorldScreenBinder`, `RenderGraphRuntime`, `SdfResidencySelector`.
- **Size:** days.
- **After:** 15.

### 19. Step 4b: Same-frame capture closure, read-only portal occlusion, catch-up, and disclosure enforcement
- **Delivers:** `RenderGraphRuntimeNode.ProduceFrame` and `WorldViewGraphHost.RootFilmedViews` seal after root camera placement and close same-frame producer discovery (`WorldScreenBinder.FitNestedCameraSkies`) to fixed point; `SdfWorldPasses.PortalOccluded` reads completed occlusion evidence without preparing residencies mid-capture; skipped residencies catch up by input kind (time seek, distance-accumulated `WorldGaitDrivers`, exposure reset on return); camera-sample and occlusion history key by view identity and binding generation; and disclosure is enforced on every bind and async GPU job install.
- **Done when:** Laws verify first-turn filming-camera discovery, sky-screen discovery during pending graph replacement, distance-exact out-and-back gait catch-up, generation-guarded exposure and occlusion readbacks across slot reuse, and 0 forbidden frames or lighting installed after disclosure narrowing or revocation.
- **Touches:** `RenderGraphRuntime`, `RenderGraphRuntimeNode`, `WorldViewGraphHost`, `WorldScreenBinder`, `SdfWorldPasses`, `WorldSessionFrameSource`, `WorldGaitDrivers`, `SdfViewExposures`, `WorldDisclosureImages`.
- **Size:** days.
- **After:** 18.

### 20. Step 4c: Fitted window slivers, nested-view quality transitions, and standing still feeds
- **Delivers:** `WorldWindowFrustumFit.TryFitWindow` clips each window's image to its visible screen sliver snapped to a glass-fixed grid and publishes crop, projection, and opening mapping together for sharing, picking, and near-plane crossing; `WorldNestedViewQuality` thresholds align to extent steps with smooth probe transitions and memory-refusal fallback keeping the standing graph; and named still feeds stand with zero redundant renders once settled.
- **Done when:** Laws verify multi-viewer sliver crops, edge-mark picks across the near plane, memory-refused quality-change retention, and 0 renders on a settled still feed (waking on external frame, exposure change, or re-converging lighting); and `worlds/gallery/gallery.puck` captures match root views through full-size portals and cameras on Direct3D 12 and Vulkan.
- **Touches:** `WorldWindowFrustumFit`, `WorldPortalVisibility`, `WorldRenderSettings`, `WorldNestedViewQuality`, `RenderGraphRuntime`.
- **Size:** days.
- **After:** 19.

### 21. Step 7a: Page-only residency admission (M2), sparse arena placement (M5), and lease/coverage fixes
- **Delivers:** `SdfResidencyGrant.ReserveGrowth` reserves only newly required sparse pages under per-region child owners while `GpuMemoryPool` admits net physical block slack once; `SdfMeshRegionArena` packs sparse regions only on unsatisfied contiguous ranges or address exhaustion (never free-word density); `GpuRegion.StageOwed` tracks exact host-word coverage across disjoint remapped writes; and `GpuBufferPages.Lease` validates revisions without rescanning pages on unrelated revisions.
- **Done when:** Laws covering shared-block multi-residency growth, overlapping pages, cancellation, new-block refusal, disjoint remapped writes, and revision-aware leases pass with held plus promised matching `MemoryAccount` and mapped plus slack matching pool blocks to the byte.
- **Touches:** `SdfResidencyGrant`, `SdfResidencySelector`, `GpuMemoryPool`, `SdfMeshRegionArena`, `GpuRegion`, `GpuBufferPages`.
- **Size:** days.
- **After:** 15.

### 22. Step 7b: Physical sparse-page compaction (M6) and Vulkan accessing-stage bind waits (L3)
- **Delivers:** A pre-admitted single-page scratch buffer compacts fragmented sparse blocks in place—queue-sealing readers without unpublishing mesh rows, copying out, rebinding unchanged virtual addresses into existing holes, copying back, restoring reader barriers, and freeing emptied blocks through `GpuMemoryPool.Trim` with zero new device allocation—and Vulkan waits on sparse binds at the first accessing stage (transfer or compute) instead of all commands.
- **Done when:** Laws with delayed readers, deferred batches, fragmented blocks, and device loss pass showing readback-verified words at unchanged addresses, 0 new device allocations during trim or compaction, 0 kept empty blocks after relief, and explicit obstruction reporting when workspace or live tails prevent release.
- **Touches:** `GpuMappedBuffer`, `DirectXGpuMappedBuffer`, `VulkanGpuMappedBuffer`, `GpuMemoryPool`, `GpuDeviceRetirement`, `GpuRegion`.
- **Size:** days.
- **After:** 21.

### 23. Step 7c: Sparse backing hardware qualification and L2 driver-overhead reservation
- **Delivers:** Sparse mapped backing is hardware-qualified on Direct3D 12 and Vulkan (verifying page alignment, separate binding queue, enhanced-barrier physical reuse, ray-query BLAS reads over sparse mesh regions, and measured L2 per-virtual-page driver overhead reserved in the workspace class).
- **Done when:** On the RTX 4070 (Direct3D 12 and Vulkan), the RTX 2060 warm player build (Direct3D 12 and Vulkan), and the Steam Deck (SteamOS RADV), the full-pool two-half budget-drop check passes: the releasable half lowers ledger held native bytes after fences with 0 new device allocations and 0 kept empty blocks, the obstructed half accounts for every pinned byte, `world.rows check on` is clean, and captures show 0 holes.
- **Touches:** `DirectXGpuMappedBuffer`, `VulkanGpuMappedBuffer`, `VulkanLogicalDevice`, `DirectXHeapArena`, `VulkanMemoryArena`, `GpuMemoryPool`, `SdfMeshRegionStore`.
- **Size:** days.
- **After:** 17, 22.

### 24. Step 9a: Lighting as a demand class, GPU probe placement, probe-cache compaction, and bounded byte ownership
- **Delivers:** `SdfMeshIrradiance` reads demand points directly from `SdfResidencySelector`, sizes and allocates volume levels on demand ahead of first sight, moves probe placement (`SdfMeshIrradianceScene.TryNearestSurface`), depth classification (`SdfMeshProbeDepth`), and diagnostics onto the GPU trace, compacts sparse probe-cache block survivors, accounts `SdfMeshTraceBottoms` and `SdfMeshIrradianceScene.EstimateGpuWords` once under `SdfLightingHold` and `SdfMeshProbeScenes`, counts faulted exports in `SdfMeshProbeScenes`, and integrates lighting-floor debt and trace-scene rebuilds into `world.wait residency`.
- **Done when:** GPU placement matches CPU placement probe-for-probe within 1 cm; after a `worlds/gallery/gallery.puck` tour on the RTX 4070, `probe-cache-blocks` payload overhead is <= 1.25x live probe bytes; retiering judge-admitted floors triggers 0 trace-scene rebuilds; and windowed wall-removal and draw-move stills match full retrace within capture noise (adding probe-spacing trace tier B only if `SdfMeshTraceJudge` declines > 10% of static floors).
- **Touches:** `SdfMeshIrradiance`, `SdfMeshIrradianceScene`, `SdfMeshProbeDepth`, `SdfMeshProbeGpuWork`, `SdfMeshProbeScenes`, `SdfMeshTraceBottoms`, `SdfLightingHold`, `SdfMeshTraceJudge`.
- **Size:** days.
- **After:** 16, 18.

### 25. Step 9b: Lighting overlay, single-content residency sharing, and RTX 2060 device-bar fit
- **Delivers:** Residencies with equal static scene keys and lighting inputs share one irradiance table (`trace-hits-device-bytes=0` on followers); duplicate content instances (including `sky$moon` and `routed$6~global4~moon`) share one residency via table overlays; resolve (`SdfWorldPackage.HistoryWindowWords` / `SDF_TEMPORAL_PERIOD`) compiles per temporal period for a shorter RTX 2060 window; and fixed shadow layers, screen-size targets, and `SdfLightingHold`'s coarsest rung fit within device bars.
- **Done when:** On `worlds/debug/debug.puck` on the RTX 4070, `world.residency` lists 1 residency per distinct content with device memory <= 8192 MiB; and on the RTX 2060 warm player build (Vulkan, 1920x1080) over the `gallery` route, peak device memory stays <= 4608 MiB and loop 2 frame rate is >= 95% of loop 1.
- **Touches:** `SdfMeshIrradiance`, `SdfWorldResidency`, `WorldFramePresenter`, `SdfLightingHold`, `SdfWorldPackage`, `SdfWorldShadows`, `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-resolve.comp.hlsl`, `worlds/standard/quality.puck`.
- **Size:** days.
- **After:** 24.

### 26. Step 6: Evictable CPU copies, deferred restore on workspace refusal, and CPU trace-hierarchy removal
- **Delivers:** `SdfMeshLibrary` charges cached-only payloads to `MemoryCategory.Cached` while keeping claimed payloads findable with 0 duplicate decodes; `SdfMesh` restore defers and retries on `SdfMeshStore.WorkspaceRefusal` instead of ending lost and rebaking; `WorldDefinitionFileSource.ForgetComposedDocuments` releases post-boot composed documents (`WorldComposedDocument`) where no reload reads them; `SdfMeshIrradianceScene` frees its CPU hierarchy and traced-level copies; and frame-thread readers never block on restores.
- **Done when:** A cold `worlds/debug/debug.puck` boot beside a solution build logs 0 `[sdf.mesh-bake] lost` lines; across turns, relocations, second-residency landings, and device loss, duplicate payload count equals 0 and frame-thread restore waits equal 0; and settled physical native bytes track `region-named` without holding a CPU trace-scene hierarchy.
- **Touches:** `SdfMesh`, `src/Puck.SdfVm/SdfMesh.Restore.cs`, `SdfMeshLibrary`, `SdfMeshStore`, `SdfMeshIrradianceScene`, `WorldDefinitionFileSource`.
- **Size:** days.
- **After:** 17, 24.

### 27. Step 8: Observed-use feedback from `SdfMeshOcclusion` into `SdfMeshPathBake.Retier`
- **Delivers:** Per-phase GPU selection marks from `SdfMeshOcclusion` (read via `SdfWorldTables.ObserveSelectionMarks` and `RenderGraphSlotResults`, keyed by row generation and table epoch, carrying consumer class) split wanted detail into observed (used or within near eye reach) and speculative (unused past grace, admitted only into spare past observed demand, evicted first, and gated on re-admission by doubling `SdfMeshTier.BiasQuietFrames`).
- **Done when:** Laws prove stale or dropped batches classify as unknown (never unused) and evicted speculative detail does not thrash; and on the RTX 4070 at the meadow under a lowered device budget, `detail-bias` drops by >= 1 half-rung versus before Step 8 with 0 eviction/re-request loops across a half turn.
- **Touches:** `SdfMeshOcclusion`, `SdfWorldTables`, `RenderGraphSlotResults`, `SdfResidencySelector`, `SdfMeshPathBake`, `SdfMeshTier`.
- **Size:** days.
- **After:** 17.

### 28. Step 10a: Predicted portal arrival, residency areas, velocity lookahead, and Ambertide distance bound
- **Delivers:** Predicted portal arrival (prototyped on paintings with unstored destination and marker, carrying matching lighting without advancing simulation), velocity-led lookahead demand with wake lead for parked worlds and turn-away cancellation, authored residency areas (occupied floors first, unoccupied evicting first), and distance-bounded residency on `worlds/concept/ambertide/ambertide.puck` bounding parked-reserve mesh tiers at strategy-camera distance.
- **Done when:** On the controlled paintings walk on the RTX 4070, crossing slowest frame <= 16.67 ms and <= approach slowest frame, the destination marker is complete on the crossing frame, and unused predicted bytes free within 10 s of turning away; and Ambertide's running match mesh region drops from ~940 MB to <= 450 MB on the Steam Machine.
- **Touches:** `WorldPortalReach`, `SdfMeshDemand`, `SdfResidencySelector`, `SdfWorldResidency`, `worlds/concept/ambertide/ambertide.puck`.
- **Size:** days.
- **After:** 18, 24, 27.

### 29. Step 10b: Terrain source-tile seam verification, routed moon residency, and full seam-walk acceptance
- **Delivers:** Terrain source tiles (`WorldPlacementStamper.SourceTilesOf`) reach authored 1.56 m relief spacing cleanly across the valley/north-west wall with verified mixed-tier seams; routed moon residency (`worlds/moon/moon.puck`) runs on the unified area/tier pipeline; and the benchmark crossing route drives free-flight and mixed-sound recording across all three crossings.
- **Done when:** `puck mesh audit` reads 0 open and 0 non-manifold edges on all source-tile tiers with 0 rim or flight border cracks under mixed neighbor tiers; and the full seam walk (forecourt-to-gallery, painting-to-garden/routed world, gallery lift at walk, run, dash, and free flight) on the RTX 4070 (Direct3D 12 and Vulkan) and RTX 2060 warm player build passes with worst frame <= 16.67 ms, `steps.shed=0`, every residency degradation counter equal to 0, held plus reserved within device bars (4070: 8192 MiB host and device; 2060: 6144 MiB host and 4608 MiB device), 0 audio cuts or restarts, 0 dropped controls, and 0 visual seams against settled captures.
- **Touches:** `WorldPlacementStamper`, `SdfWorldResidency`, `WorldBenchmarks`, `worlds/moon/moon.puck`, `worlds/debug/debug.puck`.
- **Size:** days.
- **After:** 12, 20, 23, 25, 26, 28.

## Stream 5: Allocation and churn

### 30. Rule compilation and epoch-tick dataflow allocation
- **Delivers:** Fresh-build rule compilation cuts temporary allocations beneath `RuleCompiler.CompilePlaced` and `RuleDataflow.WalkExpression`, and epoch-moving ticks reuse unchanged rule dataflow and sweep-set bindings instead of re-walking every rule.
- **Done when:** `puck host allocations` on a fresh build of `worlds/official/official.puck` reports `RuleCompiler.CompilePlaced` plus `RuleDataflow.WalkExpression` <= 500 MiB (down from ~3.6 GiB), and a law asserts an epoch-moving tick re-walks 0 unchanged rules.
- **Touches:** `RuleCompiler`, `RuleDataflow`, `WorldRuleHost`.
- **Size:** days.
- **After:** none.

### 31. Incremental collider-set, presentation-manifest, shading-edit, and relight installs
- **Delivers:** `WorldColliderSet.Build` and `WorldPresentationManifest.Builder` update incrementally over rows moved by a definition install; `WorldPrototype.DiffersInShadingAlone` avoids normalizing and copying every shape; `WorldSessionSceneEmitter.ResolveCamera` avoids installing a whole `WorldStateMirror` on first portal follow; and `SdfMeshIrradiance.BeginRelightGpu` stops doubling batch input rows per volume.
- **Done when:** On the RTX 4070 running `puck benchmark --headless --route gallery`, lift-step allocation drops from 10–12 MB to <= 1 MB per step, worst step stays <= 20 ms, and GC pauses >= 20 ms equal 0 across the route.
- **Touches:** `WorldColliderSet`, `WorldPresentationManifest`, `WorldPrototype`, `WorldSessionSceneEmitter`, `SdfMeshIrradiance`.
- **Size:** days.
- **After:** none.

### 32. LOH elimination, owned native storage for derived products, and streaming JSON serialization
- **Delivers:** `SdfFieldEvaluator` side data (including `WorldQueryField.PartOf` and `WorldCameraClearance`) moves to reference-free native tables (`OwnedBuffer`) guarded by `ReaderEpochs` on `WorldClient.StaticField`; `SdfMeshPlanarMerge.Merge`, `SdfMeshCollapse.Levels`, `SdfMeshChunks.Bake`, and `SdfMeshCluster.Build` write directly into `SdfMeshStorage` with per-place tables and stage outputs charged to each bake group's `MemoryAccount` peak; and `CanonicalJsonDocument.SerializeCompact`, `CreationDocumentJsonConverter.Write`, and `CreationDocumentJson.Read` stream without growing multi-megabyte byte arrays or pinning 2–64 MiB `ArrayPool` buffers.
- **Done when:** On the RTX 2060 warm player build over the `gallery` route, host memory stays <= 6144 MiB, `puck host heap` reports live large objects within 20% of committed LOH bytes across repeated loops, `sdf.mesh-cache` `loads-declined=0`, and `world.reload` serialization allocates <= 50 MiB (down from ~520 MiB).
- **Touches:** `SdfFieldEvaluator`, `WorldQueryField`, `WorldClient`, `WorldCameraClearance`, `ReaderEpochs`, `SdfMeshStorage`, `SdfMeshPlanarMerge`, `SdfMeshCollapse`, `SdfMeshChunks`, `SdfMeshCluster`, `MemoryAccount`, `CanonicalJsonDocument`, `CreationDocumentJsonConverter`, `CreationDocumentJson`.
- **Size:** days.
- **After:** 26.

### 33. Native allocator slack and arrival-window managed churn (Step 11 closure)
- **Delivers:** `MimallocAllocator` resident slack is bounded (giving mesh payloads and irradiance volumes dedicated heaps if live blocks pin empty pages), `WorldSnapshotStorage` cell columns have an owner row, and remaining per-frame and arrival-window managed garbage identified by `gc-verbose` and `puck host allocations` is eliminated.
- **Done when:** On both the RTX 4070 (`worlds/official/official.puck` `gallery-quick`) and the RTX 2060 warm player build (`gallery`), `host.memory` native residual stays <= 10% of named native owners, arrival-window GC pauses >= 20 ms equal 0, and settled non-bake frame-thread allocation stays <= 10 KB per frame.
- **Touches:** `MimallocAllocator`, `MemoryAccount`, `WorldSnapshotStorage`.
- **Size:** days.
- **After:** 30, 31, 32.
