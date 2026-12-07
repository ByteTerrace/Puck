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

## What remains

The terrain, the ground cover in the wind, the outpost and the ruins, the determinism test and the map product
(`puck map`, `world.map`, and the `worldMap` producer on the outpost's survey screen) stand; the scatter lab is
retired.

1. The look, which three critic rounds failed. The third rated the meadow, the cel band, the far rim, the pinnacles,
   the boulders' variety, the stream, the ruins, the drill and the value masses better than the second, and the cliff,
   the terrace's mound, the clouds and the boulders' moss not fixed. `puck look` measures each view: the second
   round's sat 60 to 99% in the middle value band with lime and yellow at 0.48 saturation; the third's cliff, hollow,
   terrace and ruins views hold 39 to 52% there, while the overview and the rim view still hold 72 to 81%, and no view
   has a true dark or a light accent. What the third named, most important first:
   - The cliff is still offset box cells with a crenellated crown and rounded lips. It wants flows that run unbroken
     across the basin with chipped lips, its joints as lines in the paint alone, and ledges with eroded edges. Its
     talus read as flat terracotta ramps; since then the aprons are grey-brown scree with a rubble cover on them,
     which no round has judged. The dark blotches on its faces are the cel band crossing the faces' relief (the shadow
     view shows the faces unshadowed): under a sun that rakes along the cliff a face's relief turns its normal either
     side of the band, so flatter faces or a less grazing sun remove them.
   - No three-value structure: deep teal shade under the lips and on the faces turned away, a mid meadow, a light
     horizon and sky, and one light accent a view. The sky's share of the light sets how dark a shade can go; whether
     an author can lower it is unchecked.
   - The far rim is layered and hazed now, but its peaks are clean planes. It wants eroded ridgelines with broken
     silhouettes. Its flat-cut tops were the prisms' own taper and are points now, unjudged. The clouds still read as
     smudges at the cloud layer's softness of 0.07; whether the layer can draw a hard painted edge is unchecked.
   - The meadow's paint read as a few huge blobs and its dominant hue as mustard; since then the gold is greener, at
     half the strength, in patches some fifteen metres across, unjudged. Past the cover's reach the ground is paint
     alone, flower drifts show only as dots, and the ledges' scrub stands in rows.
   - The water has no depth colour, shallows or foam. The third round saw black pits at the hollow's and the pool's
     lowest points in three views; the pool's close view shows none now, and no pick has named what they were.
   - The ruins have a seam, a band, a liner and fallen plates but still read as smooth sculpture: panel lines, deep
     teal frames, ribs and rounded openings. The boulders are one chamfered brick in three proportions, with moss
     still on side faces.
   - Since the third round, unjudged: the track and the stream each follow a smooth course (`course`), the track's
     gravel a creation of its own with round joints on a graded embankment, the stream one channel under calmer
     water; the terrace's pad rolls off at its shoulders; the drill's string runs into its pit; the flowers keep off
     the terrace and stand on ground of their rosettes' green. The lab's close cameras (`highland-track`,
     `highland-ramp`, `highland-pool`, `highland-stream`, `highland-rig`) hold these details for `puck look`.
2. The player's minimap as a HUD panel, which waits on HUD frames showing uploaded producers (the open items).
3. The frame bar on the Steam Machine with every cover in the wind, read under the quiet lease on a benchmark route
   of the lab's own.

## Engine gaps it meets

- Aerial perspective is tied to the draw distance ([the terrain pass](terrain-pass.md)'s step 6), which shows at the
  far rim.
