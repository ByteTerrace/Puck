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

1. The look, which two critic rounds failed (the second found the guy wires, the orange blocks, the overhanging
   boulders, the ground's arc line and the HUD box fixed, and the excavation, the flowers, the rim, the ledges and the
   value masses better). What the second named, most important first:
   - The meadow beyond the cover is a flat lime lawn: the ground needs its own clumped gold-and-green paint and flower
     colour masses in a tint the cover's blades fade into, and the turf pulled from lime toward golden-green. The
     cover's edge itself now fades (each copy shrinks into the ground over its last share of the band).
   - The cliff reads as stacked boxes: long continuous flows of varied thickness, columnar jointing within each face
     instead of block cells, partings that follow each flow and stay off the pinnacles, teal in the slate, tapered
     jagged pinnacles, and a talus apron at every foot. The black slots between some blocks are the shade-side walls
     of the faces' narrow notches (the shadow view shows them turned from the sun, with the notch's own cast shadow),
     not gaps in the bake: the rebuild's continuous flows remove them.
   - The treatment barely showed because the lab's own style was nearly continuous (a 0.1 threshold, 0.2 softness and
     half the cosine's form kept); the engine's band is sound (an extreme style bands every face). The style now bands
     at 0.3 over 0.05 with a teal shade, which reads on faces turned from the sun; under the low south-west sun on
     south faces few faces are, so the light's direction and the sky's share of the light are the next lever. One
     boulder silhouette at one scale repeats, with moss on its side faces.
   - The far rim's sectors read as giant boulders: two or three layered ridgelines with broken silhouettes, foothills
     out of the meadow and stronger haze a layer; the clouds are smudges.
   - The stream bed reads as a gutter with no water; the ruins as plain sculpture with no plating, seams or broken
     structure; the drill as a surveyor's tripod; the terrace's mound as poured concrete; the terrace's flowers still
     sit on pale pads.
   - The track runs as straight slabs with sharp elbows (authoring: a swept path would curve it), and its gravel's edge
     against the bank is ragged where the bake gives each triangle one material. The grass's clearing along it is a
     stroke now and follows its curve.
   - Unexplained: a pool that reads black or white by view (recheck once the lighting settles), and a small black dash
     on the meadow.
2. The player's minimap as a HUD panel, which waits on HUD frames showing uploaded producers (the open items).
3. The frame bar on the Steam Machine with every cover in the wind, read under the quiet lease on a benchmark route
   of the lab's own.

## Engine gaps it meets

- Aerial perspective is tied to the draw distance ([the terrain pass](terrain-pass.md)'s step 6), which shows at the
  far rim.
