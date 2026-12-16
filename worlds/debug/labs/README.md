# The labs

A lab is a small world that tests one behaviour, or a set of behaviours that
must be tested together, without the rest of the debug world. Each imports the
standard and only what its subject needs, so it bakes in minutes and settles
before anything is judged. Booting the whole debug world to test one feature
costs a long cold bake that may never settle on the lesser machines; a lab is
the place to judge that feature instead (AGENTS.md, the labs ruling). The whole
debug world is still booted for composition, seams and the benchmark route.

Every lab is also meant to be a room players reach through a portal, so each
proves the cross-world crossing it is reached by. Nothing links to or from a lab
at present: the gallery is an isolated world while it tests composition, its
level 3's twelve portals are mirrors, and a lab has no way back to the gallery.
A lab is booted alone and references no other world, except where crossing
between worlds is its subject: the avatar lab is two worlds with a door
between them, and the session cut lab a room whose screen shows a second world
through a session. None of these reaches the gallery or the debug world; the
world-link lab links the moon package, whose home is the debug world. The next
architecture pass routes the gallery's portals to the labs through their
panels, gives each lab its way back and gives the portal lab its library of
labs.

## Paintings walk

[Paintings](paintings.puck) and its [garden](paintings-garden.puck) put two mapped frames on the same plane. Every route starts 14 metres from the opening. `paintings` walks through toward the sign named `arrival-marker`. `paintings-retreat` turns at three metres and walks back to the start. `paintings-run`, `paintings-dash` and `paintings-flight` take the same crossing at speed. The marker step requires the garden authority. Start each route in its own boot.

To compare the first garden frame with the settled marker, run a separate windowed or offscreen session of this lab with a fresh cache. Arm the capture before starting the route. The first wait covers the seat transfer and the first frame the garden presents. A timed-out wait or a refused capture leaves the comparison incomplete.

```text
world.wait ready 180
world.screenshot crossing.png crossing 1
world.benchmark run paintings - timeout 120
world.wait captures 150
world.wait 200
world.wait residency 180
world.screenshot settled.png
world.wait captures 60
```

Run each leg with its own fresh, empty cache directory. Use a new directory on every repeat to keep the destination and marker unstored. These commands use Direct3D 12 on a quiet Windows host with a built World.

```powershell
puck lease quiet -- puck bench route --world worlds/debug/labs/paintings.puck --route paintings --backend directx --cache-dir obj/paintings/cross-01 --output obj/paintings/results
puck lease quiet -- puck bench route --world worlds/debug/labs/paintings.puck --route paintings-retreat --backend directx --cache-dir obj/paintings/retreat-01 --output obj/paintings/results
```

Compare the slowest work time of the `crossing` chapter with `approach` and the 16.67 ms frame budget. Check a separate visual run at the first garden frame against the settled marker. For the retreat, compare `world.residency` and `host.memory owners` at the turn and ten seconds later. Look for the arrival demand to leave, the unused garden tables to park and their device bytes to retire. A held window image can outlive those tables. A headless walk can verify routing but cannot measure the renderer.

## Booting a lab

Start a lab directly with the `puck` server: `puck_world_start` with
`document: worlds/debug/labs/<lab>.puck` (and `windowed: true` on a granted GPU
leg). By hand, `--world worlds/debug/labs/<lab>.puck` on the
[puck-world recipe](../../../.claude/skills/world-operator/SKILL.md).
Every lab on a floor is built on the labs' stage (`import "stage" defaults`,
[stage.puck](stage.puck): the debug set on an 18 m inspection floor, seating the
default character through the standard player module at its centre spawn
`stage`), and a lab
standing its own site (the tree's) or seating another character (the avatar
lab's home, which seats the standard's walker) on the set itself
(`import "../set" defaults`), which seats no one, composing its own player. The
minimal lab is the one exception: its subject is the standard alone, so it
imports nothing else (below). A lab
that declares a spawn point names where its seats boot (`bodies.seatSpawns`),
or composition refuses it, and `puck reach` checks every lab's spawns and route
points stand on ground and are walked to
([cli](../../../docs/reference/cli.md#puck-reachspawn-and-walk-reach)). Every
lab imports [lab-standard.puck](lab-standard.puck), so getting about needs
nothing new. `debug.go <place>` (lab-kit.puck's
`goCommand`, the debug world's own command) poses a body at any of the lab's
places in the labs that author it; elsewhere `body.pose spawn:<place>` does.

## What every lab carries

A lab imports [lab-standard.puck](lab-standard.puck), one import that brings:

- **The controller UI**: the debug world set's controls
  ([set-controls.puck](../../gallery/set-controls.puck), over the standard's), whose binding
  bar, play wheel and HUD show what each button does.
- **Noclip**: the standard's
  ([noclip.puck](../../standard/noclip.puck)), the seat's `noclip` channel and
  a free-flight kit for any avatar, so `body.press noclip` switches collision
  off and on. No key binds it, the lab layer included. A lab seating a suited
  avatar imports noclip ahead of its player, as the stage does, so noclip's kit
  selector reads before the suits'.
- **A sky mode** ([lab-time.puck](lab-time.puck)): `day`, `night` or `active`,
  booting in `day`. A lab's sky never runs a day cycle by default. Day holds the sky clock at noon and night at midnight, so a look or a
  timing reading is judged under a pinned sky; active lets the lab's day cycle
  run from where it stands.

A new lab gets all three by importing `lab-standard` (and the library `lab-kit`
for its floor, signs and `debug.go`), and a day cycle for the sky mode to hold:
[still-noon.puck](../still-noon.puck) is the default, and a lab with a sky of
its own (light, surface, tree, tunnel) imports that instead.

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

A look in a lab is judged only once the scene has settled;
a capture taken earlier is marked partial and carries no verdict. Pin the time
where the subject depends on it (each lab boots in its sky's day mode,
`labTime` 0, and a `world.state` read of `day` confirms it) and read what the
camera sees before naming anything in a frame (`world.view.camera`,
`world.view.pick`).

## The labs

### Minimal

[minimal.puck](minimal.puck): the standard's plain walker
([walker.puck](../../standard/walker.puck)) on an 18 m floor under the engine's
default sky, with one seat at `start`. It imports the standard and nothing
else: no lab-standard, no stage and no gallery module. That makes it the worked
example an author starts a world from, since everything it seats, frames, binds
and builds with is the standard's and it declares only its floor, its spawn
point, its seats and a route. It is also the smallest world that boots, so it
hosts the benchmark's `walk` route, the remote pair
(`puck bench route --world worlds/debug/labs/minimal.puck --route walk --remote local`)
and the four-seat run. Its body capacity of 8 leaves room for those seats.

### Climbing

[climbing.puck](climbing.puck): the default character's climb (`climbAction`,
granted by its forms in [contract.puck](../../standard/avatar/default/contract.puck))
on a studio floor under a held midday. Three bays face the seat along one line, which boots before them
facing +Z ([climbing-plan.puck](climbing-plan.puck) holds the plan):

- `climb-practice`: a holdable face 6 m tall before a block whose top is floor,
  for a climb, a top-out and a mantle;
- `climb-net`: the gallery's rope net panel, a toy-lattice frame whose net is
  the standard's rope net (the placement's `net` facet), 5 m across and 4 m
  tall, which a body takes by walking into it, climbs and sets swinging;
- `climb-wall`: the gallery's climbing wall at the gallery's size as far up as the height of
  level 3: the standard's kit (`worlds/standard/climbing.puck`) as the hall
  stands it, with the same routes
  ([gallery/climbing-routes.puck](../../gallery/building/climbing-routes.puck)) to that
  height, its frame, the holds and the pad. The hall's wall runs on to its
  ceiling with no ledge; the lab's ends in a coping whose top is a ledge, with
  a landing past it, so a climb here ends in the climb's mantle.

Places: `hero` (12 m before the faces), `climb-practice`, `climb-net`,
`climb-wall` (3 m before each); `debug.go <place>` poses a body there, facing the
face. The regions `place-climb-wall-top` and `place-climb-net-high` end the
routes. Settled when the bake's done line has printed; the climb itself is judged
in motion (a presented burst while the body climbs), not in stills. On a face, run
climbs faster and never takes or releases the hold, jump leaps up the face and
ends back on it, and the context button (`interact`) lets go; the routes press
it to drop.

The routes `climb-wall` and `climb-net` play the two climbs through seat 1's
own controls (`world.benchmark run climb-wall`), and
[climbing-wall-tests.puck](../climbing-wall-tests.puck) and
[net-tests.puck](../net-tests.puck) run them headless on this lab
(`puck test worlds/debug/climbing-wall-tests.puck`). The hall's own wall and net
were played by the prior-art debug world's routes `climbing-wall` and `net-climb`
([benchmark-route.puck](../../../experimental/debug-world/benchmark-route.puck)).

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
  `propOcclusion` (a crate, a drum, a plinth); walk the default character in to
  add its body's occluder. Each darkens the floor about it and shadows the lamp, which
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

### Session cut

[session-cut.puck](session-cut.puck): a closed room on the stage, lit by four
bare bulbs, whose screen shows a second world,
[session-cut-shown.puck](session-cut-shown.puck), through a session that world
admits. A camera films the screen for a probe. When the second world stops
letting the session see, the picture, its light on the walls, the probe's
frames and a frame comparison held before the cut all go;
[session-cut.md](session-cut.md) holds the console recipe for each check and
the names it needs. Place: `hero`, in the room facing the screen. The light is
read settled, once the lighting has converged.

### Far disclosure

[far-disclosure.puck](far-disclosure.puck): two worlds hanging in the sky over a
floor, each a sky view asking for its world's far product, which holds every
static placement of that world. Both show the watched columns
([shown-columns.puck](shown-columns.puck)). On the left, `whole`
([session-cut-shown.puck](session-cut-shown.puck)) admits the sky's session
whole, so the view draws its far product and holds no residency of its world.
On the right, `part` ([far-disclosure-shown.puck](far-disclosure-shown.puck))
admits it at the `Presentation` disclosure, less than its whole scene, so the
view draws that world as its session delivers it and names, reads and builds
no product of it.
The boot log says which: a `[world.far: …/whole shows 'whole' …]` line naming
the product, and `…/part shows 'part' whole as its session delivers it`.
`world.far` lists a product for `whole` and none for `part`. Place: `hero`,
facing the two.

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

### Lens

[lens.puck](lens.puck): the standard's see-through lens
([lens.puck](../../standard/lens.puck)) over a run of nested rooms under the
held noon. Five walls cross the run 6 m apart, each with a doorway at
alternate ends, and the four rooms between them each hold a pillar in their
own colour; the third holds a sealed room with a glowing figure inside, which
only the lens shows.

`body.press lens` turns the lens on and off; while it is on,
`body.press lensIn` and `body.press lensOut` step the cut a wall deeper or back
(R and F, or the pad's d-pad up and down, on the lens page). The route
`lens-run` (`world.benchmark run lens-run`) turns the lens on, runs every
doorway stepping deeper at the first three rooms, runs back stepping out, and
turns it off, with the lens on the whole way. `world.view.camera` names the
held framing (`lens`) and `world.counters world.field-queries` counts the cut's
walks (`crossings.marched`). Places: `hero` and `rooms-end`. Settled when the
bake's done line has printed; the cut is judged in motion, on a presented
burst while the route runs. The lens clears a cylinder about the line of
sight, so the floor stays under the player and the walls, and every surface it
shows wears the standard's `lensSight` look; the body fades from its view as it
eases in.

[lens-trail.puck](lens-trail.puck) is the same lab with the lens keeping its
temporal history and trailing what its cut uncovers (`history: Trail`): a
zoom step dissolves the wall it cuts through, halving its share every 0.15 s,
instead of removing it at once.

### Construction

[construction.puck](construction.puck): the default character builds and digs in play, every
edit a mutation through the authority, on a studio floor under the held noon.
Three stations: a build plate of 6 by 4 one-metre cells holding the standard's
block kit ([construction.puck](../../standard/construction.puck): a tile, a post
and a panel, each mounted by its sockets), a diggable wall 5 m wide and 0.5 m
thick, and a board whose one port takes the lamp module's plug.

B picks the tool up ([contexts/construction.puck](../../standard/contexts/construction.puck)),
and each press steps it from placing to digging to put away. Placing, E
attaches the held module to the nearest free mounting point of a socket that
takes it, Q and R turn it and C and X change it; digging, E cuts the held brush
and F fills it, C and X change the brush; Z and Y undo and redo the seat's own
edits. The seat's view marks where its next edit lands: the socket's lattice
about the mounting point, or the dig's quantum lattice about the stroke. The
same verbs run from the console (`help build`), each taking `at <x> <y> <z>`
in place of the view's aim, and `build.aim` echoes what the next edit would
name. The authority refuses, leaving the world and the undo depth as they
were, a module a cell already holds, a plug no socket in reach takes, a
module or a fill that would close onto a body where the socket or dig is
marked clear, and a stroke past the dig's bounds or count.

The routes `dig-front` and `dig-back` cut the doorway from one face, walk
through, fill it behind, open it again with an undo and walk back; the route
`build-plate` attaches a tile, a post on it and a panel beside it, undoes and
redoes the panel and takes all three back. Each leaves the world as it found
it. Visitors are admitted with the standard's builder grants, so a remote seat
builds as a local one does. Places: `hero`, `plate`, `wall-front`,
`wall-back` and `port`.

### Cinematic

[cinematic.puck](cinematic.puck): the standard's cinematic shot
([cinematic.puck](../../standard/cinematic.puck)) on the stage, with a gold mark
at its middle and three posts to the north. The shot `labDolly` starts at the
seat's own first-person view, holds a second, dollies 2.8 m east along a curve
fitted to four noisy middle keys while the look pans north over two seconds,
and holds its last key. `route.play dolly quiet` poses the body, shows the shot,
walks the body onto the mark while the eye moves and hands the view back, with
no benchmark panel; `lab.dolly` and `lab.dolly.stop` play and end the shot
alone. `world.view.camera` names the held framing (`labDolly`). The shot is
judged in motion, on a presented burst: no step in the dolly or the pan, a
start and stop from rest, and no glimpse of the body. Places: `cinematic`.

### Camera operator

[camera-operator.puck](camera-operator.puck): cameras that ride moving things and
frame others, each the standard's `ridingCamera`
([camera.puck](../../standard/camera.puck)), on the stage. `rear-view` rides a
camera pod the default character carries over its shoulder (an attached
placement) and looks back; `operator` rides its companion, a body flying under
its own program, and frames the character on the `camera-operator` lag;
`lift-camera` rides a platform that shifts up and down by `labLiftY`;
`crane-camera` rides the tip of an arm that turns on its clock.
`view.override camera <name>` shows each in the window and
`view.override camera auto` returns. The left wrist glass of the worn screen
shows `rear-view` while the menu is open, and a HUD frame in the window's corner
shows `operator`. `route.play operator-run` walks the body past each and opens
the menu. Each subject is judged by `world.view.camera` while it moves: the eye moves
with what it rides, never standing at the world origin or the thing's resting
place. Places: `start`, where the seats boot.

### Group framing

[group-framing.puck](group-framing.puck): the standard's shared-screen camera
(`groupCamera`, [camera.puck](../../standard/camera.puck)) holding four bodies
in one view, on the stage. The seat's body and three fighters that stand where
they are put are one group; `group-frame` rides its centroid at a fixed heading and its
`fitGroup` op stands the eye back, each frame, by the exact distance at which
every body's whole collision volume (its girth at its live scale, plus half a
metre) lies inside the frustum at the view's own aspect. `group-frame-lens` caps
that distance at 18 m and opens the lens up to 1.7 rad to hold what the distance
cannot. `view.override camera group-frame` shows it and `view.override camera
auto` returns. Move one body far from the other three with
`body.pose <x> <y> <z> 0 0 0 <body>` and watch the frame: it opens at once, so the
far body is never outside it, and closes slowly (0.6 of its size a second) as the
body returns. What to read: `world.view.camera` (the eye and aim point move so
the group's extent stays centred, the distance grows with the far body, the field
of view stays 0.9 rad on `group-frame` and widens only past 18 m on
`group-frame-lens`), and `world.view.pick` at the view's four edges, which names
the far body's volume wherever it is nearest the edge. Places: `start`.

### Strikes

[strikes.puck](strikes.puck): a strike, what a body's action reaches with,
meeting the bodies it sweeps through ([strikes](../../../docs/reference/physics.md#strikes)),
on the stage. Two bodies in the default character's mech suit carry five strikes
in place of their dash and mantle: a jab on `dash`, a low swing on `mantle`, and
three on channels the lab declares, `strikeArc` (an overhand whose two ends fall
short and whose bow reaches, inside one tick), `strikeSweep` (a half turn through
the body's front inside one tick) and `strikeCrowd` (a wide sphere over a crowd
of seventeen stones). A rigid ball rests to the east. Rules read every meeting
with `forEach: strikes()`: a jab pushes the struck body back, a swing throws what
it meets. What to read: `body.where` (`strike=`, its clock, `met=` and its predicted
`sweep=` box) after `body.press dash`, and the lab's `jab*` cells in
`world.state`, graded against the striker's own firing time
(`fired(strike, striker, dash, tick|time)`). Its `test` blocks are its proof,
including a pad press 1/64 s into its tick meeting that much later (`puck test
worlds/debug/labs/strikes.puck --reproduce`). Places: `start`, and `ahead`, 2 m
north facing it.

### Fighting kit

[fighting-kit.puck](fighting-kit.puck): the standard's fighting kit
([fighting/](../../standard/fighting/fighting.puck)) on two bodies on the stage,
each in the default character's mech suit as a fighter (`fighterForm`): a light
strike, a rotating heavy strike, an evade, a grab, a throw and a guard beside the
suit's own walk, jump and suit actions, and a carry point. Both seats fight on the standard's fight
page (`fightingPlay()`: J or the pad's West light, K or North heavy, L or the
right trigger evade, U or East grab and throw, I or the left shoulder guard);
every move is also `body.press <channel>`. Everything a hit does is the
standard's rules (`fighting()`): damage, a push along the striker's facing,
hitstop through each fighter's own clock (`fightTime`), and a guard graded by
its press's time against the strike's contact, inside the three-tick parry
window a parry, outside it a block. The tell: every windup runs on the suit's
dash hook, which leans the body and burns its back pods over the strike's own
startup, one eased cell per seat's body. What to read: `body.state 1` for the
struck body's `fightHealth`, `fightGrade` (0 hit, 1 block, 2 parry, 3 evaded),
`fightGradeLead` and `fightTime`; `body.where` for `strike=` and, through a grab
and a throw, `carrying=` and `carriedBy=` (a rule's `carry(each,
carrying|carriedBy)`). Its `test` blocks prove a hit, a rotating strike, a hit
from behind pushed away from the striker, a near miss, a trade, an evade, a
guard either side of the parry window by seven ten-thousandths of a second, and
a grab then a throw (`puck test worlds/debug/labs/fighting-kit.puck
--reproduce`). Places: `start`, and `ahead`, 1.5 m north facing it.

### Companion

[companion.puck](companion.puck): the standard companion
([companion.puck](../../standard/companion.puck)) as the subject, one for each
of two seats, on a studio floor under the held midday
([companion-plan.puck](companion-plan.puck) holds where everything stands).
Seat 1 (body 0) starts at the south end of a course that runs north: a slalom
of four posts, a stair onto a deck 2 m up and off its far edge, a spot to hop
on, a 0.9 m ledge, and a tower whose deck stands 12 m up for the jetpack. West
of the course stand a bell that rings every eight seconds and three things worth
a look (a lantern, a lit sign and an exhibit); east of it, two plinths and a far
post for the guide. Seat 2 (body 1) stands east of the start. Seat 1's companion
inhabits the placement `companion0` and seat 2's `companion1`, in whichever
slots the census seats them (`world.inhabitants` names each one's `body=`);
each wears its owner's active roster kind.

What each part uses, all of it the standard's:

- movement: the companion's driver ([addons/companion.wat](../../standard/addons/companion.wat));
  `lab.swing` swings a hand at seat 1's companion (`companionThreat`);
- senses: the lab's interests (`companionDesign(interests:)`) and the bell's
  sound (`companionSound`), read into `companionSense0` and `companionSense1`;
- guiding: `companion.guide`, lock-on ([lockon.puck](../../standard/lockon.puck)'s
  `companionLock`), pings ([marks.puck](../../standard/marks.puck)'s
  `companionMarks`) and the `labFlight` quest, a lap of the lab in the air flown
  twice, whose steps are places ([quests.puck](../../standard/quests.puck)'s
  `questWaypoints` and `companionQuest`), all in
  [companion-guides.puck](companion-guides.puck); `lab.flight` starts it;
- gadgets: each companion carries the hand torch (`companionTorch`,
  `companion.torch <owner> 1`);
- its eye: what seat 1's companion sees (`companionEye`, `companion0-eye`, the
  camera at its own eye, nothing carried) is shown by a HUD frame in the window's
  corner and by the left wrist glass of seat 1's worn screen while its menu is
  open; `companion-chase` rides 2.8 m behind it, in the frame its driver turns
  along its flight, and frames it. The guided flight it serves is not what the
  owner asked for (the companion introducing a place through its own eye,
  play); the gallery's introduction
  prototype (`worlds/gallery/introduction.puck`) replaces it once it moves into
  the standard.

The route `companion-run` (`world.benchmark run companion-run`, or
`puck bench route --headless --world worlds/debug/labs/companion.puck --route companion-run`)
plays every part in turn through seat 1's controls, the bell, seat 2's
companion and the camera feed running throughout, and ends in the guided
flight with the window on `companion-chase`. Places: `hero`, `second`,
`course`, `tower`, `bell` and `guides`; `debug.go <place>` poses a body there.
The headless readings are exact state; look and motion are judged in a windowed
World once the bake's done line has printed, in presented bursts, never stills.

The lead's readings, by chapter of `companion-run`. "The companion" is seat 1's,
the body `world.inhabitants` names for `companion0`, and `body.where` reads it by
that index; "the player" is seat 1's body, body 0:

- **Following.** Through the turns, the stair, the hops, the ledge and the
  jetpack, the companion stays within about 3 m of `body.where 0` across the
  plane and within about 2 m of the player's head height, rising past 12 m while
  the player stands on the tower's deck. Windowed: no pop, no stall against a
  stair or the deck, and `world.debug-view report contacts --json` names no
  contact between body 0 and the companion (the sweep's companion overlap,
  open-items "Sweep and visual checks").
- **Idling.** At the bell, the companion moves about within 2 m of the player
  while the player stands; it never stands still for the whole ten seconds.
- **Evading.** Each `lab.swing` reads `companionThreat.active` 1, and within
  0.5 s the companion has moved at least 0.5 m away from the swing's line, never
  through the player; its driver logs `[addon.log] companion0: evade` on stderr.
- **Senses.** At each of the three stops `companionSense0.kind` reads 3, 2 and
  1 (lantern, sign, exhibit), and `ix`/`iz` the interest's point. Every eight
  seconds `companionSound.level` reads 1 for 0.4 s, the bell glows and is heard
  from where it hangs (the rule's `lab.bell` cue, `[world.cue: lab.bell …]` on
  stderr); while the player stands at the bell, `companionSense0.sound` follows it.
- **Guiding.** After each guide line `companionGuiding0.mode` reads 1, 2 and 3:
  the companion hovers about 0.45 m over the plinth's top, then over the second while
  `companionGlow0.level` swings wider, then flies about 5 m ahead of the player toward
  the far post, and returns once the guide is cleared. Locked onto seat 2,
  `lockTarget["0"]` reads 1, `companionGuiding0.body` 1 and the companion hovers about
  2.1 m over body 1's root; after the player's ping `companionGuiding0.ping` and
  `companionGuiding1.ping` read 1, so both companions fly to it, and lapse 6 s
  later.
- **The quest's guide.** After `lab.flight`, `companionQuesting0labFlight` reads
  1, `companionGuiding0.mode` 3, and `companionGuide0` steps through
  `labFlightWayX`/`Y`/`Z` key by key as the player comes within 4 m of each point; past
  the last point the quest is done and `companionGuiding0.mode` returns to 0.
  `lab.flight` starts the quest on seat 1 alone, so `companionGuiding1.mode`
  stays 0 and seat 2's companion keeps to seat 2.
- **Two players.** Throughout, seat 2's companion (`companion1`) stays near
  `body.where 1` and follows only its own owner's locks and the group's pings.
  The menu chapter reads `bodyState(placement, companion0, companionKind)` 2,
  then 1, and the companion changes what it wears on the next tick; seat 2's
  companion's kind follows seat 2's own `companionActive`.
- **The torch.** In the night chapter `bodyState(placement, companion0, faceAt)` reads 1 and
  `faceAtX`/`faceAtZ` a point about 4 m ahead of the player; windowed, a lit cone
  falls on the floor ahead of the player as it weaves, and the beam goes out when the
  torch is switched off.
- **The camera.** The HUD frame shows seat 1 from the companion throughout, its eye
  moving with the companion and easing on `camera-operator`, never standing at
  the world origin; with the menu open the wrist glass shows the same.
- **Facing.** While the companion flies faster than about 0.8 m/s across the plane,
  `world.view.pick` or a presented burst shows it facing its travel, turning
  through a heading change over a few tenths of a second, never snapping; while
  it hovers it keeps the heading it last flew on.
- **The expression.** Each companion wears its roster kind's creation
  ([Mintstitch](../../standard/companions/mintstitch.puck) and
  [Tangerine](../../standard/companions/tangerine.puck), built to
  [the build specification](../../../docs/game/art/companion-concept-pack/build-spec.md)),
  and shows its mood in its eye, its pose and its light
  ([companion-expression.puck](../../standard/companion-expression.puck)).
  `companion.mood <owner> <mood> <seconds>` cues a mood by its position in
  `companionMoods` (0 content to 14 focused) and `companion.mood.clear <owner>`
  drops it; `body.state <body>` reads `companionMood`, and `body.rig <body> lid`
  the lid's turn. The cameras `companion-portrait` and `companion-portrait-2`
  ride before each companion's face (`view.override camera companion-portrait`).
  Windowed, in presented bursts: its wings or flippers beat as it hovers, its
  eye follows what it attends to and blinks, `lab.swing` startles and scares
  seat 1's companion, a noticed interest delights it and then holds its
  curiosity, a lock focuses it and the guided flight makes it determined, and
  each cued mood lights the regions the build specification names in that
  mood's tint. A change of mood cross-fades the two moods' light, with no dark
  frame between them (pause a few ticks after a cue to hold one), and the
  beat, the blink and the startle move at the display's rate between ticks.
  `lab.sky.night` shows the light as a glow, and `world.lighting` lists the
  two lights each companion carries (`companion0-glow`), which trade power
  and tint through a change (`world.state companionGlowPower0`).
  `view.override layout companion-portraits` shows both portraits side by
  side. Mintstitch's antennae lean by mood, trail its acceleration and ring;
  each mood arrives with a kick (delight springs open, a scare recoils); and
  the hover beat quickens with a lively mood and with speed.
  [companion-tests.puck](companion-tests.puck) reads what the simulation
  decides headless (`puck test worlds/debug/labs/companion-tests.puck --jobs 1
  --reproduce`): the mood each cue and sense asks for, a cue's lapse, danger's
  hold, the startle, the blink's rest and the lights' power.
  [companion-motion.scenarios.json](companion-motion.scenarios.json) is the
  companions' motion judged on pinned ticks (`puck motion --world
  worlds/debug/labs/companion.puck --scenarios
  worlds/debug/labs/companion-motion.scenarios.json`): the hover, the blink,
  the startle, each of the fifteen moods as it arrives and as it holds, and a
  dart and a walk beside its owner for each kind, on the `companion-motion`
  layout (both portraits, seat 1's companion from its side, and the chase).
  Each scenario's note says what its sheet should show. `lab.feed.off` hides
  the window's feed of the companion's eye, which otherwise covers a corner
  of every capture; the scenarios switch it off themselves.
- **The guided flight.** Windowed on `companion-chase`, both laps play in one
  unbroken shot from behind the companion as it leads the player, turning toward each point
  as the player nears the last, through the tower's pylons and back over the start,
  with the benchmark's frame statistics for the chapter. Headless, every chapter
  of `companion-run` arrives.

### Menu

[menu.puck](menu.puck): the default character, its menu on its worn screen
([menu.puck](../../standard/menu.puck),
[worn-screen.puck](../../standard/worn-screen.puck)) and its companion wearing
the active kind of its roster
([companion-roster.puck](../../standard/companion-roster.puck)), on the stage
under a clear day. Its header says how to work the menu: I, Escape or the pad's
Menu button opens it, the body raises its forearm standing and glances at it
walking, and the arrows mark and call a companion or turn the pages.
[menu-tests.puck](../menu-tests.puck) reads the menu's aims and the roster
headless on this lab (`puck test worlds/debug/menu-tests.puck --jobs 1
--reproduce`). Place: `menu`, a few steps from the stage's centre, facing it.

### Look tuning

[look-tuning.puck](look-tuning.puck): one stone slab under a still noon whose
wetness follows the slot row `puddles` through the render lane of the same name,
offered to the standard look tool
([look-tuning.puck](../../standard/look-tuning.puck)). O opens the tool, Left and
Right step through what the world offers, Up and Down nudge the shown value by
its step within its range, and Z and Y undo and redo a nudge; the stone darkens
and glosses on the next frame with nothing recompiled. Every nudge is the
seat's own edit, so a guest joining from another World tunes it only through
the lab's visitor grant (a Mutate over the state section narrowed to cell writes,
and an Edit over `puddles`), and is refused by name when the operator narrows
that row with `world.admission add`.
[look-tuning-tests.puck](look-tuning-tests.puck) drives a local seat through the
keys headless (`puck test worlds/debug/labs/look-tuning-tests.puck --jobs 1
--reproduce`); a guest's tuning is seen with two Worlds, the lab and a guest
world joined to it (`puck world federate`). The slab stands 6 m north of the
spawn.

### Rules

[rules.puck](rules.puck): the rule engine's features composed on the stage's
floor, each started by a console line (`world.state.cell.set rulesGo <subject> 1`)
and judged by state alone:

- `order`: three rules written a, c, b; a and b fire on one tick and c on the
  next, since a firing is seen by every rule after it that tick;
- `contend`: a sweep of 32 bindings, all due at once, under `maxFirings: 4`, so
  the rest carry to the following ticks, with a counter of the ticks it took and
  a `copyRow` of the marks once they are all set;
- `cascade`: a `stabilize` group whose members are authored against the
  cascade's direction, so each pass carries it one cell and the group settles a
  pass after the last;
- `hold`: the standard's drive hold ([timers.puck](../../standard/timers.puck)'s
  `lapsingFlag` with `gatesDrive`), which refuses body 0's drive for two
  seconds and lapses by itself;
- a bell (timers.puck's `repeatingTimer`) that strikes once a second and emits
  the cue `lab.rules.bell`.

Its `test` blocks are the verdicts (`puck test worlds/debug/labs/rules.puck --reproduce`,
which replays every tick with the rule schedules off and compares), and a route:
`puck bench route --headless --world worlds/debug/labs/rules.puck --route worlds/debug/labs/rules.puck`
plays them in one World. Each run's report, which `world.benchmark` writes to the
run's directory (`puck.benchmark.run.v2`), keeps each chapter's measured rule
sheet (`world.budget.rules --spent`) as raw answers at the chapter's start and
end, so the firings each subject took are read there.

### Utilities

[utilities.puck](utilities.puck): the standard's utility grids
([utilities.puck](../../standard/utilities.puck), the guide)
on the stage's floor, judged by state alone:

- `power`: ports 1 to 4 in a line and ports 10 and 11 apart, shared by supply,
  its links switched and able to reach by radio (`linkReach`); `powerServings`
  counts how often the policy served each port;
- `water`: two wells feeding a tank, served all or nothing;
- `wide`: 256 ports in 32 lines of 8, for the claim that a split wakes only the
  ports it moves.

From the console, `world.state.cell.set powerSwitch b 0` cuts the power line,
`world.state.cell.set powerSupply 1 40` dims it, and
`world.save.state powerPorts powerFrom powerTo powerSwitch` keeps what you built
as the source. Its `test` blocks are the verdicts
(`puck test worlds/debug/labs/utilities.puck --reproduce`): sharing, a supply
edit and a closed loop waking only what they should, cuts and mends, radio reach
at its boundary, ports joining and leaving, and the wide grid's split.

### Surface

[surface.puck](surface.puck): the standard's patterns (fractal noise, ridged
noise, cell cracks, bricks) on panels facing the seat, in rows 10 m, 20 m and
46 m north of its line, each row on its own stretch of floor. Each panel carries
its pattern twice: as colour (the standard's `crackFace`, `masonry`'s own
colour, and the lab's noise faces), which reads in any light, and as relief, which the sun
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

### Humanoid

[humanoid.puck](humanoid.puck): where the standard's humanoid avatar
([the avatar kit](../../standard/avatar/README.md)) is judged, its look, motion
and camera, worn by the default character on a grey floor under the held
midday. Nine stations stand apart, each course running north (-Z, the way the
body faces at yaw 0) from its spawn point, and nothing here adds or re-authors
an ability: the walk, run, jump, dash, mantle, climb and jetpack are the
character's forms' own ([contract.puck](../../standard/avatar/default/contract.puck),
read by the standard player module).

- `look-stage`: a closed grey room round the origin, lit only by its own lamps
  (a key, a fill, a rim light behind the body on each side and a wash on the
  walls, so no sky tints the card), whose doorway a screen hides from every
  camera. `humanoid.look front|three-quarter|side|back|close` poses the body
  there and picks one of the stage's own cameras, each 3.9 m out and framing
  the body at about four fifths of the frame's height (`close` is the basis's
  head camera); `humanoid.turntable [turns a second]` turns the disc the body
  stands on (still until asked, 0 stops it);
- `locomotion`: a 100 m lane with a mark every metre, longer at 5 and 10 m, for
  walk, run, turn on the spot, stop and start; `slalom`: posts 8 m apart, then
  4 m apart;
- `terrain`: step-ups 0.1 to 0.5 m (the step height is 0.3 m), ramps at 10, 20,
  30, 40, 50, 58, 62 and 70 degrees (the limit is 60) and two stairs, one with
  0.25 m risers and one with 0.35 m. Each item has a board on posts behind it
  and each group a banner; `terrain-steps`, `terrain-ramps-low`,
  `terrain-ramps-steep` and `terrain-stairs` stand the body beside a group and
  `humanoid.frame` shows it;
- `jump`: a run-up and raised platforms with gaps of 1, 2, 3, 4, 6 and 8 m for
  the jump, air jump and dash, and plain ledges 0.6 to 2.6 m high, none
  holdable, for the mantle: in the mech suit the body runs up the 0.6 to 1.8 m
  ones with the run held and jumps for the 2.2 and 2.6 m ones;
- `climb`: a holdable face 3.5 m tall over a block to stand on, small beside the
  climbing lab's walls;
- `flight`: four pylons with decks at 10, 20 and 30 m, bands every 5 m, for the
  jetpack (the `flight` channel, the pad's North);
- `camera`: a 2 m wide corridor, a low ceiling at 2.4 m and pillars
  (`camera-pillar` stands the body with a pillar close behind), for the chase
  camera's clearance, fade and cutaway (`camera.clearance Cutaway|Fade`);
- `suits`: four pads, one for each form the character owns (the unsuited form,
  the mech, scout and bell suits), each with a board of what it grants, before
  two plain ledges 1.4 m and 2 m high that tell the forms' mantles apart; the
  suit press (the pad's right trigger with West) or `humanoid.suit` steps the
  body to the next form where it stands;
- `motion`: the motion studio ([motion-studio.puck](motion-studio.puck)), a
  walled room west of the slalom with a metric grid lane, height poles, a
  contact course of steps, ramps and stairs and four cameras that ride the body
  (the `motion` and `motion-course` layouts). `puck motion` runs the scenarios
  of [humanoid-motion.scenarios.json](humanoid-motion.scenarios.json) there
  ([cli](../../../docs/reference/cli.md#puck-motiontick-pinned-motion-stills-and-contact-sheets)):
  the file's `setup` console lines put the body in the mech suit
  (`body.register suit 1`), and a scenario's own `setup` lines change that.
  `debug.go motion` stands the body at the grid lane's start.

The motion is proved two ways.
[humanoid-motion-tests.puck](humanoid-motion-tests.puck) holds the trials,
`puck test worlds/debug/labs/humanoid-motion-tests.puck`: it walks, sprints and
jumps the body over the terrain station's ramps, steps and stairs, in the mech
suit and in the unsuited form, and claims each run's counts and speeds through
the standard's motion watch ([motion-watch.puck](../../standard/motion-watch.puck)),
the drawn body's path included. Play is judged after the fact:
`body.trace 0 <file> <reads>` writes the body's motion each tick while you play,
and `puck motion --trace <file>` plots it and lists what stands out, pops,
blips, refusals and stalls ([cli](../../../docs/reference/cli.md)).

`humanoid.frame <station>` stands the body at a station's spawn point and shows
it from a fixed overview camera, the same every time; `debug.go` hands back the
chase camera. The lab's air is a clear day's (the standard's `clearDayAir`), so
a mark reads at 40 m. A sign outside the stage's doorway says where each
station lies. Settled when the bake is done; the look stage is judged in
stills, everything else in motion.

#### Open it by hand

From the repository root, with a Release build of the World (an agent starts it
through the `puck` server instead, as [booting a lab](#booting-a-lab) says):

```powershell
dotnet src/Puck.World/bin/Release/net11.0/Puck.World.dll --world worlds/debug/labs/humanoid.puck --state-dir artifacts/humanoid-demo/state --exit-after-seconds 0
```

`dotnet run --project src/Puck.World -c Release -- <the same arguments>` builds
it first. The view starts on the seat's chase camera. The labs' stage adds its
inspection layouts round the origin, where the look stage stands:
`three-quarter`, `front`, `rear`, `flight-stage`, `head`, `face`, `face-side`,
`shoulder`, `back-close`, `shoulder-top`, `boots`, `knee`, `boots-side` and
`boots-rear`, each shown by `view.override layout <name>`.

The controls are the standard's minimal base:
the on-foot page's binds ([on-foot.puck](../../standard/contexts/on-foot.puck)
lists them) and one of the lab's own, the pad's right trigger with West, which
presses `humanoid.suit`. Everything else is reached through the console:
`body.press <channel>` presses any channel, and each command is a verb. Fly is
rise pressed without jump, which the `fly` rule reads as switching flight mode
on in a suit that grants the jetpack, so Space and South, which press both,
stay a jump; `body.press rise` from the console flies too. While a mouse drag
orbits or steers the camera, the window locks and hides the cursor, so the drag
keeps turning however far the mouse travels.

#### Edit the character live

A creation's `document.shapes`, `palette`, `drivers`, `frames` and `volumes` are
the authoring surface; the mech suit's creation row is `default-mech`. Shape
positions and pivots use one rest frame, the creation's: +Y up, -Z forward,
with the soles near Y = 0 and a suit's hood crown near 2.06 m. Parent names
carry animation deltas, so a child's position is authored in that frame rather
than relative to its parent.

For a small live change:

```text
world.row creations default-mech document.shapes[name=kneeGuard-left]
world.row.set creations default-mech document.palette[1].roughness 0.34
world.wait 4
world.screenshot artifacts/humanoid-demo/paint.png
```

Wait for the capture's completion message, not just `world.screenshot: pending`.
Two mutations to the same creation row in one tick window collide: put
`world.wait` between edits, or submit the edited whole row once with
`world.row.set creations <json>`. `world.row creations default-mech` reads the
whole row, and its echoed JSON is what that command takes.

For larger edits, edit the `.puck` source and issue `world.reload`, which
replaces the authored geometry, materials and rig without restarting the GPU
host. It also clears the live mutation journal, so keep live edits elsewhere
before reloading. A live look-only edit keeps the registration's previous lane
expressions: when changing `looks.rows[].motion.lanes`, also change and reload
the creation document, or restart the World, so the registration is recreated.
A live edit to a suit the body is wearing does not show until the body changes
form (the held form keeps its meshes), so make it with another form worn and
swap back.

For a different close-up, edit a stage camera's `rig.operations` (each is the
standard's `lookCamera`, whose rig takes its camera's name). When copying
another camera's whole row, keep the row's own name and give its rig a unique
name; duplicate camera-program names are refused. Reload the world to restore
the saved view.

`view.isolate default-mech thigh-left thigh-right` renders only the legs, both
thighs and everything parented beneath them, still posed and animated by the
hidden rest of the suit; `view.isolate off` restores the whole suit.

#### Check an edit

Check the document's admission, the bake groups and instructions, and what one
suit bakes for an eye 4 m in front of the `hero` spawn:

```powershell
dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll creation stats --world worlds/debug/labs/humanoid.puck --prototype default-mech
dotnet src/Puck.Cli/bin/Release/net11.0/Puck.Cli.dll mesh audit --world worlds/debug/labs/humanoid.puck --prototype default-mech --cpu --eye 0,1.2,-4
```

The unsuited form's creation is `default-unsuited`, checked the same way. Then
compare the live suit with the concept pack's turnaround at the sheet's
framing, standing on the look stage:
`view.override camera orbit 0 1.03 0 7.5 <yaw> 0 19`, yaw 180 the front, 90 the
right side, 0 the back and 140 the three-quarter. The unsuited form, shorter,
frames like the off-suit turnaround at
`view.override camera orbit 0 1.17 0 6.2 <yaw> 0 19`, and
`view.override camera orbit 0 1.36 0 7.8 <yaw> 0 19` frames both forms at the
same scale. The rear three-quarter in flight is
`view.override camera orbit 0 <the body's height + 1> 0 7 35 -4 22` after
`body.press flight 1 0.1` and `body.press rise 1 0.7`. Exercise the airborne
pose and landing through the declared jump channel:

```text
body.stop
body.pose 0 0 0 0 0 0
view.override layout flight-stage
body.press jump 1 0.4
world.wait 15
body.where
world.wait 90
body.where
body.stop
view.override layout play
```

The first readback should report `airborne`, the last `grounded`. Capture the
rear while airborne to inspect the exhaust's clearance and the back item's
deploy. Keep cameras matched when comparing against a concept sheet, and tell a
pose difference from a geometry difference.

### Physics

[physics.puck](physics.puck): how bodies meet ground and each other, on a studio floor under the held midday. The
lab only lays out the standard's pieces: the courses of
[contact-course.puck](../../standard/contact-course.puck), the rigid pieces of
[kits.puck](../../standard/kits.puck) (`pieceKit`, `rigidPiece`) under the soft-contact response of
[physics.puck](../../standard/physics.puck).

North of the hero spawn, along one foot line, the walker's courses: step-ups from 0.1 to 0.5 m about its 0.3 m step
height, slabs from 10 to 70 degrees (orange past the 60 degree limit), a flight of 0.25 m risers and one of 0.35 m,
and drums with sharp, rounded and chamfered rims, low ones to stand on and tall ones to brush past. South of it: crates
stacked three and four high, a row of pucks to knock, balls let go at the top of a 20 degree ramp that faces another
across a 2 m flat, walls 2, 5 and 20 cm thick across a lane, and a solid screen turned off the world's axes. A body
that falls off the floor's edge stands at `physics-recovery` again, through the standard's
[recovery.puck](../../standard/recovery.puck).

Places: `hero`, `physics-steps`, `physics-slopes`, `physics-stairs`, `physics-drums`, `physics-pieces`,
`physics-ramp`, `physics-walls`, `physics-screen` and `physics-recovery`; `debug.go <place>` poses a body there,
facing its subject.
What decides each, once the bake's done line has printed:

- **Steps and stairs.** `body.motion` after walking each counts a step-up for the 0.1 to 0.3 m blocks and the
  0.25 m flight, and a step refusal (`stepRefusals`) at the 0.35 m and higher ones, never a snag on a block it
  steps.
- **Slopes.** The body walks up every slab to 58 degrees; at 62 and 70 it slides back (`slopeRefusals`).
- **Drums.** Standing on a low drum's top, `body.where`'s support height reads the drawn top (0.25 m) on every rim, not
  0.1 m under it; walking into a tall drum's side, a windowed look shows the body against the drawn surface, not
  sunk into a rounded or chamfered side.
- **Pieces.** Once settled, each stack's base crate's `body.where` height stays at half a crate over the floor and
  `body.motion`'s `penetration` stays within the rest band; the stacks park (`asleep=`), and walking into a puck
  knocks it along the floor.
- **Ramp.** The balls roll down the ramp, up the facing one and back, each pass shorter, and come to rest on the flat
  between them; `body.where` reads them `grounded` on every tick they roll, with `vel=` falling to zero, and none
  leaves the floor.
- **Walls.** A body walking, running or flung at the walls stops at the first, the 2 cm one, and never comes out the
  far side.
- **Screen.** Walking at the turned screen's face and edges, the body stops at the drawn slab: never at an invisible
  wall in front of it or past its corners, where its world-axis box would have held the body.

Its `test` blocks are the determinism proof (`puck test worlds/debug/labs/physics.puck --reproduce --jobs 1`, which
replays every tick with the schedule off and compares the states): the crates stand and the pucks lie flat, the balls
roll the ramp down and give up their height, a walker run into a stack moves its first crate, a walker run at the walls
stops at the first, and a walker steps up the low flight of stairs.

### Platforming

[platforming.puck](platforming.puck): the motion a side-on game is made of, at 60 ticks a second. A capsule runner is
seated through the standard's side-on seat ([side-on.puck](../../standard/side-on.puck)): the player module with its
chase camera left out, the side-on camera, a fixed view that frames a focus the rules keep ahead of the body, and
controls that bind only the run along the lane. The runner's moves are the standard's player actions
([actions.puck](../../standard/player/actions.puck)): a jump with a buffer and a grace off a ledge
(`jumpAction`'s `buffer` and `coyote`), a wall slide (`wallSlideAction`), a wall jump (`wallJump`), a drop through a
platform (`dropThrough`) and a glide (`glideAction`). Its motion is held to the lane's plane
(`motion: { plane: sideOnPlane() }`), so a body posed off the lane stands on it again from its next move.

The course runs along world X, left to right: two steps (1 m and 2.5 m), a ledge 3.5 m up, two walls 4 m apart whose
faces a body can hold, and three shelves a jump apart, each a solid met from above only
(`solid { from [0, 1, 0] passes ["dropping"] }`).

Places: `start`, `walls` and `shelves`; `debug.go <place>` poses a body there.
What decides each, read with `body.where 0` after scripted presses (`body.press strafe 1 1`, `body.press jump 1 0.3`):

- **The run.** A held `strafe` reaches 8 m/s inside a tenth of a second and stops as fast, the body facing along X and
  its Z staying 0.
- **The jump.** A held jump tops out about 3.2 m up after a third of a second; a tap is a hop. A press up to a tenth
  of a second before landing jumps on landing, and one up to a tenth of a second after running off an edge still
  jumps.
- **The walls.** Driven into a wall in the air the body holds it (`facts=…holdingunwalkable`) and slides at 3 m/s. A
  jump key still held from the ground does not jump off it; a fresh press does, and its `wallJumping` timer runs.
- **The shelves.** A jump from under a shelf passes through it and lands on its top. `body.press down 1 0.3` then a
  jump press drops through to the shelf below, which catches the body.
- **The glide.** A `glide` press in the air, held, holds the fall at 2.5 m/s; letting go falls again.
- **The view.** `world.view.camera` reads an eye 14 m in front of the lane looking down -Z whatever way the body
  spawns or turns, and the picture stops at the course's ends.

### Shapes

[shapes.puck](shapes.puck): one display station holding the whole catalog, as
[shapes.md](../../gallery/shapes.md) describes. `gallery.show <exhibit>` shows any exhibit
on its turntable, the blends and the cubic blends among them, and
`gallery.go <exhibit>` stands a body before it.

The lab opens on `motion-nod`. Watch the throat flex as the head nods. Once
`world.residency` reports `all-landed`, `skinned-rows` should be positive and
`world.counters sdf.mesh-skin` should report blended vertices.

Places: `hero` and `gallery` at the console, and a spawn point per exhibit.

### Blends

[blends.puck](blends.puck): every seam profile in every role it takes, each a grey
box joined to an orange sphere by one blend, standing on a plinth. A row is a
profile (hard, the three smooth minimums, round, chamfer, stairs, groove, pipe,
the square and V sections, then xor and the tube) and a column a role: union on
the left, intersection in the middle, subtraction on the right. Judge each seam
from every side on a settled scene: a smooth or round seam should read as one
surface, a chamfer as a flat bevel, stairs as even steps, a groove or pipe as a
round channel or bead of constant size, and the orange should cover exactly the
surface the sphere wins.

Places: `hero` before the rows, and a spawn point named for each row's profile in
the aisle on its right.

### Attachments

[attachments.puck](attachments.puck): a figure whose look builds its creation at
runtime from a base and the attachments its registers pick
([how attachments compose](../../../docs/rendering/sdf/authoring-scenes.md#attachments-compose-a-creation-at-runtime)).
The base is primitive bones, its arms swinging on one driver, with its eyes in
palette slot 1, which it leaves open. Two choices dress it:

| Register | Value | Attachment |
|---|---|---|
| `attachArm` | 1 | A blaster on the right forearm, a blue flow volume streaming forward from its muzzle |
| `attachArm` | 2 | A shield on the left forearm, wobbling on a driver of its own |
| `attachHelm` | 1 | A visor over the eyes that defines slot 1, so the eyes glow cyan |
| `attachHelm` | 2 | A crest over the head and a stripe, in the accent colour, painted down the torso |
| `attachColour` | 1 | Sand and teal: colours alone, redefining the figure's body, trim and accent colours |
| `attachColour` | 2 | Slate and gold |

`body.register attachArm 1 placement:attach-figure` dresses the figure and `0`
takes a choice off; any body verb addresses the figure as
`placement:attach-figure`. `world.looks` prints
the choices. Judge on a settled scene: each attachment rides its bone through
the arm's swing, the figure keeps drawing what it wore until the new
composition's meshes land (no blank frame), the visor's glow reaches the base's
eyes, a colour choice recolours the body, the limbs, the crest and its stripe
together and bakes nothing, and switching back to a combination worn before
bakes nothing new.

Places: `hero` on the floor and `figure` just before the figure.

### Board games

[board-games.puck](board-games.puck) holds one game station playing every game
of the gallery's catalog; its header says what it holds. Its four chairs each
hold one occupant and pose the body that sits in them (`world.tabletop
station0-table` lists who holds which;
`WorldEngagement` is the engine's chair contract),
and its admission lets a remote player sit too: `puck bench serve --world
worlds/debug/labs/board-games.puck --listen <ip:port> --bundle <dir> --seats 2`
stages the pair.
[board-games-stress.puck](board-games-stress.puck) is its stress root, not a
lab.

### Card table

[card-table.puck](card-table.puck): one Crazy Eights table as a world of its
own, with no floor and no bodies, a player at seat 1 against three computers.
It is the table the website runs in a browser tab
([`Puck.World.Browser`](../../../src/Puck.World.Browser/README.md#running-a-table))
and a hosted authority runs for players on several machines
([the companion app plan](../../../docs/plans/companion-app.md)). Its header
lists the inbox writes a player makes and the rows a player reads.

### Portals

[portals.puck](portals.puck): one portal of the standard's portal module
([portal.puck](../../standard/portal.puck)) and its control panel
([panel.puck](../../standard/panel.puck)) on a studio floor under the held
midday, with a library of one entry, NOWHERE, a world with no document. It
links to no other world, so it shows the mirror and the fallback. Work the panel
at its right (the context button, then a tap on a row) and the portal leads
there instead, its glass showing it at once. MIRROR, the list's last row, leaves
the portal unconnected: its glass reflects the lab and walking in steps you
back out, turned about. NOWHERE cannot be reached, so the portal falls back to
the mirror for it. The gallery's level 3 stands twelve of the same portal
([gallery.md](../../gallery/README.md#the-portals)).

Places: `hero` and `portal-panel` at the panel, `portal` 3.2 m before the
portal's glass; `debug.go <place>` poses a body there. `world.portals` names the
door's route (`route=<n>/1`; 1 is the mirror), and `world.state.cell.set
panelChoice portal <n>` points it from the console as a tap does.

### Avatars

[avatars.puck](avatars.puck) and [avatars-visit.puck](avatars-visit.puck): a
character carrying the avatar it claims from one world into another. The home
seats the standard's plain walker and exports it; the visit is the labs' stage,
seating the default character, whose admit policy (`seatDefaults.admit`) takes
a claimed avatar under a 3 m/s
speed envelope. `identity.avatar walker` makes the seat's character claim the
walker, and walking through the door (`debug.go door`) carries it to the visit,
which installs the walker's rows under the module's hash when the crossing
commits and seats the body in them, its pace held to 3 m/s. `world.assign`
shows the installed selectors (`avatar=` and `otherwise=`), and
`identity.show`'s moveEffective the clamped pace. A character claiming nothing
wears the visit's own default character; one claiming the default character is
seated in the home as the walker, since its looks read rows no module carries
yet. Each world's door leads to
the other. Both stand under the labs' midday ([still-noon.puck](../still-noon.puck)),
its sky mode and the set's controls and noclip (lab-standard). The home stands
on the debug set (`import "../set" defaults`), the visit on the labs' stage, which seats
the default character (`import "stage" defaults`). Each floor carries a sign that says where you are and what
to do, and each door shows its destination's title on its lintel.

Places: `hero` on each floor, `door` 3.2 m before the door; `debug.go <place>`
poses a body there.

### World link

[world-link.puck](world-link.puck): a world linking another world as any
author's would, by import and one door. It composes the moon package's link
pieces ([link.puck](../../moon/link.puck): the moon's library entry and its gilt
door) and its sky ([link-sky.puck](../../moon/link-sky.puck): the moon system's
sun with the moon hanging in it, which the lab's sky mode holds). The moon was
built for the debug world, its home, and names no lab, yet its frame sends each
traveller back out of the door it came through: a body that leaves through this
lab's door comes back through it, and one that left the debug world's lawn goes
back to the lawn. A traveller carries that way back from world to world, and
`body.place` names it (`came=<authority>:<placement>/<face>`, first to last).
The lab and the moon may run on two hosts: the lab declares its own namespace
(`lab-world-link`) and admits visitors, so the moon's frame returns a body to
the address the moon's own admission rows vouch for the lab at (the `endpoint`
of the pin naming `lab-world-link`, which `puck world federate` writes),
through the same reservation a door to another host takes. A lab no row
vouches for, or one that does not answer, sends it to the frame's fallback,
the debug world. One that came by no door (a seat booted on the moon, a body
that climbed through the sky seam) is offered there too. The debug world
lands a body it minted itself and one the moon minted. It is designed to
refuse a body this lab minted, which reaches it through the moon and not from
its own world
(the arrival door):
the frame then turns the body back as a mirror and it stays on the moon, the
refusal named on `world.portal`. The same holds at the moon's seam. Until
that door is built the debug world lands such a body. On two hosts the lab's
door glass and sky show nothing of the moon: a window or sky view observes
only a world its own host runs, and starting a copy of the moon beside the
moon's own authority would show it past that authority's admission, so the lab
refuses it by name until the moon's host relays what they show
([networked play](../../../docs/plans/networked-play.md), item 9). The moon's day,
beacon, sky and seam read its home only while something runs it, and a read
starts no world: booting the lab starts the moon, through its door and sky, but
not the debug world. On the moon the day runs from its authored start, the
beacon stays dark and the sky below is clear, until a traveller sinks through
the moon's seam or takes the frame's fallback, which starts the debug world as
any arrival does.

Places: `hero` on the floor, `moon-door` 3.2 m before the door;
`debug.go <place>` poses a body there.

### Custody

[custody.puck](custody.puck): a bare floor whose document declares its own
`host.authorityNamespace`, for opening a second instance of the same world, as a
portal back into one's own world does. After boot, `world.instance.start again
worlds/debug/labs/custody.puck` starts it; `world.instance.status boot` and
`world.instance.status again` each name an `authority` identity, the namespace
for the first and the namespace joined to its lifetime for the second. The host
admits every custody peer through one door that refuses, by name, an identity
another live instance answers to. Place: `hero`.

### Tunnel

[tunnel.puck](tunnel.puck): the gallery's escape tunnel ([gallery/tunnel.puck](../../gallery/building/tunnel.puck),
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

### Tree

[tree.puck](tree.puck): the gallery tree ([gallery/tree.puck](../../gallery/building/tree.puck))
and its walkway alone, with just enough of the building for every branch to
land: the hall's floor about the trunk, a stretch of balcony at each landing,
the magic barrier behind each level-1 landing and the doorway at each level-2
and level-3 landing, under the debug world's day, on the debug set
(`import "../set" defaults`) with the default character composed as its player.
[tree-walk-tests.puck](../tree-walk-tests.puck) plays the walkway's route
`tree-walk` through seat 1's own controls on this lab and reads where the walk
got to and why it stopped, if it did. Place: `hero`, at the walkway's approach.

### Constraint solvers

Three labs, each on the stage under a held midday, exercise one model of the
`solveFinite` transform with authored console verbs and a text readout row.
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

### Odds

[odds.puck](odds.puck): exact chance algebra (`GeneratingFunction` via NTT and
`MultisetFingerprint` via Schwartz–Zippel) proved at four tables built from
[chance-tables.puck](../../standard/chance-tables.puck) on a studio floor under
a held midday:

- `dice`: exact 3d6 counts, tail probabilities and expected value (`odds(...)`)
  beside 2,400 seeded 3d6 trials drawn from the same `d6` generator;
- `deck`: exact 52-card 2-card hand odds without replacement (`odds(...)` over
  `valueDeck`), live 6-card bag odds (`bagOdds(...)` over `deckLiveBag`), and
  150 seeded without-replacement hands;
- `search`: an `ArenaSearch` job (`wagerExpectation`) with `chance { row:
  wagerRoll, atDepth: 1, draws: 4 }` collapsing 4d6 (1,296 tuples -> 21 sums)
  and folding its affine expectation in closed form to choose the roll (14) over
  a guaranteed 13;
- `fingerprint`: Schwartz–Zippel multiset fingerprints (`fingerprint(...)`,
  `fingerprintAdd`, `fingerprintRemove`, `fingerprintUnion`) agreeing across
  forward order, reverse order, disjoint-half union, and add/remove round-trip.

Places: `hero` / `odds` facing all four tables, plus `dice`, `deck`, `search`
and `fingerprint` (`debug.go <place>`).

Its `test` block is the determinism proof (`puck test worlds/debug/labs/odds.puck --reproduce --jobs 1`): the seeded
tallies finish, the closed-form odds are the true counts, and while the tallies run the live bag loses a card, gets it
back and has a card's value changed, and the forward bag's fingerprint follows a removal, a re-add and a move, each
reading checked against the exact answer.

### Chance

[chance.puck](chance.puck): sliding-window aggregates (`StateDomain.Window` over
`SlidingAggregate`), evenly spread draws (`LowDiscrepancy`, `Stratified`,
`UniformPlane`, and spread dealer shuffles), and display fractions
(`simplestFraction` / `simplestRatio` over `SimplestRational`) proved at three
tables built from [chance-tables.puck](../../standard/chance-tables.puck) on a
studio floor under a held midday:

- `windows`: 12 scored rounds pushed into entry-bounded `Max`, `Sum`, and
  `Summary` windows of capacity 5 inside an undo-enabled staged workflow
  (`winTurn`), rewound 5 turns via `rewindGroup(winTurn)` and replayed forward
  to confirm exact undo and replay agreement, beside a 10-tick burst window
  (`winBurst`) that expires automatically without further pushes;
- `spread`: 1,000 seeded 10%-rare loot draws comparing plain uniform
  (`WithReplacement`) against `LowDiscrepancy` and `Stratified` (recording hits
  and longest dry streak in each), 16 stratified 2D `UniformPlane` spawn points
  covering all 16 cells of a 4x4 grid, and a 16-card 4-suit deck shuffled with
  a `Stratified` dealer stream;
- `fractions`: `simplestFraction` and `simplestRatio` paired with `odds(...)`
  and `bagOdds(...)`, bound onto the `chance-display` HUD panel ("1 in 6 (5 to
  1)", "1 in 11 (10 to 1)", "2 in 5 (3 to 2)").

Places: `hero` / `chance` facing all three tables, plus `windows`, `spread` and
`fractions` (`debug.go <place>`).

Its `test` block is the determinism proof (`puck test worlds/debug/labs/chance.puck --reproduce --jobs 1`): the windows
end where the scores put them and agree after the undo and the replay, the draws finish and cover their grids, the
fractions are the simplest ones, and the live bag's odds follow a removal and a re-add.

### Wind

[scatter-flow.puck](scatter-flow.puck) uses one world flow to bend and tint
scattered grass and flowers. The `meadow-detail` camera shows planted roots
and moving tips. The `meadow-fronts` camera shows the gusts across the patch.
The `meadow-walk` benchmark follows the meadow from its edge.

### Highland

[highland.puck](highland.puck) is Puck's procedural generation in one place, at the gallery's visual bar: a remote upland
basin part-way through being surveyed, somewhere else in the same universe (its design is
the highland plan). A layered cliff of stacked flows closes it to the north, a meadow
runs south from its foot, a damp hollow sends a stream bed south-west, a survey outpost stands on a terrace, and an
ancient machine lies half sunk in a boulder field to the east.

- One set of terrain bands (`terrainBand`) paints the ground and the cliff by slope and altitude
  (`terrainMaterial`) and gives the scatter its density (`terrainBandScatterDensity`), so turf, scree and slate are
  where the cover says they are. Over the bands the meadow is painted in patches of the lattices its covers read
  (`terrainPatch`), so the paint lies under each cover and carries its pattern past where the cover streams, and the
  cliff's faces are painted as standing columns (`terrainJoints`).
- The survey's field lattice holds `moisture` (wet in the hollow and along the stream) and `track` (along the service
  track), each painted as a stroke. The reeds and tall grass read the first and every cover reads the second through
  `field(...)`, so the track grows nothing.
- Seven covers stream round the viewer: a sward, flower drifts, tall grass, reeds, scrub on the cliff's shelves and
  rubble on its talus, each thinning and shrinking into the ground toward its reach (`thinShrink`), and solid slate
  boulders in three silhouettes, which stream whole. The boulders' collision is built round a body as it nears, the
  survey's sparse table (`highlandSurvey`) overrides single boulders (`world.view.pick` names a boulder's key as
  `scatter=<id>`), and a rare surveyed variant shows the survey's paint. The flowers stand off the origin and turned
  25 degrees, so a placement's position and turn move its cells.
- Water stands in the hollow and runs down the stream bed as one sheet wearing the standard's flow layer (`flowed`).
- The far rim is two rings of peaks (`terrainPeak`), each paler and bluer than the one before it.
- Every plant bends in one gust flow (`flowBend`).
- Stepping stones across the stream are one solid hashed `jitter`.
- The outpost (a relay mast whose fan antenna opens with the `highlandRelay` slot, a drill rig over an excavation, a
  cabin and survey stakes) wears the architecture kit; the ruins wear a weathered, mossed alloy.
- The cabin's survey screen shows the basin from above round the body (the `worldMap` producer, the map `puck map`
  and `world.map` draw); its first image lands a few minutes after boot, while the map draws beside the frame.

Places: `hero`, `cliff-foot`, `hollow`, `terrace` and `ruins` (`debug.go <place>`); cameras: `highland-overview`,
`highland-cliff`, `highland-hollow`, `highland-terrace`, `highland-rim`, `highland-ruins` and
`highland-survey-screen`, and close ones on the details (`highland-track`, `highland-ramp`, `highland-pool`,
`highland-stream`, `highland-rig`).

[highland-tests.puck](highland-tests.puck) is the determinism proof (`puck test worlds/debug/labs/highland-tests.puck
--reproduce --jobs 1`): the lab with its override table running on the clock, a walker crossing the boulders' collision
cells in the boulder field and at the cliff's foot, and the `moisture` field edited mid-run so the replay restores the
edited lattice.

### Waystation

[waystation.puck](waystation.puck) is rain over a small place at night: a way-keeper's station on a mountain road (its
design, its steps and what is still to build are the waystation plan). A cobbled
yard lies on a shelf cut into a hillside, with a stone hut, a glass-roofed porch, three lanterns and a trough.

- The rain is the standard's `rainfall` (`../../standard/rainfall.puck`): one state row, `rainfall`, from 0 (dry) to 1
  (a downpour), and a particle emitter (`render.particles`) whose density a rule derives from it. `rainfall.set <0..1>`
  sets it. The streaks are generated, never stored, and take the sky's and the lanterns' light. They land on whatever
  the view shows and splash off it, and none falls in the world's shelter from the leaning rain: under the hut's roof,
  the porch's glass or a body standing in the open.
- Every row of the place is `rainWetted`: dark and glossy in the open and dry where the leaning rain cannot reach
  (`surface.sheltered`), so a strip under the porch's open side wets and the floor deeper in stays dry. The
  cobbles (`domed` stones) pool on the level, with rings where drops fall; the other rows shed their water and carry
  the wet film alone. The surfaces soak in seconds and dry in minutes after `rainfall.set 0` (`rainfallWet`).
- The porch's low edge and the hut's back eave drip (`rainfallDrips`): drops let fall from the lip, gathering speed,
  and they go on after the rain stops until the surfaces dry. The porch's glass roof is `rainBeaded`, best seen from
  `waystation-under-glass`; the window under it stays clear. The mist follows the rain (`rainfallFog`).
- The rain has a voice: a hiss and a low roar that fall under the porch's glass and the hut's roof, and a drumming heard
  only there, each following the listener's shelter (`listener.sheltered`), all silent at `rainfall.set 0`. `audio.mix.render 4 <file.wav>` writes what the listener hears where the machine has no audio
  device.
- The sky is the standard's day cycle held in the first hour of the night under a full cloud deck, with a low moon
  for the hillside's form and the glints on the wet ground (`waystation-sky.puck`); `lab.sky.active` lets it run.

Places: `hero`, `porch`, `road-west` and `trough` (`debug.go <place>`); cameras: `waystation-overview`,
`waystation-porch`, `waystation-under-glass`, `waystation-lantern`, `waystation-cobbles`, `waystation-eaves`,
`waystation-trough` and `waystation-window`.

Its benchmark route is `waystation-walk`: across the cobbles in the downpour, under the porch's glass, out past the
eaves to the trough, and back to the lantern as the rain stops and returns
(`puck bench route --world worlds/debug/labs/waystation.puck --route waystation-walk`). Its determinism proof is
[waystation-tests.puck](waystation-tests.puck) (`puck test worlds/debug/labs/waystation-tests.puck --reproduce`):
the rain's rows after it stops, thins and returns.
