# Eclipse

Light both red suns, then shoot the black hole between them. A gold ball
joins play for up to 12 seconds. Bumpers pay triple and another scoop is
worth 5,000. Losing either ball ends the eclipse. The survivor plays on.

Each sun kicks the moons in the glass on its side. Start an eclipse with
every moon at rest for a perfect eclipse worth 4,000 instead of 2,000.

Hold **A** to draw back the plunger and release to launch. **LB** and **RB**
move the flippers. Catch a slow return by holding a flipper up. Lower it
to let the ball roll towards the tip, then press again. An early contact
sends the ball across the table. A late one aims up the middle.

The green line above the drain marks a free return in the first 90 ticks.
The gold bar counts down an eclipse. Connecting a pad takes over the
demonstration. Disconnecting releases the controls and leaves you in charge.

## Play without hands

Run `puckc run worlds/pinball --fresh --seed 7 --no-gamepads` for two
alternating players. One watches each return, the other plays by the clock.
[launch.replay](launch.replay) exercises a pad. Try these
[console](../../spec/console.md) lines in a running game.

```puck
pinball.allow(events = 65536)
pinball.stage(scene = .hail, seed = 7)
pinball.look(view = .ways, item = 0)
wait 24
pause
step(1)
Eclipse.told
Umpire.fault
capture
resume
```

* `stage` restarts the sky, controls of the pilot, springs and score.
  It keeps manual control, best score, player totals, budget, ledger and
  audit history. Choose `.game`, `.avalanche` (two glasses of 30),
  `.crush` (four converging silver balls), `.hail` (60 fast meteors)
  or `.flood` (960 slow meteors). Use a fresh run for a fresh first fault.
* `pinball.shower(count = 300, speed = 2)` targets 0 to 960 meteors, adding
  up to eight per tick at free inlets. Speed 0 to 32 scales the velocity of
  newcomers. Reducing the target lets excess meteors leave in play.
* `allow` sets 1 to 65,536 events per tick. The default is 4,096.
  Try 1 in avalanche to see a time fault.
* `pinball.shine(lamps = 64, rays = 32)` raises the ordinary six lights
  and one ray per receiver to the maximum. Lights 0 through 3 are the three
  bumpers and the scoop. Balls come next, then meteors. The light grid
  has 44 by 72 receivers. Six groups of lights cast shadows independently
  before the paving interpolates the sum.

## See the last tick

Set `pinball.look(view = .none, item = 0)` to return to play.
Only [Lantern](lantern.puck) reads the settings.

| View | Reading |
|---|---|
| `.ways` | Bright ends show direction. Blue ends at a rail, red at a bat, yellow at a body, mint at the gate, purple at the scoop, grey at the drain and green at tick end. Magenta means a retry. |
| `.normals` | Same colours, pointing away from the surface. |
| `.speeds` | Ten ticks of velocity, clipped to eight units. |
| `.events` | Last 256 ticks relative to the busiest tick. Newest at right. |
| `.energy` | Square root of kinetic energy, full scale at 2,400. |
| `.lamps`, `.one_lamp` | Light on the bare playfield. Select one lamp by its zero-based index. |

For ways and normals, item zero shows all recorded legs. A positive item
isolates the body in slot `item - 1` **before** this tick's drains.
At most the first 256 legs are kept. `Eclipse.told.legs` gives the full
count and `Umpire.recent` records how many were omitted. A meteor tail
shows its heading, while the ways show where it actually went.

## What can give way

[Table](table.puck) advances every course to the next event in time.
Ties go to gate, rail, bat, pair, scoop, drain, then a retry. Lower rail,
bat and body numbers go first. After each impulse every affected course
is reconsidered. The first 8,192 [broad phase](../../src/std/physics/broadphase.puck)
pairs fit in the buffer. On overflow the table reports blindness and
checks swept boxes directly. An inconclusive [sweep](../../src/std/physics/sweeps.puck)
advances only to its last safe point.

`collide` exchanges exactly opposite weighted raw impulses. Drag, gravity,
flippers, bumpers, joining a support, separating sunk discs, speed cuts
and jams can all change total momentum. After 48 contacts a body can
stand still for the tick. A moving bat can free it. Beyond 192 contacts
a bat can stall. The stroke is cancelled and the tick plays against
stationary rubber with the remaining budget. When the first attempt spends
the entire budget and cannot finish, the table rolls back the motion.
If a retry runs short, play stops at its last event. Check `left`, `stalled`,
`jams`, `cut` and `unsure` in `Eclipse.told`.

[Umpire](umpire.puck) latches the first fault and counts all reports in
`pinball.faults`. It checks the arrival ledger, unplayed time, pair buffer,
all final disc pairs and final rubber clearance. Recorded paths are checked
against stationary rails and against each other over shared time intervals.
The tolerances are 32 raw steps against rubber and rails and 64 between
discs, allowing for repeated rounding in a pile. The umpire cannot certify
missing legs or the entire moving arc of a flipper. `Umpire.worst` tracks
the deepest pair by arrival number across slot changes.

The normal budget can run out under a slow flood. With seed 7 and
65,536 events allowed, a pile of 954 bodies took 8,229 events in a tick.

After 600 quiet ticks each moon must stay within 0.005 units of its own
resting point. Only a new stage, changed population or a kick restarts
that glass's settling period. Look at `Umpire.hardest` and
`Umpire.most_events` when a slow heap costs more than a fast shower.
