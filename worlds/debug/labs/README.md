# The labs

A lab is a small world that tests one behaviour, or a set of behaviours that
must be tested together, without the rest of the debug world. Each imports the
standard and only what its subject needs, so it bakes in minutes and settles
before anything is judged. Booting the whole debug world to test one feature
costs a long cold bake that may never settle on the lesser machines; a lab is
the place to judge that feature instead (AGENTS.md, the labs ruling). The whole
debug world is still booted for composition, seams and the benchmark route.

Every lab is also a room players reach. The gallery's lab wing, in level 0's
north aisle, stands a door for each lab ([lab-wing.puck](../lab-wing.puck)):
walk into a door's glass and you come out of the lab's `arrival` frame; turn
round and walk into the frame and you come back out of the same door. So each
lab also proves the cross-world crossing it is reached by.

## The wing

[gallery/layout.puck](../gallery/layout.puck)'s `labWingPlan` holds one row a
lab: its id, the arcade bay its door stands in, its document, its plaque and
whether it is open. Adding a lab is one row there and a document here that
expands [lab-kit.puck](lab-kit.puck)'s `labWayBack` with the same id. A row
whose `open` is false keeps its door and plaque, its glass reading OPENING
SOON, and names no destination, so it costs nothing until its lab lands.

The doors stand on the aisle's second tile row in from the north wall, glass
toward the nave, in a court either side of the tree's bay. A door's plaque
stands at its right, so a bay holds one door; once every bay but the tree's
(and the corner stairs') is taken, a door stands on the pier between two bays,
`labWingRowStagger` tile rows nearer the nave, clear of its neighbours' plaques
(a plan row's `bay` is then a half number and its `row` is that nearer row):

| Door | Bay | Lab | Open |
|---|---|---|---|
| `lab-seating` | 1 | [seating.puck](seating.puck) | yes |
| `lab-climbing` | 2 | [climbing.puck](climbing.puck) | yes |
| `lab-light` | 3 | [light.puck](light.puck) | yes |
| `lab-lights` | 3.5, staggered | [lights.puck](lights.puck) | yes |
| `lab-surface` | 4 | [surface.puck](surface.puck) | yes |
| `lab-formation` | 4.5, staggered | [formation.puck](formation.puck) | yes |
| `lab-moth` | 5 | [moth.puck](moth.puck) | yes |
| `lab-loadout` | 7 | [loadout.puck](loadout.puck) | yes |
| `lab-shapes` | 8 | [shapes.puck](shapes.puck) | yes |
| `lab-tree` | 9 | [tree.puck](tree.puck) | no |
| `lab-board-games` | 10 | [board-games.puck](board-games.puck) | yes |
| `lab-portals` | 11 | [portals.puck](portals.puck) | yes |

In the debug world, `debug.go lab-wing` stands a body at the aisle's west end
looking down the doors, and `debug.go lab-<id>` before each door, facing it.

A door is the standard portal module ([portal.puck](../../standard/portal.puck))
standing free, wired to its lab ([destinations.puck](../destinations.puck)),
and its glass is the module's portal face (`portalFace`): it shows the lab live
while you stand outside and ripples when a body touches it. A lab's way back
leads to the gallery booted alone ([gallery-root.puck](../gallery-root.puck)),
never the debug world, which no lab reaches while it is held
([build/HeldWorlds.txt](../../../build/HeldWorlds.txt)). Its `arrival` frame is
dark glass (a `none` source): a window back onto the gallery would start the
whole gallery beside a lab booted alone, which is what a lab exists to avoid.
The gallery starts only when a body crosses back.

## Booting a lab

Start a lab directly with the `puck` server: `puck_world_start` with
`document: worlds/debug/labs/<lab>.puck` (and `windowed: true` on a granted GPU
leg). By hand, `--world worlds/debug/labs/<lab>.puck` on the
[puck-world recipe](../../../.claude/skills/puck-world/SKILL.md#running-it).
Every lab is built on the stage (`basis: "../stage"`, which seats the Moth through
the standard player module) and imports [lab-standard.puck](lab-standard.puck),
so getting about needs nothing new. `debug.go <place>` (lab-kit.puck's
`goCommand`, the debug world's own command) poses a body at any of the lab's
places in the labs that author it; elsewhere `body.pose spawn:<place>` does.

## What every lab carries

A lab imports [lab-standard.puck](lab-standard.puck), one import that brings:

- **The controller UI**: the debug world set's controls
  ([set-controls.puck](../set-controls.puck), over the standard's), whose binding
  bar, play wheel and HUD show what each button does.
- **Noclip**: the debug world's ([noclip.puck](../noclip.puck)), the seat's
  `noclip` channel, so `body.press noclip` switches collision off and on. Its
  bindings are noclip.puck's own, and the lab layer binds nothing.
- **A sky mode** ([lab-time.puck](lab-time.puck)): `day`, `night` or `active`,
  booting in `day`. A lab's sky is never the debug world's 24-minute cycle by
  default. Day holds the sky clock at noon and night at midnight, so a look or a
  timing reading is judged under a pinned sky; active lets the lab's day cycle
  run from where it stands.

A new lab gets all three by importing `lab-standard` (and `lab-kit` for its way
back), and a day cycle for the sky mode to hold: [still-noon.puck](../still-noon.puck)
is the default, and a lab with a sky of its own (light, surface, tree, tunnel)
imports that instead.

The mode is one state cell, `labTime` (0 day, 1 night, 2 active). Set it with
`lab.sky.day`, `lab.sky.night` or `lab.sky.active`, or
`world.state.cell.set labTime $value <0|1|2>`. Holding writes the `day` row back
to the hour `labHours` names whenever the cycle's advance has moved it, so the
cycle's own clock is the only one. A lab whose day mode should hold another hour
redeclares the table (`light.puck` holds half past eleven, `surface.puck` half
past eight):

```puck
state {
  world {
    table labHours {
      day = (8.5 / 24)
    }
  }
}
```

## What a settled judgement needs

A look in a lab is judged only once the scene has settled
([the definition](../../../.claude/skills/verification/SKILL.md#readings-and-measurement));
a capture taken earlier is marked partial and carries no verdict. Pin the time where the subject depends on it (each lab boots in its sky's day
mode, `labTime` 0, and a `world.state` read of `day` confirms it) and read what the camera sees before
naming anything in a frame (`world.view.camera`, `world.view.pick`).

## The labs

### Climbing

[climbing.puck](climbing.puck): the Moth's climb (`climbAction`, granted by her
[contract](../avatars/moth/contract.puck)) on a studio floor under a
held midday. Three bays face the seat along one line, which boots before them
facing +Z ([climbing-plan.puck](climbing-plan.puck) holds the plan):

- `climb-practice`: a holdable face 6 m tall before a block whose top is floor,
  for a climb, a top-out and a mantle;
- `climb-net`: the gallery's rope net panel, a toy-lattice frame whose net is
  the standard's rope net (the placement's `net` facet), 5 m across and 4 m
  tall, which a body takes by walking into it, climbs and sets swinging;
- `climb-wall`: the gallery's climbing wall at the gallery's size
  ([climbing.md](../../../docs/plans/climbing.md)) as far up as the height of
  level 3: the standard's kit (`worlds/standard/climbing.puck`) as the hall
  stands it, with the same routes
  ([gallery/climbing-routes.puck](../gallery/climbing-routes.puck)) to that
  height, its frame, the holds and the pad. The hall's wall runs on to its
  ceiling with no ledge; the lab's ends in a coping whose top is a ledge, with
  a landing past it, so a climb here ends in the climb's mantle.

Places: `hero` (12 m before the faces), `climb-practice`, `climb-net`,
`climb-wall` (3 m before each); `debug.go <place>` poses a body there, facing the
face. The regions `place-climb-wall-top` and `place-climb-net-high` end the
routes. Settled when the bake's done line has printed; the climb itself is judged
in motion (a presented burst while she climbs), not in stills.

The routes `climb-wall` and `climb-net` play the two climbs through seat 1's
own controls (`world.benchmark run climb-wall`), and
[climbing-wall-tests.puck](../climbing-wall-tests.puck) and
[net-tests.puck](../net-tests.puck) run them headless on this lab
(`puck test worlds/debug/climbing-wall-tests.puck`). The hall's own wall and net
are played by the debug world's routes `climbing-wall` and `net-climb`
([benchmark-route.puck](../benchmark-route.puck)).

### Light

[light.puck](light.puck): one room a subject round a plaza, under the held
midday ([light-noon.puck](light-noon.puck): the real sun's size, so a window's
patch stays crisp) and the debug world's thin air, so no subject's light
reaches another's:

- `light-mirror`: a room floored in the gallery's glossy tile (`lookTile`,
  `lookFloorRoughness`), lit through a wide east window, with a dark pier and a
  clear glass balustrade (`lookGlass`): the screen-space reflections of a pier,
  a window and glass on a floor seen at a glance, and clear glass against light;
- `light-occluders`: a roofed room behind a baffle under a bright pendant lamp
  holding a standing citizen and three props with the standard's
  `propOcclusion` (a crate, a drum, a plinth); walk the Moth in to add her
  body's occluder. Each darkens the floor about it and shadows the lamp, which
  outshines the little daylight round the baffle (`world.occluders` lists them);
- `light-night`: a closed room behind a baffle, dark but for its own light:
  three bare bulbs, a screen showing the test pattern and a console whose panel
  is an emitter face (`lightsAs: Face`);
- `light-stained`: a closed room whose east wall holds the gallery's stained
  glass bay (`stainedGlassBay`, the gallery's `lookStained`), the sun coming
  through it in colour onto the floor;
- `light-barrier`: an open-fronted bay holding the gallery's magic barrier
  (`filmArch`, the gallery's `lookBarrier`), standing free so a body passes
  through it;
- `light-haze`: a hall 30 m long, closed but for its doorway and lit by three
  bulbs, for the thin air's haze indoors (it must not glow with the open sky).

Places: `hero` on the plaza and `light-<room>` 3 m before each doorway. The
night room and the haze hall settle only once the irradiance volume has
converged; read `world.exposure`'s `camera=` there before judging.

### Lights

[lights.puck](lights.puck): one straight avenue of 512 point lights spaced every
0.5 m across 255.5 m of neutral studio floor (`x = -127.75..127.75`, `z = -6`),
grouped into 16-lamp colour bands (amber, warm gold, mint, ice blue) under a
held midnight sky (`labHours.day = 0.0`). Each lamp's 450-lumen range reaches
only its own ~8 m stretch, so the host's `SdfLightGrid` bins the row across 32
cells and each depth-split 8×8 cluster lists only the ~17 local lamps whose
spheres meet its box (`cluster-lights` and `lights-dropped` on
`world.counters gpu pass sdf.world$views-filter`).

`lights.look center|west|east|row` frames a band square on or sights down the
whole 512-lamp avenue from the west end (`row`), separating near, middle and far
depth clusters; `view.override camera auto` hands the chase camera back. Places:
`hero`, `lights-west`, `lights-east`, `lights-row`.

### Surface

[surface.puck](surface.puck): the standard's patterns (fractal noise, ridged
noise, cell cracks, bricks) on panels facing the seat, in rows 10 m, 20 m and
46 m north of its line, each row on its own stretch of floor. Each panel carries
its pattern twice: as colour (the standard's `crackFace` and `brickFace`, and
the lab's noise faces), which reads in any light, and as relief, which the sun
picks out at a grazing angle. Every pattern stands as a pair: band limited on the
right (`filterScale` 1) and unlimited on the left (`filterScale` 0 for the
noises, no pixel floor on the edge ramps), so shimmer reads as the difference
between the two in a presented burst
(`world.screenshot <path.png> presented 8`), never in a settled still. Along the
floor's south side a sight line runs 150 m east, a marker post every 10 m,
through fog at a visible density with an authored `anisotropy` of 0.6. The sun
is held at half past eight, 28 degrees up and 35 degrees round from the line
toward the panels' side ([surface-sky.puck](surface-sky.puck)), so it lights
the panels' faces and a view east along the line looks into the forward glow.

`surface.look near|middle|far|sight` frames a row square on from its viewing
distance, or the sight line from its head, with the operator camera, and parks
the body out of view; `view.override camera auto` hands the view back. Judge
each row from that command so every capture frames it the same way.

Places: `hero`, `surface-near`, `surface-middle`, `surface-far` (6 m before
each row) and `surface-sight` (the sight line's head, facing east along it).

### Moth

[moth.puck](moth.puck): where the Moth's look, motion and camera are judged,
on a grey floor under the held midday. Eight stations stand apart, each course
running north (-Z, the way she faces) from its spawn point, and nothing here
adds or re-authors an ability: the walk, run, jump, dash, mantle, climb and jetpack
are her forms' own ([contract.puck](../avatars/moth/contract.puck), read by the standard player module).

- `look-stage`: a closed grey room round the origin, lit only by its own lamps
  (a key, a fill, a rim light behind her on each side and a wash on the walls,
  so no sky tints the card), whose doorway a screen hides from every camera.
  `moth.look front|three-quarter|side|back|close` poses her there and picks one
  of the stage's own cameras, each 3.9 m out and framing her at about four
  fifths of the frame's height (`close` is her basis's head camera);
  `moth.turntable [turns a second]` turns the disc she stands on (still until
  asked, 0 stops it);
- `locomotion`: a 100 m lane with a mark every metre, longer at 5 and 10 m, for
  walk, run, turn on the spot, stop and start; `slalom`: posts 8 m apart, then
  4 m apart;
- `terrain`: step-ups 0.1 to 0.5 m (her step height is 0.3 m), ramps at 10, 20,
  30, 40, 50, 58, 62 and 70 degrees (her limit is 60) and two stairs, one with
  0.25 m risers and one with 0.35 m. Each item has a board on posts behind it
  and each group a banner; `terrain-steps`, `terrain-ramps-low`,
  `terrain-ramps-steep` and `terrain-stairs` stand her beside a group and
  `moth.frame` shows it;
- `jump`: a run-up and raised platforms with gaps of 1, 2, 3, 4, 6 and 8 m for
  the jump, air jump and dash, and plain ledges 0.6 to 2.6 m high, none
  holdable, for the mantle: in the mech suit she runs up the 0.6 to 1.8 m ones
  with the run held and jumps for the 2.2 and 2.6 m ones;
- `climb`: a holdable face 3.5 m tall over a block to stand on, small beside the
  climbing lab's walls;
- `flight`: four pylons with decks at 10, 20 and 30 m, bands every 5 m, for the
  jetpack (F);
- `camera`: a 2 m wide corridor, a low ceiling at 2.4 m and pillars
  (`camera-pillar` stands her with a pillar close behind), for the chase
  camera's clearance, fade and cutaway (`camera.clearance Cutaway|Fade`);
- `suits`: three pads, one for each form she owns (her body, the mech suit,
  the scout suit), each with a board of what it grants, before two plain ledges
  1.4 m and 2 m high that tell the forms' mantles apart; the suit press (T) or
  `moth.suit` steps her to the next form where she stands.

`moth.frame <station>` stands her at a station's spawn point and shows it from
a fixed overview camera, the same every time; `debug.go` hands back the chase
camera. The lab's air is clear (a fog density of 0.0002 a metre) so a mark reads
at 40 m. The `arrival` frame stands outside the stage's doorway, and a sign by
it says where each station lies. Settled when the bake is done; the look stage
is judged in stills, everything else in motion.

### Shapes

[shapes.puck](shapes.puck): one display station holding the whole catalog, as
[shapes.md](../shapes.md) describes. `gallery.show <exhibit>` shows any exhibit
on its turntable, the blends and the cubic blends among them, and
`gallery.go <exhibit>` stands a body before it. The `arrival` frame stands 8 m
before the console, facing it.

The lab opens on `motion-nod`. Watch the throat flex as the head nods. Once
`world.residency` reports `all-landed`, `skinned-rows` should be positive and
`world.counters sdf.mesh-skin` should report blended vertices.

Places: `hero` and `gallery` at the console, and a spawn point per exhibit.

### Board games

[board-games.puck](board-games.puck): the physical chess table beside a game
station playing chess, Klondike and FreeCell; its header says what it holds and
why the Go and Reversi tables are not there yet. Its `arrival` frame stands
behind the `board-games` spawn point, its front toward the station.
[board-games-stress.puck](board-games-stress.puck) is its stress root, not a
lab with a door.

### Portals

[portals.puck](portals.puck): one portal of the standard's portal module
([portal.puck](../../standard/portal.puck)) and its control panel
([panel.puck](../../standard/panel.puck)) on a studio floor under the held
midday, with a small library of its own: five of the other labs and NOWHERE, a
world with no document. Walk into the portal's glass to cross; work
the panel at its right (the context button, then a tap on a world) and the
portal leads there instead, its glass showing it at once. MIRROR, the list's
last row, leaves the portal unconnected: its glass reflects the lab and walking
in steps you back out, turned about. NOWHERE cannot be reached, so the portal
falls back to the mirror for it. The gallery's level 3 stands twelve of the
same portal ([gallery.md](../gallery.md#the-portals)).

Places: `hero` and `portal-panel` at the panel, `portal` 3.2 m before the
portal's glass; `debug.go <place>` poses a body there. `world.portals` names the
door's route (`route=<n>/6`; 6 is the mirror), and `world.state.cell.set
panelChoice portal <n>` points it from the console as a tap does. The way back
from a lab it leads to is that lab's own frame, which leads to the gallery's lab
door rather than back here, until the way home travels
with the traveller ([the decision](../../../docs/decisions/play.md#portals-and-their-panels)).

### Tunnel

[tunnel.puck](tunnel.puck): the gallery's escape tunnel ([gallery/tunnel.puck](../gallery/tunnel.puck),
gallery.md ruling 9) standing alone before a west wall: the low hatch and the
false-wall exit open into the hall at floor level, and the high hatch onto a
balcony 4.5 m up the same wall. The hatches' bores climb and turn to a lit
junction under the wall's far side, and the exit's bore turns from it to the
false wall. A body's size follows its place along the tunnel, eased at both
ends: the hatches' size at either hatch, the junction's in its chamber and full
size at the exit. The lab shrinks a body on its way to each hatch, which a
full-size body cannot pass: the floor before the low hatch eases it down to the
hatch's size over 8 m, and the balcony holds it there, as level 1 does in the
gallery. [tunnel-walk.puck](tunnel-walk.puck) holds the plan and the routes.

Places: `hero` in the hall facing the false wall, `tunnel-hatch-low` at the
start of the low hatch's approach, `tunnel-hatch-high` on the balcony;
`debug.go <place>` poses a body there. The routes `tunnel-walk` (a small walker
from the low hatch to the high one and back to the exit) and `tunnel-slip` (a
full-size body slipping in through the open false wall) play through seat 1's
own controls (`world.benchmark run tunnel-walk`), and
[tunnel-tests.puck](../tunnel-tests.puck) runs them headless
(`puck test worlds/debug/tunnel-tests.puck`). `world.state sizeTunnel-gallery`
reads the false wall's state; `world.state.cell.set sizeTunnel-gallery due
<seconds>` holds it open until that time on the tunnel's clock
(`sizeTunnel-gallery-clock`).

### Constraint solvers

Three labs, each on the stage under a held midday, exercise one model of the
`solveFinite` transform with authored console verbs and a text readout row.
Each stands a door in the wing (`lab-formation`, `lab-loadout`, `lab-seating`).
Each solve names a `refusal` slot, which records whether the solver answered,
proved there is no answer or ran out of budget, so one rule branches on it
instead of a second rule behind the same gate.

- [formation.puck](formation.puck) ([notes](formation.md)): the weighted
  assignment model, with repair after one position closes, eligibility, manual
  checks, refusals, a tie demonstration and the least total cost the solve
  records.
- [loadout.puck](loadout.puck) ([notes](loadout.md)): the multiple-choice
  knapsack, with a live capacity, zero-weight and negative-value items, a
  required group, the difference between "nothing fits" and "out of budget", the
  best value, how many kits reach it, and a variant that picks another equally
  good kit.
- [seating.puck](seating.puck) ([notes](seating.md)): the general pairwise
  compatibility model, with pins, closed tables and refusals by proof and by
  budget.

`ConstraintLabTests` (`tests/Puck.World.Transpiler.Tests`) drives the same rows
headlessly.
