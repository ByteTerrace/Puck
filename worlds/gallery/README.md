# The gallery

The gallery is one building in the selected
[canyon workshop](../../docs/game/art/canyon-workshop-pack/README.md) direction:
four storeys round a nave, with the exhibits, the portal paintings, the board
games, four stairs and two glass lifts. It is built of modules a world composes
floor by floor, all standing under one root placement whose frame (a position, a
yaw and a uniform scale) places the whole building ([the modules](#the-modules)).
This folder is the gallery package ([manifest.json](manifest.json)), which any
world imports and changes as it needs: the official world
([official.puck](../official/official.puck)) composes its modules with its own
seats, population and admission, and the debug world stands the building with
its own floors.
[`gallery.puck`](gallery.puck), the package's entry, boots the whole building alone,
[`gallery-shell.puck`](gallery-shell.puck) its shell and theme with no module,
and [`gallery-half.puck`](gallery-half.puck) and
[`gallery-double.puck`](gallery-double.puck) the building at half and twice its
size. No gallery root reaches the debug world's own document, which
[build/HeldWorlds.txt](../../build/HeldWorlds.txt) holds out of validation:
`puck compile --validate` refuses a root that reaches it and names the
reference. So the gallery booted alone stands the painting wing's room
([painting-room.puck](painting-room.puck): its fins) without the debug world's
showcase paintings, whose worlds lead back into the debug world, and no lab leads
back to the gallery. The gallery is an isolated world while it
tests composition: it starts no other world, so `world.instance.status` lists
only the boot instance ([what was taken out](#what-was-taken-out)).

## The owner's rulings on the plan

The owner walked the gallery and ruled its shape:

1. **The climbing wall stands on the east end wall**, in place of the centre
   stained glass, rising from the nave's floor to the ceiling with the whole
   nave open in front of it ([the climbing wall](#the-climbing-wall)).
2. **Stained-glass windows flank the climbing wall high on the east wall**, so
   the east end is the tallest, most glazed wall.
3. **The entrance is at the west end, on the nave's centre line**, wide, well
   designed, tasteful and inviting. A visitor walks in looking straight down the
   nave to the climbing wall, like a giant hallway, so nothing stands on the
   nave's axis between the two. The old south entrance is closed.
4. **Two glass lifts flank the climbing wall at the east end**, and they work
   with the floors' sizes: riding to level 1 shrinks the rider and riding away
   grows it back, through level 1's size field and the lift mechanism the hall
   already had ([the lifts](#the-lifts)). The old lift and its tower outside the
   south wall are gone.
5. **Level 3's outer walls are clean for the painting portals**: twelve, six on
   the south wall and six on the north, one to a bay (`galleryPortalBays`).
6. **The board game room stays on level 2, with twelve game stations** in place
   of its old tables ([the board game room](#the-board-game-room)).
7. **Every part of the gallery is a module**: the building shell, the tree, the
   climbing wall, the lifts, the portals, the game stations, the gaming devices,
   the shape displays and the play floor's nets. A floor composes the features
   it enables, so the shell and its theme can be judged alone and each feature
   judged in place, and an artist can reuse any of them in another building. The
   aim is a standardized system that pushes the Puck language, finds engine
   gaps, makes performance follow from composition (a feature left out costs
   nothing), and leaves artists free to compose.
8. **The whole gallery scales with one value**, as an SVG group does. The
   building places every module through one frame (position, yaw and a uniform
   scale), and its physics follows that scale (gravity, walking and jumping
   speeds, step heights, reach), so moving through a scaled gallery feels
   exactly as it does at full size. The windows deliberately give the scale
   away: they show the outside world at its true size, so a grown or shrunk
   gallery reads only through the glass. This is the lifts' Wonderland idea
   seen from the other side: shrinking the rider and growing the building are
   one transform.
9. **Two mouse holes, one on floor 0 and one on floor 1, are small players'
   escape hatches.** Their tunnels meet at a junction a walker can plainly see,
   so a player can cross from one hatch to the other in either direction or go
   on to a single exit at the bottom: a disguised false wall that parts when
   someone comes through and returns them to full size as they step out. While
   it is parted, a curious full-size player can slip in. Size follows the
   walker's place along the tunnel continuously, eased at both ends, and the
   tunnel grows with them, so the change reads as one unbroken magical moment.
   The tunnel has character, not a mouse house's theming: uneven walls in the
   gallery's techno-natural style, torch-like lights, and a railing like a
   theme park's queue, all at the walker's scale wherever they stand. The exit
   faces the climbing wall or the entrance (the owner's choice of the two). It
   faces the climbing wall: it stands in the hall's west end facing east, so
   visitors walking in from the entrance never see it head-on, and a player
   stepping out at full size looks straight up at the climbing wall and its
   stained glass.

10. **A new top level is the holodeck floor**, so the building grows a storey.
    It holds twelve segregated rooms, six to a side as on the other floors. Each
    is a small walk-in studio, not a painting or a doorway like a portal, with a
    control panel in the portals' design,
    and choosing a lab works as the portal panels do. Everyone may use it, and it
    draws players up through the board game floor. While a room's door is open,
    the room shows one shared, neutral but intriguing void. When the door closes,
    the room connects and carries its occupant into another world, a lab among
    them: bigger on the inside. The floor exists to stress the engine's room
    separation. A closed room is an isolated, effectively infinite space, and
    everything outside it (the rest of the gallery) goes neutral, so the world
    inside gets nearly all of the CPU and GPU, within reason. Every lab offers a
    uniform base and a diegetic way for players to learn and test as developers
    do.

## The plan

[`building/layout.puck`](building/layout.puck) holds every dimension below, and
the documents place by its names. Positions are in the building's own frame,
in metres: x runs east from the hall's old west face, z north from the south
wall's outer face, y up from the ground. The debug world stands the building
at `gallerySite`.

```text
  z 46.85 +-------------------------------------------------------------------+
          | (@) |  north aisle (level 0) and north gallery (1 to 3)     | Z  |
          | NW  |  displays                                             | NE |
  z 39.05 |- o ----- o ---- o ---- o ---- o ---- o ---- o ---- o --[ L ]Go-|
          |  bridge |                    .-----------.                    W |
  ======> |  on     |   NAVE: a void     | clearing  |  to the skylights, C |
 entrance |  1 to 3 |   from level 0's   |  (tree)   |  the climbing wall C |
  ======> |         |   floor            '-----------'  (C), tall bays (W)W |
  z  7.8  |- o ----- o ---- o ---- o ---- o ---- o ---- o ---- o --[ L ]Go-|
          | Z  |  west hall          |  painting wing (level 0)        | (@) |
          | SW |                     |  board game room (2)            | SE  |
  z  0    +----+---------------------+---------------------------------+-----+
          x -3.75             12.8 wing over the south forecourt     67.8 73.1
```

`Z` is a switchback stair and `(@)` a spiral stair, one in each corner of the
aisles. `L` marks a lift and `G` its glazing in the east facade. Its doors open
onto the balcony edge. `C` marks the climbing wall and `W` the tall windows on
either side.

| What | Where | Size |
|---|---|---|
| Footprint | x -3.75 to 73.1, z 0 to 46.85 | walls 0.3 m thick |
| Storeys | level k's floor top at 4.5k + 0.05 | slab 0.3 m, ceiling 4.2 m over the floor, roof at 18.05 |
| Nave | x 12.2 to the east wall, z 7.8 to 39.05 | 31.25 m wide, 60.6 m long, open from level 0 to three skylights, the middle one over the tree; the tree's bay and one either side hold no displays, a clearing three bays long across the nave |
| Arcades | piers every 5 m, 0.4 m behind each balcony edge | a branched pier on every level, 4.2 m tall, one wide bay between each pair |
| Balcony edges | round the nave's void on levels 1 to 3 | level 1: a toy lattice from floor to fascia ([the lattice](#the-lattice)); levels 2 and 3: glass balustrade, brass rail 1.1 m up, one run a bay from pier foot to pier foot and one across the bridge ([the balustrades](#the-balustrades)). A doorway opens each bay where [the central tree](#the-central-tree)'s branches land on levels 2 and 3; the lifts' shafts close the last bay of each edge |
| Stairs | one in each corner of the aisles, in the end bays (0 and 14), every one serving every storey: switchbacks south-west and north-east, spirals south-east and north-west, so the plan reads the same turned half round | eighteen 0.25 m risers a storey, but for the two storeys either side of level 1, whose risers grow finer toward it (see "The size of level 1"). Both forms fill 4 by 4 tiles (5 by 5 m) and arrive on the aisle's tile row in front of the arcade, clear of its end pier. A switchback has two 2.4 m flights of eight 0.47 m treads either side of a spine and a 1.25 m half landing against the long wall. A spiral climbs one turn a storey round a 0.5 m newel, its treads 0.52 m deep 1.5 m out; each floor rails its well but where the stair arrives |
| Lifts | two glazed shafts (`galleryLiftCars`), one at each balcony edge where the last arcade bay meets the east facade | the shaft fills the east wall opening and the car boards through a landing door at every level |
| Entrance | x -3.75 in the west wall, across the nave's middle five tiles | 6.25 m wide, 3.4 m high under the bridge, a teal portal and a lettered canopy on two columns over the west forecourt |
| Projecting wing | x 12.8 to 73.1, levels 2 and 3, 4 m south of the wall | on eight arches 7.5 m apart over the south forecourt |
| Terrace | x -3.75 to 12.8, z 0 to 7.5, off level 3 | the roof of the west wing's south aisle; the south-west stair arrives on it inside a guarded well. Its north wall stands on the south arcade's line, a doorway to the bridge in the middle of each of the arcade's first two bays, and its east wall holds one to the south gallery |
| Window bays | one every 4 m along a face, but level 3's portal bays | opening 3.2 by 3.1 m, sill 0.6 m; the nave's end wall holds a 3.2 by 7.3 m bay of clear glass through levels 0 and 1 and one of stained glass through levels 2 and 3 either side of the climbing wall, each midway between the wall and a lift's shaft |
| Display stations | the nave's two lines, 4.5 m in from each balcony edge, and along the middle of each gallery | a display plinth 2.5 m wide with its cap 1.05 m up, staged 12 m or more apart on a cream pad |

The default character is 2.06 m tall in its suits, so a door is 2.7 m or more, every
display leaves a walkway of 2.5 m or more round it, and the stairs keep 2.4 m
of headroom over every tread.

## What stands where

| Level | South of the nave | The nave | North of the nave |
|---|---|---|---|
| 0 | The south-west stair; the west hall and its lobby inside the entrance (in the debug world, the desktop and the typesetter's bench); the painting wing from x 30; the south-east stair and the south lift's landing | The showcase: twelve displays, a pair across the nave in each odd arcade bay, the central tree at its centre, and the climbing wall on the east wall between the lifts | The north aisle between the north-west and north-east stairs, with a bench or planter in each bay of its north wall; the north lift's landing |
| 1 | The toybox: a lounge beside the south-west stair; its game stations; the south-east rental stall; the south lift's landing | void | The toybox's other game stations, facing the south ones across the void; the north-west rental stall; the north lift's landing |
| 2 | The board game room, the south gallery from x 12.8 and the projecting wing, its stations in two rows | void | the north lift's landing (every display is on level 0) |
| 3 | The terrace, with the south-west stair's head; the south gallery, its outer wall the six south portals' ([the portals](#the-portals)) | void | The north gallery, open, its outer wall the six north portals' |

[shapes.md](shapes.md) lists the displays and what each exhibit shows,
[prior-art paintings.md](../../experimental/debug-world/paintings.md) the old painting wing, and the tables' own pages their games.

## Benchmark routes

The full-size [gallery root](gallery.puck) plays two tours and four
threshold checks. The [route source](route.puck) takes its waypoints
from the building plan and uses the lift buttons to move between storeys.

| Route | Walk |
|---|---|
| `gallery` | Start outside the entrance. Walk the north aisle, ground-floor displays and paintings, then ride up to the toybox, both rows of board-game tables, and the upper painting galleries and terrace. |
| `gallery-quick` | Start each chapter at a bookmark: before the first level-3 portal, the tree's barrier on the north balcony, the south row of tables, and the arcade cabinets at night. |
| `gallery-seams-walk`, `gallery-seams-run`, `gallery-seams-dash` | Cross the entrance from the forecourt and board the north lift at the named pace. |
| `gallery-seams-flight` | Use the jetpack over each threshold. Land and switch it off before using the lift controls. |

Every crossing uses the seat's controls from a fixed start. Check `arrival`
for each chapter. A run can finish after a failed approach. Read the end stamp in the report
before using the figures. The
[route benchmark's reference](../../docs/reference/cli.md#puck-benchmarkthe-route-benchmark)
gives the commands and report layout.

## What was taken out

The gallery is an isolated world while it tests composition alone, so three
things that started or reached another world are out of the building, and the
labs' way back with them, each to come back in a later architecture pass:

- **The lab doors.** Level 0's north aisle stood a freestanding portal for each
  lab under [labs/](../debug/labs/README.md). The aisle's north wall keeps a bench or
  planter in every bay again. The labs are to be reached through level 3's
  portals, each lab a library entry its panel lists ([the portals](#the-portals)).
- **The labs' way back.** Each lab stood an `arrival` frame whose glass led
  back out of the gallery root. A lab now boots alone and references no other
  world. The carried origin record that would return a traveller to the portal
  they entered by is designed and not built
  ([the way home](../../docs/plans/building-in-play.md#stream-3-moving-and-player-placed-portals)).
- **The endless fall.** A painting in the wing's floor under its twin in the
  ceiling, so a body that stepped onto the floor glass dropped out of the
  ceiling glass still falling. Level 1's floor hole over it had stayed closed
  since it was tabled, and its rail code went with it.
- **The linked pair.** Two brass-framed paintings on the wing's middle and
  east fins, each leading out of the other, in the same world.

Both of the last two led into the gallery's own instance, through a `self`
reference the building declared, which is gone too. Nothing else in the gallery
roots starts or admits another world: with no entry in
[portal-library.puck](portal-library.puck)'s `galleryPortalLibrary`, a portal is
a mirror onto its own world.

## The portals

The owner's rulings: a painting portal is one module an artist places, as the
game stations and gaming devices are, and the gallery's level 3 holds twelve,
one against the outer wall of each of six bays on each gallery, facing across
the nave's void as level 1's deck stations face it. A portal wired to nothing
is a mirror, and the gallery wires nothing until an artist does
([the building-in-play plan](../../docs/plans/building-in-play.md#stream-3-moving-and-player-placed-portals)).

[gallery/portals.puck](building/portals.puck) stands them where
[layout.puck](building/layout.puck)'s `galleryPortalBays` puts them: bays 5 to
10 on each side, the south ones against the projecting wing's south face (whose
floor reaches 4 m past the building's south wall from the lift's bay east), the
north ones against the north wall, each `portalStandOff` in from its wall. A
portal is the standard's portal module
([worlds/standard/portal.puck](../standard/portal.puck)) in a teal frame over
a brass lip. Every portal of the building is the same module: the prior-art painting
wing's canvases hung it on a wall ([prior-art paintings.md](../../experimental/debug-world/paintings.md)), and these stand
it free.

Each of the twelve is a mirror: its glass shows the gallery reflected, and
walking in steps you back out of the same portal, turned about. These upper
mirrors share the gallery's world.
To wire one, add an entry to [portal-library.puck](portal-library.puck)'s
`galleryPortalLibrary` (a `portalEntry`: the destination's name, its world
document, the face a traveller steps out of there, a title and a note) and name
the entry a portal starts on in `galleryPortalWiring`; the file's header holds
the worked example. [gallery/portals.puck](building/portals.puck) then declares
the library's references and destinations, and every portal with a library
stands the standard's control panel
([worlds/standard/panel.puck](../standard/panel.puck)) at its right.

Walk up to a panel and press the context button (E, or the pad's RB): the
camera eases to the panel's desk view and the left mouse button taps its glass.
A tap on a world in its list points the portal there, and MIRROR, the list's
last row, leaves it unconnected; PREV and NEXT turn the list a page. The glass
beside it shows the new world at once, and a body that walks in arrives there.
The same press steps back. The panel's choice is the world cell `panelChoice`
at the portal's id, which the portal's door reads through its routes (the
engine's `WorldFaceRoutes`), so `world.state.cell.set panelChoice
portal-south-5 0` points the first south portal at its first entry from the
console, and `world.portals` names each door's route (`route=0/1`, and the
fallback's place, one past the last entry, for a mirror). The panels are
terminals too, numbered after the display stations in the gallery's one
`terminalPlay`; their hidden console belongs to the displays alone.

`debug.go portal-south-5` (any portal's id) stands a body before a portal,
facing it, and `debug.go portal-south-5-panel` at a wired portal's panel. A
portal's glass draws at the share of the screen it covers and only while it is
seen, and it holds a session only while its door is open, one route at a time;
a mirror's session shares the gallery's own image and draws as one more view of
the gallery's own frame.

## The entrance

The way in is one wide doorway in the west wall on the nave's centre line
([gallery/shell.puck](building/shell.puck)'s `shellEntrance`, layout.puck's
`entrance*` values): a deep teal portal round an opening five floor tiles wide
and 3.4 m high under the bridge, a brass threshold across it, and a cream canopy
lettered GALLERY on two teal columns over a forecourt of the hall's terracotta
paving, a planter either side. From the doorway the hall runs straight ahead:
the west hall under the bridge, then the nave's full height, the tree at its
centre and the climbing wall rising up the east wall between the two lifts.
Nothing stands on the nave's axis between the doorway and the wall but the tree:
the holiday firs stand on the showcase rows. `debug.go gallery` stands a body
outside the doorway facing in, and `gallery.shot atrium` looks down the hall
from just inside it.

## The lifts

The viewing lifts flank the climbing wall in the east facade. A rider can
look west down the nave or east toward the planned peak and waterfall, with
the brass handrails below the side windows. Teal posts and floor beams frame
each shaft's glass. The cream facade bands stop at the shaft posts.
[Water feature views](../../docs/game/art/water-feature-pack/README.md#views-from-the-gallery)

The cars board from the same balcony edge at every level. At ground level
that edge is the aisle before the corner stairs. Above it, the shaft's glazed
front and its wing continue the balcony guard to the adjacent pier. The
landing door opens through that guard when the car is there. Both cars use
the same set of lift rules. [Controls and queue](shapes.md)

Riding to level 1 shrinks a rider and riding away grows it back: each shaft is a
stretch of level 1's size field ("The size of level 1", below), so the car's
ride between level 0 (or 2) and level 1 carries the rider's size with its
height.

**The controls' hooks.** Each landing's CALL plate stands at its control point,
on the shaft's front beside the door (layout.puck's `galleryLiftLandings`: a
row a car and landing with its plan point, its facing and the reach box a body
presses from), and each car's panel is the rail across its back. A new panel
stands at those points and writes the cells the buttons write:
`liftHallOf<car>[level]` calls a car to a landing, `liftCarCallOf<car>[level]`
sends it to a level, `liftOpenReq[<car>]` and `liftCloseReq[<car>]` work its
doors, with the north car's key 0 and the south car's 1.

| Console line | What it does |
|---|---|
| `gallery.lift <level> [car]` | Calls a lift to a level, the north one (0) by default |
| `gallery.level <level>` | Stands a body on a level's landing before the north lift's door |
| `debug.go lift`, `body.pose spawn:lift-south 0` | Stands a body in the north car, or the south |
| `world.state liftAt` | Each car's height in sixteenths of a metre (level k is 72k) |

## The board game room

The board game room is level 2's two galleries. Its stations are the debug
world set's game stations ([game-station.md](game-station.md)), each one table
that plays chess, Klondike and FreeCell on a holodeck board, laid out as the
toybox's machines on level 1 and the portals on level 3 are (layout.puck's
`galleryGameStations`): six along the south gallery (`a1` to `a6`) and six along
the north (`b1` to `b6`), one to an arcade bay in the portals' bays, each row two
tiles in from its arcade's piers and mirrored about the nave, so each north
station stands across the void from its south twin. A station stands with no
yaw, so its near chair (the menu's) is at its south edge: the wall's side on the
south gallery, where the player faces the void, and the balcony's on the north.

The gallery booted alone, the official world and the fresh debug world stand all twelve ([gallery/games.puck](building/games.puck), on a floor set that enables `gameStations`);
the prior-art debug world stood only `a1` ([prior-art game-station-deck.puck](../../experimental/debug-world/game-station-deck.puck)),
beside its own older tables. The stations play one set of rules, each station's
game its own ([game-station.md](game-station.md#how-a-station-is-built)).
`debug.go boardroom` stands a body at the room's west end; `gallery.shot
board-room` looks along it.

## The painting portals

Level 3's outer walls carry the painting portals' places (layout.puck's
`galleryPortalBays`): six on the projecting wing's south wall and six on the
north wall, one in each arcade bay from bay 5 to bay 10, each row giving the
wall point at its bay's centre and the way it faces into the gallery. Level 3
keeps those faces bare: no window, switch, bench or planter stands in them.
`gallery.shot portals-south` looks at the south six.

## The toybox

The owner's ruling: level 1 is the Wonderland floor, with a colourful,
childlike quality that draws players in from outside. With the floor empty,
what draws them is the colour and the live game screens flickering there,
showing off the games the world hosts. Players on the other levels look across
the nave's void into it.

So level 1 wears the toybox's colours (look.puck's `lookLevelToybox` and its
pastel piers), and [gallery/toybox.puck](building/toybox.puck) stands twelve
Humble Gaming Deck stations on it, six on each gallery, each facing the nave
and mirrored across the void (layout.puck's `toyboxPlan` and `toyboxStations`).
Along each gallery a living-room television set and a two-player arcade cabinet
alternate, a station and its twin across the void in one colourway:

| Bay | Station | Deck program |
|---|---|---|
| 2 | television set (sunflower, cherry rug) | `cartridges/deck/moving-sprite.deck` |
| 3 | arcade cabinet BOUNCE (tomato) | `cartridges/deck/moving-sprite.deck` |
| 5 | television set (candy pink, sky rug) | `cartridges/deck/colour-bars.deck` |
| 6 | arcade cabinet BOUNCE (cobalt) | `cartridges/deck/moving-sprite.deck` |
| 7 | television set (sky blue, lilac rug) | `cartridges/deck/moving-sprite.deck` |
| 8 | arcade cabinet BOUNCE (mint) | `cartridges/deck/moving-sprite.deck` |

The cabinet is the standard's `arcadeCabinet` with two players: a tapering
upright with a chamfered hood, a glowing marquee flanked by speaker grilles,
one picture in a deep dark well with its glass leaning back, and a control deck
sloping out below it with a cream panel for each player (a ball-top stick and
six buttons in two curved rows, marked P1 and P2 at the deck's outer front
corners), lit T-molding down its fronts and a neon underglow. The
television set is the standard's
`televisionSet` and `lounge`: a toy television with rabbit ears on a low stand,
the deck on the stand's shelf with a pad cabled to each of its two ports lying
on a rug, and two beanbags behind the pads
([architecture.puck](../standard/architecture.puck)). The plan leaves the
corner bays and the walls beside them clear (the corner stairs and the lifts'
landings), bay 4, and the east bays from the net's to the lifts'.

The ball bounces on its own with no one playing, so the screens move with the
floor empty. A deck runs while someone inside the building, on any storey,
stands within `toyboxAttention` of its screen on the side it faces (toybox.puck's
`toyboxAttention`, `toyboxBehind` and `toyboxAttendedFrom`, its machine's
`attention`), or plays it, and stands suspended otherwise, resuming from the
frame it stopped on: the screens a player in the hall can make out are live,
and the floor costs no emulation while nobody inside is near. A body outside
the walls, on a forecourt or the grounds, attends no deck at any distance,
since the building's inside is the place `place-gallery-interior`
(regions.puck), which every gallery root declares; the roof terrace stands
within that place's box, so a body there still attends
([machine hosting](../../docs/emulation/shared/machine-hosting.md#queued-screen-machine-hosting)).
Each screen is a deck's video in its station's dark bezel, at the
largest size the bezel frames, through the standard's CRT material. Walk up to
a station and press the context button (E, or RB on a pad) to play it, through
the same device route and `devicePad` kit as a Wonderland device
([prior-art devices guide](../../experimental/debug-world/devices.md)). Every station seats two players: the first seat to
engage it plays the deck's first controller port, and a second seat that
engages while the first still plays takes the second, all on the station's one
screen, whose route names both ports (the standard's `deckRoute`); leaving frees
the port for the next seat. The decks are the toybox's own
(`toybox-cabinet-south-3` and so on, layout.puck's `toyboxMachines`), so the
gallery booted alone hosts them, and the debug world runs them beside the
Wonderland devices. A cartridge rented from the rack (below, "The cartridge
rack") inserted at a station's console changes what its deck runs. Each can
also swap by hand among the shipped deck programs and the
owner's local `roms/hgd` folder: `machine.content <deck>`, then
`machine.swap <deck> <name>`. The machine rows, pictures, pad and routes are the
standard's [machines.puck](../standard/machines.puck).

Read them with `machine.state` (a machine's `segments` and frames advance while
its `attention` reads `attended`, and stand still while it reads `unattended`)
and `screen.state <index>` (screens 20 to 31, one to a station in the plan's
order, south then north), which names each player's port
(`engaged=p1@controls+p2@controls-2`) and prints the pad each port receives.
`gallery.shot toybox` looks from level 2's north balcony down across the void
at the south stations, and `gallery.shot toybox-across` from level 1's south
balcony edge at the north ones. A shot is a camera, which attends nothing:
stand a body in the hall first (`gallery.go toybox`), or fly the free camera
there, or the decks it films stand on the frame they stopped at.

### The lattice

The owner's ruling: every floor can be reached by jetpack except the
Wonderland floor, which is walled off from full-size bodies, so its puzzles
can turn on size without a way to cheat. A body enters level 1 by its corner
stairs or the lifts, and shrinks on the way unless it holds the full-size pass
("The size of level 1", below).

So every edge level 1 shares with the nave's void stands behind a toy
construction lattice (the standard's `lattice`,
[architecture.puck](../standard/architecture.puck)) whose frame holds a real
rope net. A panel fills each arcade bay along the south and north edges from
pier to pier, but the lifts' bay, which the shafts close, and the tree's gate
bays, which a barrier fills; a half-tile panel closes each edge to the east
wall; and four equal panels fill the bridge's edge, meeting on the nave's axis.
Each stands on level 1's floor and reaches into the fascia under level 2's
edge, and neighbouring posts overlap at every joint and corner.

**The nets.** The owner ruled, after trying the first one: "Replace the whole
level with the net. Make sure it is proper colorful, not garish, but properly
complementary/bold." And then: "I wanted shrunken players to slip through the
nets." So every panel carries the standard's `latticeNet` facet
(architecture.puck, `ropeNet`'s material), a mesh of knots from post to post
and from the floor to the head, pinned at the frame, that the authority steps
as rope (the engine's net, drawn by
[displacing one rest mesh](../../docs/rendering/sdf/mesh-baking-and-residency.md#draw-time-height-and-sheet-displacements)).
Bodies meet its strands, and the openings between them are real: the strands
across stand at most 0.42 m apart and the strands up about 0.48 m apart
(layout.puck's `toyLatticeNet`, 4 cm rope), so an opening is narrower than the
slimmest full-size body, the default character's unsuited form at 0.5 m across, and four
times as wide as a body at Alice's size, with no sill across its foot.

- **At full size** a body is held: it cannot fly or jump in from the void or
  drop out, and none climbs over a net, since its head meets the fascia. A
  body that walks into a net takes it and climbs it like a park climbing net
  (the standard's climb, suited or unsuited), and its weight bellies
  the net under its hands in proportion to the weight, about a fifth of a
  metre, with a bounce and a ripple outward. A body leaning on a net bulges
  it.
- **At Alice's size** a body walks straight through a net's mesh, brushing
  aside any strand it touches, and never takes the net: a hold only takes a
  net a body cannot pass. Beyond the net lies the void.

A net's drawn strands and knots move with its nodes. It settles and sleeps
when no one touches it, and a net held still by a climber who hangs on sleeps
too.

The colours are bold rather than pastel (look.puck's `lookToyNet`). Every frame
wears one cobalt, a step deeper than the floor's, which grounds the nets against
the sky walls, and every knot the grout's warm white. Each panel strings its two
strand sets in a complementary pair: tomato and teal, sunflower and violet,
tangerine and azure, raspberry and leaf, each a saturated middle value, never
neon, the cool one a step lighter so the two sets hold equal weight. The pairs
step by bay along each edge, the same at each north and south pair as the
piers' pastels are, and continue round the bridge.

`debug.go rope-net` stands a body before the net of the north edge's bay 11
(layout.puck's `toyLatticeNetBay`); `world.nets` reads every net's nodes,
deflection, holders and leaners; `world.benchmark run net-climb` plays a climb
there, and the [climbing lab](../debug/labs/README.md#climbing) holds a copy of a panel,
plays the same climb headless in [net-tests.puck](../debug/net-tests.puck), and walks a
body into it at both sizes (`net-slip`).

**The tree's barriers.** Each level-1 branch ([the central tree](#the-central-tree))
ends at a magic barrier filling the arch behind its bay (architecture.puck's
`filmArch`, the `gallery-barrier` rows in [gallery/shell.puck](building/shell.puck),
coloured by look.puck's `lookBarrier`): a glass pane in the arch's shape and
three thinner arch-shaped films nested inside it, standing a few centimetres
before and behind it, every one glowing with the standard magic film
(shading.puck's `magicFilm`), a rainbow that turns and ripples outward from the
arch's centre, twinkles and brightens at the edges. A ray through the middle
crosses all four, so the barrier is the glass layers' exhibit: each sheet tints
and glows over those behind it, and the colours deepen toward the middle. It is
a dead end that tells a player there is a way across. The pane is a solid that holds every body, small or full size, except
one holding a wonder pass (layout.puck's `wonderPasses`): the `wonderPass`
register a puzzle sets, or a [wonder key](#the-wonder-key) carried switched
on. Such a body walks through the barrier and onto level 1 at its full size,
since the same registers are level 1's size passes ("The size of level 1",
below). The engine's mechanism is the solid's `passes`: the authority leaves
the row's colliders out of that body's own sweeps (the physics skill's
contracts). Levels 2 and 3 meet their branches through doorways
(architecture.puck's `edgeDoorway`).

The other ways in, checked: the window bays and skylights are solid glass;
the bridge is level 1's own floor, inside the lattice. The corner stairs and the lifts are the ways in,
and the tree's two level-1 branches for a body holding a wonder pass.

### The time puzzles

The owner's rulings:
two puzzles on the play floor use the time field, the standard's personal ability
([time-field.puck](../standard/time-field.puck)): T, or the pad's West with the
left trigger held, casts a field round the body that stands where it was cast for
twelve seconds and slows the local time of what it covers to a tenth. Its caster
keeps normal time. Any player casts, one field at a time, and at most the
standard's `timeFieldsStanding` fields stand at once. [gallery/time-puzzles.puck](building/time-puzzles.puck) holds
both, in bay 4, which the toybox leaves clear on both galleries (layout.puck's
`timeButtonBay`); the gallery booted alone has them too. Both are for a body at
full size: at Alice's size a body slips through any net, and a station's screen
is out of its reach.

**The button and the net (the solo puzzle).** A round brass button lies on the
south gallery's floor against the wall. A body standing on it sinks it three
centimetres, and the bay's net (the lattice panel `south-4`) parts: its ropes
splay out to an ellipse's rim and the strands round it bow and crowd, opening a
hole a full-size body walks through, with a ring of light running out over the
strands and motes rising off them (the net facet's `opening`). Stepped
off, the button rises over a quarter of its local second and the net closes once
it has risen. The button's middle stands 6.8 m from the net; the default character sprints at
10 m/s and its mech suit's dash adds 3 m in a fifth of a second, so the way is shut
before any run reaches it (layout.puck's comment holds the arithmetic). A field
cast while standing on the button covers it, its rise takes ten times as long,
and its caster sprints through. Beyond the net lies the void.

**The tiles (the group puzzle).** Five stone tiles lie in an arc on the north
gallery's floor, each lighting its blue inlay while a body stands on it. One body
covers one tile, so a player alone cannot hold them all. Five bodies on all five
at once unlock Moth Valley (`cartridges/deck/moth-valley.hgd.puck`) on half the
toybox's stations, the six arcade cabinets, for a tease of 90 of each cabinet's
local seconds: the cabinet's deck runs it over whatever it ran, a cartridge put
in meanwhile included, and goes back when the tease ends. A field cast at a
cabinet (from its console or before its screen) takes the cabinet's tuning: it
stands fifteen minutes, its caster cannot cast again until it ends, and the
cabinet's tease, slowed to a tenth, lasts those fifteen minutes. Working out to
spend a field there is the puzzle's second half. Moth Valley is not on the
cartridge rack, so the tiles are the way to play it.

The state a puzzle reads: `timeNetOpen` (1 while the net is told to open),
`timeButtonHeld`, `timeButtonDue` and `timeButtonCap` (the cap's offset) for the button,
`timeTileHeld[time-tile-<n>]`, and `timeUnlocked[<station>]` and
`timeUnlockDue[<station>]` for the cabinets. The field's own rows are the
standard's: `timeFieldOn[<body>]` and its centre, end and cooldown, and each
target's clock, `timeRate`, `timeBase` and `timeAnchor` (`world.state timeRate`
reads every target's rate). `world.nets` reads the net's `openness=`, `opens=` and
`driven=` beside its nodes. [time-field-tests.puck](time-field-tests.puck) plays
the button with and without a field, the tiles and a field at a cabinet, and a
body walking through the parted net.

### The wonder key

Four keys stand on a pedestal on level 3's south gallery, 3.4 m in from the
balcony edge where the tree's south branch lands, so a climber who reaches the
top of the tree steps off the branch in front of them
([gallery/rentals.puck](building/rentals.puck), lent through the rentals' one
loan row). Press the context button (E, the pad's right shoulder) before a key
to take it; it hangs on a cord at the body's chest, its violet gem glowing. A
body holds one key. While the key is switched on, its `wonderKey` register is
1, so the barrier lets it through and level 1 keeps it its full size, where its
devices and stalls are in reach.

The key toggle switches a carried key off and on again: H, or the pad's North
with the right trigger held (I with X), a plate on the Debug page. Switched
off, its gem goes dark, it passes nothing, and level 1's stairs and lifts
shrink its holder as they shrink anyone. A key goes back to its stand at the
stand's east end (the returns tray, with the context button), or when its
holder leaves the gallery or the world.

The state a puzzle reads: `rentalKeyLoan[<ordinal>]` is the index of the body
holding the key (-1 on its stand), and `rentalKeyLit[<ordinal>]` is 1 while it
is switched on and 0 while off. `body.where` shows the body; `world.state
rentalKeyLit` reads every key.

**The rentals.** [gallery/rentals.puck](building/rentals.puck) stands an
L-shaped kiosk in the arcade bay beside each spiral stair's bay (south-east and
north-west), its advanced-brick arm along the arcade's pier row between two
piers' feet and its brick arm reaching back into the aisle, so the plan reads
the same turned half round: a cobalt counter under a sunflower lip, each device
standing in its own lit cubby with a number plate below it, a lit header naming
the arm over a candy-pink canopy, and a blade sign at the corner over the
returns tray. Each counter lends
12 Humble Gaming Bricks on one arm and 12 Advanced Gaming Bricks on the other,
one colourway each, 48 devices in the world. The context button before a
device rents it: the device leaves the counter and rides the renter's hip. The
context button before the counter's outer corner (the returns tray) returns it,
and leaving level 1 returns it too. `rentalLoan` (keyed by ordinal, 1 to 48)
holds -1 for a device on the counter and the holder's body index while it is
on loan; `rentalDevice`, `rentalDeviceModel` and `rentalDeviceColour` name each
device. The stalls are a device pool: each device has one handheld machine
(`rental-handheld-<device>`, for example `rental-handheld-se-hgb-01`) whose
`runsWhen` advances it only while the device is on loan, and one screen (40
and up, by ordinal) whose `carry` lists the device's two carried rows, so the
world stands 48 machines and screens whatever its player count. Both rows ride
the body `rentalLoan` names (their attach facet's `state`), so the rented
device's glass shows its game wherever the renter walks. `machine.state
rental-handheld-se-hgb-01` reads `running` while it is rented. The context
button engages the renter's own device, anywhere (only its holder engages it,
the engage radius measured from the device), and the device then moves from the
hip row (`rental-carried-<ordinal>`) to the hands row (`rental-played-<ordinal>`)
through `rentalShown`; the same press leaves and puts it back on the hip.

**The cartridge rack.** The decks' library is a folder list
(toybox.puck's `toyboxLibrary`: the shipped `cartridges/deck`, then the
owner's local `roms/hgd`), and each title of it is a number: the mountable
files in listing order, folder by folder, by file name within one
(`WorldMachineContentFolder.TryTitle`), so the shipped titles are 1 to 3
(layout.puck's `toyboxShipped`: the colour bars, Moth Valley, the moving sprite) whatever the local folder holds; `machine.content <deck>` prints each
file's `title=`. A low rack on level 1's south gallery (bay 9, before a
window's sill, its cartridges below the glass) lends the library as cartridges (rentals.puck's `rentalCartridgeSlots`: a
title, a label and how many copies). Its cartridges go on loan through
`rentalCartridgeLoan` (keyed by ordinal from 1, the holder's body index, -1 on
the rack), and a held cartridge's row rides its holder's right hip. The context button before a cartridge rents it,
and before the rack's east end (the tray) returns it; leaving level 1 returns
it too. Engaging a station's screen from its console (the floor on the
station's +x side) swaps the held cartridge with the one in its deck: the
cartridge stands in the console (`toybox-slot-<station>`), `toyboxTitle` takes
its title, and the deck's machine, whose `contentBy` reads that cell, runs it
from the next tick. Engaging from the console with empty hands takes it out and
the deck runs its own program again; engaging from before the screen plays
without touching the cartridge. A cartridge in a deck reads -2 in
`rentalCartridgeLoan`, and the station's `toyboxCartridge` cell holds its ordinal. The slots past the
shipped titles carry numbered labels (`DECK TITLE 4`), since no file name
enters the document; a slot whose title the folder does not hold lends a
cartridge whose deck runs its own program. `rentals-tests.puck`
rents, inserts, ejects and returns one.

**Adding your own titles.** Drop a Humble Gaming Deck image (an iNES `.nes`
file the deck's header check accepts) into `roms/hgd/` at the repository root;
the folder is git-ignored and may be absent. The next `machine.content
toybox-television-south-2` lists it with its `title=` (4 for the first local
file in name order), and the rack's slot of that number lends it. A file the
deck cannot run is listed with `refused=` and takes no number. Brick and
advanced-brick titles are not on the rack yet; their devices swap by hand
(`machine.swap rental-handheld-se-hgb-01 <name>`) from the folders devices.puck lists.

## The central tree

The owner's ruling: a giant, natural tree grows at the hall's exact centre, a
diegetic tutorial that teaches players they can climb and then walk its
branches to the other floors. [gallery/tree.puck](building/tree.puck) grows it
on tile (30, 18), bay 7 on the nave's centre row (layout.puck's `treeX`,
`treeZ`), in a clearing three bays long that no display stands in. Its plan is
counted in tiles: `treeBaseTiles` is the trunk's radius at the floor and
`treeRimTiles` the walkway's rim, and every other dimension of the walkway and
its pads derives from those two, so the tree grows on the grid by them. It
stands as two creations on one spot:

- `gallery-tree`, solid: a tapering trunk 5 m across at the floor, braided
  strands standing a little proud of it, five buttress roots that flare from
  low on the trunk to the floor, a timber walkway spiralling up it on bark
  brackets (shelf fungus under every fifth tread) with burls between the
  turns, and six branches, each a bark limb carrying a timber deck from a
  level pad on the spiral out to its balcony, forking and carrying knots, with
  nests in two of the forks. A low rail of living branch runs along every
  edge a body could fall from, about the suited default character's hip, rising from a stub here
  and there; it collides exactly as drawn, so a body can stand on it or jump
  over it, and what keeps a walker on the walkway is its width. The rail is a
  hand-polished timber capsule on square posts sunk into the treads and decks,
  with a thinner lower rail between them (drawn only). Each tread, pad and
  deck segment is several boards of uneven width with gaps between them, pegged
  with iron, and the timber is scuffed pale along the walking line and rubbed
  at its edges. Lanterns hang on brass arms over the treads and from an iron
  crook at each pad.
  Everything a body stands on or will climb is built from
  shapes contact admits, the standard's [limbs.puck](../standard/limbs.puck):
  a root or a branch's limb is a chain of flattened superellipsoids along a
  curve (`limb`), a deck is boards on the chords of its walking line
  (`deckedLimb`), the treads are boards round the trunk (`spiralTreads`), the
  rails are capsules (`guardRun`, `spiralGuard`, `limbGuard`), and the trunk is
  a stack of drums blended into one taper (`trunkCore`). The creation sets
  `contact: Shapes`, so those shapes collide as analytic primitives under the
  smooth blends that draw them as one grown surface, and a body walking the
  tree runs no field solve; the strands, boughs, forks, knots, burls,
  brackets, the rails' posts, the lanterns and nests are drawn only. Its bark
  carries no creation relief, which would collide as drawn. It is the
  standard's [wood.puck](../standard/wood.puck) `barkSurface`: plates longer
  along the grain than across, split by dark furrows, each plate its own tone,
  crusted pale where it weathers, freckled with lichen and greened with moss
  in the furrows, on faces that look up and low on the trunk. The plates raise
  the shading normal (`relief`) from the same pattern that colours them. The
  grain runs along each limb's own axis and twists as the trunk climbs; the
  timber is the same file's `timberSurface`.
- `gallery-tree-canopy`, not solid: the boughs that carry the foliage, each
  crossing the walkway level between two of its turns, a twig from the
  nearest bough's end to every clump no bough reaches, so no clump floats,
  and the dark mass closing the crown over the trunk's top.
- The foliage, not solid: leafy clumps (foliage.puck's `leafyClump`, a dark
  mass clothed in whole flat leaves), one creation for each colour family
  (`gallery-tree-clump-crown`, `-deep`, `-warm`, `-blossom`), placed in rings
  (tree.puck's `treeRings`: the crown, a flat ring of small clumps under the
  roof, and two tiers under the crown) and round each branch's fork
  (`leafyClumps`: a sunflower spiral on a dome high in the void under the
  skylights, so sky shows between the clumps). No clump stands where a body
  walks (`treeClumpClear`): the walkway's annulus and the space over every
  deck stay clear, so the decks walk through lanes in the leaves. Every copy
  draws its family's one baked mesh at its own size and turn, and shades as
  one soft volume (`softVolume`), so a clump's outline is leaf tips while the
  light falls across it as across a round mass. One fork in three is golden.

**Climbing it.** The treads start on the trunk's east side, just south of
east, and climb a storey a turn: one every 18 degrees, each 0.225 m above the
last, under the default character's 0.3 m step (`treeTreadStart`, `treeTreadStep`,
`treeTreadRise`). Each is a board out to a rim 5 m from the trunk's axis
(`treeRim`), its risers radial, so its top spans its whole step at every
radius, and a body walks the spiral midway between the trunk's foot and the rim
(`treeWalkRadius`).
The way in is the floor between the first riser and a root that flanks it.
The tree's lab, [labs/tree.puck](../debug/labs/tree.puck) (document id `lab-tree`),
holds the tree with just the floor and the balcony landings its branches
reach; boot it to build, walk and judge the tree, and `body.pose spawn:tree 0`
stands the body at the foot there and in the gallery root.

**The branches.** Two reach each of levels 1 to 3, one to each balcony edge
(`treeLimbs`, `treeLanding`), each landing at its own bay. Each leaves the
spiral from a tread that opens onto a level pad (`treePadFrom`,
`treePadReach`, `treePadWidth`), from whose outer edge its deck walks out to
its balcony, so the canopy turns as the pairs climb. A level's south branch
rises to its floor from below it, its north branch falls to it from higher.
Level 1's pair cross the open bay of the lattice to a magic barrier, level 2's
and 3's step through doorways in the balcony edge. Each deck ends at its
balcony's edge, its top flush with the floor.

**Level 1's branches give no size.** The owner's design: a level-1 branch ends at a magic barrier that sells the player a way across: carry the wonder key, and cross without level 1's size change affecting you. Without a pass the barrier holds every body, small or full size ([the lattice](#the-lattice)).

The tree's colours, bark relief and leaf clumping are look.puck's `lookTree`.
`gallery.shot hall` stands just east of the roots.

## The climbing wall

A sandstone climbing wall rises the full height of the hall in the middle of
the nave's east end wall, on the nave's axis, facing west down the whole hall
([gallery/climbing-wall.puck](building/climbing-wall.puck), layout.puck's
`climbWall*` values), so a visitor walking in at the entrance looks straight at
it. It is one face from the pad at its foot to the ceiling: no ledge, band or
walkway crosses it. A player who walks into it climbs past the toybox's level,
the board game room's and the portals', to the ceiling 17.7 m over the floor,
with the nave, the tree and the galleries below; there the face ends and the
climber hangs until letting go. A fall, or letting go at the top, lands on the
sage pad at its foot. It answers the tree pack's
[climbing pier](../../docs/game/art/gallery-tree-pack/07-climbing-pier.png),
grown from a bouldering face into a climb of the whole hall.

The end wall holds the climb in the middle and a glazed lift shaft in each
corner. One tall window bay stands between the climb and each lift, with clear
glass on levels 0 and 1 and stained glass on levels 2 and 3.

| Part | What it is | Size |
|---|---|---|
| Face | Sandstone plates in four tones from sand to coral over teal seams, each plate a canyon plane leaning a few degrees | 4 m across, 17.45 m from the pad to the ceiling |
| Frame | Cream cheeks either side and its body back to the east wall, floor to ceiling | 4.4 m across, 1.1 m deep |
| Pad | Three sage foam blocks, a step up from the floor | 5 m across, reaching 2.5 m out from the face, 0.25 m tall |

**What can be held.** Only the face: its placement alone carries
`grip { holdable: true }`, so the standard's `climbAction` takes it and nothing
else of the wall. A climber stops at the face's edges, since the cheeks beside
them cannot be held, and under the ceiling, where the face ends with nowhere to
stand. The face's plates and every hold are drawn only. A climber's contact is
the face's flat backing, so the hold system reads one plane and the body climbs
anywhere on it at the ability's pace and stamina; the hands and feet its rig
plants on the drawn surface find the holds. By the climb's own figures (the
standard's `climbAction`: 2.2 m a second against a wheel that lasts ten seconds
of climbing) the whole wall takes about four fifths of the stamina wheel.

**The routes.** Three lines of holds climb the face, each one saturated colour
(look.puck's `lookClimb`), so a route reads from across the nave:

| Route | Line | Holds |
|---|---|---|
| Sunflower | Up the middle, the gentlest | Jugs, slopers and foot chips, 0.6 m apart |
| Teal | Up the north side, a climber's right | Crimps, pinches and foot chips, 0.72 m apart |
| Berry | Up the south side, a climber's left, the hardest | Slopers, pinches, crimps and foot chips, 0.8 m apart |

Every route ends just under the ceiling. Six pastel volumes,
mint and butter, stand on the face between the routes, and a hold that lands on
one stands on its front. Each hold carries a recessed bolt. A route is a line of
points on the face (`climbRoutes`), along which the standard's `climbRoute`
lays a hold every pitch, stepping to either side in turn; each hold is a copy of
its family's prototype, so the wall's 75 holds bake as ten small creations.

The pieces are the standard's
([climbing.puck](../standard/climbing.puck)): the face, the frame, the hold
families (jug, crimp, sloper, pinch, foot chip, volume), the bolt and the pad,
which any world can stand.

| Console line | What it does |
|---|---|
| `debug.go climbing-wall` | Stands a body on the floor before the pad, facing the wall |
| `gallery.shot climbing-wall` | Looks up the wall from the nave's floor |
| `gallery.shot climbing-wall-across` | Looks at the wall from level 2's south gallery, across the void |
| `gallery.shot east-end` | Looks at the whole east end from the nave: the wall, the lifts and the glass |
| `world.benchmark run climbing-wall` | In the debug world, climbs it through seat 1's own controls: onto the pad, up the face to the ceiling, then lets go and lands on the pad |

The [climbing lab](../debug/labs/README.md#climbing) stands the same wall as far up as a
ledge the height of level 3, so a climb there ends in the climb's mantle, which
the hall's wall has no ledge for.
`puck test worlds/debug/climbing-wall-tests.puck` plays that climb headless
and checks that the body held the face past the heights of levels 1 and 2, stood on the ledge
and on the landing past it, never ran out of stamina, never fell and never ended a step
inside a surface, and that a climber who lets go lands on the pad.

## The displays

The owner's ruling, in the plan's own words: "The nave should widen and have
fewer larger exhibits." The level-0 slice is judged against the kit pack's
[level-zero exhibit hall](../../docs/game/art/gallery-kit-pack/level-zero-exhibit-hall.png),
whose hall reads about twice as wide as the old one, with one tier of wide bays
and a few large exhibits staged far apart on pads, not two dense lines of
plinths. And: "These new displays are intended to be very high tech devices
that players will actually interact with as a form of tutorial. They'll be able
to select from a list of shapes, like what we have now but player selectable
per display. Eventually we'll let the player mold their own shape using basic
operations/tools."

So the exhibits stand on display stations, each built to the kit pack's
[display plinth](../../docs/game/art/gallery-kit-pack/display-plinth.png) and the
discovery pack's [shape workbench](../../docs/game/art/canyon-discovery-pack/shape-workbench-v2.png):
a teal base, the ochre body, a cream cap with the glowing turntable, and a
console across the front. Each display starts on one of the gallery's groups
(primitives, stretched, extruded, revolved, and so on), and its turntable shows
one exhibit at a time, at twice the exhibits' own scale.

### Display consoles

The owner's ruling, in the plan's words: go digital. The console is one
seamless interactive screen, like the consoles in Star Trek: The Next
Generation: the face the buttons and panels rested on, tastefully integrated,
in place of the three panes, the two knobs and the button. It is multi-purpose
and will later host easter eggs. The player uses it by tapping: with a real
finger on a real touchscreen, fully diegetic, and with the mouse; keyboard and
gamepad bindings come later. Its first layout is a simple shape enumeration:
the player scrolls through every shape in the catalog, across every display and
not just this station's group, and tapping one shows it on this station's
turntable.

So the console is one tilted glass screen in a cream bezel that spans the
plinth's front under the cap, with a brass lip where a hand rests
([architecture.puck](../standard/architecture.puck)'s plinth). Its interface
glows on the glass in an LCARS-like layout in the kit's own palette
(`consoleLook`): an ochre elbow frames the top left and turns into the top bar,
whose cap counts the catalog; Previous and Next buttons stack down the left column
beside a list of every exhibit, the chosen one lit amber with its group beside
it; and the right of the screen gives the chosen exhibit's title, its group and
its place in the catalog, and its note, over the turntable's row: `<`, a pause
and play button, `>` and the pace the turntable keeps. A tap on a row shows that
exhibit; a drag scrolls the list a row for each row the pointer travels and taps
nothing; Previous and Next turn it a page. [shapes.md](shapes.md#the-displays) lists
the displays and the console lines.

The terracotta foot of the left column is LEARN: a tap opens the exhibit's
[learn panel](../../docs/reference/standard-library.md#learn-panelpuck) on the same glass. It says
the exhibit plainly first; THE MATHS adds the engine's own formula for it,
typeset from the formula tree the renderer runs, the formula with its live
value written in, its terms a row each (a tap highlights one wherever it
appears) and the step by step, which a drag, a flick or the wheel scrolls. The
sphere, box, torus and rounding exhibits scrub: dragging the bar at the panel's
foot sizes the exhibit about its centre, and the formula's number follows. The
smooth union, cubic union and chamfer union exhibits scrub their softness: each
drag step re-emits the exhibit and rebakes its seam. BACK
returns to the catalog.

Every exhibit turns on its turntable by default, once every 24 gallery seconds
(`turntableSecondsPerTurn` in [shapes.puck](shapes.puck)), as a collector's
showcase turns a piece so it is seen from every side. The console's pause button
holds it where it stands and play starts it again from there; `<` and `>` step
its pace up to three times faster either way, `<` past the slowest pace into
turning the other way round. The turn is the engine's placement `turn` facet,
the exhibit's yaw growing by a rate times the gallery clock from a phase, so it
needs no rule a tick: a button's rule changes the rate and rebases the phase in
the same write, which keeps the angle where it stood.

A tap is a contact: a finger or a pen tip on a touchscreen, or the mouse's
primary button, which is the mouse's contact while it is held. Every console
reads the contacts on its glass through one sweep (`forEach:
contacts(display-<id>-screen)`), so a click and a touch answer alike. Walking
in first person the mouse aims with the view, so a click casts through the
reticle at the view's centre, not where the hidden cursor last rested. At a
terminal the station view takes the camera, so a click there casts from the
cursor, in first person or third.

The owner's ruling: a player walks up to a display, uses it, and ends up at
the hero angle every display shares, and while using it the inputs go to the
display, as a result of Puck code rather than an engine special case. So every
display is a terminal ([terminal.puck](../standard/contexts/terminal.puck), expanded for
the displays by [shape-station.puck](shape-station.puck)'s `shapeStation`, which
[gallery/displays.puck](building/displays.puck) calls):

- Standing before a console (within 1.6 m of the display's spawn point), the
  context button (E, or the pad's RB) uses it: the body stands at the display's
  spawn point and the seat's camera eases to the display's station view
  (`gallery-station-<id>`, shape-station.puck's `lookStation`), whose near plane cuts
  the body away where it stands between the camera and the console. In the debug
  world the E key's lamp lights while the body is in reach.
- While the player uses it, the left mouse button is the console's tap and nothing
  turns the camera or walks the body: the seat's controls are the terminal's binding
  group, and the debug world's `terminal` input family suspends its movement
  (input-modes.puck). E or Backspace (RB or B, or the right mouse button)
  steps back, and the camera eases back to the chase camera. Leaving the
  reach any other way (`gallery.go`, a pose) steps back too.
- Away from a terminal, a press that lands on a console's glass is still the
  console's alone until it is released (pointer capture, the standard's
  `pointerCapture` row): a drag on the list scrolls it and never orbits the
  camera, while a press anywhere else is the camera's drag.
- `gallery.station <display>` still films a display from the station view
  without using it.

The owner asked for a restricted console at the stations, and then ruled that
it is diegetic: part of the station's own screen in its look, a secret baked
into the world, which anyone watching that screen sees too. So
while a player uses a display, the backtick turns its screen into a hidden terminal
(the standard's terminal console,
[terminal-console.puck](../standard/contexts/terminal-console.puck), with the
gallery's command set `galleryConsole` in
[shape-station.puck](shape-station.puck)). The screen placement responds
to the display's `terminalConsoleOpen` cell with its terminal mode
(`terminalScreenPaints` in [shapes.puck](shapes.puck)): the same dark glass
under faint scanlines, ochre rules in the console's palette, the last line run
in teal over its reply in cream, and the line being typed in amber behind a
prompt, in type large enough to read from a step or two behind the body. Nothing on
screen hints that it exists, and taps on the glass do nothing while it shows.
Every key the player types goes into the line, and the backtick returns the screen to
its interface (Escape opens the menu, which the console does not offer); stepping back
closes it too. The console's state is the display's, not the player's, so another
player engaged at the same display types into the same line, and everyone
looking at the glass watches the characters appear. It answers only these
lines, and only for the display it belongs to:

| Line | What it does |
|---|---|
| `show <exhibit>`, `shape <exhibit>` | Shows an exhibit (its prototype name) on this display's turntable, as a tap on its row does. |
| `list` | Names the groups. |
| `list <group>` | Names a group's exhibits. |
| `turntable on`, `turntable off` | Sets the turntable turning, or stops it. |
| `speed <-3..3>` | Sets the turntable's pace and the way it turns; 0 stops it. |
| `help` | Names the commands. |

Any other line answers that it is not a command here and changes nothing. A
command posts its action to the display's terminal mailbox, and the
`gallery-console-command-<display>` rule carries it into the cells the screen
writes (`gallerySelect`, and the turntable's mailbox with `galleryTurnCodes`),
so a typed command and a press on the glass leave the same state. The typed
text reaches the simulation only as the seat's `terminalText` input events,
which the authority admits only while the seat's body works the open console, and the
console's rules can write only the line and mailbox of the display it is
engaged with, so no line reaches a console verb or another display.

Read the state with `world.state terminalNear` and `world.state terminalAt`
(keyed by body index: the display's place in `galleryDisplays` plus one, 0 for
none), `world.state terminalConsoleAt` (keyed by body: the display whose console
it works), `player.bindings 1` (`group=terminal` while engaged,
`group=terminal-console` while the console is open), and the console's rows,
keyed by that display number (`world.state terminalConsoleOpen`,
`terminalLine`, `terminalReply`, `terminalAction`).

Every part of a display is an engine mechanism a world authors:

- A display's `gallerySelect` cell holds the catalog index of the exhibit its
  turntable shows: an exhibit's place in the whole gallery's walking order,
  which is its identity, and any display may hold any exhibit's. The console's
  list, `gallery.go`, `gallery.show`, `gallery.step` and the tour each write it.
- The turntable is one placement whose `respond` entries swap which exhibit's
  prototype stands there, one entry for every exhibit in the catalog but the
  display's first, each a state condition on the display's cell. A row's
  holding is a set of entries held as machine words (`WorldResponseHolding`), so
  a row lists as many entries as a catalog holds. A response may show an
  animated creation, so the motion exhibits keep their clock and their controls
  on any display.
- The screen placement carries a pointer surface (`WorldPointerSurface`): a
  rectangle on the glass that a seat's pointer ray maps onto, with the list and
  the buttons as its named regions. Rules read it as
  `pointer(any, display-<id>-screen, region|row, <region>)` beside
  `pointer(…, press, tap)`, the standard's tap channel, which the left mouse
  button presses and a touchscreen's contact will. The press, drag, release and
  page rules in [shape-station.puck](shape-station.puck)'s `shapeStation` are the whole
  interaction.
- The screen's lettering is text paints bound to the display's cells: the list's
  rows are cells one rule rewrites from the catalog by index (`setState` with a
  `$cell:` key) whenever the scroll or the selection moves, each row's ink a
  colour tag the list's markup reads, and the chosen exhibit's copy another rule
  copies whenever the selection moves, however it moved.

### Molding a shape later

The display's state is shaped for player operations. The selection names an
exhibit by its catalog index, so an operation is a cell beside it, keyed by the
display (`galleryMold<operation>.<display>`: a scale, a second exhibit to blend
or subtract and its amount), and the molded shape is a creation of the display's
own whose shapes read those cells, as `motion-state-blend` reads
`galleryInputs.probe` and re-emits its seam. The turntable then shows that
creation through one more response entry, and the console's screen gains a
layout of regions for the operations. Nothing about the station or its list
changes. None of the operations is built yet.

## The modules

The floor plan chooses which modules the building includes. The
[`galleryBuilding` template](building/building.puck) takes the building's frame,
floor plan, seat count and player capacity. The shell and the stained glass
are present in every variant.

`gallery.module <name> off` hides one visible feature locally. Use `on` to
restore it. The frame placements and the command's choices come from the same
list after resolving dependencies. The shell offers only `stainedGlass`.
The half-size and double-size buildings omit `gameStations`. Wonder changes
simulation state, so it has no visibility switch. The [module tests](module-tests.puck)
check these choices and the features that the mouse house and time puzzles bring with them.

| Module | Template | Floor |
|---|---|---|
| `lifts` | [`building/lifts.puck`](building/lifts.puck)'s `galleryLifts` | every level |
| `displays` | [`building/displays.puck`](building/displays.puck)'s `galleryExhibits` | 0 |
| `tree` | [`building/tree.puck`](building/tree.puck)'s `galleryTree` | 0 (it rises through every level) |
| `climbingWall` | [`building/climbing-wall.puck`](building/climbing-wall.puck)'s `galleryClimbingWall` | 0 |
| `stewards` | [`building/stewards.puck`](building/stewards.puck)'s `galleryStewards` | 0 |
| `holiday` | [`building/holiday.puck`](building/holiday.puck)'s `galleryHoliday` | 0 |
| `toybox` | [`building/toybox.puck`](building/toybox.puck)'s `galleryToybox` | 1 |
| `rentals` | [`building/rentals.puck`](building/rentals.puck)'s `galleryRentals` | 1 |
| `wonder` | [`building/wonder.puck`](building/wonder.puck)'s `galleryWonder` and its zones | 1 |
| `mouseHouse` | [`building/mouse-house.puck`](building/mouse-house.puck)'s `galleryMouseHouse` | 1 |
| `nets` | level 1's lattice in [`building/shell.puck`](building/shell.puck) | 1 |
| `timePuzzles` | [`building/time-puzzles.puck`](building/time-puzzles.puck)'s `galleryTimePuzzles` | 1 |
| `gameStations` | [`building/games.puck`](building/games.puck)'s `galleryGames` | 2 |
| `portals` | [`building/portals.puck`](building/portals.puck)'s `galleryPortals` | 3 |
| `flaw` | [`building/flaw.puck`](building/flaw.puck) | none while the owner has it tabled |

[`building/layout.puck`](building/layout.puck) defines `galleryFloorsAll` for the full
gallery, `galleryFloorsScalable` for the scaled galleries and `galleryFloorsShell`
for four empty floors. `galleryModulesOf` resolves dependencies before the
building reads those choices. Time puzzles need rentals and nets. Rentals need
the toybox's decks. The mouse house needs Wonder's size field.

The shell also adapts to the plan. A level-1 edge with no nets is railed, a lift
shaft fills its opening in the east wall and guards its landing, and a branch
landing with no tree is netted or railed.

[`building/root.puck`](building/root.puck) is the
module a world standing the gallery as its own site imports (`worlds/official/official.puck`,
the fresh [`worlds/debug/debug.puck`](../debug/debug.puck), and the gallery's own roots):
`galleryStand(frame, floors, seats, players, home, portalLibrary, portalWiring)` stands the building with
the places, the lawn it stands on (reaching 12 m past both forecourts and the
north and east walls), the size register, the placement envelope and the font it
needs, and three functions give the values a world's own choices read from it:
`galleryForecourtSpawn(frame)` (the spawn `forecourt` on the west forecourt
facing the entrance, where the play wheel's Respawn returns),
`galleryStandBodies(floors)` (the bodies the building stands on its own — lift cars
and game stations — which a world adds to its players' in `bodies.capacity`) and
`galleryVisitorControls(floors)` (what a visitor needs Control over to work
what a local seat works, every rental handheld's screen included). The
building's rentals lend from the devices the stalls stock to whichever body
rents one, so a visitor rents as a seat does. Every
world-level choice stays with the world: its namespace, admission, body
capacity, seats, sky and metadata. `gallery.puck`,
`gallery-shell.puck`, `gallery-half.puck` and `gallery-double.puck` each expand
`galleryStand` with their own frame and floors over the gallery set's settings
([`set.puck`](set.puck)), and take the gallery's own world-level choices: its
seats, population, spawn and admission ([`gallery-world.puck`](gallery-world.puck)'s
`galleryWorldChoices`), and its player, day and controls
([`defaults.puck`](defaults.puck)). The official world makes those choices
itself.

### One frame

The building is placed by one frame, the standard's
[`frame.puck`](../standard/frame.puck): `{ position, yaw, scale }`, as an SVG
group's transform places what it holds. Two doors carry it:

- The root placement `gallery` carries the frame's three values, and every row
  of the building names it as its `parent`. A parent's scale composes into its
  children's offsets and sizes, so a row's drawn form, colliders, faces, net,
  region, board and anchored lights all take the building's scale, and its spawn
  points stand where the root puts them.
- What stands in the world's own coordinates carries the same frame through
  `galleryAt(frame, point)` (`frameAt`): a static creation's paints (the floor's
  tiles and pads, the consoles' and slates' lettering), a screen's face, a speaker,
  a camera shot's eye and aim, the time fields' targets and the size field's zones.

What rides a lift's car is attached to the car's body, which has no static frame,
so those rows carry the frame's scale themselves, and so does the lamp anchored to
the car. A box in world coordinates stays square to the world's axes, so it is
exact at a whole number of quarter turns; the reaches stand under the root
instead, so they turn with it at any yaw.

A body in the building takes its scale through the building's one size field
(`gallerySizeField`, `sizeField-gallery`): its sizes are the building's, scaled
by the frame, so its collider, speeds, gravity, jump, step height and reach follow
and moving through a scaled building feels as it does at full size. At any scale
but one the entrance holds a zone that carries a body from the world's size
outside to the building's inside across the doorway, and back as it walks out.
The building's windows show the world outside it at its own size, since the world
beyond the glass is the importing world's, drawn once at its own scale: a scaled
building reads as scaled only through its windows.

## The kit

The pieces that repeat are the standard's
([`architecture.puck`](../standard/architecture.puck)), built to the
[gallery kit pack](../../docs/game/art/gallery-kit-pack/README.md)'s sheets and
stamped by the shell and the displays: the display plinth, the branched pier, the window bay,
the fan shade, the balustrade, the lattice, the planter, the bench and the banner.
[`gallery-kit.puck`](../debug/gallery-kit.puck) holds one of each for
`puck creation preview`. A piece bakes once however many times the plan stamps it.

The fan shades are moving parts. Each leaf swings about its hub on one driver
that follows its level's `hallBlinds` cell, so `gallery.blinds <level> Down`
spreads that level's shades over its south and east windows and `Up` gathers
them.

The end wall's upper tier of tall bays, high either side of the climbing wall
on levels 2 and 3, which no fan shade covers, is stained glass (the standard's
`stainedGlassBay`, the `gallery-bay-stained` prototype): the bay's surround
about a leaded light of 119 coloured panes held by lead came, a sun rising over
green hills under a blue sky in a ruby border (look.puck's `lookStained`, the
pattern written as rows of palette indices). Each pane is glass that tints what
is seen through it; the morning sun puts the came's grid on the nave's floor
and far wall, but the light through the panes is not yet coloured there.

### The balustrades

Every railing is a run of the standard's `balustrade` along a real drop,
between two things that end it: a pier's foot, a wall, a doorway's post or the
corner post of the run it meets (shell.puck's `shellRails`). A run closes with a
post at each end that stops in the open or against a wall, where half the post
is engaged, and its other posts stand one even bay apart between them, about
1.3 m. A run is laid in equal pieces that share the post at each joint, so no
post stands doubled, and a piece's creation is one per length and pair of ends
however many runs stamp it.

| Run | From | To |
|---|---|---|
| A balcony bay, levels 2 and 3 (and level 1 without its nets) | One pier's foot | The next pier's foot |
| Either side of a branch's doorway | The pier's foot | The doorway's post |
| The bridge's edge, in four pieces | The south arcade's corner pier | The north arcade's corner pier |
| A spiral stair's well: its side | The wall behind it, or the back run's line where the wing's floor lies behind | The front's corner |
| A spiral stair's well: its front, either side of the two tiles the stair arrives through | The side's corner post, and the far edge of the arrival | The near edge of the arrival, and the wall |
| The terrace's south and west edges, on the top of level 2's outer wall | The terrace's corner | The south gallery's wall, and the bridge's wall |

## The look

The reference for level 0 is the kit pack's
[level-zero exhibit hall](../../docs/game/art/gallery-kit-pack/level-zero-exhibit-hall.png):
from the centre aisle at 1.6 m, the near displays' consoles, the large
exhibits on their turntables, the far displays and the canyon beyond the end
wall's wide bays all read, with teal branches meeting cream
balcony edges under brass rails on both sides. The entrance and the hall's
west end answer the workshop pack's
[entrance atrium](../../docs/game/art/canyon-workshop-pack/entrance-atrium-v2.png),
and the outside its selected
[baseline](../../docs/game/art/valley-and-gallery-concepts/canyon-workshop.png):
thick cream bands and ochre cladding, inset glazing, deep-teal arches under the
projecting wing and orange fan shades on dark hubs; the glass lifts stand
inside, at the nave's east end.

Floors are glazed terracotta tiles 1.2 m square with a 1 cm joint, a repeating
paint, and each display stands on a cream pad painted over them with the
joints carried across it. Ceilings are coffered on the same module. Every
large surface is brushed (the standard's `brushed` shade program): its value
drifts a few hundredths over patches a couple of metres across, so no wall,
pier or floor is one flat colour. The kit's paints are plain dielectrics, and
the primitives that open the nave each take a material of their own.

### Lighting

Every light in the building comes from something a body can see, and there
are four kinds:

| Source | What it is | Its light |
|---|---|---|
| The sun | The world's sun, with its night moon and the companion star ([day.puck](day.puck), its day and companion in [day-system.puck](day-system.puck) over the moon package's [frame.puck](../moon/frame.puck)) | Through the windows and skylights |
| The flaw | The glowing tube that weaves through every floor ([flaw.puck](building/flaw.puck)) | A chain of tube lights along it, each in one storey, on that storey's switch |
| Screens | The toybox's twelve visible pictures ([toybox.puck](building/toybox.puck)) | Each lights what stands before it with its own picture: the engine reduces the picture to its mean on the GPU and shades it as an area light the size of the face. The irradiance volume does not trace screens yet, so their light reaches only the surfaces before them and bounces nowhere |
| Lamps | Each lift car's luminous ceiling and the south-west stair's pendant, hung from the soffit of level 2's half landing (the standard's `pendantLamp`) | A spot at the lamp's glowing face, in that face's colour, giving what the face shows (`glowSpotPower`); the pendant follows level 1's switch and goes dark with it |

Glowing marquees, indicators and the display consoles' interfaces are emissive
surfaces that light nothing directly. A material's emission reaches its
surroundings through the irradiance volume's bounce. The consoles' interfaces
are paint on glass, which the volume does not trace, so they light nothing yet.
`gallery.inspect On` pins the camera at EV100 7 so that captures of different
exhibits compare at one exposure. It adds no light.

### Tuning it

[`building/look.puck`](building/look.puck) names every value a look pass tunes,
once: the paints, the tile's size, joint and glaze, the pads, the kit's
colours, the brush amounts, the fan shades' proportions, the times of day and
the bookmarked viewpoints. The plan's sizes and spacings are
[`building/layout.puck`](building/layout.puck)'s, the kit pieces' forms
[`architecture.puck`](../standard/architecture.puck)'s, and the primitives'
own materials `exhibitSubjects` in [`shapes.puck`](shapes.puck). Edit a value,
`world.reload`, and look again from the same shot.

| Console line | What it does |
|---|---|
| `gallery.shot <name>` | Films the gallery from a bookmarked viewpoint; `view.override camera auto` returns to the chase camera. (`gallery.view` is the exhibits' debug-view command, [shapes.md](shapes.md)) |
| `gallery.time [day]` | Moves the day to a fraction, noon when omitted; 0.62 is the afternoon reading. Hold the advance as [prior-art debug.md](../../experimental/debug-world/debug.md#time-of-day) gives it |
| `gallery.blinds <level> Up\|Down` | Gathers or spreads a level's fan shades |

| Shot | What it faces |
|---|---|
| `hall` | The level-zero hall painting's viewpoint: the centre aisle 30 m from the east wall, 1.6 m up, looking east between the nave's four displays. The slice the look is judged on |
| `hall-side` | The nave from beside its south arcade, looking north-east across it |
| `plinth`, `arcade`, `bay`, `balcony`, `floor`, `ceiling`, `furniture` | What each kit sheet draws: the primitives display's console, the north arcade, the end wall's wide bays, the balcony edges from the bridge, the tiles and a pad, a coffered soffit, a banner and planter |
| `atrium`, `outside` | Down the hall from just inside the entrance, and the west front from the forecourt |
| `east-end`, `lifts` | The east end wall from the nave, and the north lift from level 2's south gallery |
| `board-room`, `portals-south` | Along the board game room, and level 3's south wall where the portals hang |
| `toybox`, `toybox-across` | Level 1's south stations from level 2's north balcony, and its north stations from level 1's south balcony edge |

A shot's eye and aim are placed in the building's frame (`galleryAt`) when the
document compiles, as the other world-space pieces are.

## The size of level 1

The owner's ruling: a body reaches level 1 by the stairs or the lifts, but too
small to use its devices or rental stalls; a puzzle grants the pass that lets
it in at full size. The level stays its normal size, so it is giant to a small body.
[`building/wonder.puck`](building/wonder.puck) holds it: its zones and sizes join
the building's one size field (the standard's
[`size-field.puck`](../standard/size-field.puck), `gallerySizeField` in
[`building/building.puck`](building/building.puck)), standing in the building's
frame, whose zones are, first match winning:

- **Each corner stair's well**, two storeys of it: from level 0's floor up to
  level 1's, and from level 2's floor down to it. A body's size follows its
  height over the flight, `full * power(small / full, t)` with `t` the fraction
  of the storey it has climbed or descended, so it shrinks smoothly as it goes
  into level 1 and grows as it leaves, and each tread costs it the same share
  of its stride. The zones come from layout.puck's `galleryStairs`, so a stair
  moved there moves its zone, and height serves a switchback and a spiral
  alike.
- **Each lift's shaft**, the same two storeys: the car's ride between level 0
  (or 2) and level 1 is the transition, so a rider shrinks or grows with the car,
  and an observer outside sees it through the car's and the shaft's glass. The
  lifts serve level 1 like any other level.
- **Level 1's floor**: the two aisles to their arcades' plane and the bridge,
  never the nave's void, and never the balcony strip outside the arcade where
  a tree branch lands before its barrier. Alice's size throughout (`small`,
  look.puck's `lookWonderSize`, 0.15).

Outside these zones a body keeps the size it last took (the owner's design):
the stairs and the lifts are the routes that size a body, and a body with no
pass meets each level-1 branch's barrier whatever its size. The other way off
level 1 is through a net ([the lattice](#the-lattice)): at Alice's size a body
slips through the mesh into the void and stays small (owner). It has two ways
back to full size: a steward on level 0 restores it, or it climbs back to
level 2 and leaves it by a lift or a stair, which sizes it.

**The passes.** A body holding either of the wonder passes (layout.puck's
`wonderPasses`) nonzero takes its full size in every zone, so level 1, its
stairs and its lifts keep its size, and the tree's barriers let it through. The
`wonderKey` register is 1 while the body carries a [wonder key](#the-wonder-key)
switched on. The `wonderPass` register is a puzzle's to set, with
`setBodyState(key: $each, state: "wonderPass", value: 1)`: the cake in [the
little house](#the-little-house) sets it, and `gallery.wonder pass on` sets it
by hand. Both registers belong to the
body, so a pass does not persist with the player between sessions: an identity
fact would, but `setIdentityFact` refuses a seat driving under no identity.

**Out of reach while small.** A screen's engage reach is its route's radius
times the body's size, measured on the ground plane and within that reach of
the screen's height (`WorldTick.CheckScreenEngagePolicy`). At Alice's size a
cabinet's picture, 1.62 m over the floor, is far above the body's 0.45 m reach; at
full size it is within 3 m. A terminal ([`terminal.puck`](../standard/contexts/terminal.puck))
names what it needs in `needs`, such as `[{ register: "size", atLeast: 0.5 }]`:
a body that falls short stands in no terminal's reach, so the context button
does nothing there.

**The stairs shrink with the body.** A body's step height is its kit's 0.3 m times
its size (`WorldBody.StepHeight`), so the two storeys of each corner stair
either side of level 1 are shaped to the size it has on them: each storey's
piece is its own creation (`gallery-switchback-<k>`, `gallery-spiral-<k>` in
`gallery/shell.puck`), its foot and head taking their floors' sizes (Alice's on
level 1, full elsewhere, from the same `lookWonderSize` the field reads), and
the standard's riser schedule (`stairFlight`, `stairRiserCount` and
`stairStepHeight` in [`architecture.puck`](../standard/architecture.puck))
steps the reciprocal of its size evenly over the risers. Each riser is then
the same share of its size, 0.25 m at full size, so every step costs it the
same stride and leaves it the same 1.2 margin of step height over the riser;
the storey's rise stays 4.5 m, so the risers grow finer and more numerous
toward level 1 (a switchback's flights take 16 and 40 treads, a spiral 60 a
turn, against 8, 8 and 18 elsewhere), and the treads shrink with them at the
flight's slope. To an observer it is an ordinary stair that grows finer as it
nears level 1, and the body shrinks in step with it. A spiral's treads turn as far
as they rise, so their centres stay on the one helix its panes and handrail
follow. Retuning `lookWonderSize` reshapes these flights at the next reload.

The size is fixed-point state on the authority, so a body's collider, pace, step
height, jump, reach and camera follow it, and a window, another player or a
spectator sees it the size it is. A body asked to grow where it does not fit
(under a low ceiling) stays the largest size that fits, and grows on once it is
clear. The register's envelope (`size.puck`) allows a tenth to one.

The author's shortcuts:

| Console line | What it does |
|---|---|
| `gallery.go toybox [body]` | Stands a body on level 1's south aisle; it takes the size its pass gives it |
| `gallery.wonder pass on [body]`, `gallery.wonder pass off [body]` | Grants or takes back a body's pass |
| `gallery.wonder size <s> [body]` | Sets a body's size directly; it holds wherever no zone stands, and level 1, its stairs and its lifts size it again |
| `gallery.wonder small <s>` | Retunes the size level 1 gives a body without the pass, from the next tick |
| `world.state sizeField-gallery` | Reads the field's `full` and `small` sizes, the building's scale applied |
| `body.state 0` | Reads body 0's `size` |

To keep a retuned size, edit `lookWonderSize` in `gallery/look.puck` and let
the watch reload it.

## Ways back to normal size

The owner's ruling: a visitor who leaves the toybox small has several ways
back to its normal size. Being small should be a way to play, never a trap, so
small doors lead to exploration, puzzles and rewards, and anyone in the gallery
who is asked helps. A body leaves level 1 small by stepping off one of the
tree's level-1 branches onto the toybox's balcony and back (outside every zone
it keeps the size it took there, too small for the treads above, so its way is
down the trunk to the nave). The ways back:

- **The stairs and the lifts.** Level 1's size field gives a body its full size
  as it climbs or rides out ([The size of level 1](#the-size-of-level-1)).
- **A steward.** Four stewards stand on level 0, each one of the default
  character's crew (the owner's Arcade Flight Crew sheet in [its concept
  pack](../../docs/game/art/moth-concept-pack/README.md)) in its own colours.
  Walk up to a steward's slate and press the context button (E, the pad's RB):
  it greets you on the slate and lists what you can ask. W and S (the pad's
  d-pad) move the mark, Space or Enter (the pad's South) asks, and E or
  Backspace (RB or B) steps away. "Help me back to my normal size" gives the
  body its full size. [gallery/stewards.puck](building/stewards.puck) holds them.
- **The little house's cake.** [Below](#the-little-house): a mouse door on
  level 1 whose reward is the full-size pass.

| Steward | Crew | Where (layout.puck's `stewardPlan`) |
|---|---|---|
| `tree` | Vector | Level 0, 6.5 m east of the tree's trunk on the nave's axis, facing it: where a visitor coming down the trunk's walkway steps off |
| `lobby` | Skylark | Level 0, in the west hall beside the way in from the entrance, facing it |
| `north` | Bulwark | Level 0, the north aisle in the tree's bay, under the toybox's north gallery, facing the nave |
| `wing` | Forge | Level 0, the painting wing, against its south wall in the west court (between the debug world's garden and night paintings) and facing the aisle, clear of the way along it: before a small visitor walks into a painting |

None stands on level 1's floor: there the stairs and the lifts already give a
body its size back as it leaves, and the toybox's games stay a pass holder's.

**How a steward works.** Talking is the standard's conversation
([contexts/conversation.puck](../standard/contexts/conversation.puck)): a
speaker's reach, the context button, a script of choices, and what a choice
does carried out in the firing that says it. What a steward says is world state
keyed by the steward (`conversationSaid`), written on its slate for everyone
near to read. Asking for your size back sets the size fields' released hold
(`sizeHold` 1): every size field then gives the body its full size, at once off
the fields and, on a field's own ground, until the body walks off it. While a
seat talks, the debug world suspends its movement (`input-modes.puck`), so its
step keys move the mark rather than the body.

| Console line | What it reads |
|---|---|
| `world.state conversationWith` | The steward each body talks with, by its place in `stewardPlan` from 1 (0 for none) |
| `world.state conversationShow` | What each steward shows: 0 its resting line, 1 or 2 its choices with that one marked, 3 or 4 its answer |
| `world.state conversationSaid` | Each slate's text |

### The little house

A toy house stands free on level 1's north gallery in bay 12, its front toward
the nave ([gallery/mouse-house.puck](building/mouse-house.puck), placed by
layout.puck's `mouseHouse`). Its front door is a mouse door: the standard's
`sizedDoorway` (architecture.puck), an opening sized for the default character's
suited capsule at a fifth of its size with room to spare, so a body at the toybox's size walks in
and a full-size one meets the frame. Inside is one low room with a cake on a
table at its back. Press the context button before the table and the cake
grants the full-size pass: level 1's size field gives the body its full size
from then on, the tree's barriers let it through and the toybox's games are in
its reach. The room's ceiling stands lower than the door, so a body growing
inside stays one the door admits; it grows to its full size as it steps out
under the gallery's own ceiling (`WorldBody.SetScaleWithinClearance`).

`world.state` reads nothing new here: `body.state 0` shows `wonderPass`, and
`gallery.wonder pass off` takes the pass back to try the house again.

### The escape tunnel

Ruling 9's tunnel is a module, [gallery/tunnel.puck](building/tunnel.puck)'s
`galleryTunnel`, over the standard's size tunnel
([size-tunnel.puck](../standard/size-tunnel.puck), its README entry): a junction
and three branches, the two hatches' and the exit's, each a polyline in the
building's frame from the junction to its mouth. A walker's size is Alice's
(`lookWonderSize`) at either hatch, `lookTunnelJunctionSize` in the junction's
chamber and full size at the exit, eased along each branch as one curve that
runs on through every turn, and the bore is built at the walker's size wherever
they stand. The exit is a false wall in the hall's wall paint whose two leaves
swing open into the hall before a walker coming out and stay open three
seconds after the last one leaves its bore, long enough for a full-size player
to slip in. It stands in its lab ([labs/tunnel.puck](../debug/labs/tunnel.puck)), which
[tunnel-tests.puck](../debug/tunnel-tests.puck) walks; the building does not place it
yet, and its points in the building's frame are still to be chosen.

| Console line | What it reads |
|---|---|
| `world.state sizeTunnel-gallery` | The false wall: `due` (the clock time it stays open until), `target` (1 opening, 0 closing), `left` and `right` (each leaf's turn) |
| `world.state sizeField-tunnel-gallery` | The tunnel's named sizes, which `world.state.cell.set` retunes live |
| `body.state 0` | `size`, the walker's size as the tunnel sets it |

## What is still open

- **Dormant pool runtimes.** A gated-off pool machine is not advanced but its
  runtime is created at boot, 24 runtimes for 12 seats. Creating a runtime on
  the first tick its `runsWhen` holds would make an unused pool free.
- **World-space pieces.** A static creation's paints and a screen's face are
  placed in the world's frame, so the building places them from its frame when
  the document compiles (`galleryAt`). They follow the frame a world gives the
  building, but not the root if a world moved or turned it at run time, and a
  paint's box stays square to the world's axes, so the floor's tiles and pads lie
  on the tiles' grid only at a whole number of quarter turns. The fixtures that
  stand by world coordinates outside the building (the moon's door, its beacon,
  the globe's lever) are placed from the debug world's `galleryFrame`.
- **A scaled building's inhabitants.** A body an inhabited placement spawns keeps
  its own size register, so in a scaled building the game stations' holodeck
  pieces and cards, and the lift cars' bodies, stand at full size; the stations
  take no scale at all yet (the standard's `game-station.puck` places its table,
  glass and boards by world point and yaw), so the scaled roots leave them out.
  A body an inhabited placement spawns under a scaled frame should start at that
  frame's scale, through its size register, so its collider and motion follow.
- **A distribution under a scaled parent.** A distributed row's copies take the
  composed scale, but the lattice's spacing between them does not
  (`CreationStampLattice` places the offsets unscaled). No row of the building is
  distributed.
- **The placement scale envelope reads rows' own scales.** An unauthored
  `placements.policy` derives its envelope from each row's own scale, not its
  composed one, so a child of a scaled parent can stand outside it. The gallery's
  roots author the debug world's policy, which holds the building at twice its
  size.
- **The kit's banner.** Its motif is geometry a few millimetres proud of the
  cloth, because a paint cannot follow each copy of a static piece.
- **The console's future, recorded and not built** (the owner's ruling):
  - the avatar's hand mirrors the player's real touch on the screen;
  - hidden ports under the display's overhang, where an avatar connects a gaming
    brick by link cable and plays it on the console's screen, as old Nintendo
    kiosk stations did;
  - player shape molding ([Molding a shape later](#molding-a-shape-later)).
- **Pointer capture ignores occlusion.** A press is the console's when the
  pointer's ray meets any console's glass, as the `$pointer:` read does, so a
  console far behind a wall under the cursor still takes the press from the
  camera's drag.
- **The station's pad controls are the leave buttons alone.** While a seat uses
  a display, the pad steps back (RB, B) but does not yet drive the list; a pad
  cursor or a focus over the list is the console's keyboard and gamepad work.
- **Touch reaches the console through contacts.** The console's rules read the
  first pointing seat's ray and its tap channel. A touchscreen's contacts (a
  finger, a pen tip, the mouse while its button is held) carry their own phase
  and number, so once they reach pointer surfaces through the same resolver a
  screen's do, the press, drag and release rules read each contact instead, and
  the tap channel's binding goes.
- **The list scrolls by whole rows.** A drag moves the list a row each row the
  pointer crosses, since a text paint's lines stand at fixed places; a smooth
  scroll waits for an interface that lays its rows out each frame.
