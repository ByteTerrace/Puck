# The valley, the moons and the flight between

A deep valley around the gallery under a sky with federated moons reached seamlessly either by portal or by flying a ship through the atmosphere into space and landing. Old valley/moon documents under `experimental/debug-world/` are prior art. The moon is rebuilt as a package of its own, owned by neither the gallery nor the debug world, which a world other than the gallery links and shows ([the wave](wave.md)'s goal 3); the valley's places and crossings are rebuilt in `worlds/debug` and `worlds/standard/`.

## Remaining phases

- **Phase 2 — One real moon, then a second.** Rebuild one federated moon world with surface arrival, return portal, sky `View` layer and intentional lighting; measure before adding the second moon.
- **Phase 3 — Exact frames for finite bodies.** Subtract an exact render origin before narrowing `FixedPosition` to float across interpolation, cameras, shading, shadows, GI and picking; widen planetary gravity arithmetic; then lift the 8,192 m `WorldRenderDefaults.MaxFarDistance` cap and decouple haze extinction from draw distance.
- **Phase 4 — Residency and merged world adjacency.** Stream valley terrain tiles and moons via [streaming and memory](streaming-and-memory.md) step 10; render far neighbour ridges from disclosed floors beyond the crossing band (feeding [visibility](visibility.md) V5) with cross-border shadows and immediate drop on permission revocation.
- **Phase 5 — Atmosphere, clouds and flight.** Add a body-frame spherical-shell atmosphere with surface occlusion (keeping valley mist), bounded clouds, and continuous exposure into vacuum; keep Moth free flight unassisted and ship assisted cruise/touchdown as authored `worlds/standard/` motion programs.
- **Phase 6 — Approach and handoff.** Carry full body frame (orientation, up, linear/angular velocity, integrator remainder, held input, identity, history) across the seam with zero silhouette pop between the moon's far product and detailed surface.
- **Phase 7 — Round trip at the frame bar.** Complete gallery -> rim -> clouds -> vacuum -> moon landing -> portal -> gallery (and reverse flight, including cold work and refused/delayed transfers) at the frame bar on all target devices and both backends.

## The trip to the moon

Built mechanisms: radial terrain octants, radial `WorldGravityArea`, `InfinityViewSpec` (`Follows`, `Bound`, `GeometryCoverage`, `FarProduct` / `SdfFarProduct`), `WorldClockView` (`altitude`), nested keyed clocks (`IWorldKeyTrack.NestedAt`), `WorldMount` rider/camera/boarding/crossing (`WorldMountBoard`, `EntitySnapshot.Mount`), `WorldAdjacencyPresentation.Apart`, `WorldRouteStep.Fly`, `jetpack` template, `ActionFact.Weightless`, and followed `day`.

Open gaps on the trip (in priority order):
1. **Crossing frame-thread stall & duplicate residency.** Windowed trips still stall on crossing because a portal window in the moon's scene opens a second full residency of the debug world (`routed$session$...`) instead of reusing the existing residency or its `SdfFarProduct` while small.
2. **Device allocation refusal crashes the World.** `SdfMeshRegionStore.EnsureCapacity` throws when multi-residency memory budgets fill; a refusal must shed detail rather than aborting.
3. **Articulation across a joined seam.** Propagate neighbour part poses and sizes inside the seam band ([cross-world](cross-world.md#open-cross-world-interactions)).
4. **Full-frame crossings (non-up-aligned).** `WorldFrameIsometry` and adjacency validation currently admit yaw only, forcing moon arrival at the far pole; carry full 3D orientation, up and angular velocity (Phase 6).
5. **Door crossings with riders.** Portal doors do not yet carry a ship's pilot rider automatically (only adjacency crossings do).
6. **Vehicle custody title.** Define ship ownership/recall custody under [companion custody](companion-redesign.md).
7. **Moon terrain facet resolution.** Raise moon surface detail with [terrain pass](terrain-pass.md) so ground stops showing coarse facets underfoot.
8. **Pre-start moon routed residency.** Warm the seam neighbour's routed residency while inside the approach band so the crossing frame does zero residency planning (removes 210–330 ms crossing hitches).
9. **Replay tape seam content.** Record neighbour contact-band bodies and definition identity on the tape (`WorldEventFeed`) so re-driving a cross-seam contact tick is self-contained.
10. **Open artistic choices (when reached):** whether moons dominate day or night, and target ascent duration.

---

[Plans](README.md) · [Terrain pass](terrain-pass.md) · [Cross-world](cross-world.md) · [Streaming and memory](streaming-and-memory.md)
