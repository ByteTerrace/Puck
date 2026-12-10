# Visibility and submission

Retained instance submission, GPU culling and multi-view sharing for dense scenes and crowds. Settled rules live in [rendering decisions](../decisions/rendering.md#a-raster-pass-draws-only-what-it-can-show).

## Open build order

| Step | Lands | Check |
|---|---|---|
| M2. Bar-device leg | Measure whether dense foliage is geometry-bound on the RTX 2060 and Steam Deck (`world.counters gpu pass sdf.world$mesh`), ordering V3/V4 against V2 | Quiet-window pass timings and counts |
| V1a. One shared compaction | The mesh occlusion pass already compacts each phase's surviving commands in slot order (count, then compact, in `sdf-mesh-occlusion.comp.hlsl`). Lift that prefix-scan and ordered scatter into one shared HLSL header and use it wherever another pass compacts work (the probe client, the shade bins) | Executed commands still equal drawn survivors in `world.counters gpu pass sdf.world$mesh`; the other passes compact through the header |
| V1b. Buckets, split record and stable identity | Split instance and geometry records, establish the render-origin contract, bucket draws by `(geometry, level)` on vertex-pulling draws, move history to instance identity, and run a switchable pass-by-pass indexed-draw experiment on both backends | Command count matches visible `(geometry, level)` buckets; picking, motion vectors, portal straddle clips and material-id ties hold on both backends |
| V2c. Authored motion on the GPU | A transform slot has one writer, fixed at registration: the host for a still or simulated slot, and, for authored presentation motion that reads only time, state cells and constants, a GPU kernel that interprets the compiled motion program's rows. Compile eligible programs once (deciding `SdfShadeOps` extension against a sibling motion op table) into a CPU evaluator, the GPU transform kernel, program-derived bounds and per-instance inputs, eliminating per-tile wind prototypes. The kernel writes each slot's current and previous transform before selection, with a swept box from its program for culling and the shadows. Picking evaluates one slot on the CPU on demand; nothing in simulation reads a programmed pose | Presented bursts match CPU motion (the meadow's blades move as before); picks agree; pose-packing scales with visible animated instances, and `sdf.transforms.packed-rows` over `sdf.creations.packs` falls to the simulated slots at the spawn |
| V3a. Lossless lowering | Collapse collinear runs on isolated meshes and emit exact geometry where the program proves it | `puck mesh audit` clean; blade triangle counts drop sharply |
| V3b. Faster simplifier | Improve `SdfMeshCollapse` acceptance search and attribute quadrics, or benchmark an error-aware replacement under Puck's bounds | Land-stage thread-seconds drop with `puck mesh audit` no worse |
| V4a. Early-depth variant | Non-fading mesh raster pipeline with `[earlydepthstencil]` | Mesh GPU time and shaded fragments drop while faded avatars still show geometry behind them |
| V4b. Packed visibility target | [The frame budget's step 6](frame-budget.md#open-steps) | |
| V5. Views and shared crowds | One residency instance-row read shared across views; a multi-residency instance table for merged worlds | Nested views read each residency once; crowd scaling holds |

**Upper-hardware watch list (after baseline holds):** D3D12 Work Graphs 1.0 on RTX 4070 for V1 compaction and bucketing; mesh-shader meshlets and software rasterization only if M2/V3 show large meshes remain geometry- or triangle-setup-bound.

---

[Plans](README.md) · [Virtual geometry](virtual-geometry.md) · [Rendering](rendering.md) · [Open items](open-items.md#residency-and-streaming)
