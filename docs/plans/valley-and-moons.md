# The valley, the moons and the flight between

A deep valley around the gallery under a sky with federated moons reached seamlessly either by portal or by flying a ship through the atmosphere into space and landing. Old valley/moon documents under `experimental/debug-world/` are prior art. The moon is the package `worlds/moon` ([README](../../worlds/moon/README.md)), which the fresh debug world (`worlds/debug/moon-link.puck`) and the world-link lab (`worlds/debug/labs/world-link.puck`) link. The valley's places and crossings are rebuilt in `worlds/debug` and `worlds/standard/`.

## The owner's rulings

- **The valley** is a basin or caldera with relatively close slopes, not far
  away: the walls rise near the clear floor rather than beyond open plains.
  The built valley is sized to that.
- **The Nexus island is not part of this design yet.** The valley stands on its
  own.
- **Two moons** that look relatively close in the sky, one lighter and one
  darker, both pocked by asteroid craters; no rings yet. Phase 2 finishes one
  and measures it before the second.
- **A ship flies from the valley to the moon, and a portal reaches it too**
  (the owner's ruling, superseding "the Moth's wings, no craft"): a player
  can fly a ship from the debug world up through the atmosphere to the debug
  moon and land, and can also step through a portal to it. Each way in is made
  as seamless and natural as its perspective allows (the owner: "Implement what
  is needed to make each perspective as seamless/natural as possible"), in
  keeping with [one world, many perspectives](../decisions/play.md#the-game).
  The ship is a real engine body a seat possesses; its flight is an authored
  motion program in `worlds/standard/`, and the Moth's own free flight stays.
- **The journey is continuous, planet to atmosphere to space to the moon, and
  movement includes jetpack flight and a space mode** (the owner's direction,
  naming No Man's Sky for the continuous journey and Anthem and Firefall for
  jetpack movement, "but with our fancy tech"). The flight from the valley up
  through the air, into space and down onto a moon has no load or cut at any
  stage, the portal stays a second way in, and both are built on Puck's own
  properties (federated worlds, the shared mesh store, the view clock, the
  rider's mount). Jetpack flight (thrust, hover, boost) is an authored motion
  program in `worlds/standard/`, as the dash is, and a space mode is a seat
  program that changes the camera rig and motion model by altitude or medium,
  never an engine-coded feature. The rock skip exists to show continuous
  transport inside a moving frame, as a submarine carries its crew, and the
  same mount relationship carries riders in ships and stations across a seam.
- **Landing is open,** anywhere a body can stand, as it is now.
- **Each moon is a federated world of its own**, beside the debug world rather
  than inside it: "it actually makes sense in Puck for a moon and the debug
  world to be federated worlds", whether both run in one process or on two
  hosts. Crossing to a moon exercises custody, what a visited world may write,
  and seams ([worlds and federation](../decisions/worlds-and-federation.md)).
  The moons are places to explore, not backdrops.
- **The valley as built falls short** (the owner, walking it): its walls read as
  soft white masses with metre-scale grain, without material, with clipped
  exposure and no sense of distance. It needs a real terrain pass, not tuning:
  terrain-scale noise (ridged and domain-warped, octaves from kilometres to
  centimetres), slope and altitude materials, contact on the drawn relief, the
  exposure meter fixed at its cause, and distance haze, each a generic engine
  capability. The standard package ships **two terrain material sets an author
  chooses, a natural alpine one and a stylized painterly one**; the valley uses
  the painterly one, after the owner's selected Canyon workshop direction (warm
  terracotta and peach strata, green ledges, a grassy floor;
  [references](../game/art/valley-and-gallery.md)). The design and its order of work are
  [the terrain pass](terrain-pass.md).

Still open, for when the work reaches them: whether the moons dominate the day
or the night, and how long the ascent is.

## Remaining phases

- **Phase 2 — The second moon, and what the first still lacks.** *Check:* a windowed boot of `worlds/debug/debug.puck` on both backends shows the moon lit on its sun side over the moon door, the door's glass shows the pole pad, a crossing lands on the pad and the return lands at the door (`body.where`, `world.transfer`), the moon's `day` and `moonBeacon` follow the debug world's, and the moon's sky shows the valley without a full residency of it (`world.residency`). Still to rebuild from `experimental/debug-world/`: the ship and its launch pad, the `moon` flight route, the doors opened in play (`agreement.puck`), the sun's world and the companion on the moon, exposure that follows altitude, a moon lab under `worlds/debug/labs/`, and the moon trip on the debug world's benchmark route. Measure before adding the second moon.
- **Phase 3 — Exact frames for finite bodies.** Subtract an exact render origin before narrowing `FixedPosition` to float across interpolation, cameras, shading, shadows, GI and picking; widen planetary gravity arithmetic; then lift the 8,192 m `WorldRenderDefaults.MaxFarDistance` cap and decouple haze extinction from draw distance.
- **Phase 4 — Residency and merged world adjacency.** Stream valley terrain tiles and moons via [streaming and memory](streaming-and-memory.md) step 10; render far neighbour ridges from disclosed floors beyond the crossing band (feeding [visibility](visibility.md) V5) with cross-border shadows and immediate drop on permission revocation.
- **Phase 5 — Atmosphere, clouds and flight.** Add a body-frame spherical-shell atmosphere with surface occlusion (keeping valley mist), bounded clouds, and continuous exposure into vacuum; keep Moth free flight unassisted and ship assisted cruise/touchdown as authored `worlds/standard/` motion programs.
- **Phase 6 — Approach and handoff.** Carry full body frame (orientation, up, linear/angular velocity, integrator remainder, held input, identity, history) across the seam with zero silhouette pop between the moon's far product and detailed surface.
- **Phase 7 — Round trip at the frame bar.** Complete gallery -> rim -> clouds -> vacuum -> moon landing -> portal -> gallery (and reverse flight, including cold work and refused/delayed transfers) at the frame bar on all target devices and both backends.

## The trip to the moon

Built mechanisms: radial terrain octants, radial `WorldGravityArea`, `InfinityViewSpec` (`Follows`, `Bound`, `GeometryCoverage`, `FarProduct` / `SdfFarProduct`), `WorldClockView` (`altitude`), nested keyed clocks (`IWorldKeyTrack.NestedAt`), `WorldMount` rider/camera/boarding/crossing (`WorldMountBoard`, `EntitySnapshot.Mount`), `WorldAdjacencyPresentation.Apart`, `WorldRouteStep.Fly`, `jetpack` template, `ActionFact.Weightless`, and followed `day`.

Open gaps on the trip (in priority order):
1. **One residency of the debug world through its own mirrors, and the crossing stall.** The moon's arrival portal is a mirror of the moon (`portalOrigin` glass observes `$self`), so no window shows the debug world from the moon. The second residency of the debug world is a shared scene of its own level-3 mirrors (`routed$session$<n>$<m>$shared`, from `SharedSceneOf`): a mirror session of the boot world draws from the World's residency only when its proof shares the authority's scene, or shares its content and the World's residency can draw its varying placements for an audience (`SettleSessionRoutes`, `OverlayAudienceOf`); otherwise its feeds group into a second scene of the whole world. Which condition fails is unverified: read the `[world.session: ...]` and `[world.screen: ... draws its own scene ...]` narration and `world.screens`' door (`shares:`) with a mirror in view, then fix that condition at its cause; done when `world.residency` lists one residency of the debug world with a mirror in view. A window that covers only a few pixels could draw the shown world's `SdfFarProduct` instead, which needs an authored threshold on the session source or the world's `render.farProduct` (neutral default: never). Unverified: whether a windowed trip still stalls on crossing; measure it on the trip before working on it.
2. **Device allocation refusal crashes the World.** `SdfMeshRegionStore.EnsureCapacity` throws when multi-residency memory budgets fill; a refusal must shed detail rather than aborting.
3. **Articulation across a joined seam.** Propagate neighbour part poses and sizes inside the seam band ([cross-world](cross-world.md#open-cross-world-interactions)).
4. **Full-frame crossings (non-up-aligned).** `WorldFrameIsometry` and adjacency validation currently admit yaw only, forcing moon arrival at the far pole; carry full 3D orientation, up and angular velocity (Phase 6).
5. **Door crossings with riders.** Portal doors do not yet carry a ship's pilot rider automatically (only adjacency crossings do).
6. **Vehicle custody title.** Define ship ownership/recall custody under [companion custody](companion-redesign.md).
7. **Moon terrain facet resolution.** Raise moon surface detail with [terrain pass](terrain-pass.md) so ground stops showing coarse facets underfoot.
8. **Pre-start moon routed residency.** Warm the seam neighbour's routed residency while inside the approach band so the crossing frame does zero residency planning (removes 210–330 ms crossing hitches).
9. **Replay tape seam content.** Record neighbour contact-band bodies and definition identity on the tape (`WorldEventFeed`) so re-driving a cross-seam contact tick is self-contained.

---

[Plans](README.md) · [Terrain pass](terrain-pass.md) · [Cross-world](cross-world.md) · [Streaming and memory](streaming-and-memory.md)
