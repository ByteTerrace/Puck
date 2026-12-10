# Ambertide

A real-time strategy game on a tidal shore, a world of its own: there is no character to walk, and the seat is the
view over the shore. Two courts work the same flats for the amber each tide leaves, build on the high ground above
them, and fight over the fords. Boot it with `--world worlds/ambertide`.

The benchmark for the genre is the base-building strategy game of the late 1990s and early 2000s (Command & Conquer:
Tiberian Sun, Emperor: Battle for Dune, StarCraft): a harvester economy, structures placed from a sidebar, a tech
order, mixed forces of light, heavy and flying units, static defence and fog of war. The benchmark is for how the game
plays and how much there is to look at on screen, never for its look, names or assets: everything here is Puck's own.

## What is its own

**The tide is the map.** The sea rises over the flats every few minutes and falls again. At low water the flats are
open ground: harvesters work them and armies cross them. At high water the courts stand on separate islands, and only
what flies or wades can raid. Every few tides a king tide also takes the low shore. The amber is left by the ebb, so
the economy breathes with the water, and an attack is timed against it.

## Look intent

The gallery's painterly treatment (The Wind Waker, quality toon animation) in the gallery's accent family (cream,
ochre, coral orange, deep teal), on a place of its own: a broad estuary shore in warm light. Big value masses first:
pale wet sand, a dark teal sea, a golden-green headland, slate rock. Then clumped detail: marram grass on the dunes,
thrift and samphire on the saltmarsh, a wrack line, pools left in the sand. The two courts are told apart by
silhouette before colour. The seat's court, the Duskwing Survey, are salt-wrights: light structures on tarred piles
so the tide runs under them, lattice masts and guy lines, tensile canvas, machinery out in the open, tall and
asymmetrical, in charcoal tar and saffron with bone canvas, copper going verdigris and sodium lamps (from salt works,
tide mills, stilt platforms, lattice signal masts and dredgers). The second court builds low, heavy and symmetrical:
faceted casemates of cobalt glaze over an ivory core with slate joints, machinery hidden behind shutters, cold cyan
light at the seams (from glazed ceramic, basalt columns and kilns).

Everything is seen from a strategy camera 25 to 60 m away, so the bar is read at that distance: a unit is told from
any other by its silhouette, a court by its colour, and a structure by what it does (a wheel that turns is power, a
vat that glows is a refinery). A unit that fights shows it: a turret that tracks, a shot that travels, a hit that
lands. Nothing on screen is a placeholder.

**References** (other people's work, kept out of the repository; each named by its source):

| Reference | Traits to take |
|---|---|
| The Wadden Sea and Morecambe Bay at low water (photographs) | Ripple-marked sand to the horizon, winding channels that hold water, a sheen where the sand is wet, the tide coming in as a thin fast sheet. |
| Mont-Saint-Michel's bay | High ground as an island at high water and a headland at low; a causeway the sea takes. |
| Machair and marram dunes of the Outer Hebrides | Golden-green grass in clumps over pale sand, flower drifts, a scarp where the turf ends. |
| Command & Conquer: Tiberian Sun (Westwood, 1999) | How much reads at once: a base as a dense cluster of distinct working buildings, a glowing resource field, cliffs and ramps that shape the fight, lighting that sets a mood. |
| Emperor: Battle for Dune (Westwood, 2001) | Courts told apart by silhouette and colour, harvesters as the map's traffic, a hazard that belongs to the ground itself. |
| The Legend of Zelda: The Wind Waker | The painterly direction: held colour, readable big shapes, water that reads as water. |
| Mega Man Legends, Firefall | Bright chunky machines set in open land. |

## How it plays

The seat is the Duskwing Survey, on the south-west headland; the second court, played by the world's own rules, holds
the north-east. Each starts with a keep, a mill, a depot, a works, sentinels, gleaners, lancers, bulwarks and a kite.

| Input | What it does |
|---|---|
| Move (left stick, WASD) | Pans the view over the shore; the view's zoom is the seat's own. |
| Left mouse button, south face button | Picks the unit under the cursor; held and dragged, every unit of the court in the box. |
| Right mouse button, east face button | Sends what is picked to the cell under the cursor. A unit sent onto a foe fights it. |
| Z, X, C, F | Asks the works for a gleaner, a lancer, a bulwark or a kite, paid in amber (on the pad: the west, north and right shoulder buttons and the right trigger). |
| V, B, then the left button | Places a sentinel or a mill on the cell under the cursor, where the frame shows green. |

- **The tide.** The status panel names the tide's stage and counts down to the next. A cell floods when the water
  stands over its ground, so the flats close from the channels outward; a unit caught standing in the sea is hurt
  until it leaves. Shoals stand on the flats a hand or two high: the lower go under at an ordinary high water, and
  the tallest stay islands until a king tide.
- **Amber.** The ebb leaves amber in six fields: one off each court's ramp, one on each court's own far flats, and two
  on the flats between. A gleaner drives to the nearest, loads, and hauls it to its court's depot; the works spends
  it.
- **Picking.** A picked unit shows a band in its court's mark colour round its feet, or under its belly if it flies.
- **Fighting.** A lancer skirmishes, a bulwark holds a line, a sentinel guards the ground round it, and a kite flies.
  Each shot is a body that flies to its mark. A court whose keep falls has lost.
- **Flying.** A kite holds its height over everything: the sea, the scarps and every structure are nothing to it, and it
  never blocks or is blocked by a unit on the ground. Two kites never share a cell of the air, so a flight sent to one
  cell settles in a cluster about it. It is fast and fragile, and it strikes anything on the ground, a bulwark hardest,
  since a bulwark cannot strike what flies. Lancers and sentinels can, and three lancers or a sentinel bring a kite down.
- **The second court** gathers, builds its force and raids on an ebb once it has the soldiers for it. At high water,
  when its soldiers cannot cross, it sends its kites at the seat's gleaners and depot, and they fly home when the water
  falls or one is badly hurt.

## How it is built

Everything is `.puck`: there is no engine code for this game.

| File | What it holds |
|---|---|
| `shore.puck` | The shore as one sculpted creation (headlands, ramps, channel, pools, stacks), its paint and cover, the sea as a sheet the tide's level drives, and the grid the rules play on, derived from the same landform data. |
| `rules.puck` | The game: the tide's clock, the flow fields units follow (`boardDistance`), picking and orders, steps, harvesting, production, placing, fighting, the second court, and the status panel. |
| `court-units.puck`, `court-structures.puck` | The two courts' units and structures as rigged creations, with their looks' drivers reading the game's rows (`tideLoad`, `tideWork`, `tideHurt`, `tideAim`). |
| `sheet-units.puck`, `sheet-structures.puck` | Model sheets: each look standing, moving and in the second court's livery, for judging the art alone. |

Every unit and structure is an engine body wearing its look. A structure assembles as it rises and sheds its pieces
as it falls; a fallen unit flies apart as a wreck.

## What is open

- No fog of war, minimap or sound.
- The status panel is text; a command bar with the makes and the places as buttons is owed.
