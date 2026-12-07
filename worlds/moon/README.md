# The moon

The moon is a world of its own ([moon.puck](moon.puck)): a cratered sphere
600 m in radius whose pull points at its centre. It belongs to no other
world's package. Its home planet shows it in the sky, stands a door onto it and
hands a climbing body across a seam to it. Today the home planet is the debug
world ([../debug/moon-link.puck](../debug/moon-link.puck)). Any other world may
link it with a door alone, as the world-link lab does
([../debug/labs/world-link.puck](../debug/labs/world-link.puck)): the moon's
frame sends each traveller back out of the door it came through. The gallery
links no other world, so it shows no moon; it imports `frame.puck` as a
library alone, for the sun's star and the space past the air, and keeps its own
day, sun path and companion ([../gallery/day-system.puck](../gallery/day-system.puck)).
A library import selects the names it takes (`import "../moon/frame" { sunStar }`),
so the package's day (`systemDay*`) and `sunTurn` stay out of the importer's scope.

| File | What it holds |
|---|---|
| [frame.puck](frame.puck) | The system: where the moon stands against the planet, both pulls, the seam derived from them, the shared sun and day, and `moonView`, the sky layer a planet shows the moon with |
| [surface.puck](surface.puck) | The cratered ball, divided into source tiles by the bake, its craters and regolith, and the pad at the north pole |
| [formations.puck](formations.puck) | The basalt: an arch, spires and columns at named sites, and the boulders strewn over the ground |
| [moon.puck](moon.puck) | The world: its pull and tides, the pad, the frame that sends each traveller back, the beacon, its sky and exposure, and the rows that follow the planet |
| [link.puck](link.puck) | What a linking world writes: `moonEntry`, the moon as its portal library names it, and `moonDoor`, a gilt frame wired to it |
| [link-sky.puck](link-sky.puck) | A linking world's sky: the system's sun and day, with the moon hanging where `moonCentre` puts it |

## The look

The reference is the moon seen through the portal in
[The last branch goes to the moon](../../docs/game/art/gallery-inspiration-pack/last-branch-goes-to-the-moon.png):
silver-lilac powder ground, arching basalt formations, a deep midnight-violet
sky and the blue-green planet hanging beyond a still horizon. The ground is
shaped after real lunar craters, simplified until it reads at a glance:

- **Craters are bowls in a raised rim**, and every one follows the sphere
  (`terrainCrater` in the standard's [terrain.puck](../standard/terrain.puck)):
  a cone lifts the rim and its outer flank, which falls away at a fixed slope
  until it meets the ground, and a sphere carves the bowl, its edge passing
  through the crest. A crater is a direction, a radius and depths in shares of
  that radius, so one recipe scales from a 3 m pock to the 165 m crater under
  the planet. Fresh simple craters are about a fifth as deep as they are wide
  (Pike); these are shallower, so a walker crosses most of them.
- **Large craters grow a central peak**, as lunar craters do once they pass
  about 15 km across (Pike); here each landmark sets its own, and a field
  gives one to every crater at least `peakFrom` metres in radius.
- **Many small craters, few large ones.** Twelve named landmarks are placed by
  hand where a traveller meets them; medium and small craters are laid on a
  jittered golden-angle lattice over the sphere (`roundCraterField`), and the
  ground within 170 m of the pad is pocked thickly with small ones on the same
  lattice over that cap, each crater kept clear of everything laid before it
  and of the pad and the formations.
- **Young craters are bright.** Fresh ejecta is paler than the regolith round
  it until space weathering darkens it (the reason lunar ray craters such as
  Tycho stand out), so about a quarter of the craters are painted with a paler
  material, floor, walls and blanket alike.
- **The regolith** is one silver-lilac material painted by terrain bands: a
  deeper lilac on crater floors and steep walls, paler on what stands over the
  plain, broken by a slow mottling. Pocks under a metre, at two sizes, tilt its
  light (`shadePocks` in the standard's [shading.puck](../standard/shading.puck))
  rather than being modelled.
- **The basalt** is dark slate-violet, dusted pale wherever it faces up, so it
  reads against the silver ground from far off. Its formations carry a little
  relief of their own and collide as the field the bake draws, so a body walks
  under the arch and climbs the columns. Boulders are scattered over the
  sphere (`radialScatter`), thickest on rims and walls where impacts throw
  them, and none on the pad.
- **The sky** is midnight violet from the ground and from orbit, bright enough
  under the sunlit ground's exposure to read as a colour, not as black.

Sources: R. J. Pike, "Size-dependence in the shape of fresh impact craters on
the moon", in *Impact and Explosion Cratering* (1977), 489–509
([abstract](https://ui.adsabs.harvard.edu/abs/1977iecp.symp..489P/abstract));
R. J. Pike, *Geometric interpretation of lunar craters*, USGS Professional
Paper 1046-C ([report](https://pubs.usgs.gov/pp/1046c/report.pdf)); the
[ray system](https://en.wikipedia.org/wiki/Ray_system) and
[Copernican period](https://en.wikipedia.org/wiki/Copernican_period) articles
and J. R. Elliott et al., *Icarus* (2018)
([paper](https://eaps.purdue.edu/minton/docs/Icarus%202018%20Elliott.pdf)) for
why fresh ejecta is bright and darkens with age.

## How the two worlds are linked

The moon and its planet share one frame up to a shift: a point at `p` on the
moon is the point `p + moonCentre` of the planet. Everything below follows
from that one relation.

| Link | The planet's side | The moon's side |
|---|---|---|
| Seeing | A sky `view` layer of the moon's far product (`moonView`), anchored where the moon's origin stands | A sky `view` layer of the planet's far product, so the valley rises over the horizon as a traveller walks south |
| Crossing by door | The `moon-door` portal on the west lawn, wired to the moon's `arrival/glass`; while its glass stands under `moonDoorFarBelow` pixels on the display it shows the moon's far product and holds no residency of the moon | The `arrival` frame on the pad, which sends each traveller back out of the door it came through, and one that came by none to the planet's `moon-door/glass`; its glass is a mirror |
| Crossing by seam | The `sky` adjacency, level with the point where the two pulls balance | The `sky` adjacency seen from above |
| One clock | The planet owns `day` | The moon's `day` follows it, so the moon's lit side is the side the planet's sun is on |
| Acting | The `moonBeacon` switch beside the door | `moonBeacon` follows it, and the moon's own rule lights the pad's beacon |

## Getting there

In the debug world, `debug.go moon-door` stands a body before the door with the
moon hanging over it. Walk into the glass and you step out of the frame on the
moon's pad; walk back into that frame and you step out of the door on the lawn.
The frame's glass is a mirror, since it leads each traveller somewhere of its
own: `body.place` names the way a body came (`came=`), and `world.portals`
names the frame's fallback. Press the context button at the switch beside the
door to light the beacon on the pad, which the door's glass shows.

From the world-link lab (`--world worlds/debug/labs/world-link.puck`),
`debug.go moon-door` stands a body before the lab's door; the moon's frame
brings it back to the lab. The lab and the moon may run on two hosts: the way
back records the address the lab listens at, and the frame returns the body
there through the same reservation a door to another host takes. A lab that no
longer answers, or refuses the body, sends it to the frame's fallback, the
planet. Whether the planet lands it is
[custody's question](../../docs/decisions/worlds-and-federation.md#every-arrival-is-decided-by-custody-records-at-one-door):
a world lands a traveller only from the world that minted it, or back from the
world it sent it to. The planet takes back a body of its own and takes a body
the moon minted. A body the lab minted is neither, so under that rule the
planet refuses it, the frame turns it back as a mirror, and it stays on the
moon with the refusal named on `world.portal`. The rule is designed and not
built: today the planet lands such a body. On two hosts the lab's door glass
and sky show nothing of the moon, since a window or sky view observes only a
world its own host runs; the moon's host relaying them is open work
([remote content](../../docs/plans/remote-content.md), step 7).

The north pole faces away from the planet: the arrival stands where a body's up
is the world's up, since a crossing turns a body about up only. Walk south from
the pad to see the planet rise.

`--world worlds/moon` boots the moon as the boot world, alone. Its followed
rows, its sky and its seam read the planet only while something runs it, and a
read starts no world ([the decision](../../docs/decisions/worlds-and-federation.md#who-a-follower-follows-and-what-a-read-starts)):
the day runs from its authored start, the beacon stays dark and the sky below
is clear until a traveller takes the frame's way home or sinks through the
seam, which starts the planet as any arrival does.

## What it does not do yet

- The crater count is held down by the bake. The moon draws tens of millions
  of triangles near the pad and a cold bake takes minutes, bound by the bake's
  CPU stages ([terrain pass](../../docs/plans/terrain-pass.md), item 1). A
  contact query walks a few dozen instructions however many craters stand, but
  each costs about 150 ns of interval arithmetic, so one walking body costs
  about a millisecond of motion a tick, which a crowd cannot afford
  ([open items](../../docs/plans/open-items.md), relieved ground).
- Walking on the RTX 2060 under Direct3D 12, the probe lighting falls behind
  the moving windows (`moving-geometry-behind:` with `scene-build`,
  `trace-owed` and `unwritten`); the same state on other worlds is tracked in
  the [wave](../../docs/plans/wave.md)'s lighting row. Walking over meshes
  that have landed misses no refresh. The moon's missed refreshes come
  while meshes land, in the first seconds after a boot or a teleport: the
  frame thread stalls on the mesh staging, the store's plan and the upload's
  fence ([open items](../../docs/plans/open-items.md), an arrival stalls the
  frame thread).

- The ship, its launch pad and the round trip by flight live only in the prior
  art (`experimental/debug-world/launch.puck` and `moon-route.puck`). The seam
  is linked, but nothing in the debug world flies a body up to it yet.
- The moon's door is always open. The prior art's doors that the two worlds
  agree to open in play (`experimental/debug-world/moon-door.puck`, through the
  standard's `agreement.puck`) are not rebuilt here.
- The second, darker moon, the sun's own world and its companion star are not
  built.
- The moon's home is one named world, by design: its `day`, beacon, sky and
  seam read the debug world whichever world a traveller came from, and only the
  way back is each traveller's own. Reached from the world-link lab, the moon
  keeps its own day, since the lab is no planet of its system.
- The frame's glass is the mirror rather than a window onto each viewer's own
  way back, which one shared window cannot show.
