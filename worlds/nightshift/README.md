# Night Shift

Light the six houses before the keeper freezes. Bring half the moths into
warmth and step onto the green arrow in the southwest. Each win raises the
fraction by 1/32, up to 13/16. A shift lasts at most ten minutes.

## Under the glass

Use the **left stick**. Look for the keeper in the brightest blue pool.
The purple racks load your pack automatically. Each upright cell matches
the pack gauge. An empty rack still shows five dark slots.
Walk over an amber socket to fit up to two cells. Four in your pack will
light the first two houses. Cross between the two rows at either end.
The arch at the southwest exit turns green when you can leave.

Press **north** to swing the striped louvres in your row. The centre aisle
opens as the upper one closes, or vice versa. The blades move next tick
and vent the warmth of all six houses. A red rim on the keeper means a
moth or the keeper was in the way. Move clear and try again.

Hold **south** to shield against red beetles. A bite stuns you for one
second, costs six seconds of heat and breaks a cell if you have one.
The shield drains heat twice as fast as darkness. Release it near a lit
lamp to warm up. Press **east** to burn one cell for up to 15 seconds.
In the last ten seconds of warmth the glass frosts over. Watch for the
keeper's shiver and the little light on the hood turning blue.

The four gauges show heat, pack, progress toward shelter and time to
the next surge. Every 30 seconds a surge blows one cell in a lit socket
and each depot takes one replacement if it fits. The predicted victim
flashes red for the last three seconds. Keep a spare for the way home.

Watch the brass squares on the paving. A moth there counts even in a
shadow. Heat travels around corners at one tile every three ticks.
The light you see goes in straight lines and the keeper carries a cold lamp.

## Without hands

Run `puckc run worlds/nightshift --fresh --seed 7 --devices none`.
The pilot alternates a delivery route with a dangerous walk into a patrol.
Once a pad takes over, it keeps control across shifts. [rounds.replay](rounds.replay)
uses a pad. [pilot.replay](pilot.replay) pins the automatic shutter moves,
the first surge and the journey home.

Try these [console](../../spec/console.md) lines with the world running.

```puck
nightshift.tour(seed = 7)
Tour.stage
nightshift.last
nightshift.fault
pause
step(1)
capture
resume
```

The tour runs 120 ticks of rapid outages, 120 under 128 lights, 90 at
512 shadow samples with 512 moths, 45 with 4,096 moths steering every tick
and 12 with all 4,096 hatched at a single point and inspecting the entire
flock. It restores ordinary play. Seed zero cancels it and restores defaults.
Stages count ticks even if a tick takes longer than 1/30 second.

## Separate the loads

```puck
nightshift.reset(scene = .whiteout, seed = 7)
nightshift.load(lights = 128, samples = 512, copies = 16)
nightshift.flock(size = 4096, every = 1, budget = 4096, kept = 64)
nightshift.reset(scene = .knot, seed = 8)
```

`reset` keeps both dials. Choose `.rounds` for empty sockets, `.blackout`
for one lamp and a surge every three seconds, `.whiteout` for six lit lamps
or `.knot` for coincident moths under the first lamp. `flock` restarts the
scene. Size and inspections per moth run from 1 to 4,096. Keep 1 to 64
neighbours, steering every 1 to 6 ticks. Restore the small run with

```puck
nightshift.load(lights = 13, samples = 1, copies = 1)
nightshift.flock(size = 64, every = 6, budget = 24, kept = 8)
nightshift.reset(scene = .rounds, seed = 7)
```

`load` changes only drawing. Raise lights from 13 to 128, samples from
1 to 512 or additive pollen copies from 1 to 16. The six kernels always
reserve 777 tile words, 4,096 wings and 128 wicks of four words each,
and 296 × 168 receivers of ten words across the rays and two blur buffers.
That is 2,059,812 bytes per frame, twice that for Vulkan's two slots,
apart from presentation, swapchain and depth. Samples accumulate locally.
A wall skips the shadow loop. Distant wicks skip tracing. Inactive
instances still pay for vertices. Resize and capture during the tour
to exercise the separate window and still allocations.

## Read the glass

`nightshift.view(mode = .wick, item = 6)` isolates the keeper. Items 0 to 5
are sockets in reading order, 7 to 12 patrols and 13 to 127 lights riding moths.
Only active items cast rays. Use item zero outside the two single-light views.

| Mode | What to look for |
| --- | --- |
| `.play` | Normal light and pollen |
| `.heat` | Amber strength of the simulation field from 0 to 12 |
| `.wick` | One emitter through the walls and louvres |
| `.blocker` | Within eight metres, green for any clear sample and red for none |
| `.cost` | Traced rays divided by samples, blue to red |
| `.coverage` | Number of contributing lights on the same scale |
| `.grid` | Violet density in 1.5 m cells after flight |
| `.speeds` | Desired velocities from the last turn |
| `.changed` | Changed walls and heat in mint, previous keeper position in red |
| `.proof` | Green for agreement, magenta for a wrong sight mask or shift age |
| `.parliament` | Threads from each moth to the lamps that can shelter it |

Proof traces from tile centres to all six socket centres within eight
metres. A corner touching either closed square blocks the ray. Compare
with fixed-point segment clips against wall boxes and carry the age from
rays through both blur passes to the paving. This check is visual only.

NightGlass runs last and no game instance reads it. To test, start two paused,
padless seed-7 runs. Send these lines to both, omitting the second line
in one. Compare the last three answers. The saved view itself differs.

```puck
resume
at(12, nightshift.view(mode = .proof, item = 0))
at(60, Watch.history)
at(61, nightshift.last)
at(62, nightshift.fault)
```

## The moth parliament

Keep the moths where they are and erase the last twelve waves from any
subset of the six lamps. A lamp that just went out still has a vote.
Gold wings hang on one lamp. Mint wings with white stripes can lose a
thread and stay warm. Folded blue wings have no source of shelter here.
The threads show dependence. Heat can travel around a corner even when
the thread crosses a wall.

Try this from a fresh paused run. Look between the two lamps at bottom left.

```puck
resume
nightshift.view(mode = .parliament, item = 0)
nightshift.reset(scene = .whiteout, seed = 3)
pause
step(50)
capture
NightGlass.votes[8]
NightGlass.votes[16]
NightGlass.votes[24]
```

The two lamps shelter 11 and 9 moths separately, 19 together. The mint
moth counts just once. To keep other lamps, add their numbers in reading
order, 1, 2, 4, 8, 16 and 32. Read `NightGlass.frame[24]` for whether
that pair meets the quota. Zero falls short, one meets it and two meets it
with the fewest lamps. Winning the game still takes all six.

Watch's walking distances and wave ages give
each tile a six-bit set of lamps that could keep it warm. Count the moths
by set. Summing over subsets of the erased lamps counts every cold moth
once. In this view `NightGlass.votes[63]` should equal `Moths.safe`.
With seed 7 at tick 900, lamp 1 alone still shelters 15 moths despite the
surge. Read `NightGlass.votes[2]` again at tick 924.

## Catch the first bad tick

`nightshift.fault` stays clear or keeps the first tick, kind, two subjects,
measurement and permitted value. Play continues. Even a scene reset keeps
the evidence. Read `nightshift.last` or ask `nightshift.sample(number = 50)`
for one of the last 256 ticks, numbered from one. An expired entry gives
`null`. While paused read `Watch.history` directly. Door bits 1 and 2 mark
the north and south shortcuts. Busiest counts the last steering snapshot.

* Cells in depots, pack and sockets plus burned, broken and blown cells
  must equal 15 plus initial fuel and actual refills.
* For each tile the youngest source age at least its walking distance
  away gives heat 12 minus age, or zero if none survives. Six breadth-first
  maps and Watch's own record of the last twelve waves check a third of the
  rows per tick and the whole floor on a shutter change.
* Every moth must keep its slot, fly at zero height and avoid walls. Count
  centres at heat 6 or more again. For one rotating moth per turn compare
  a full-budget query with repeated minima by raw squared distance then
  slot. Reverse its actual neighbour list and require identical steering.
  A grid fault gives observer and rank. Zero means the operation failed,
  1 to 64 identify the first different result and 65 means order mattered.
* Check both legs of the keeper's step against nearby closed squares.
  Allow 12 raw steps below the 0.3 m radius for eight of sweep skin, three
  of slack and one of rounding. All other simulation comparisons are exact.
* Watch predicts refills, stock, the pack and each socket in transfer order.
  Check the shutter request against the keeper and flock, then both blades
  and the change flag on the next tick.
* Trace six patrols from the seed, carrying signed raw remainders. A bite
  needs an unshielded crossing outside the 30 ticks of stun. Check the heat
  and the broken cell separately, even when the pack is empty.
* Every moth flies from its seeded hatch or previous position. A tile and
  two 16-bit fractions preserve every step in six bytes per moth. Check
  steering in rotating groups of 16, including the hatch. Rebuild the goal
  from the draw, gradient or orbit, then blend with the prior velocity and
  the neighbours' pull. [Chorus](chorus.puck) independently bins nearby
  slots, visits the occupied cells by the same rotation and inspection
  budget, and recomputes the three forces before velocities change.
  It takes directions with `unit_vector` and works out coincident pairs
  from their slot numbers on the floor plane. It shares the final speed
  limit in `Flocks.clamp_length` and the tuning in `Moths.instinct`. Editing the weights or `wander` takes
  effect on the next turn for both flight and audit. Watch takes the
  keeper's button states as inputs and shares crossing and crate geometry.
* A shift is won in the tick in which the keeper stands at the arrow with six
  lamps lit and enough moths in the warmth. It is lost without heat or time.
  Watch keeps its own score. For `score`, subjects 0 through 4 mean rounds,
  wins, losses, fastest win and shelter target. 18001 denotes no best time.

For the last steering turn, `Watch.first` starts the run of `Watch.heard`
checked slots. `nightshift.unseen` counts the other steering decisions,
48 at rest and 4,080 at full flock. `Watch.missed` adds them across shifts.
All positions are still checked. A single wrong heading on slot 47 at
hatch escaped the first sample and stayed undetected through tick 1,500.

Faults planted in copies with seed 7

| Planted | Named | At tick |
| --- | --- | --- |
| Heat stays the same in the dark | `warmth` | 1 |
| Moth 6 hatches a quarter metre east | `motion` | 1 |
| Moth 3 ignores its headings | `deaf` | 1 |
| Moth 0 ignores its headings only in light | `deaf` | 72 |
| All neighbours lose cohesion | `pull` | 1 |
| All neighbours lose alignment | `pull` | 6 |
| Omit moth 1 from every neighbour list | `pull` | 312 |
| The first shutter stays put | `shutter` | 3 |
| A bite from across the room | `warmth` | 10 |
| Beetle 2 skips a step | `patrol` | 12 |
| The keeper walks past the first socket | `fuel` | 36 |
| No refill and no credit | `depot` | 900 |
| One delivery counts twice | `score` | 1461 |
| The fastest time gains a tick | `score` | 1461 |
| Each win adds seven instead of eight | `score` | 1552 |
| A beetle lets the unshielded keeper pass | `bite` | 1814 |
| Moth 9 jumps a metre at age 50 | `motion` | 50 |
| A swung door leaves the old light | `heat` | 561 |
| Lamp 5 never lights | `heat` | 570 |
| The surge never comes | `fuel` | 900 |
| One cell keeps a lamp burning | `heat` | 902 |
| The exit opens without all lamps | `ending` | 934 |
