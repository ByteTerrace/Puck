# Eclipse

A three-ball table for one pad. From `experimental/vNext`, use the [Release compiler](../../spec/author.md#set-up).
Start with a pad connected for manual play. A vacant seat runs the demonstration. Connecting during it takes over the current ball. Disconnecting releases the controls.

* Hold **A** (south) to pull the plunger. Release to launch. Full travel takes one second. The green bar across the drain saves an early loss during the first 1.5 seconds.
* Use **LB** and **RB** separately. Let a bat drop to reload it. Hold one up to catch a slow return against the inlane. Release to roll toward the tip, then press again. Early on the stroke the tip sends the ball across the table. Later the face points up the middle.
* Hit the two red suns to turn them gold. Either scores 100. The blue crown pays 250. The lamps carry between balls of the same round.
* The purple scoop pays 150 and feeds the left orbit, a little differently each time. Once both suns light, follow the gold chevrons between the posts. The same shot pays 2,000 and releases a gold ball from the right orbit. A miss can come straight down the centre.
* For up to twelve seconds with two balls, all three bumpers pay triple and the scoop pays 5,000. Watch the amber bar above the drain. The two balls share the switches and flippers and pass through each other. Losing either ends the bonus. Keep playing the survivor. When time expires the gold ball disappears.

The left panel shows the round score, best completed score and balls including the one in play. The right shows the current shot. The final score stays for two seconds before a fresh round.

## Play without a window

Each command replaces the pinball save. The seed is hexadecimal. Each run covers 600 seconds at 60 ticks per second, including the plunger and pauses.

```powershell
puckc run worlds/pinball --fresh --ticks 36000 --seed 1
puckc run worlds/pinball --fresh --ticks 36000 --seed 2
puckc run worlds/pinball --fresh --ticks 36000 --seed 3
```

`Eclipse.totals[0]` watches position and speed, predicts two ticks ahead and chooses one flipper per ball. `totals[1]` presses both flippers for eight ticks out of every 24. They alternate three-ball rounds. Both use the same input path and draw a pull of 10 to 60 ticks. Only the demonstration uses the seed to choose a pull.

Divide `points` by `rounds` for points per completed round. Divide `ticks` by `60 * balls` for mean seconds from launch through final drain of a completed turn. A save keeps that clock running. `shortest` and `longest` are in ticks. `strokes`, `switches`, `scoops`, `eclipses`, `jackpots` and `spent` include play in progress. A switch scores once per bumper per ball per tick. `spent` counts ticks in which a ball used all five impact resolutions.

See the [play results, timing estimates and reduced compiler cases](authoring.md).

## Collision model

One tick applies downhill acceleration with a carried remainder, rolling drag and a speed limit of four units. The ball diameter is 1.5. Each straight move stops at the earliest contact among the rails, posts, bumpers and gate, which stand still, and the bats, which go from one place to another in the same tick. The scoop tests the centre path up to that first surface. A bounce spends only the time to contact. At a tie, rail order decides. An exhausted impact budget drops the untravelled part of the tick.

The two 5.5-unit flippers swing between ±27 degrees. During a tick the tip follows a chord. Eight equal moves bound even a full stroke to less than 0.625 units per move, inside the combined 1.375 radius of ball and rubber. Each pose resolves overlap on the same side before the next move. A stationary bat needs only one sweep interval. Above y = 10 even a full tick at speed four cannot reach the highest rubber at y = 18 − 5.5 sin(27°) − 1.375 > 14. The bats cannot pinch a ball between their tips. The smallest centre gap is four.

`Cushions` embeds the planar cast in `Sweeps` and gets the contact direction from `Segments.closest_points`. A post is a zero-length rail. `Contacts` and `Supports` provide general convex queries. These shapes have a segment witness and need no iterative search for a separating axis. `Field` uses `Rates` for gravity, `Springs` for the bats and `Rotations` to place the tips. It adds the local surface velocity after reflecting in the moving frame.
