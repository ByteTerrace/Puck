# Bake and residency work list

This finite work list consolidates the remaining unbuilt work for job-system scheduling, field-algebra authoring features, mesh-bake throughput, streaming residency and GPU/CPU memory budgets, and managed allocation churn. Items are ordered for landing within five streams with explicit cross-stream dependencies by item number. An item's number is its name: a landed item's section goes, and the rest keep theirs. Delete this file when the last item lands.

## Stream 1: Job-system remainder

### 3. 40-seat crossing and multi-row silo determinism laws

`ParallelTickDeterminismLawTests` still needs a 40-seat crossing fixture and a multi-row silo fixture. Compare serial crossing logs and per-tick hashes with no pool, two workers and four workers, and check that the silo master step tracks its longest row.

- **Touches:** `ParallelTickDeterminismLawTests`, `WorldBoundaryScan`, `WorldSiloHost`.
- **After:** none.

## Stream 2: Field-algebra features

### 8. Verify zero flips and full coverage on Highland with Vulkan

On RTX 4070 Vulkan, `sdf-mesh-bake` uses 96 registers, 0 B private and 0 B shared, and water-arc and all 12 stretched exhibits pass. [Highland](../../worlds/debug/labs/highland.puck) has 358 audited groups, 15 unstored, zero open or non-manifold edges, 1,442 flips (253 on `highland-rim-far-3` shape `b80f70d7` tier 10) and one uncovered sample (`highland-rim-7` shape `ab039011` tier 8).

## Stream 3: Bake throughput

### 11. Coarse-level skipping in the sparse final lattice

The dense crossing law passes and RTX 4070 Direct3D 12 refines 3.51% fewer cells, yet fine samples rise from 186,877,798 with the `CurvedSplit` clear-cell return disabled to 188,072,317 (+0.64%) with the integrated contour and grid changes. Five of 1,390 matched groups gain flips despite lower totals (11,948 to 11,817 flips and 189 to 186 uncovered crossings), leaving the 25% sample cut with zero per-group regressions and no missed crossings open.

- **After:** none.

### 13. Certified skipping in the main bake

The topology and 0.1 mm position checks pass, and certificates alone cut RTX 4070 Vulkan field rows from 861,710,285 to 730,233,096 (15.26%), while the integrated run reaches 876,304,581 (+1.69% against disabled) including 134,397,006 fan queries at completion. Count all GPU evaluations toward the 15% cut and recheck coverage on matched groups, as the integrated audit has zero open edges and 184 uncovered crossings.

- **After:** 11.

### 14. Cold bake time and GPU contour comparison on the RTX 4070 and RTX 2060

The GPU packets meet the 0.1 mm CPU replay bound and `puck bench startup worlds/debug --bake` on RTX 4070 at 1280×720 gives 350.236 s on Direct3D 12 and 512.656 s on Vulkan, with crossings plus contour at 27.78% and 28.63% of stage CPU against the 60 s and <50% targets. Complete both backend comparisons on both cards using the same workload within each pair, and isolate the RTX 2060 surface regression below.

- **After:** 11, 13.

## Stream 4: Residency

### 20. Step 4c: Fitted window slivers, nested-view quality transitions, and standing still feeds

CPU laws cover fitted window crops and near-plane picks, retained views on quality refusal and zero redundant renders on settled still feeds with wake on external frames, exposure changes or lighting updates. Compare full-size gallery mirror and named camera captures with matching root views on RTX 4070 Direct3D 12 and Vulkan.

- **Touches:** `WorldWindowFrustumFit`, `WorldPortalVisibility`, `WorldRenderSettings`, `WorldNestedViewQuality`, `RenderGraphRuntime`.
- **After:** none.

### 23. Step 7c: Sparse backing hardware qualification and L2 driver-overhead reservation

The sparse backing work in progress on `codex/restart-pages` passes 64 CPU checks and both RTX 4070 full-pool tests with 2 MiB copied, 4 MiB returned after fences, exact pinned bytes, no new device allocations or empty blocks, and 13/13 groups with clean row checks and zero holes on each backend. Check the 86 B/MiB rounding allowance against driver overhead (below measurement resolution on the 4070), match the Vulkan exhibit capture to Direct3D 12 and repeat both warm player tests on the RTX 2060.

- **Touches:** `DirectXGpuMappedBuffer`, `VulkanGpuMappedBuffer`, `VulkanLogicalDevice`, `DirectXHeapArena`, `VulkanMemoryArena`, `GpuMemoryPool`, `SdfMeshRegionStore`.
- **After:** none.

### 28. Step 10a: Predicted portal arrival, residency areas, velocity lookahead, and Ambertide distance bound

The paintings routes exercise predicted lighting and arrival, velocity lookahead, area priorities and turn-away headlessly, and Ambertide bounds distant detail. Verify a cold RTX 4070 crossing with a complete marker on the first frame, worst frame ≤16.67 ms and no slower than approach, unused bytes released within 10 s of retreat, and Steam Machine match meshes ≤450 MB from about 940 MB.

- **Touches:** `WorldPortalReach`, `SdfMeshDemand`, `SdfResidencySelector`, `SdfWorldResidency`, `worlds/concept/ambertide/ambertide.puck`.
- **After:** none.

### 29. Step 10b: Terrain source-tile seam verification, routed moon residency, and full seam-walk acceptance

All four speeds reach the entrance, painting and lift headlessly, and the 1.5625 m relief fixture passes 196 tier pairs across 28 meshes and 47,628 samples with zero open or non-manifold edges. Check Highland mixed-tier flight for cracks, then verify crossing capture and first-person visibility, shared moon delivery and the rendered walk at every speed on both cards and backends.

- Run walk, run, dash and free flight on the RTX 4070 and warm RTX 2060 player with worst frame ≤16.67 ms, `steps.shed=0`, no degradation, missing controls, audio cuts or restarts, or visual seams against settled captures.
- Keep held plus reserved host/device memory within 8,192/8,192 MiB on the 4070 and 6,144/4,608 MiB on the 2060.
- Check `world.nesting`, `world.residency`, `host.memory owners` and `world.wait residency` for one routed destination shared by a seat, a window and a full-scene sky with equivalent delivery.

- **Touches:** `WorldPlacementStamper`, `SdfWorldResidency`, `WorldBenchmarks`, `worlds/moon/moon.puck`, `worlds/debug/debug.puck`.
- **After:** 20, 23, 28.

### 34. Parked text-bearing routed world across two kernel reloads

Routed brightness and binding fixes show 13 glyphs at 220 nits with zero faults after two Direct3D 12 reloads, one park and one wake (tables generation 2, kernel 3), while shader compilation remains active. Vulkan shows the text in a single capture, so repeat the park, two reloads and wake on both RTX 4070 backends after shader and residency settlement and compare current generations, text and glyph faults.

- **Touches:** `SdfWorldResidency`, `SdfWorldTables`, `WorldTextCatalog`, `WorldScreenBinder`.
- **After:** none.

### 36. Windowed Vulkan portal replacement, reopening, and shutdown diagnostics

The gallery portal replacement applies headlessly. Verify replacement, reopening and clean shutdown in a settled windowed RTX 4070 Vulkan player with zero GPU leaks or validation errors.

- **Touches:** `VulkanRenderer`, `SdfWorldResidency`, `SdfMeshRegionStore`, `WorldScreenBinder`.
- **After:** 20.

## Stream 5: Allocation and churn

### 32. Verify memory and reloads on the RTX 2060

The RTX 2060 warm gallery holds a 593 MB large-object heap, zero declined loads, one applied and one unchanged reload and a 5,065 MiB private-resident peak against 6,144 MiB. Repeat three loops with the frame allocation fixes, type metadata shared by process and start time, budgeted Direct3D 12 staging and heap trimming, and check the readings below.

- Verify 0 B per settled frame from about 300 B with `puck host allocations`, including `WorldPresentationCopy.Machines`, `SdfMeshIrradiance.WakeTrace` and `SdfGlassRecorder.Record`.
- Verify that `puck host heap` names every type and holder for the 10 objects totalling 144,108,315 B in loop 3.
- Reduce the 3.2–3.6 GB of nonresident driver commitment through on-demand storage, budgeted heaps and trim. Report `driver-nonresident`, `private-resident-peak`, `private-commit-peak`, `held-at-commit-peak` and `device-at-commit-peak` at matched positions.
- Verify reload serialization and deserialization within 50 MiB against 486 MiB for deserialization alone. A local prepared debug title read uses 24,456 B after a cache miss or 21,424 B after a hit and the delta uses 941,248 B. Item 38 includes compilation and installation.

### 33. Native allocator slack and arrival-window managed churn (Step 11 closure)

`host.memory` reports native ownership, but allocator slack, snapshot cell attribution and arrival churn still need qualification. Check the RTX 4070 official `gallery-quick` route and RTX 2060 warm `gallery` for residual native bytes ≤10% of named owners, no arrival pauses ≥20 ms and settled non-bake frame allocations ≤10 KB per frame.

- **Touches:** `MimallocAllocator`, `MemoryAccount`, `WorldSnapshotStorage`.
- **After:** 32.

### 38. Verify incremental compilation and installation in the official world

Warm RTX 4070 Vulkan official-world title edits take 519/271 ms and allocate 43,397,584/36,220,752 B, and computed `bodies.reconnectGraceSeconds` edits take 311/152 ms and 41,714,224/35,918,576 B with one declaration lowered and emitted, one member recomposed and one validation. Repeat on a fully settled world with section and shared binding reuse, checking clean-build output, locations, refusal diagnostics and invalidation on changed, removed or newly available inputs against the <1 s and ≤50 MiB compile-through-install targets (RTX 2060 baseline 2.64 GiB, 19.4 s compile and 4.7 s load).

## Open findings

### RTX 2060 Vulkan surface work

At 1080p with `rtx2060`, a fresh writable store and a published SPIR-V player, the [official world](../../worlds/official/official.puck) Vulkan bake takes 7,048.158 s against 1,373.6 s and all groups land at 7,221 s. The surface kernel accounts for 1,028.025 s of about 1,113 GPU seconds, against 1.374 s for crossings plus contour and about 58.5 s for lighting.

| Surface measure | Vulkan | Earlier Direct3D 12 reference |
| --- | ---: | ---: |
| Rows | 80,659,238 | 35,139,711 |
| Work | 903,383,030,748 | 54,982,050,612 |
| ns per thousand units | 1,137.97 | 640.09 |

Vulkan reports 143,837,738 walks, 171,499,200 lane walks and 354,344,064 unpulled rows. Match the Direct3D 12 build and progress before attributing work per row to search, input mix or backend cost.

### Visibility and host admission during the first landing

Preparation frames withheld from display contribute to the original 15,053 hole frames. Visible missing floors now force haze, including on background rays, and host admission limits workspace growth. Repeat both RTX 2060 cold runs with zero hole frames and a 6,144 MiB private-resident cap against 7,780,241,408 B with writes blocked and 6,852,120,576 B with writes enabled. Report nonresident driver commitment separately.

### Other stored debug mesh findings

- The [debug](../../worlds/debug/debug.puck) Direct3D 12 audit has 21 flips on each `toybox-television` shape `fe3c531c` at tier 4, up from 7 in the coarse-skip control.
- The same [debug](../../worlds/debug/debug.puck) comparison gives 19 flips on `gallery-bay` shape `04d4aefa` tier 3, up from 18.
- The same [debug](../../worlds/debug/debug.puck) comparison gives one flip on `gallery-lift-shaft-south` shape `a964e359` tier 5, up from zero.

- `toybox-cabinet-0` shape `e7833810` tier 4 in [debug](../../worlds/debug/debug.puck) has 25 uncovered crossings on each backend. The same shape appears on two further cabinet rows.
- The chess king foot shape `323c1794` tier 9 in [debug](../../worlds/debug/debug.puck) has 20 uncovered crossings on Direct3D 12 and 19 on Vulkan.

### Meadow navigation stops before the gallery approach

In [residency-pressure.puck](../../worlds/debug/residency-pressure.puck), omit `direct: true` from the first `go` in `gallery-approach` and run `route.play gallery-approach - quiet`. The route planner reports no path over open ground from the grounded walker at (-59.93, 0.02, 36.00) to (-41.925, 0, 36). The chapter ends after the pose and camera steps. Direct steering reaches the gallery interior, so the fixture uses it to exercise rendering. The navigation issue remains open until the planned route reaches the same destination without direct steering.
