# Eclipse

Light both red suns, then shoot the scoop between the posts. The gold ball
joins play for up to 12 seconds, under a shower of meteors. Losing either
ball ends the bonus. The survivor stays in play.

Each sun kicks the moons in the glass at its side. If all moons lie still
when the eclipse begins, it is a perfect one and worth twice as much.

Hold **A** to pull the plunger. Release to launch. Use **LB** and **RB**
for the flippers. Catch a slow return by holding a flipper up. Lower it
to let the ball roll towards the tip, then press again. An early contact
sends the ball across the table. A later one aims up the middle.

Connecting a gamepad ends the demonstration and takes over the current ball.
Disconnecting releases the controls without restarting the demonstration.

## What it stresses

[Table](table.puck) plays a tick as a row of events and not as steps: the
next impact of anybody is worked out by a sweep, played, and all whom it
concerns look again. So nothing passes through anything at any speed, and
[Sweeps](../../src/std/physics/sweeps.puck) and
[BroadPhase](../../src/std/physics/broadphase.puck) are asked harder here
than elsewhere.

[Umpire](umpire.puck) looks over each tick by other means: every way against
every rail by the distance of segments, bodies against each other one by
one, the ledger of who came and went, and moons that should lie still. The
first thing that is wrong stays in `Umpire.fault`, and `pinball.faults`
counts them. It keeps the last 256 ticks in short.

## Dials and situations

| Call | What it does |
|---|---|
| `pinball.stage(scene = .avalanche, seed = 3)` | Clears the table and begins `game`, `avalanche`, `hail`, `flood` or `crush` |
| `pinball.shower(count = 300, speed = 2)` | Keeps so many meteors on the table |
| `pinball.allow(events = 65536)` | Lets a tick have so many events. The rest of a tick that needs more is not played, and that is a fault |
| `pinball.shine(lamps = 64, rays = 8)` | Lamps, and rays that look for the shadow of each |
| `pinball.look(view = .ways, item = 0)` | Lays a view over the picture: `ways`, `normals`, `speeds`, `events`, `energy`, `lamps`, or `one_lamp` with its number as `item` |

## Where it gives in

With seed 7 and 65,536 events allowed:

- Meteors that fly are easy. 960 at 32 units a tick need at most 446 events.
- Slow ones that heap up above the flippers are not. 480 need at most 1,200
  events a tick, and 960 up to 12,245. With the 4,096 of an ordinary game the
  first thing to give in is that number, at some 900 in a heap.
- After that it is time: each event asks everybody whether it concerns them.
- In a heap of 480 two discs once lay 0.0015 in each other, where 0.001 is
  allowed. A disc that had more than 48 events in a tick stands still until
  the next one, and `told.jams` counts that. Its neighbours press on.
