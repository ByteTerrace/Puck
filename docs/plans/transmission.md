# Transmission and self-shadow

Wrapped materials currently self-shadow inconsistently past the terminator and cascade boundaries jump softness ~7× because filter radii clamp in cascade texels (`SdfMeshShadowMaxTexels`) with no blend band. Note: the tiled glass coverage pool (`SdfGlassPool`, `frame/sdf-glass.hlsli`) is already built.

## Open implementation steps

1. **`transmit-identity` — body key, body table and two cascade depth layers:** supply a per-draw `Body` key through stampers and bake into `SDF_MESH_BODY_WORD`; add `R32Uint` to `GpuPixelFormat` (`DirectXGpuFormats`, `VulkanGpuFormats`) and integer clears on `GpuColorAttachment`; write primary body id (`B1`) under `[earlydepthstencil]` and peel a second depth layer (`L2`) in one `RecordMeshPhase`; read `L1`/`B1`/`L2` through one `sdfMeshShadowCaster` decode; delete `SdfMeshDraw.EnclosesSolid` and rename `SdfMesh.Encloses` to `Solid`. Skip the extra attachment and peel when no palette uses positive wrap. *Check:* device witness on both backends, body-table reuse law, atomic vs raster L2 equivalence, and wrapped cheek/straddle captures.
2. **`transmit-plane` and metre-sized shadow filter:** replace constant/slope shadow offsets with footprint-clamped exact-gradient resolution (`Inside`/`Near`/`Far`/`SDF_SHADOW_UNRESOLVED`) and a metre-sized filter driven by authored `angularRadius` and blend band in `render.shadowCoverage`. First prototype a min/max shadow depth pyramid (carrying depth, body and layer per reduced texel) behind a switch against a brute-force reference on four blockers (deep overhead, displaced sideways, thin moving, spanning pyramid levels); merge into `transmit-plane` if within bound, otherwise keep the blend band and increase near-cascade taps.
3. **`transmit-authored` — authored mesh classification:** draw authored meshes two-sided, replace `ClosedOutward` with a spatial-hash closure classifier and optional `Solid` on `WorldPrototypeMesh` (`puck schema`), classifying 100k triangles in <100 ms.
4. **`transmit-gi` — probe trace rule:** add a third hit word in `SdfMeshIrradianceScene` resolving body and `Solid`, skipping originating triangles and enforcing the same terminator/wrap rule on sun rays.
5. **Glass facing and zero-add skips:** skip atomic additions of zero in glass accumulation, and replace per-fragment 3-vertex triangle-facing reconstruction with unified rasterizer facing or a per-triangle value coordinated with [visibility](visibility.md#open-build-order)'s indexed-draw experiment.

**Owner call:** Steam Deck transmission quality/budget defaults once `transmit-identity` measurements exist on target hardware.

---

[Plans](README.md) · [Illumination](illumination.md) · [Visibility](visibility.md)
