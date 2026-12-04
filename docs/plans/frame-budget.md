# The GPU frame's budget

Target on the RTX 4070 at 2560×1440: keep the per-pixel pipeline well inside the 16.7 ms frame bar and under 1,000 MiB of per-pixel screen storage. Coarser 4×4 probe lookup (`sdf-world-views-probes.comp.hlsl`), shadow-block classification (`sdf-shadow-blocks.comp.hlsl`), half-rate reflection rays (`views-reflections`), split temporal history (`HistorySurfaceWords`, `HistoryWindowWords`), four-seat placement and the tiled glass pool (`SdfGlassPool`, `frame/sdf-glass.hlsli`) are built.

## Open steps

1. **Windows allocate by octave:** record native session windows at their render grid into a corner of an octave-sized allocation (`SdfViewSnapshot.ImageWindow`) so resizing a window does not allocate a second graph beside the first; update screen emission, picking and capture readers to map that sub-rect. *Check:* `session` family `allocated` stays within twice `peak` over the route.
2. **Prefiltered environment (conditional):** measure `SDF_VIEWS_OMIT_REFLECTION` first. If the sky/panel reflection loop in `worldEnvironmentReflection` costs more than 0.4 ms, emit roughness-prefiltered planes from `sdf-sky-environment-reduce` as a World table while keeping the exact panel loop for mirrors.
3. **Coarse-pyramid skipping in reflections:** `views-reflections` currently takes ~28 march steps on floors because near pixels fill coarse nearest-depth cells. Track farthest depth beside nearest (or test coarse levels against the ray's receiver) so `views-reflections` stays under 0.5 ms.
4. **Motion in the sample record:** write per-pixel motion in the surface pass (which already fetches triangle vertices) so `resolve` stops running `sdfPreviousPoint` and `sdfMeshDrawUnmoved` per output pixel. *Check:* `resolve` under 0.7 ms standing and moving.
5. **One probe cache per residency:** replace per-view probe histories (~60 MiB per view at 1440p) with one world-space hashed cache shared across views of a residency. *Check:* no view holds a probe history; rated nested views gather only newly entered cells.
6. **Packed integer mesh target:** shrink the mesh visibility target to two integer words (`uint2`, drawing depth from the depth attachment) and update the pyramid, occlusion, probe lookup and reflection passes.
7. **Verify slot limits and built timings:** read `world.gpu-timing` in a quiet window for `surface` (<1.2 ms), `views-probes` (<0.8 ms), `views-reflections` (<0.5 ms), `resolve`, glass pool counters (`slots`, `slots-claimed`, `tiles-unslotted`), and `sdf.world$views-probes` `lights-rounded` / `groups-without-extras` (grow `SdfViewsProbeListedLights` or the extra-slot pool if either is non-zero). Verify four-seat placement (`main$place$1` single dispatch) on both backends.

## Reconstruction

The temporal history is split into double-buffered motion-following metadata (`HistorySurfaceWords`, 3 words/px) and one retained eight-phase colour window (`HistoryWindowWords`, updated in place for stationary pixels and restarted on motion), with air written once per render sample (`SdfWorldPackage.SampleAir`). Moving per-pixel motion into the surface sample record (step 4 above) removes the remaining mesh-table reprojection walks in `resolve`.

## Options weighed

- **One world-space probe cache per residency** (step 5) beats per-view screen-space probe histories (~15 MiB per lookup, two lookups per view, plus nested views) because every view of one world queries the same probe volume.
- **Octave sub-rect allocation for windows** beats coarser octave steps (`RenderGraphExtent.StepsPerOctave`), which over-render pixels by up to 2× just past a step.
- **Fused views-and-filter kernel** was measured slower due to lost occupancy across program-specialized jobs and is not pursued.

---

[Plans](README.md) · [Rendering](rendering.md) · [Open items](open-items.md#the-gallerys-per-pixel-cost-and-its-leads)
