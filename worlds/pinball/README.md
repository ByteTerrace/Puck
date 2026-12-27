# Eclipse

Two tin suns sleep on a toy pinball table. Wake both, then shoot the hole
between them: the light goes out, and a gold ball joins play for up to 12
seconds. Bumpers pay triple and another scoop is
worth 5,000. Losing either ball ends the eclipse. The survivor plays on.

Each sun kicks the moons in the glass on its side. Start an eclipse with
every moon at rest for a perfect eclipse worth 4,000 instead of 2,000.

Hold **A** or the space bar to draw back the plunger and release to launch.
**LB** and **RB**, the triggers, the arrows or the keys A and D move the
flippers. The score card names the button of what you hold. Catch a slow return by holding a flipper up. Lower it
to let the ball roll towards the tip, then press again. An early contact
sends the ball across the table. A late one aims up the middle.

A ball lost in its first 90 ticks comes back for nothing.
The orange bar counts down an eclipse. The first press takes over the
demonstration. Disconnecting releases the controls and leaves you in charge.

## The next second

The toy on the right is no replay and no guess. A game is one value
(`Eclipse.Game`): no clock, no script and no draw from outside. The toy is a
copy of it, played on by the same solver as if no hand moved any more, 60
ticks ahead of the table. The beads on its string are where the balls will
be, one for every fourth tick. A string has the colour of its ball. Large and
full is soon, small and pale is late. A new arrival starts a new string even
if it occupies the same slot. The sign above the toy says how many ticks
it is ahead, when that is not a second.

When a hand moves, that future is gone. A visible string longer than eight
ticks stays intact for ten ticks under the sign `OLD FUTURE` and goes pale. Its beads fall as the new
string appears. The toy begins again from the
table, eight ticks in each tick, until it is a second ahead. The key in its
side whirls meanwhile. That tick had no promise, so `CAME TRUE` leaves it out.

If the toy was wrong, it cracks through the body it was wrong about, its key
stops, and it says `NOT TRUE` until a new scene. If somebody edits the rules
while the game runs, the table cuts the string before playing another tick.
`Eclipse.rules` fingerprints the text of Eclipse, Table, Cushions and Field at
build time, and that of the [library modules](../../src/std/editions.puck) that they
stand on. Even comments there change the saved edition and count in
`Umpire.edits` on a live edit. Edits to the picture
or umpire leave promises standing. A lie on the new string always counts.

The umpire compares each bead's position and colour directly. It also checks
five 32-bit fingerprints covering places and kinds, speeds and gravity carry,
springs, scoring and books (including the plunger and queued returns).
A fingerprint can collide. The first 32 bodies have individual words.
`Umpire.fault` names the tick, the first kind that parts (`a`, in that order
from zero), and the body (`b`, 32 for unknown or no body). A lie about
body 33 must never put a crack through body 1. The least step of one moon's
speed, planted in the future of tick 700, came out as `promise`, tick 700, kind 1, body 5.
`Umpire.true_ones` counts those that came true: 34,126 of 36,000 ticks with
seed 7, while the hands of the demonstration cut the string 1,873 times.

`pinball.foresee(ahead = 120, pace = 120, thought = 65536)` turns it up: how far
the toy looks, how many ticks it plays in one, and how many events it may
take for that. It stops for the tick once it has taken more. So in a crowd
it takes longer to be a second ahead again after a hand has moved.
Before the flipper correction, this was
how far it saw in eight looks, 31 ticks apart and 600 ticks after the shower
began, with seed 7:

| Meteors | Speed | Ahead, in ticks |
|---:|---:|---|
| 0 and 60 | 2, 8 | 60 each time |
| 240 | 8 | 60 60 60 43 60 60 60 8 |
| 480 | 8 | 14 60 60 60 60 60 14 35 |
| 800 | 8 | 60 60 60 60 35 60 22 16 |
| 800 | 32 | 60 20 12 52 60 60 27 19 |

In that build the toy took 2.5 times what the
table did. Over 7,200 ticks without a window, on a Windows desktop with little
else to do, a tick took 48 µs without it, 170 µs with it, and 320 µs with the
line above, whose slowest tick took 8 ms.

`ahead = 0` stops prediction and mirrors the table.
Turning the dial leaves outstanding promises due until the hand moves.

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
Eclipse.now.told
Umpire.fault
capture
resume
```

* `stage` restarts the sky, controls of the pilot, springs and score.
  It keeps manual control, best score, player totals, budget, ledger and
  audit history. Choose `.game`, `.avalanche` (two glasses of 30),
  `.crush` (four converging silver balls), `.hail` (60 fast meteors)
  or `.flood` (960 slow meteors). Each scene starts a new fault record.
* `pinball.shower(count = 300, speed = 2)` targets 0 to 960 meteors, adding
  up to eight per tick at free inlets. Speed 0 to 32 scales the velocity of
  newcomers. Reducing the target lets excess meteors leave in play.
* `allow` sets 1 to 65,536 events per tick. The default is 4,096.
  Try 1 in avalanche to see a time fault.
* `pinball.shine(lamps = 64, rays = 32)` raises the ordinary six lights
  and one ray per receiver to the maximum. Lights 0 through 3 are the three
  bumpers and the hole. Balls come next, then meteors. The light grid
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
At most 256 legs are kept, in a crowd from another start in each tick. `Eclipse.now.told.legs` gives the full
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
and jams can all change total momentum. Flipper penetration can add up to
0.016 units per tick of normal speed per impact. The rebound counts toward
that correction, which stops at tick end. A turning bat can also kick a
stuck ball. Every new velocity starts a fresh sweep. After 48 contacts a body can
stand still for the tick. A moving bat can free it. Beyond 192 contacts
a bat can stall. The stroke is cancelled and the tick plays against
stationary rubber. That second attempt has a budget of its own, so a tick
costs at most twice what `allow` says. If it runs short too, play stops at
its last event and the rest of the tick is lost. Check `left`, `stalled`,
`jams`, `cut` and `unsure` in `Eclipse.now.told`.

[Umpire](umpire.puck) keeps the first fault of a scene and counts all reports
in `Umpire.faults`. A new scene opens a new book, and the old first fault stays
in `before`. `unseen` counts the ways for which there was no room. Beyond 256 a
tick begins elsewhere among them each time. If somebody has a speed and nobody moves for 30 ticks, it says
`frozen`: a flooded table once stood still for good while its clock ran on.
It checks the arrival ledger, unplayed time, pair buffer,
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
