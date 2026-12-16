# Ambertide

A real-time strategy game on a tidal shore, a world of its own: there is no character to walk, and the seat is the
view over the shore. Two courts work the same flats for the amber each tide leaves, build on the high ground above
them, and fight over the fords. Boot it with `--world worlds/concept/ambertide`.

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

The game has a direction of its own. Nothing in it is taken from another world of this repository: other worlds'
`.puck` is read to learn how a mechanism is written, and no shape, palette, style record or motif is copied or
restyled from one. The world imports the standard's mechanisms (terrain bands, scatter, rigs, kits) and sets every
look value itself, in its own set (`set.puck`), its own treatment and ink (`shore.puck`) and its own cover.

**The place is a salt coast.** A white pan of cracked salt runs to the horizon under a thin bright haze. The tide
that floods it is brine, rose-pink as a salt works' evaporation ponds run, with pale foam drifting on it. The high
ground is blue-black basalt, standing in six-sided columns at every scarp and shedding lengths of column onto the
pan, capped with rust-red glasswort where it lies flat. Nothing green grows here and the sea is never blue. Halite
grows on the pan in tumbled cubes. The flats carry the rills the ebb drains along, and a dark strand line stands at
the height the flood reaches, so the ground that stays dry at high water is drawn on the shore itself. Tide-poles
mark each ford: two rows of tarred posts stand in the channel either side of the bar, crusted white at the high-water
line and lamped in amber on the outer pair, so a crossing reads as the gap between them (`shore-marks`).

**Amber lies in fields.** A field is a stain of honey on the white pan, deepest where the amber is thickest, under
pointed six-sided crystals lit from within: the brightest thing on the map, as a resource should be. At its heart
stands its lode, a split boulder of dark resin under a crown of tall crystals, which the field grows back from. A
gleaner at work shows it: a gold plume of amber dust off its drum, its work lamps lit, and the amber rising in its
bed.

Big masses first, at the distance the game is played from: white pan, pink brine, black rock, red cap. A dark or
saturated thing reads on the pan and a pale one vanishes, so both courts are built in dark and saturated masses.

**Two courts, told apart by silhouette before colour.**

- *The Duskwing Survey* (the seat's) are salt-wrights. Their works stand on piles so the tide runs under them, with
  lattice masts and guy lines, tensile canopies of sailcloth, and their machinery in the open: rake wheels, drums,
  winches, booms. Tall, spindly at the top and asymmetrical, in charcoal tar, saffron panels and raw copper going
  green, lit by warm sodium lamps.
- *The second court* builds low faceted casemates, wedges and six-sided prisms that echo the basalt, with glazed
  plates over a pale core, no masts, and its machinery behind shutters with light leaking at the seams. Heavy and
  symmetrical, in cobalt and pale steel, lit cold cyan.

Everything is seen from a strategy camera 12 to 90 m away, so the bar is read at that distance: a unit is told from
any other by its silhouette, a court by its shape and then its colour, and a structure by what it does (a wheel that
turns is power, a vat that glows is a refinery). A unit that fights shows it: a turret that tracks, a shot that
travels, a hit that lands. Nothing on screen is a placeholder.

**References** (the world outside the repository; each named by its source). Places and working things are taken
from; other games are a benchmark for how much reads at once, never a source of looks.

| Reference | Traits to take |
|---|---|
| Salar de Uyuni and the Bonneville flats (photographs) | A white pan to the horizon, salt cracked into polygons with raised rims, a hard glare and a pale sky. |
| Lake Hillier, Las Coloradas and the Camargue salt ponds | Brine that runs rose to magenta, white crust at its edge, the colour deepest where the water is deepest. |
| The Giant's Causeway, Fingal's Cave, Svartifoss | Basalt in six-sided columns: stepped tops, sheer organ-pipe faces, broken lengths at the foot. |
| Glasswort (salicornia) marsh in autumn | A low red mat of jointed succulent fingers, brightest at the tips, in drifts and never as a lawn. |
| Halite crystals | Cubes grown into one another, white to faintly rose, glinting. |
| Salt works, tide mills, stilt fishing platforms, dredgers | Light working structures on piles over water, open machinery, masts and rigging. |
| Glazed ceramic armour, kilns, faceted basalt | Low heavy forms in plates, sealed, with light at the seams. |
| Mont-Saint-Michel's bay | High ground as an island at high water and a headland at low; a causeway the sea takes. |
| Base-building strategy games of 1999 to 2001 | The benchmark only: a base as a dense cluster of distinct working buildings, a glowing resource field, cliffs and ramps that shape the fight, courts told apart at a glance. |

## How it plays

A match is a skirmish against the world's own player. The seat is the Duskwing Survey, on the south-west headland; the
second court holds the north-east and is played by a plan written in the rules, by the same rules and costs as the
seat. Each starts with a keep, a mill, a depot, a works, two sentinels, two gleaners, four lancers, two bulwarks, a
kite and 400 amber. A court that has neither a keep nor an ark standing loses the match.

| Input | What it does |
|---|---|
| Move (left stick, WASD) | Pans the view over the shore; the view's zoom is the seat's own. |
| Left mouse button, south face button | Picks the unit under the cursor; held and dragged, every unit of the court in the box. |
| Right mouse button, east face button | Sends what is picked to the cell under the cursor. A unit sent onto a foe fights it. |
| Q (left trigger), then the right button | Advance: what is picked goes to the cell and fights what it meets on the way. |
| G, H | Stop: what is picked lets its order go. Hold: it stands its ground, and neither chases nor gives way. |
| T, then the left button | Sets the works' rally ground, where what it makes goes. |
| E (pad: down) | Braces the picked bulwarks that stand free, and lifts those braced. |
| Z, X, C, F, R | Asks the works for a gleaner, a lancer, a bulwark, a kite or an ark (on the pad: the west, north and right shoulder buttons and the right trigger). |
| J (pad: up) | Deploys the picked ark into a keep where it stands. |
| V, B, N, M, then the left button | Places a sentinel, a mill, a depot or a works on the cells from the cursor east and south, where the frame shows green. |

The console says the same in words: `tide.match <seed> [easy|normal|hard] [seat|easy|normal|hard]` starts a fresh
match, `tide.go`, `tide.advance`, `tide.pick`, `tide.stop`, `tide.hold`, `tide.brace`, `tide.deploy`, `tide.rally`,
`tide.make` and `tide.place` give the seat's orders, and `help tide` lists them.

- **The match.** `tide.match` clears every row the last match wrote and every board the rules derive (the steps'
  cost, each court's sight, threat and reach), restarts every beat it keeps (the keeps' yield, each court's sight and
  plan, the seat's order slots), turns every body as it stands at boot, parks the shots and stands both openings.
  Everything a match draws (the second court's opening) comes from its seed, so a seed replays the same match under
  the same orders however many matches came before; seed 0 draws one. The second word picks the second court's
  level. The third gives the seat's court to a plan as well, so two plans play a whole match against each other. For the first two minutes (the grace) no push sets out and no
  scout flies; then the match runs until a court has no keep and no ark, and everything stops where it stands. A match
  from seed 3 runs about twenty minutes, and the owner ruled that length right: a match is not shortened.
- **The status panel** reads the court's amber and its income over the last minute, its supply against its cap, the
  tide, the match's clock and phase (and who won), the works' line and how far the unit in hand is, what is picked,
  where the court was last struck, its way back while it has no gleaner, and the keys. The fog (`tideSeen1`, the cells the seat's court sees now) is in the
  state for a view to draw.

- **The ground.** A unit walks from the middle of one two-metre cell to the middle of the next, straight or on the
  diagonal. A cell is closed where the ground falls too steeply, under a stack, and wherever a column of rock stands
  within a body's width of a way through it (`shoreOutcropCells`), so nothing brushes the rock as it goes by.
- **The tide.** The status panel names the tide's stage and counts down to the next. A cell floods when the water
  stands over its ground, so the flats close from the channels outward; a unit caught standing in the sea is hurt
  until it leaves. Shoals stand on the flats a hand or two high: the lower go under at an ordinary high water, and
  the tallest stay islands until a king tide.
- **Amber fields.** The shore draws six field sites from its seed: one off each court's ramp, and two pairs on the pan
  between. Each has a lode at its heart, a blocked cell nothing can harm, and its field is the open sand within three
  cells of it, about thirty cells, richest by the lode (three a cell on the first ring, two on the next, one at the
  rim). A match opens with every field grown. A gleaner drives to its field, rakes a cell (a take every 1.2 seconds,
  four to a load), goes back to the cell it last raked while that one holds amber, and hauls the load to its court's
  depot, where it unloads a piece every half second. So a field is stripped from the side its gleaners come from.
  Each ebb a field grows back one step out from its lode: a cell gains one where it, a field cell beside it, or the
  lode touches amber, up to its ring's richness. A gleaner that sees an armed foe near hauls home what it has. A
  standing keep yields a piece of amber a second besides.
- **The way back.** A court that has lost its economy stays in the match while a keep stands. With its depot down, its
  gleaners unload at the ring round its first keep. With no gleaner standing and no way to make one (no works, or not
  the amber), a keep fields a gleaner free a minute after the last one fell and each minute after
  (`tideKeepFieldTicks`, 0 turns it off); the status panel says so. The foe can deny it by striking the gleaner down
  or the keep. Without a works its plan saves for one before any other structure.
- **Supply.** Each unit standing counts against its court's supply; the cap is 8 and 6 more for each mill standing, up
  to the 20 units a court's pool holds. The works waits while supply is full, so a lost mill is a slower court.
- **The works** makes what its line holds, in the order asked, up to five; it waits for the amber, and a unit rolls out
  to the rally ground. Every structure a court can lose (a mill, a depot, a works, a sentinel) can be placed again at
  its cost on clear, dry ground (a headland's top, or pan that stands over an ordinary high water) within nine cells of
  one of its keeps, and is in use once its building time is up.
- **Bracing.** A bulwark braces as a siege piece: bracing takes 1.2 seconds, in which it neither moves nor strikes;
  braced, it stands where it is, its hull fixed, and strikes from 13 m (past a sentinel's 9 m) at half again its blow,
  which breaks structures. Lifting takes 1.2 seconds more. An order to move lifts a braced bulwark first.
- **The ark** is made at the works (500 amber, 20 seconds): slow, tough and unarmed. Deployed where a keep's ground
  round it is clear and dry, it becomes its court's second keep where it stands, the keep rising as any structure
  does. A second keep is ground to build round and counts for the match: a court falls only when it has neither a keep
  nor an ark.
- **Orders.** A move order goes where it is sent and ignores what it passes. An advance stops to fight whatever comes in
  reach and goes on a moment after its last blow. A unit standing idle, or advancing, that is hurt by a foe out of its
  reach closes on it, but no more than seven cells from where it stood before it walks back. A held unit never moves.
  A unit on foot that the tide cuts off from the cell it is sent to stays where it is, and the panel counts it.
- **Picking.** A picked unit shows a band in its court's mark colour round its feet, or under its belly if it flies.
- **Fighting.** Each armed body strikes within its reach: the foe it struck last while that one is still in reach, else
  the nearest armed foe, else the nearest foe of any kind, and never one already struck down that tick. The blow's
  strength is one table's (`tideVersus`): each kind's damage against light units (gleaners, lancers), heavy (bulwarks),
  air (kites) and structures. Each shot is a body that flies from the striker's layer to its mark's.
- **Counters**, in three lines:
  - Lancers swarm kites; kites break bulwarks, which cannot strike the air.
  - Bulwarks crush lancers and structures; sentinels hold a ramp against light units and kites.
  - Gleaners cannot fight, and the second court hunts them first.
- **Flying.** A kite holds its height over everything: the sea, the scarps and every structure are nothing to it, and it
  never blocks or is blocked by a unit on the ground. Two kites never share a cell of the air, so a flight sent to one
  cell settles in a cluster about it. It is fast and fragile, and it strikes anything on the ground, a bulwark hardest,
  since a bulwark cannot strike what flies. Lancers and sentinels can, and three lancers or a sentinel bring a kite down.
- **The second court's plan** thinks a few times a second and knows only what its court has seen: every cell within six
  of one of its entities, and where it last saw each foe (an `observe` knowledge row). It plays an opening of six
  steps put in an order drawn from the seed (a gleaner, a mill, a sentinel, a lancer, a bulwark, a kite), then keeps
  its gleaners up to its level's count and sends them by a minimum-cost assignment to the amber fields it can reach on
  foot at the present tide, two to a field at most, fields on its own side of the pan first, none where it sees a foe.
  A field below four pieces counts as stripped, and the assignment moves its gleaners to the next field until an ebb
  grows it back. It raises again any structure it loses
  after its level's delay, a mill when supply runs short, and sentinels to three at the ramp nearer a foe it sees. It
  keeps its works busy with what counters what it has seen. When its headland is struck its soldiers at home advance
  on the place, and walk back once it has been quiet. Once the grace and its level's tides have passed, it pushes on
  a slack or falling tide when it has the soldiers (two fewer for each tide the match runs past its grace, down to three) and its
  court can walk from its rally ground to the target: the seat's gleaners it has seen, else the depot, else the keep. It breaks off when the push has lost too much of its strength or the
  turn is called. A push's bulwarks brace when a structure comes within their braced reach and lift to go on once
  none is, and the guard's bulwarks brace where they stand their ground. At high water it raids with its kites at the
  gleaners and depot it knows of, and they fly home when the water falls or one is badly hurt; between raids one kite
  scouts the amber fields and the seat's ramps. Rich (900 amber), with one keep, from the third tide on, it makes an
  ark and sends it to the nearest dry pan a keep fits on, where it deploys; once it sees the seat's first keep gone,
  its pushes go on to the second keep or the ark it knows of.
- **Levels** differ only in pace and waste (`tideLevels`): easy thinks every two seconds, keeps three gleaners, pushes
  with ten after two tides and fights a push nearly to the last, builds no counters and never raids with kites; hard
  thinks every half second, pushes with seven after one tide, breaks off at half strength and rebuilds at once.

## How it is built

Everything is `.puck`: there is no engine code for this game.

| File | What it holds |
|---|---|
| `shore.puck` | The shore as one sculpted creation (headlands, ramps, channel, pools, stacks), its paint and cover, the sea as a sheet the tide's level drives, and the grid the rules play on, derived from the same landform data. |
| `rules.puck` | The game: the match and its seed, the tide's clock, the flow fields units follow (`boardDistance`), what each court can reach on foot (a `Reach` flood), what each sees and remembers (`observe`), picking and orders, steps, harvesting and the gleaner assignment (`solveFinite`), production, supply and placing, fighting, the court plans, and the status panel. |
| `amber.puck` | The amber's looks: the cluster a cell of a field wears at each richness, and the lode a field grows from. |
| `court-units.puck`, `court-structures.puck` | The two courts' units (each court's four, and its ark) and structures as rigged creations, with their looks' drivers reading the game's rows (`tideLoad`, `tideWork`, `tideHurt`, `tideAim`, `tidePicked`, `tideBrace`). |
| `sheet-units.puck`, `sheet-structures.puck` | Model sheets: each look standing, moving and in the second court's livery, for judging the art alone. |

Every unit and structure is an engine body wearing its look. A structure assembles as it rises and sheds its pieces
as it falls; a fallen unit flies apart as a wreck.

## The benchmark route

The route `ambertide-match` plays one match as a player plays it, for the frame bar
(`puck bench route --world worlds/concept/ambertide --route ambertide-match`, or `world.benchmark run ambertide-match` in a
running World). Its seat program is the standard's `panner` ([seat-programs.puck](../../standard/seat-programs.puck)): the
left stick glides the view over one heading, and every order is the game's own button on its channel. The seat has no mouse
in a benchmark, so each button aims at the cell under the view's focus, as a pad player's does: the route glides onto a
unit's cell and taps `confirm`, holds `confirm` through a glide to drag a box, and glides onto the target cell and taps
`cancel` to send. The second court plays itself, and the tide's clock runs from the match's first tick. The route opens
by asking for a fresh match on its own seed (`tide.match`), so each loop of a run, and a run armed at any tick, plays
the same match from its start.

| Chapter | The view | What moves |
|---|---|---|
| the home headland at work | Over the south-west headland, gliding along its base | The works makes a lancer and a bulwark; gleaners work the field; the second court builds |
| the army sets out for the foe's headland | The home row of units, then the foe's base, then back to the home ramp | The box takes four lancers and two bulwarks, and advances them across the shore |
| across the fords and the bar | From the home ramp over a ford and the bar to the foe's ramp | The army crosses the flats |
| the fight on the foe's headland and the flood | The foe's base, then the whole shore at the farthest zoom, still for ten seconds | Sentinels, shots, wrecks and falling structures; the tide turns and the flood rises over the flats |

## What is open

- The fog is in the state (`tideSeen1`) but nothing draws it yet, and the minimap shows every body.
- A push goes straight at its target by the shortest way; choosing the weaker of the seat's two ramps (fewer
  sentinels seen) and routing through it is not built.
- Sight is one range for every kind, counted as steps on the grid, and nothing blocks it.
- A stripped amber cell keeps its key in `tideAmber` at zero: a rule cannot remove a cell from a board, so the amber's
  deal keeps an empty child for every cell a field has ever held.
- Only the bulwark anchors. A second anchoring unit with another payoff is not built.
- The plan founds its second base only on dry pan near its own headland; it never deploys on the seat's side or
  places structures round a second keep.
