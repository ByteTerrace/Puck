# The highland lab

Owner: the Steam Machine's pairing session, which does the work itself (the owner's ruling); subagents serve it
only for review, research and second opinions.

The highland lab (`worlds/debug/labs/highland.puck`) replaces the scatter lab. It proves Puck's procedural generation
(terrain, ground cover, scatter, paths through them and water's course) in one standalone place, built to the
gallery's visual bar. Like the moon, it is somewhere else that a portal will one day reach: a different place in the
same universe. It stresses what the debug world's caldera will stress, so the pieces it adds to `worlds/standard/`
serve the valley, the gallery and the moon alike.

## The place

A remote upland basin part-way through being surveyed and settled. A layered cliff of slate and teal-grey rock
closes it to the north, its steps (each a sheer face over a grassy ledge) shedding a scree fan onto a meadow floor.
Golden-green grass grows in clumps, short over the floor and tall at the edges, with coral and cream flower drifts. A
damp hollow in the west sends a stream bed south. East lies a mossy boulder field around the half-buried ruins of
an ancient machine. A survey outpost stands on a terrace below the cliff: a relay mast, a drill rig in a cleared
excavation, survey stakes and cable runs, reached by a service track graded into the slope. The basin's far rim
streams out to the horizon.

**Look intent.** The gallery's painterly treatment (The Wind Waker, quality toon animation) with the gallery's
accent family (cream, ochre, coral orange, deep teal), but a cooler dominant palette, so a visitor reads another
place in the same universe: where the valley is warm terracotta, the highland is slate, teal-grey and golden-green.
Big value masses first, then clumped detail (Kazuo Oga's gradient before detail). Every material wears the
standard's cel style with a held teal shadow tint, as the moon wears its own. The tech uses the gallery's
architectural language (cream and ochre modules, deep teal frames, rounded openings, orange fan shades) in the
spirit of Mega Man Legends' bright ruins, Firefall's thumper drills and Horizon Zero Dawn's overgrown machines.

**References** (other people's work, kept out of the repository; each named here by its source):

| Reference | Traits to take |
|---|---|
| The Faroe Islands' terraced basalt ([geology](https://en.wikipedia.org/wiki/Geology_of_the_Faroe_Islands)) | A cliff of stacked lava flows: sheer faces (*hamar*) over grassy ledges (*rók*), thin reddish layers between flows. |
| The Quiraing, Isle of Skye ([landslip](https://en.wikipedia.org/wiki/Quiraing)) | Basalt escarpment over rounded slipped ground, pinnacles, talus at the foot. |
| Horizon Zero Dawn (Guerrilla, [GDC 2017](https://www.guerrilla-games.com/read/gpu-based-procedural-placement-in-horizon-zero-dawn)) | Ecotopes driving placement, density and colour; species weights; clearings; overgrown machine ruins. |
| Far Cry 5 (Ubisoft, [GDC 2018](https://gdcvault.com/play/1025557/Procedural-World-Generation-of-Far)) | Recipes that react to the land; species competing for ground; humidity in shade; grass following wind. |
| Ghost of Tsushima (Sucker Punch, [GDC 2021](https://gdcvault.com/play/1027214/contactUs)) | Noise-clumped grass varying height, colour and lean; wind as a core system; flower colour masses. |
| The Legend of Zelda: The Wind Waker and Breath of the Wild | The painterly direction; readable big shapes; a reusable kit of boulders and grass. |
| Mega Man Legends, Firefall | Bright, chunky tech set in green land; a drill dropped into the ground. |

## What it stresses

| Capability | Where the place shows it |
|---|---|
| Terrain bands (slope, periodic altitude, curvature) shading the ground | Cliff faces and their thin layers, grassy ledges, scree, the meadow. |
| The same bands driving scatter density | Rocks on scree and the boulder field, grass on the floor and ledges. |
| A field lattice the scatter samples | Moisture in the hollow and along the stream bed: reeds, lusher grass, flowers. |
| A field a path paints | The service track clears grass, flowers and rocks along its course. |
| Clumping and slope aspect | Grass clumps and flower drifts; lusher ledges in the cliff's shade. |
| Progressive thinning and background streaming | The meadow and rocks running out to the far rim. |
| Collision built on demand for streamed solid rocks of several variants | The boulder field and scree; a body climbs a boulder. |
| A solid hashed `jitter` placement | Stepping stones across the stream bed. |
| A sparse state table overriding single copies | Surveyed boulders carrying the survey's mark. |
| Wind bending scattered copies | Grass, reeds and flowers swaying in gusts. |

## Order of work

1. This design, then the lab's terrain: the basin floor's relief, the layered cliff, the hollow and stream bed, the
   outpost terrace and the far rim, under a painterly terrain material with the cel style.
2. The ground-cover kit in `worlds/standard/` (grass, tall grass, flower drifts, reeds, slate rocks, scrub), each
   template taking its colours and a style, scattered by programs that read bands, moisture, clumping noise and the
   track's field.
3. The outpost and the ruins, from the architecture kit and new tech pieces in `worlds/standard/`.
4. Wind: an engine lane builds the bend in the mesh passes (`lane/scatter-wind`); the lab opts its plants in.
5. One map of the world from above, read twice. A debug map (`puck map` offline, `world.map` in a running World)
   draws height and slope from the contact field, every scatter copy by variant, field lattices, spawn points,
   cameras with their view cones, paths and placements, and in a running World the bodies and their trails: what
   is where, read headless and deterministically by a person, a test or an agent. The player's minimap is a HUD
   element over the same map, baked once per world, with live markers, so it adds no second 3D view a frame.
6. The determinism test (`highland-tests.puck`) carries the scatter lab's proofs: a walker crossing streamed rocks,
   a field edited mid-run and the override table on the clock.
7. Two look-critic rounds on settled captures from every side, then the scatter lab and its test are deleted.

## Engine gaps it meets

- Scattered copies are rigid (`WorldRigidAssets`): wind is the lane's work above.
- A lattice fill has no stroke along a path (`WorldLatticeFill` holds rectangles, noise, discs and draws), so a
  track is painted as rectangles along its curve; a path stroke fill is the generic form.
- The terrain pass's own gaps (aerial perspective tied to draw distance, steep-face contact) show at the far rim
  and the cliff ([the terrain pass](terrain-pass.md)).
