# Visibility and submission

Retained instance submission, GPU culling and multi-view sharing for dense scenes and crowds. Settled rules live in [rendering decisions](../decisions/rendering.md#a-raster-pass-draws-only-what-it-can-show).

## Open build order

| Step | Lands | Check |
|---|---|---|
| M2. Bar-device leg | Measure whether dense foliage is geometry-bound on the RTX 2060 and Steam Deck (`world.counters gpu pass sdf.world$mesh`), ordering V3/V4 against V2 | Quiet-window pass timings and counts |
| V2a. Rate holds on placements | Route placement roots through `SdfUpdateRateTiers` so far foliage poses at lower rates without breaking wind continuity | `world.debug-view rates` tints far foliage; 8-frame presented burst shows continuous motion |
| V2b. Retained instance updates | Remove full list rebuilds in `SdfMeshDresser` and restage only changed slots; rigid draws read their transform slot directly ([virtual geometry G4](virtual-geometry.md#open-build-order)) | Frame-thread trace shows no list rebuild; `sdf.instances records.changed` scales with moved slots |
| V1a. Ordered compaction | Compact surviving draws in staged order via one shared parallel prefix-scan and ordered-scatter HLSL header (reusable by probe client and shade bins) | Executed commands equal drawn survivors in `world.counters gpu pass sdf.world$mesh`; empty-command cost measured |
| V1b. Buckets, split record and stable identity | Split instance and geometry records, establish the render-origin contract, bucket draws by `(geometry, level)` on vertex-pulling draws, move history to instance identity, and run a switchable pass-by-pass indexed-draw experiment on both backends | Command count matches visible `(geometry, level)` buckets; picking, motion vectors, portal straddle clips and material-id ties hold on both backends |
| V2c. Authored motion on the GPU | Compile eligible presentation motion programs once (deciding `SdfShadeOps` extension vs sibling motion op table) into a CPU evaluator, GPU transform kernel, program-derived bounds and per-instance inputs (eliminating per-tile wind prototypes) | Presented bursts match CPU motion; picks agree; pose-packing scales with visible animated instances |
| V3a. Lossless lowering | Collapse collinear runs on isolated meshes and emit exact geometry where the program proves it | `puck mesh audit` clean; blade triangle counts drop sharply |
| V3b. Faster simplifier | Improve `SdfMeshCollapse` acceptance search and attribute quadrics, or benchmark an error-aware replacement under Puck's bounds | Land-stage thread-seconds drop with `puck mesh audit` no worse |
| V4a. Early-depth variant | Non-fading mesh raster pipeline with `[earlydepthstencil]` | Mesh GPU time and shaded fragments drop while faded avatars still show geometry behind them |
| V4b. Packed visibility target | `uint2` visibility target reconstructing depth from the depth attachment ([frame budget](frame-budget.md#open-steps) step 6) | `surface` and `pyramid` GPU time improve with AO/stills preserved |
| V5. Views, shadows and shared crowds | Conservative receiver-conditioned caster culling across cascades; one residency instance-row read shared across views; multi-residency instance table for merged worlds | Moving caster cases shadow visible receivers cleanly; nested views read each residency once; crowd scaling holds |

**Upper-hardware watch list (after baseline holds):** D3D12 Work Graphs 1.0 on RTX 4070 for V1 compaction/bucketing; mesh-shader meshlets and software rasterization only if M2/V3 show large meshes remain geometry- or triangle-setup-bound.

---

[Plans](README.md) · [Virtual geometry](virtual-geometry.md) · [Rendering](rendering.md) · [Open items](open-items.md#residency-and-streaming)
