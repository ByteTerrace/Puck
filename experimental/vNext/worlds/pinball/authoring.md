# Writing Eclipse in Puck

## Ten minutes on each seed

The [commands and counter definitions](README.md#play-without-a-window) use a fresh save per seed. The figures below are the end states of 36,000 ticks each on `7595363200`. Each player uses the same controls. They alternate rounds, so their launch draws and time at the table differ. Compare points per completed round. Points exclude unfinished rounds, life includes all completed balls and events include play in progress.

| Seed | Player | Rounds | Points | Per round | Balls | Live ticks | Mean life (s) | Bumper hits | Scoops | Multiballs | Jackpots |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | Timed | 6 | 505,700 | 84,283 | 20 | 25,072 | 20.89 | 633 | 138 | 35 | 53 |
| 1 | Tapping | 6 | 66,100 | 11,017 | 18 | 7,605 | 7.04 | 112 | 26 | 9 | 5 |
| 2 | Timed | 5 | 661,750 | 132,350 | 15 | 22,865 | 25.41 | 717 | 138 | 32 | 76 |
| 2 | Tapping | 4 | 186,050 | 46,513 | 13 | 9,995 | 12.81 | 245 | 52 | 14 | 23 |
| 3 | Timed | 5 | 624,050 | 124,810 | 15 | 22,838 | 25.38 | 747 | 161 | 33 | 83 |
| 3 | Tapping | 5 | 66,950 | 13,390 | 15 | 6,785 | 7.54 | 109 | 26 | 7 | 4 |

Divide the column totals for each player. Timed shots earned 111,969 per round with 23.59 seconds per ball. Tapping earned 21,273 with 8.84 seconds. The shortest and longest completed turns were 105 and 4,545 ticks. All six `spent` counters were zero. The verified checkpoint state hashes in seed order were `611872e0107a3f8deb9aef2b287313d6`, `90145539740ff29b2e3291bc48987751` and `6220af67e98e78c0761587015d7bd2da`.

## Cost of a tick

`puckc prices` on `7595363200` reports 5,295,482.6 ns usual and 8,125,231.7 ns longest for `world pinball`. These are [Steam Deck model estimates](../../spec/budget.md#2-the-plans-budget-section). One tick at 60 Hz has 16.67 ms. The estimate charges both balls and the full sequence of eight bat poses. A single ball away from moving rubber uses one interval. This is why the estimate should not be read as an average measured during play.

The percentages below are local to each function, rounded by `puckc ask`. Append `worlds/pinball` to each query.

| Query | Estimated cost by line |
| --- | --- |
| `puckc ask Eclipse.tick` | 50% for each call to `Field.roll` |
| `puckc ask Field.roll` | 100% for the loop's call to `slice` |
| `puckc ask Field.slice` | 94% for the obstacle casts, 5% for the scoop cast |
| `puckc ask Cushions.travel` | 89% for `Sweeps.sweep` |

## Reduced cases for the compiler

Save each as `probe.puck` and run `puckc ask Probe probe.puck` in the vNext tree.

### A suggested edit changes the type

```puck
module Probe
fn test(x: fixed64x2, b: bool) -> bool {
  return x == (if b then 0.1 else 0, 0)
}
```

`R017` asks for a rounding point. Its suggested `let part2: fixed64 = (if b then 0.1 else 0, 0)` gets `T001`. Changing the suggested type to `fixed64x2` works. The return test in `Eclipse.eject` binds that vector.

### Constants in shaders

[Passes](../../spec/lang.md#passes) says constants and table elements need no `shown`. Both of these get `E003`.

```puck
/// A shader reading a constant.
module Probe
struct Dot { x: fixed64 }
const dot: Dot = Dot(x = 1)
pass paint: graphics(screen) {
  vertex(i: vertex_index) -> position { (corner(i) * dot.x, 0, 1) }
  fragment -> color0 { (1, 1, 1, 1) }
  draw 3
}
```

```puck
/// A shader reading a constant.
module Probe
const dots: [[u8; 1]; 1] = ["A"]
pass paint: graphics(screen) {
  vertex(i: vertex_index) -> position { (corner(i) * float32(dots[0][0]), 0, 1) }
  fragment -> color0 { (1, 1, 1, 1) }
  draw 3
}
```

`shown(dot).x` and `float32(shown(dots[0][0]))` pass. The rail geometry and text in the cabinet use these forms. This is a difference between the reference and checker.

### Mutation testing

The smallest failing selection reproduced on the 16-CPU Windows host is `puckc plant worlds/pinball --only collect` at `7595363200`. Use the default processor count. It throws an unhandled `OutOfMemoryException` in `Session.Module` from `Planting.Try`. Selecting `eject` instead completes. The full command also failed at `bc3b01b1d3` and `c15d761eb1`. The compiler has a 512 MiB managed heap limit. Reducing the worker count lets the command complete.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '2'
puckc plant worlds/pinball --all
```

On `1f2282e2fd` the command above reports no missed mutation with a demonstrated difference in Cushions, Eclipse or Field. It also reports some edits that the checker rejects or that show no difference on any input tried. The latter remain undecided. The examples cover exact contacts, tangents, the last safe bounce in a narrow gap, simultaneous hits and both launch directions. A mirrored stroke catches the last surviving change to right-hand surface velocity.

## What the author supplies

These are counts of nonblank, noncomment source lines, including declarations and braces, after `puckc format`. They measure the size of the missing facilities. A library version would still need a caller to supply the table rules. The last two rows count individual edits already inside the source, so the rows should not be added.

| Count | Missing facility | How to recount |
| ---: | --- | --- |
| 77 | Time remaining after consecutive impacts, local surface velocity and moving capsules | `Field.slice` 44, `impact` 28, `pose` 5. Includes the bumper policy inside `impact`. |
| 48 | A planar disc cast and energy-safe rebound | `Cushions.Rail` 5, `offset` 5, `travel` 30, `bounce` 8. The module is independent of scoring and the world. |
| 28 | Drawing digits and letters from a small font | In `Eclipse`, six lines for `glyphs`, one for `powers`, 21 from `var code` to the end of `cabinet`. Excludes the words and layout. |
| 8 | Bounds the checker lacks on directions, displacements and sweep fractions | In `Field`, the seven one-argument clamps outside tests and the clamp on `first` before subtraction. The angular stops, contact fraction along a bat and plunger limit are game rules. |
| 6 | Extra bindings or wrappers for the cases above | One typed vector in `Eclipse.eject`'s test, two reads of `Field.rails`, two of `Field.scoop` and one of `labels`. |

The missing physics operation with the widest use is a swept disc against a moving capsule, with a witness, surface velocity and a distinct result for an exhausted search. A sphere sweep already solves most of the stationary case. A caller that takes any partial advance as a hit can fire a switch on a miss.

## Exactness on the table

* In raw steps the incoming velocity `(0, -2)` projected against `(2, 1)` with zero restitution rounds to `(1, -2)`. Squared speed goes from four to five. The example after `Cushions.bounce` checks the correction. When rounding adds energy, the response removes one step from each nonzero lane.
* A resting ball on top of either outside post stays at the same position and zero velocity after settling. The `property` after `Field.roll` compares consecutive ticks with gravity on. Gentle contacts remove inward motion. The gravity remainder still advances.
* Release a fully raised left bat with the ball at `(-4.5, 14.9)` and vertical velocity `0.74998`. Resolving against the frozen pose repeatedly consumed all five impacts. In the moving frame a ball can separate and still travel down. The next move follows the tangent for the rest of that slice, preserving rebound velocity for the next pose.
* With the original return, `--dice 1 --ticks 36000` counted 2,566 scoops, zero strokes and no drains. The shorter reproduction is the test after `Eclipse.eject` with its old exit at `(-8, -20)` moving at `(0.48, 0.85)`. It collects again on tick 14. A fixed outside return also produced a repeatable loop with the timed player. The return now retains one eighth of the incoming vertical speed in addition to the ejector speed.
* A ball at `(-5.9494, -5.5992)` moving by `(3.2, -2.4)` misses the left bumper by 0.001. A 16-step sweep with tolerance 0.0001 stops at about 0.443 of that move. This is a valid safe prefix. Treating it as contact fired the switch. The example after `Cushions.travel` checks for a miss. The full-path distance also fixes the guide stall after the second press at `(-7.99016, 15.69583)`, reproduced after `Field.roll`.
* At the start of a new pose a disc can be inside the rubber but moving away. Try a post at the origin with radius 0.25, a disc at `(0, 0.9)` with radius 0.75, and displacement `(0, 1)`. Departing from overlap needs a push now. Departing from exact touch at `(0, 1)` is clear. The cast distinguishes these before the caller resolves the impact.
