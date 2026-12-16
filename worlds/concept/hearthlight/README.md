# Hearthlight

Hearthlight is a turn-based strategy game on a hex island, and a world of its
own ([hearthlight.puck](hearthlight.puck)). It has no character to walk and no
table to sit at: the seat is a camera over the island, and the game is the
world's rules over its state. Boot it with `--world worlds/concept/hearthlight`.

Three courts, the Moths, the Beetles and the Wasps, carry fire across a dark
island. A court holds the ground its hearths and beacons light. It sees only
what its own lights and units reach, and at night its units are safe only
inside its light, while the gloom rises in the dark. The court holding the most
light at the last dawn wins, or the last court with a hearth burning.

| File | What it holds |
|---|---|
| [hearthlight.puck](hearthlight.puck) | The world: the island's size, the court the screen plays, the seat's view, and where the rules, looks and sky are expanded |
| [rules.puck](rules.puck) | The game as rules over state: generation, orders, combat, light, the gloom, harvest, training, events, each court's views, the computer players, the controls and the HUD |
| [looks.puck](looks.puck) | The creations the views deal: the ground tiles, each court's units, the hearths, the improvements and the marks |
| [sky.puck](sky.puck) | The day cycle, whose clock the game's hours move |

## How it plays

You play the Moth Court against two courts the computer plays. A round is an
hour, and every court moves in it at once. Eight hours make a day, and the last
three are night. The game runs five days.

- **Kindlers** carry the ember. One kindles a **hearth** where it stands, two
  cells clear of any other hearth, and is spent. A court holds up to four.
- A hearth lights the ground two cells round it, gathers from its own cell and
  its six neighbours each hour, and trains one unit when its court can pay.
- **Tenders** build on the cell they stand on. Beside a hearth they build what
  the ground gives: a **garden** on meadow, shore or dunes (nectar), a **resin
  tap** in a forest, a **wax comb** on hills. Beyond a hearth's reach they
  raise a **beacon**, which lights and watches the ground round it.
- **Guards** fight beside their foe, and **slingers** strike from two cells
  away and take no blow back. Two dice decide a fight, with hills, forest,
  hearths and beacons defending. A guard that empties a cell steps in, and a
  hearth beaten down with no defender changes hands.
- **Nectar** feeds a court's units and trains them, with **resin** and **wax**,
  which also build.
- By day, and at night inside your light, a unit mends a point of health each
  hour. At night outside it, the dark takes one.
- At night the **gloom** may rise on open ground no court lights. A gloomling
  makes for the nearest hearth and razes one it takes. Dawn burns it.
- Each hour's close draws an event: blooming meadows, a wild hive, a wildfire,
  a hard chill, a swarm of fireflies that charts land for everyone.

You see only what your court has charted, and only the units your lights and
units reach now. The other courts' views are rows only their own seats read.

## Controls

| Do | Mouse and keyboard | Pad |
|---|---|---|
| Glide the view | W A S D (Left Shift for speed) | Left stick, d-pad |
| Turn and tilt the view | Drag with the middle button | Right stick |
| Zoom | Wheel | |
| Pick a unit, order it onto a marked cell, or set what a hearth trains | Left button, or Space | South button |
| Let go of the picked unit | Right button | East button |
| Kindle a hearth, or build | F | West button |
| Next unit with moves | Tab | Right shoulder |
| End the hour | Enter | North button |

A mouse points with its cursor. Without one, the cell under the middle of the
view is pointed at, so gliding the view aims. A picked unit's cell wears a gold
ring, the cells it may step to a cyan one, and a foe it may strike a red one.

## From the console

- `strategy.order <court> <unit> <cell>`, `strategy.act <court> <unit>`,
  `strategy.train <court> <hearth> <type>` and `strategy.end <court>` post a
  court's orders exactly as a seat's buttons do.
- `strategy.human <court> <0|1>` hands a court to the computer or to a player.
  `strategy.human 1 0` lets the world play itself.
- `strategy.pace <ticks>` sets how long the computer waits between orders.
- `world.state strategyNews`, `strategyLit`, `strategyRound` and
  `strategyWinner` follow a game.

## What it proves

- **A different genre in `.puck` alone.** Generation, turns, orders, combat,
  economy, events, fog of war, computer players, controls and HUD are rules,
  state and placements. The engine supplies mechanisms only.
- **Hex boards.** The island is a `hex` topology, its cells dealt as
  placements over a `hex` distribution region by key, so each court's sparse
  views stand every tile and unit on its own cell.
- **Fog of war as disclosure.** Each court's views are rows only its own seat
  reads. A player on another machine is shown its own court's alone. The
  screen the world runs on shows what the document deals, so this world deals
  the one court its screen plays.
- **A seat that is a view.** The standard's overhead seat
  ([../../standard/overhead.puck](../../standard/overhead.puck)) is a focus the
  camera orbits, and a pointer picks a cell on a board with no one seated at it.
- **The world's own clock.** The game's hours write the sky's clock, so the sun,
  the moon and the hearths' light follow the rounds.

## The benchmark route

The route `hearthlight-hours` plays the game's hours as a player plays them, for the frame bar
(`puck bench route --world worlds/concept/hearthlight --route hearthlight-hours`, or `world.benchmark run hearthlight-hours`
in a running World). Its seat program is the standard's `panner` ([seat-programs.puck](../../standard/seat-programs.puck)):
the left stick glides the view over one heading, and the game's buttons are pressed on their channels. The seat has no mouse
in a benchmark, so a button aims at the cell under the view's focus: the route glides onto a unit's cell and taps `confirm`
to pick it, onto a neighbouring cell and taps it again to step, and ends its court's hour with the End button after each
glide. The hour closes once the computer's two courts have ended theirs, so the sun, the moon, the hearths' light and the
gloom follow the route's taps.

| Chapter | The view | What moves |
|---|---|---|
| the first hearth at dawn | Over the Moth Court's hearth, picking and stepping its guard | The first hours; the other courts' kindlers and tenders |
| across the island to the second court | Over the island's middle, then the Beetle Court's hearth and the shore beside it | Hours close; the second court's units and lights |
| the third court on the far shore | The same for the Wasp Court | Hours close; the third court's units and lights |
| the whole island at its farthest | The island's middle at the farthest zoom, still while four hours close | Every court's lights, units and fog at once |

## What is open

- Only the screen's own court is played by a seat. A second player, on the same
  screen or another machine, has its court's rows and orders ready
  (`strategy.human`, `strategy.order`) and no controls of its own yet.
- A split screen cannot show each seat its own court's view: the screen shows
  what the document deals to every seat alike.
