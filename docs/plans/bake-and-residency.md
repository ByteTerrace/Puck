# Bake and residency work list

This finite work list consolidates the remaining unbuilt work for job-system scheduling, field-algebra authoring features, mesh-bake throughput, streaming residency and GPU/CPU memory budgets, and managed allocation churn. Items are ordered for landing within five streams with explicit cross-stream dependencies by item number. An item's number is its name: a landed item's section goes, and the rest keep theirs. Delete this file when the last item lands.

## Stream 1: Job-system remainder

### 3. 40-seat crossing and multi-row silo determinism laws
- **Delivers:** Parallel tick determinism tests cover a 40-seat fixture straddling a world boundary and a multi-row silo fixture across worker counts.
- **Done when:** Both laws pass in `ParallelTickDeterminismLawTests` at no pool, 2 workers, and 4 workers, matching serial crossing logs and per-tick state hashes while the silo master step tracks its longest row.
- **Touches:** `ParallelTickDeterminismLawTests`, `WorldBoundaryScan`, `WorldSiloHost`.
- **After:** none.

## Stream 2: Field-algebra features

### 8. Finish the highland mesh audit on Vulkan

The RTX 4070 at `3e108dd835` meets the Vulkan kernel limits. Water-arc and all twelve stretched exhibits pass. The Vulkan audit of [highland](../../worlds/debug/labs/highland.puck) covers 358 groups with 15 unstored. It reports 0 open edges, 0 non-manifold edges, 1,442 flipped triangles and one uncovered sample. The largest cluster is `highland-rim-far-3` shape `b80f70d7` at tier 10 with 253 flips. The uncovered sample is on `highland-rim-7` shape `ab039011` at tier 8. Verify zero open edges, non-manifold edges and flips on the stored terrain with full coverage.

## Stream 3: Bake throughput

### 11. Coarse-level skipping in the sparse final lattice

The dense crossing law passes. In the RTX 4070 Direct3D 12 cold debug bake, the control disables the clear-cell return in `CurvedSplit`. With skipping enabled the two residencies refined 3.51% fewer cells, but total fine samples rose from 186,877,798 to 188,072,317, up 0.64%. The counters at bake completion rose from 178,139,755 to 179,948,077. Thin-sheet and gap samples grew by more than the savings in regional detail.

Both audits matched all 1,390 audited groups by geometry and tier. Five groups gained flips even though total flips fell from 11,948 to 11,817 and uncovered crossings fell from 189 to 186. The builds also differ in contour and vertex-grid work. The remaining target is at least 25% fewer fine samples and zero per-group audit regressions, with no missed crossings.

- **After:** none.

### 13. Certified skipping in the main bake

The uncertified comparison passes the topology and 0.1 mm position law. On the RTX 4070 Vulkan cold debug bake the control disables fine, gradient and slab certificates. The control evaluated 861,710,285 field rows. Enabling certificates on the same base reduced the total to 730,233,096, down 15.26%. With GPU fan checks integrated, the total was 876,304,581, up 1.69% against the control. The completion reports include 134,397,006 fan queries. Count these evaluations when checking the 15% total reduction.

The integrated Vulkan audit had zero open edges and 184 uncovered crossings. Keep the law and verify zero open edges and uncovered crossings alongside the total GPU sample target.

- **After:** 11.

### 14. Cold bake time and GPU contour comparison on the RTX 4070 and RTX 2060

The GPU crossing and contour path uses the CPU contour as its replay oracle. Keep the 0.1 mm oracle bound. For each device, measure both Direct3D 12 and Vulkan. The targets are 60 s cold and less than 50% of stage CPU in crossings and contour together.

The RTX 4070 cold debug bake under `puck bench startup worlds/debug --bake` took 350.236 s on Direct3D 12 and 512.656 s on Vulkan. Crossings and contour used 27.78% and 28.63% of stage CPU. Both audits had zero open and non-manifold edges. Timed crossing and contour kernels across the debug and moon completion reports totalled 0.980 s on Direct3D 12 and 1.150 s on Vulkan. GPU field work and indirect lighting have separate counters.

On the RTX 2060, compare the same [official world](../../worlds/official/official.puck) at 1920 × 1080 with the `rtx2060` profile, a writable empty store and a published player with SPIR-V. The Vulkan baseline finished in 1,373.6 s. With the GPU packet changes it was still running at 4,497 s with 1,205 of 1,424 groups landed, 218 baking and three first details owed. Device use was 99% with two jobs in flight. Capture the Direct3D 12 comparison and identify the regression on both backends. Compare GPU time at matched progress for the crossing and contour kernels, field queries including fan checks, GI trace, relight and structure builds, and the remaining frame passes. Admission wait sums across waiting jobs. Lighting overdue measures age. Neither measures GPU service time.

- **After:** 11, 13.

## Stream 4: Residency

### 20. Step 4c: Fitted window slivers, nested-view quality transitions, and standing still feeds
- **Delivers:** `WorldWindowFrustumFit.TryFitWindow` clips each window's image to its visible screen sliver snapped to a glass-fixed grid and publishes crop, projection, and opening mapping together for sharing, picking, and near-plane crossing; `WorldNestedViewQuality` thresholds align to extent steps with smooth probe transitions and memory-refusal fallback keeping the standing graph; and named still feeds stand with zero redundant renders once settled.
- **Done when:** Laws verify multi-viewer sliver crops, edge-mark picks across the near plane, memory-refused quality-change retention, and 0 renders on a settled still feed (waking on external frame, exposure change, or re-converging lighting); and `worlds/gallery/gallery.puck` captures match root views through full-size portals and cameras on Direct3D 12 and Vulkan.
- **Touches:** `WorldWindowFrustumFit`, `WorldPortalVisibility`, `WorldRenderSettings`, `WorldNestedViewQuality`, `RenderGraphRuntime`.
- **After:** none.

### 23. Step 7c: Sparse backing hardware qualification and L2 driver-overhead reservation
- **Delivers:** Sparse mapped backing is hardware-qualified on Direct3D 12 and Vulkan (verifying page alignment, separate binding queue, enhanced-barrier physical reuse, ray-query BLAS reads over sparse mesh regions, and measured L2 per-virtual-page driver overhead reserved in the workspace class).
- **Done when:** On the RTX 4070 (Direct3D 12 and Vulkan) and the RTX 2060 warm player build (Direct3D 12 and Vulkan), the full-pool two-half budget-drop check passes: the releasable half lowers ledger held native bytes after fences with 0 new device allocations and 0 kept empty blocks, the obstructed half accounts for every pinned byte, `world.rows check on` is clean, and captures show 0 holes.
- **Touches:** `DirectXGpuMappedBuffer`, `VulkanGpuMappedBuffer`, `VulkanLogicalDevice`, `DirectXHeapArena`, `VulkanMemoryArena`, `GpuMemoryPool`, `SdfMeshRegionStore`.
- **After:** none.

### 28. Step 10a: Predicted portal arrival, residency areas, velocity lookahead, and Ambertide distance bound
- **Delivers:** Predicted portal arrival (prototyped on paintings with unstored destination and marker, carrying matching lighting without advancing simulation), velocity-led lookahead demand with wake lead for parked worlds and turn-away cancellation, authored residency areas (occupied floors first, unoccupied evicting first), and distance-bounded residency on `worlds/concept/ambertide/ambertide.puck` bounding parked-reserve mesh tiers at strategy-camera distance.
- **Done when:** On the controlled paintings walk on the RTX 4070, crossing slowest frame <= 16.67 ms and <= approach slowest frame, the destination marker is complete on the crossing frame, and unused predicted bytes free within 10 s of turning away; and Ambertide's running match mesh region drops from ~940 MB to <= 450 MB on the Steam Machine.
- **Touches:** `WorldPortalReach`, `SdfMeshDemand`, `SdfResidencySelector`, `SdfWorldResidency`, `worlds/concept/ambertide/ambertide.puck`.
- **After:** none.

### 29. Step 10b: Terrain source-tile seam verification, routed moon residency, and full seam-walk acceptance
- **Delivers:** Terrain source tiles (`WorldPlacementStamper.SourceTilesOf`) reach authored 1.56 m relief spacing cleanly across the valley/north-west wall with verified mixed-tier seams; routed moon residency (`worlds/moon/moon.puck`) runs on the unified area/tier pipeline; and the benchmark crossing route drives free-flight and mixed-sound recording across all three crossings.
- **Done when:** `puck mesh audit` reads 0 open and 0 non-manifold edges on all source-tile tiers with 0 rim or flight border cracks under mixed neighbor tiers; and the full seam walk (forecourt-to-gallery, painting-to-garden/routed world, gallery lift at walk, run, dash, and free flight) on the RTX 4070 (Direct3D 12 and Vulkan) and RTX 2060 warm player build passes with worst frame <= 16.67 ms, `steps.shed=0`, every residency degradation counter equal to 0, held plus reserved within device bars (4070: 8192 MiB host and device; 2060: 6144 MiB host and 4608 MiB device), 0 audio cuts or restarts, 0 dropped controls, 0 visual seams against settled captures, and `world.nesting`, `world.residency`, `host.memory owners`, plus `world.wait residency` confirming a seat, window, and full-scene sky with equivalent delivery share one routed destination.
- **Touches:** `WorldPlacementStamper`, `SdfWorldResidency`, `WorldBenchmarks`, `worlds/moon/moon.puck`, `worlds/debug/debug.puck`.
- **After:** 20, 23, 28.

### 34. Parked text-bearing routed world across two kernel reloads
- **Delivers:** A parked text-bearing routed world adopts two successive kernel reloads on wake, rebinds its glyph atlas, and draws current geometry and kernel generations.
- **Done when:** On the RTX 4070 (Direct3D 12 and Vulkan), parking a text-bearing routed world (`world.residency`), applying two kernel reloads, reopening, checking `world.shaders.status`, and waiting on `world.wait residency` captures the same text with current generations and 0 glyph faults.
- **Touches:** `SdfWorldResidency`, `SdfWorldTables`, `WorldTextCatalog`, `WorldScreenBinder`.
- **After:** none.

### 36. Windowed Vulkan portal replacement, reopening, and shutdown diagnostics
- **Delivers:** Windowed Vulkan GPU resource diagnostics confirm zero leaks or validation errors across gallery portal exhibit replacement, reopening, and clean shutdown.
- **Done when:** On the RTX 4070 windowed Vulkan build after settling gallery portal exhibits, GPU resource diagnostics report 0 leaks and 0 validation errors across mesh replacement, reopening, and clean shutdown.
- **Touches:** `VulkanRenderer`, `SdfWorldResidency`, `SdfMeshRegionStore`, `WorldScreenBinder`.
- **After:** 20.

## Stream 5: Allocation and churn

### 32. Verify memory and reloads on the RTX 2060

The RTX 2060 perf-9 reading at `fc80c83abb` meets the 6,144 MiB private-resident peak target at 5,065 MiB. The large-object heap holds at 593 MB across the last two loops, `loads-declined=0`, and the saved edit and explicit reload each answer once, first applied and then unchanged. Keep those checks in the three-loop warm `gallery` run with the `rtx2060` profile.

For a title edit of the 29,066,115-byte composed debug document, a local Release check measured 24,456 bytes for the first edit after a compiled-world miss and 21,424 after a hit. Cutting the delta allocated 941,248 bytes. Both edits matched the fresh read's content pin. These readings start after source compilation and composition. An edit that changes inputs to a boot draw or placement expansion still needs fresh preparation.

Compare the following readings at the same route positions.

- Cut the 3.2–3.6 GB of nonresident driver commitment. Commit on use, size Direct3D 12 heaps and staging to the budget, and release unused storage on trim. Report `driver-nonresident` with every memory reading alongside `private-resident-peak`, `private-commit-peak`, `held-at-commit-peak` and `device-at-commit-peak`. The 6,144 MiB bar applies to `private-resident-peak`.
- Name the holders of the 10 objects accounting for 144 MB in loop 3 with `puck host heap`.
- Bring the settled frame thread from about 300 bytes per frame to zero. Check `WorldPresentationCopy.Machines`, `SdfMeshIrradiance.WakeTrace` and `SdfGlassRecorder.Record` with `puck host allocations`.
- Keep reload serialization and deserialization within 50 MiB. Deserialization used 486 MiB in perf-9. Item 38 covers the whole edit.

### 33. Native allocator slack and arrival-window managed churn (Step 11 closure)
- **Delivers:** `MimallocAllocator` resident slack is bounded (giving mesh payloads and irradiance volumes dedicated heaps if live blocks pin empty pages), `WorldSnapshotStorage` cell columns have an owner row, and remaining per-frame and arrival-window managed garbage identified by `gc-verbose` and `puck host allocations` is eliminated.
- **Done when:** On both the RTX 4070 (`worlds/official/official.puck` `gallery-quick`) and the RTX 2060 warm player build (`gallery`), `host.memory` native residual stays <= 10% of named native owners, arrival-window GC pauses >= 20 ms equal 0, and settled non-bake frame-thread allocation stays <= 10 KB per frame.
- **Touches:** `MimallocAllocator`, `MemoryAccount`, `WorldSnapshotStorage`.
- **After:** 32.

### 38. Extend incremental recompilation beyond direct text edits

The compiler can re-emit directly authored literal text in a single document and its imported modules. In a local Release check on a copy of the debug world, changing the root title and then a binding label in `worlds/standard/contexts/conversation.puck` each re-emitted one literal and recomposed one member. Compiled bytes, input facts, composed bytes, content pins and the prepared document matched a clean build for each edit.

| Edit | Compile | Compose | Read and prepare | Cut delta |
| --- | ---: | ---: | ---: | ---: |
| Root title | 53.2 MiB | 154.5 MiB | 24,880 bytes | 5.6 MiB |
| Imported label | 53.5 MiB | 154.7 MiB | 154,040 bytes | 1.1 MiB |

These phases exclude the authority's validation and install. For a one-value edit in the warm official world, compile and apply the edit in under 1 s with at most 50 MiB allocated end to end, including validation and install. The RTX 2060 perf-9 baseline at `fc80c83abb` is 2.64 GiB, 19.4 s to compile and 4.7 s to load. Break out deserialization for item 32.

- Extend reuse to computed values, shared declarations and structural edits. Compare with a clean compile, including source locations and diagnostics on refusals. Changing or removing a previously read input, or creating a previously absent dependency, must invalidate every affected result.
- Count the declarations lowered and emitted again. Reuse those whose syntax and transitive inputs hold. Report allocation and elapsed time against the same warm edits before the change and verify that both fall.

## Open findings

### Visibility and host admission during the first landing

- On the RTX 2060, the cold run at `fc80c83abb` ended with no holes but recorded `hole-frames=15053`. Cover every visible group without a resident floor with haze, including before the first mesh is ready. Check that `hole-frames=0` throughout the run.
- Under `rtx2060`, private resident bytes peaked at 7,780,241,408 with writes blocked and 6,852,120,576 with writes enabled. Workspaces and copies of unstored meshes must yield to the account so both peaks stay within 6,144 MiB. Report nonresident driver commitment separately.

### Other stored debug mesh findings

- The [debug](../../worlds/debug/debug.puck) Direct3D 12 audit has 21 flips on each `toybox-television` shape `fe3c531c` at tier 4, up from 7 in the coarse-skip control.
- The same [debug](../../worlds/debug/debug.puck) comparison gives 19 flips on `gallery-bay` shape `04d4aefa` tier 3, up from 18.
- The same [debug](../../worlds/debug/debug.puck) comparison gives one flip on `gallery-lift-shaft-south` shape `a964e359` tier 5, up from zero.

- `toybox-cabinet-0` shape `e7833810` tier 4 in [debug](../../worlds/debug/debug.puck) has 25 uncovered crossings on each backend at `3e108dd835`. The same shape appears on two further cabinet rows.
- The chess king foot shape `323c1794` tier 9 in [debug](../../worlds/debug/debug.puck) has 20 uncovered crossings on Direct3D 12 and 19 on Vulkan at `3e108dd835`.

### Meadow navigation stops before the gallery approach

In [residency-pressure.puck](../../worlds/debug/residency-pressure.puck), omit `direct: true` from the first `go` in `gallery-approach` and run `route.play gallery-approach - quiet`. The route planner reports no path over open ground from the grounded walker at (-59.93, 0.02, 36.00) to (-41.925, 0, 36). The chapter ends after the pose and camera steps. Direct steering reaches the gallery interior, so the fixture uses it to exercise rendering. The navigation issue remains open until the planned route reaches the same destination without direct steering.
