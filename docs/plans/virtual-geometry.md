# Virtual geometry

Unifies demand tiers (`SdfMeshTier`) and collapse levels (`SdfMeshCollapse`, `SdfMeshCollapse.CellShares`) into one error-budgeted chain of rungs per shape, adds tight bounds for skinned draws, and introduces far-field parents and per-draw clusters (`SdfWorldTables.ObserveSelectionMarks`).

## One error budget along one chain

Tiers (`SdfMeshTier.PixelShare = 0.5`) and collapse levels (`SdfMeshDetail.CoarserPixels = 1`) still use four separate screen-size formulas and cause one nearby copy to force fine detail on all shared copies. Remaining steps:

1. **Unify screen-size projection:** replace `SdfMeshDemand.PixelAt`, `SdfMeshDetail.Of`, `WorldCreationInstances` and `WorldSeatViewports.PixelsPerMetre` with one straight-line distance formula passed to shaders as data, then re-pitch tiers/levels or allow level-0 eviction once lighting stops tracing fine meshes.
2. **Audit every tier offline:** run `puck mesh audit --cpu --tier` across representative prototypes to size chain deviations.
3. **Build one chain of rungs with recorded deviation:** store each rung's bidirectional deviation from the authored field via `SdfMeshFieldLevels.Measure` over the authored group's bounds (never `SdfMeshAudit`, which shrinks bounds when a part vanishes). Step down only when recorded deviation fits the consumer's pixel/texel budget; never step down by choice to a coverage-only floor; gate rungs coarser than the floor on appearance filtering. *Check:* walking up to one copy changes no distant copy's triangles; a two-part group losing a part is marked unqualified.
4. **Thin ground cover with distance (after V1b):** drop whole plants cleanly by stable occurrence rank and an authored curve (`WorldGaitDrivers.CurveHeight`), never fading pixels.

## Open build order

| Step | Lands | Check |
|---|---|---|
| G3a. Rigidly skinned member boxes | Per-member boxes in mesh/record; kernel union under live slots and host twin for rate decisions (blended draws stay `unboxed`) | Off-frustum/occluded rigid membered draws emit zero vertices while still shadowing visible receivers and picking accurately |
| G3b. Blended draw boxes | Publish admitted separation `D` from `CreationMotion.MovingBlends` into mesh/record, widen union box by `D`, and delete `unboxed` | Posed audit at envelope extremes finds zero vertices outside the box |
| G5. Occlusion-aware rate floor | Grow sight query list past `MaxScreenSurfaces`, feed swept reach boxes per rated body and cascade receiver-box queries so unseen bodies rate at the floor tier, so a pose is at most one floor period old when it comes into view | Hidden bodies drop to floor tier while shadow/glass casters stay live; `world.cull frustum` lapses occluded readings |
| G6. Creation proxy and union parent | Parent/child alternatives rule in selection kernel, per-member pieces and union parents with per-triangle source table for `SdfDressedPickMap.Resolve` | Distant creations and chunked unions draw parents only (never both parent and children); picks match |
| G7. Stand parents (measured exception) | Contoured far-field parent over repeated static copies, adopted only if it beats the rung chain and V1b buckets on bytes, derivation and frame cost | Overlook forest reads at sub-pixel error and beats shared path on cost |
| G8. Demand-tier arrival contract | Velocity lookahead, cancellation and one in-flight budget (owned by [streaming](streaming-and-memory.md#open-build-order) step 10) | Owed error stays within one tier past landing budget; peak bytes stay under budget |
| G9. Cascade clusters and cluster hierarchy | Extend built view-side clusters to shadow cascade passes and add a seam-moving cluster hierarchy | Cascade draws cull per cluster with zero seam cracks in presented bursts |
| G10. Glass levels | The glass pass draws each mesh's own triangles (`SdfMeshDetail`), so the gallery's glass draws 1.77M triangles, all at collapse level 0, and the RTX 2060 runs at half rate at the glass. Give glass the opaque draws' level selection | The gallery's glass draws at the coarsest level its error allows, as an opaque draw does |

*Parked:* G2 (level source past collapse floor) reopens only if a candidate cuts coarsest triangle totals by an order of magnitude at equal recorded error. *Measurement owed:* far-cascade receiver-mask occupancy under moving sun and wind (D8).

---

[Plans](README.md) · [Visibility](visibility.md) · [Streaming and memory](streaming-and-memory.md) · [Open items](open-items.md#bake-detail)
