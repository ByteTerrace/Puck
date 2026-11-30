# Painting wing

The gallery's painting wing, on level 0, hangs framed canvases that are doors,
as in Mario 64. Walk or jump into a canvas and you pass through it; until you
do, its glass shows where it leads. Each canvas ripples like an event horizon
(see [the ripple](#the-ripple)).

[painting-room.puck](painting-room.puck) stands the wing's room: its fins, the
pair across the room and the endless fall, which lead within the world that
stands the wing; the full-size gallery root imports it, and the debug world
through [paintings.puck](paintings.puck). That file adds the showcase paintings
onto the debug world set's other worlds, and only the debug world imports it: each showcase world's way back leads into the debug
world, which no gallery root reaches
([build/HeldWorlds.txt](../../build/HeldWorlds.txt)). The frames and the rule
that hangs a row as a portal are [painting-frames.puck](painting-frames.puck)'s,
which both share.

| Where | Painting | What it does |
|---|---|---|
| South wall, west court | `painting-garden`, gilt frame | Opens onto the garden ([garden.puck](garden.puck)), a sunset plot. The garden's `arrival` frame is the way back. |
| South wall, west court | `painting-night`, gallery frame (white mat in a black frame) | Opens onto the night field ([night.puck](night.puck)), a snowfield under stars. Its `arrival` frame is the way back. |
| South wall, west court | `painting-city`, ornate frame | Opens onto the city ([city.puck](city.puck)), a town on a river bend. Its teal `arrival` frame is the way back. |
| South wall, east court | `painting-moon`, gallery frame behind a curtain | A door opened in play onto the moon ([moon-door.puck](moon-door.puck), [moon.md](moon.md#through-the-painting)): a press on its step offers the moon an agreement ([the standard's template](../standard/agreement.puck)), the moon's rules grant it by opening the socket on its pad, and the curtain draws aside for the seat that pressed. The switch to its left lights the moon's beacon. |
| South wall, east court | `painting-galaxy`, brass frame | Opens onto the planetoid field ([galaxy.puck](galaxy.puck), [galaxy.md](galaxy.md)): six small bodies in open space, each with gravity of its own shape, toured by launch pad. The frame on the first one is the way back. |
| West fin, east face | `painting-globe`, gilt frame | Opens onto the bottle world ([globe.puck](globe.puck)), a closed room whose gravity this world owns. The post two metres before it is its lever ([globe-lever.puck](globe-lever.puck)): each press turns the room's pull a quarter turn, a second later, with whoever is inside. |
| East wall | `painting-sun`, brass frame | Opens onto Perihelion ([sun.puck](sun.puck), [sun.md](sun.md)): a rock the system's star passes once a day, the same star that lights the valley. The iron frame on its pad is the way back. |
| Middle fin east face and stair fin west face, facing each other | `painting-link-west` and `painting-link-east`, brass frames | Two paintings facing each other 12.9 m apart across the east court: step into either and step out of the other, facing out of it. |
| Floor and ceiling, east court | `painting-fall-floor` and `painting-fall-ceiling`, gilt squares | The endless fall: a body that steps onto the floor glass drops out of the ceiling glass still falling, and falls through the floor again, forever. |

Every painting is the standard's portal module
([portal.puck](../standard/portal.puck)) hung on a wall, as level 3's portals
and the lab wing's doors are the same module standing free
([gallery.md](gallery.md#the-portals)): a row that painting-frames.puck's
`paintingPortals` reads names where it hangs, its frame (the look's rings round
the canvas) and where it leads, an entry of the debug world's destinations
([destinations.puck](destinations.puck)) or, for the pair across the room,
this world itself. A painting leads to one world for good, so it stands no
panel. The floor and ceiling paintings lie flat, so each is a creation of its
own wearing the module's face.

The wing is level 0's south aisle east of the entrance lobby
([gallery.md](gallery.md#the-plan)), open to the nave through the arcade, under
a "PAINTING WING" board where the lobby meets it. Three fins stand out from its
windowless south wall and make it two courts, the last screening the south-east
stair that fills its east end.
The wing's own downlights and a track of wall washes over each wall painting
(`wing-down-*` and `wing-wash-*`, gallery/gallery.puck) light it whatever the lobby's
switch says, and each canvas, which shows a live view, lights it further. Each painting has a plaque; the floor painting's lies on
the floor before it, and a rail rings the hole in level 1's floor over the
ceiling painting (below).

`debug.go painting-room` stands a body where the lobby meets the wing, looking
along it, and `debug.go portals` before the west court's south wall, where the
chase camera frames its paintings. `debug.go
portal-garden`, `portal-night`, `portal-city`, `portal-galaxy`, `portal-globe`,
`portal-link` and `portal-fall` stand it before each painting, facing it.

The brass diamond on a teal keel beside the linked paintings is the
[portal row witness](portal-rows.puck): authored triangles and a field carried
by one body. The tour holds it across the glass and withdraws it, then does the
same with the rigid stand-in. They exercise clipping for host, in-place and
copy rows; [the arrival memo](../../docs/plans/arrival-proportional.md#windowed-r1c-verification-request)
owns the counter and capture checks.

## Walk in

Issue each line through the console or the World's MCP attachment.

- The garden: `debug.go portal-garden`, then walk ahead. The body arrives at the
  garden's `arrival` frame walking -Z. Turn round and walk +Z into the frame
  and it comes back out of the painting. The garden's `far` frame, twelve metres
  on, is a second way back.
- The night field: the same from `debug.go portal-night`.
- Across the room: `debug.go portal-link`, then walk ahead (west). The body
  comes out of the east painting walking west, back across the room.
- The endless fall: `debug.go portal-fall`, then walk ahead onto the floor
  painting. A body posed above it (`body.pose 62.325 3 18.775 0 0 0`) falls onto the
  glass and in.

A headless seat keeps its heading at -Z, so there `body.fly` walks along the
heading and a sideways walk is a strafe: `body.pose spawn:portal-garden`, then
`body.fly 1 0 0 0 0 0 2` walks -Z into the garden painting, and `body.pose
56.425 0.05 14.975 90 0 0`, then `body.fly 0 -1 0 0 0 0 2` walks -X into the west
painting.

A door fires once the body's origin, at its feet, passes through the glass. A
wall painting's canvas reaches the floor, so the feet cross it, and the wall
behind the glass holds nothing back while the body stands in the opening
(`WorldPortalHoleContactField`), and offers nothing to climb or anchor to through
the glass, so a walk into the door is not taken for a climb up the wall.

## The endless fall

The floor and ceiling paintings are a shaft in the debug world itself: both name
the destination `self`, which references the debug world's own document, so the
transfer resolves to the running World
(`world.destinations` reads `active=global:gen0@boot`), and each crossing moves
the body in place rather than transferring it to another world.

A body falling out of the ceiling painting needs 2.2 m of air over its head, so
level 1's floor is holed over the ceiling painting (`fallSlab` in
[gallery/gallery.puck](gallery/gallery.puck)) and railed on level 1. The hole is a real hole: a body
that falls into it from level 1 falls through the ceiling painting's back and
onto the floor painting, and from there it is in the loop.

- Each crossing narrates on stderr:
  `[world.transfer: transfer=24 'boot' seat 1 crossed painting-fall-floor/glass -> painting-fall-ceiling/glass in place, at (66.00, 4.11, 22.60) moving (0.00, -10.20, 0.00) m/s, scale 1.00]`.
  The fall speeds up on each lap until it holds at the Moth's 40 m/s sink
  speed (its `fall` hold's `envelope.sinkSpeed`).
- `body.where 0` gives the pose and `vel=(x, y, z)`, the authoritative velocity
  in metres per second.
- `world.portals` lists every face; `inside=1` on `painting-fall-floor/glass`
  means the seat stands latched just through its glass.

The floor glass shows the shaft as seen from just under the ceiling glass, so
the shaft repeats down through it to `views.nestingDepth` levels, the deepest
showing the fallback colour.

### Get out

Press Backspace (or the play wheel's Respawn sector on a pad) to respawn at the
stage spawn. From the console,
pose the body out of the shaft: `body.pose spawn:stage` returns it to the origin,
or `debug.go portal-fall` stands it before the floor painting. Flying out sideways
(`body.fly 0 1 0 0 0 0 1`) also works: a crossing keeps planar velocity, so the
body leaves the glass's footprint.

## The ripple

Each canvas is an opening whose source authors `ripple: true`
(`WorldScreenSource.Session.Ripple`, valid only under `projection: window`).
Presentation only; nothing in the simulation reads it.

- Idle: the canvas image is refracted by three slow interfering waves, with a
  faint caustic highlight riding them.
- Contact: a body whose middle (or, on the floor and ceiling glass, whose feet)
  comes within 0.45 m of the glass, inside its outline, sends concentric rings
  from the point it touched across the whole canvas, fading within about a
  second. A body that passes through sends stronger ones, and a body that
  arrives out of a painting rings it. Up to four contacts show at once and sum.
- The opening is reactive in a temporal view, so the moving refraction is not
  smeared by the history.

The contacts come from the bodies' render poses and the presentation clock
(`WorldOpeningRipples`); the shading is `sdfOpeningRipple` in
`shade/sdf-environment.hlsli`. A presented capture shows it:
`world.screenshot <path.png> presented 8`, then `world.wait captures 30`.

## Testing

A same-world pair cannot be booted by a `puck test` block: the generated world
carries a minted document id, so the destination `self` (which names the
`debug` document) resolves to another world instead of the running one. Show the
linked pair and the fall by running the debug world headless and driving it with
the lines above, reading each crossing's `world.transfer` echo.
