# Arrival work proportional to change

Row-stable draw staging (`SdfMeshRows`, `StageMeshDraw`, `GpuRowCursor`), derived clip rows, hit resolution (`sdfMeshResolveHit`), pooled scene arrays and direct store decode are built. Only the clustered top-level trace scene and windowed verification of the row table remain.

## Open steps

- **R2. Piece rows:** built together with [visibility](visibility.md#the-build-order)'s V1b (split instance and geometry records, stable identity).
- **S2. Clustered top level:** group static draws in `SdfMeshIrradianceScene` into spatial cells whose clusters are reused by equal sorted draw lists and backed in the scene arena, rebuilding only changed clusters on pack. *Check:* ray cross-check and irradiance laws pass; a pack rebuilds no unchanged cluster; abandoning an upload on scene change causes no Vulkan device loss.

## Windowed R1b verification request

Windowed checks owed on both Direct3D 12 and Vulkan:

- **R1h (hit resolver):** zero `gpu.mesh-hits.rejected` and `sdf.instances.targets.stale` across the route, and counted rejections under `world.rows force hit-bound` with no lost device under Vulkan GPU-assisted validation.
- **R1a / R1b (rows):** cross-check over the route and an arrival, `world.view.pick` across a hand-over and portal, unaffected group occupancies preserved across `world.reload` and responding-placement toggles, and `SdfMeshRows.PackingFreeDivisor` checked against `start-over.pack` and `peak.rows.extent`.
- **R1c (derived clips):** host-mesh and rigid-body straddle and withdrawal across a portal on both backends, verifying both clipped halves and restored whole rows.

---

[Plans](README.md) · [Visibility](visibility.md) · [Illumination](illumination.md) · [Open items](open-items.md#residency-and-streaming)
