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
  (the owner's ruling, superseding an earlier one that the avatar fly there
  on its own jetpack, with no craft): a player
  can fly a ship from the debug world up through the atmosphere to the debug
  moon and land, and can also step through a portal to it. Each way in is made
  as seamless and natural as its perspective allows (the owner: "Implement what
  is needed to make each perspective as seamless/natural as possible"), in
  keeping with [one world, many perspectives](../decisions/play.md#the-game).
  The ship is a real engine body a seat possesses; its flight is an authored
  motion program in `worlds/standard/`, and the avatar's own jetpack flight
  stays.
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

## The bar a rebuilt valley meets

The old valley (its walls and rim, the glacier, the caldera water, the overlook
and the lawn) moved with the old debug world into `experimental/debug-world/`,
which no lane builds or boots. What its look critics and the owner found there
is the bar the rebuilt places meet, beside the walk above; the engine gaps they
found stand on their own in [the visual bar](open-items.md#the-engine-gaps).
The walls wait on [the terrain pass](terrain-pass.md)'s steps 4, 3, 6 and 7,
and the caldera water on [water](water.md)'s gaps 5 and 8; the caldera water's
first proof follows them.

- [high] The rim and walls (`valley-north-west` and siblings) were one olive
  colour with blotches and lumpy surfaces, with none of the direction's
  strata, ledges or vegetation, and a flat blue-purple hard-edged region at the
  north-west rim.
- [high] The owner's walkthrough, stopped after two places: at the stage the
  ground was flat and bland (wants the terrain program's breakup, micro relief,
  denser rule-placed cover; dapples read as smears; rocks as soft blobs); at
  the glacier the ice read as a striped road on a ridge (domes for cliffs,
  patchy snow lenses, dice-like moraine boulders, no framing peaks); the
  overlook's chase camera started inside a wall. The ground and walls wait on
  the terrain pass's relief and materials, not more sculpting.
- [high] The caldera water failed its reference
  ([caldera pack](../game/art/caldera-water-pack/README.md)): the glacier
  (`glacierMass`), rebuilt, awaited its look critic; the falls were a flat slab
  with tile seams and an opaque white impact disc; the pool flat cyan with a
  hard edge; the river ran in a concrete trough. Rebuild each to its panel,
  building the rendering features they need ([water](water.md)).
- [high] Cel is the debug world's treatment
  ([decision](../decisions/rendering.md#a-light-is-shadowed-wherever-it-lights-and-cel-shading-is-a-style-per-material)),
  opted into per material (`celMaterial`). Owed: the walls' shade reading as
  mass (limited by the domes' smooth macro form), each place's guide naming
  its outside references, and dawn and night legs.
- [high] The lawn's trees read as inflatable toys (smooth lobes, tube trunks,
  one green, one species): a research round on tree structure through the SDF
  bake, then trees authored in `worlds/standard/foliage.puck`.
- [high] Whites took a yellow-green cast at noon from what the debug world
  authored (`lawnTurf` about twice a real lawn's reflectance outshining the sky
  `dayCycle`; `wonderWall` bouncing green): a look call for the lead.
- [medium] Daylight at spawn washed colours out at `day` 0.6: re-check under
  the image meter.

## Remaining phases

- **Phase 2 — The second moon, and what the first still lacks.** *Check:* a windowed boot of `worlds/debug/debug.puck` on both backends shows the moon lit on its sun side over the moon door, the door's glass shows the pole pad, a crossing lands on the pad and the return lands at the door (`body.where`, `world.transfer`), the moon's `day` and `moonBeacon` follow the debug world's, and the moon's sky shows the valley without a full residency of it (`world.residency`). Still to rebuild from `experimental/debug-world/`: the ship and its launch pad, the `moon` flight route, the doors opened in play (`agreement.puck`), the sun's world and the companion on the moon, exposure that follows altitude, a moon lab under `worlds/debug/labs/`, and the moon trip on the debug world's benchmark route. Measure before adding the second moon.
- **Phase 3 — Exact frames for finite bodies.** Subtract an exact render origin before narrowing `FixedPosition` to float across interpolation, cameras, shading, shadows, GI and picking; widen planetary gravity arithmetic; then lift the 8,192 m `WorldRenderDefaults.MaxFarDistance` cap and decouple haze extinction from draw distance.
- **Phase 4 — Residency and merged world adjacency.** Stream valley terrain tiles and moons via [streaming and memory](streaming-and-memory.md) step 10; render far neighbour ridges from disclosed floors beyond the crossing band (feeding [visibility](visibility.md) V5) with cross-border shadows and immediate drop on permission revocation.
- **Phase 5 — Atmosphere, clouds and flight.** Add a body-frame spherical-shell atmosphere with surface occlusion (keeping valley mist), bounded clouds, and continuous exposure into vacuum; keep the avatar's jetpack flight unassisted and ship assisted cruise/touchdown as authored `worlds/standard/` motion programs.
- **Phase 6 — Approach and handoff.** Carry full body frame (orientation, up, linear/angular velocity, integrator remainder, held input, identity, history) across the seam with zero silhouette pop between the moon's far product and detailed surface.
- **Phase 7 — Round trip at the frame bar.** Complete gallery -> rim -> clouds -> vacuum -> moon landing -> portal -> gallery (and reverse flight, including cold work and refused/delayed transfers) at the frame bar on all target devices and both backends.

## The trip to the moon

Built mechanisms: radial terrain octants, radial `WorldGravityArea`, `InfinityViewSpec` (`Follows`, `Bound`, `GeometryCoverage`, `FarProduct` / `SdfFarProduct`), `WorldClockView` (`altitude`), nested keyed clocks (`IWorldKeyTrack.NestedAt`), `WorldMount` rider/camera/boarding/crossing (`WorldMountBoard`, `EntitySnapshot.Mount`), `WorldAdjacencyPresentation.Apart`, `WorldRouteStep.Fly`, `jetpack` template, `ActionFact.Weightless`, and followed `day`.

The round trip flew only in the old debug world (prior art), and not
continuously: the valley's exposure blew out above about 1,500 m, the valley
dropped out of view below at the seam, and the crossing stalled. The ship and
its route are not rebuilt, so no live world has flown it.

Open gaps on the trip (in priority order):
1. **The moon door's boot-time moon residency, and the crossing stall.** A door's glass that joins the moon's endpoint scene makes a full routed residency of the moon (`routed$<n>~global4~moon`, as large as the moon's own), which the debug world held from boot with the body at spawn, never sighted and never parked. Two mechanisms are meant to close it, neither yet checked in a run: a routed residency is judged by sight from its first frame (`SdfWorldResidency.JudgeBySight`), so one no view sees parks; and the door's glass draws the moon's far product while it stands under `farProductBelow` pixels on the display (`worlds/moon/link.puck`'s `moonDoorFarBelow`), joining the moon's scene only once it is larger. Done when a cold boot at spawn lists no moon residency in `world.residency`, walking to the door makes one once its glass passes the threshold, walking away releases it, and settled captures either side of the threshold show no pop. Unverified: whether a windowed trip still stalls on crossing; measure it on the trip before working on it.
2. **Full-frame crossings (non-up-aligned).** `WorldFrameIsometry` and adjacency validation currently admit yaw only, forcing moon arrival at the far pole; carry full 3D orientation, up and angular velocity (Phase 6).
3. **Door crossings with riders.** Portal doors do not yet carry a ship's pilot rider automatically (only adjacency crossings do: `WorldInstanceHost`'s adjacency transfer collects the mount's riders and enqueues each).
4. **Vehicle custody title.** Define ship ownership/recall custody under [companion custody](companion-redesign.md).
5. **Moon terrain facet resolution.** Raise moon surface detail with [terrain pass](terrain-pass.md) so ground stops showing coarse facets underfoot.

Articulation across a joined seam and the pre-started neighbour residency are
[cross-world](cross-world.md#open-cross-world-interactions)'s items 1 and 2.
Taping the seam's neighbour content, so re-driving a cross-seam contact tick
is self-contained, is the neighbour record in
[transfers, federation and server](open-items.md#transfers-federation-and-server).

---

[Plans](README.md) · [Terrain pass](terrain-pass.md) · [Cross-world](cross-world.md) · [Streaming and memory](streaming-and-memory.md)
