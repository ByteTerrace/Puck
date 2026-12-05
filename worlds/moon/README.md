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
| [surface.puck](surface.puck) | The cratered shell, divided into source tiles by the bake, and the pad at the north pole |
| [moon.puck](moon.puck) | The world: its pull and tides, the pad, the frame that sends each traveller back, the beacon, its sky and exposure, and the rows that follow the planet |
| [link.puck](link.puck) | What a linking world writes: `moonEntry`, the moon as its portal library names it, and `moonDoor`, a gilt frame wired to it |
| [link-sky.puck](link-sky.puck) | A linking world's sky: the system's sun and day, with the moon hanging where `moonCentre` puts it |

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
longer answers, or refuses the body, sends it through the frame's fallback to
the planet. On two hosts the lab's door glass and sky show nothing of the moon,
since a window or sky view observes only a world its own host runs; the moon's
host relaying them is open work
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
