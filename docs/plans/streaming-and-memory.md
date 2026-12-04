# Streaming and memory

Residency and memory accounting operate as one system under `MemoryAccount`, `GpuDeviceMemoryWork`, `SdfMeshDemand` and `SdfMeshTier`. Steps 0–3 (the `seams` route instrument, per-segment device readings and `MemoryAccount.ReadPools`, disjoint physical-row accounting, and one reservation across residencies) and the core of source tiles (`WorldPlacementStamper.SourceTilesOf`) and mapped sparse regions are built. Settled rules live in [residency decisions](../decisions/residency.md).

## Open build order

| Step | Delivers | Depends on |
|---|---|---|
| 0–3 readings | Quiet-window baseline of `seams` route, per-segment API vs ledger readings on both backends (4070, 2060 player build, Deck), and `MemoryAccount` pressure/trim checks | Built; GPU legs owed |
| 5. Floor and eviction | Complete coverage check (`SdfMeshTraceJudge` against field), out-of-view floors, priority-ordered eviction across residencies, rungs past the floor, and in-device relocation so no missing mesh ever leaves a hole | Step 3; step 7 for physical relief |
| 4. Staged by demand | Plan and stage a residency's meshes from demand points without requiring a render (`SdfFrameContent.DemandViews`), enabling warm portal/seam arrivals and fixing `world.wait residency` | Step 3 |
| 7. Backing and compaction | Qualify sparse mapped regions on hardware (D3D12 and Vulkan), add page-only credit, placement policy and physical compaction so memory returns to the OS/driver without buffer replacement | Step 3; GPU leg |
| 6. CPU copies | Evictable CPU mesh library/document copies widened through `SdfMesh.Hold`, and static draw rows freed once lighting stops tracing fine meshes | Steps 2, 5, 9 |
| 8. Observed use | Feed `SdfMeshOcclusion` visibility back to `SdfMeshPathBake.Retier` so unseen groups release fine tiers before visible detail coarsens | Step 5 |
| 9. Lighting on the same demand | Make lighting its own demand class sized by probe spacing ([illumination](illumination.md#after-the-gpu-trace)) so view tier swaps stop rebuilding the trace scene | Steps 3, 5 |
| 10. Areas, tiles, then the moons | Authored residency areas, velocity-led lookahead demand and demand cancellation, complete terrain source tiles with seam checks, and routed moon residency | Steps 5, 8 |
| 11. Managed churn | Cut remaining per-frame and bake/arrival managed allocations identified by `gc-verbose` and `puck host allocations` traces on both 4070 and 2060 | Independent |

## Open questions

- **Owner calls (non-blocking defaults in place):**
  1. *Pressure feel on a turn:* default drops unobserved detail first (sharp ahead, brief sharpening on fast turns) while keeping near-eye detail all round; alternative softens evenly.
  2. *Character floor under crowd pressure:* default draws coarsest mesh tier; alternative is an authored standard stand-in once crowds exist.
- **Hardware and sizing readings owed:** Steam Deck RADV heap budgets and SteamOS headroom; whether Vulkan budget tracks DXGI on RTX cards and Linux RTX over-budget behaviour; fixed byte cost per residency and per character; sparse block slack/compaction cost; quiet-frame bias interval (`SdfMeshTier.BiasQuietFrames`).

---

[Plans](README.md) · [Virtual geometry](virtual-geometry.md) · [Residency decisions](../decisions/residency.md) · [Open items](open-items.md#residency-and-streaming)
