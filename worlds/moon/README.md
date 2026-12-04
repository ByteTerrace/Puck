# The moon

The moon is a world of its own ([moon.puck](moon.puck)): a cratered sphere
600 m in radius whose pull points at its centre. It belongs to no other
world's package. Its home planet shows it in the sky, stands a door onto it and
hands a climbing body across a seam to it. Today the home planet is the debug
world ([../debug/moon-link.puck](../debug/moon-link.puck)), the only world that
links it. The gallery links no other world, so it shows no moon.

| File | What it holds |
|---|---|
| [frame.puck](frame.puck) | The system: where the moon stands against the planet, both pulls, the seam derived from them, the shared sun and day, and `moonView`, the sky layer a planet shows the moon with |
| [surface.puck](surface.puck) | The ground: eight octant sectors of one cratered sphere, and the pad at the north pole |
| [moon.puck](moon.puck) | The world: its pull and tides, the pad, the frame home, the beacon, its sky and exposure, and the rows that follow the planet |

## How the two worlds are linked

The moon and its planet share one frame up to a shift: a point at `p` on the
moon is the point `p + moonCentre` of the planet. Everything below follows
from that one relation.

| Link | The planet's side | The moon's side |
|---|---|---|
| Seeing | A sky `view` layer of the moon's far product (`moonView`), anchored where the moon's origin stands | A sky `view` layer of the planet's far product, so the valley rises over the horizon as a traveller walks south |
| Crossing by door | The `moon-door` portal on the west lawn, wired to the moon's `arrival/glass` | The `arrival` frame on the pad, wired back to the planet's `moon-door/glass` |
| Crossing by seam | The `sky` adjacency, level with the point where the two pulls balance | The `sky` adjacency seen from above |
| One clock | The planet owns `day` | The moon's `day` follows it, so the moon's lit side is the side the planet's sun is on |
| Acting | The `moonBeacon` switch beside the door | `moonBeacon` follows it, and the moon's own rule lights the pad's beacon |

## Getting there

In the debug world, `debug.go moon-door` stands a body before the door with the
moon hanging over it. Walk into the glass and you step out of the frame on the
moon's pad; walk back into that frame and you step out of the door on the lawn.
Press the context button at the switch beside the door to light the beacon on
the pad, which the door's glass shows.

The north pole faces away from the planet: the arrival stands where a body's up
is the world's up, since a crossing turns a body about up only. Walk south from
the pad to see the planet rise.

`--world worlds/moon` boots the moon as the boot world. Its sky, its frame home
and its followed rows observe the planet, so the debug world starts beside it.

## What it does not do yet

- The ship, its launch pad and the round trip by flight live only in the prior
  art (`experimental/debug-world/launch.puck` and `moon-route.puck`). The seam
  is linked, but nothing in the debug world flies a body up to it yet.
- The moon's door is always open. The prior art's doors that the two worlds
  agree to open in play (`experimental/debug-world/moon-door.puck`, through the
  standard's `agreement.puck`) are not rebuilt here.
- The second, darker moon, the sun's own world and its companion star are not
  built.
- The moon's home is one named world. A second planet linking it (the official
  world) needs the way home to lead back to wherever a traveller came from.
