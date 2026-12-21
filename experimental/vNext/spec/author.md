# Move a ferry

Steer right to cross the river, left to return. Let go to stop.
You can build the same ferry and [run it without a screen or controller](#without-a-screen-or-controller).

## Set up

Open a terminal in `experimental/vNext` and run the [Release build](../README.md#build-and-laws)
once. For this session, call the program that checks and runs your world
`puckc`. In PowerShell use

```powershell
function puckc { dotnet bootstrap/Compiler/bin/Release/net11.0/puckc.dll @args }
```

In a Linux shell use `puckc() { dotnet bootstrap/Compiler/bin/Release/net11.0/puckc.dll "$@"; }`.

## Give the ferry a position

Make a folder called `out/ferry`. Save this as plain UTF-8 text in
`out/ferry/ferry.puck`.

```puck
module Ferry
import Pads
input helm: Pads.Stick
state {
  x: fixed64 in -0.75..=0.75 = 0
}
const stride: fixed64 = 0.125
tick {
  x = clamp(x + helm.dir.x * stride)
}

world ferry {
  rate 60
  seat pad
  Ferry(helm = pad)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

Run `puckc check out/ferry`. Look for `All checks passed.` and a summary of
what ran or came from the cache.

## Draw the ferry

Insert this before `world ferry`.

```puck
pass paint: graphics(screen, clear = (0.02, 0.12, 0.25, 1)) {
  vertex(i: vertex_index) -> position {
    (corner(i) * 0.2 + (shown(x), 0), 0, 1)
  }
  fragment -> color0 { (1, 0.65, 0.1, 1) }
  draw 3
}
```

Run `puckc run out/ferry --fresh`. **This replaces the previous ferry save.**
Push right to move the gold triangle across the water. Release to stop.
Close the window before adding the key. For [headless play](#without-a-screen-or-controller),
skip this run and keep building.

A **pass** draws part of a picture. `clear` paints blue water.
The numbers give red, green, blue and opacity, from zero to one.
`draw 3` asks for three points. For each point the **vertex** block
gets its number, 0, 1 or 2. `corner(i)` gives one corner of a triangle.
Shrink it, then add the ferry’s position. The last two numbers keep
depth and scale fixed. The **fragment** block colours the inside gold.

The centre is (0, 0). Right and down are positive. The edges are at
−1 and 1. For each picture, or **frame**, `shown(x)` blends the last
two positions without moving the ferry.

## Follow one tick

Read from `world ferry`. At `rate 60` the world takes 60 steps, or
**ticks**, a second. `Ferry(helm = pad)` puts one copy of the **module**
`Ferry` in the world. This **module instance** gets its **input** `helm`
from the player in **seat** `pad`. The budget limits memory.

The **state field** `x` holds the position, initially zero at midstream.
Its **declared range** `-0.75..=0.75` includes both banks. Without the
`=` in `..=`, the right bank would be out of reach.

`import Pads` lets us use [`Pads.Stick`](../src/std/pads.puck).
Its **member** `dir` gives the stick’s direction. Push halfway right
and `helm.dir.x` is about 0.5. Multiply by the
constant `stride` to move about 0.0625. From 0.7 that would overshoot.
`clamp` stops the ferry at 0.75 using the range on `x`.

The next line sees the new position. Untouched fields keep their values.

## Where does the ferry round?

`fixed64` is a **fixed-point number** with steps of 1/65,536. Storing
`x` rounds to the nearest step, ties to even.
Imagine a stride of one step. Two halves in one [formula](arithmetic.md#fixed-formulas)
move the ferry one step. Write `let half = stride / 2` first and `half`
rounds to zero. Now `half + half` won’t move the ferry.

For speeds below half a step per tick, [`Rates.step`](../src/std/rates.puck)
keeps the remainder for later ticks.

## Give the ferry a key

Save this as `out/ferry/keys.puck`.

```puck
module Keys
enum Place { hook aboard(u8) }
state { key: Place? }
begin { key = .hook }

export fn take(own: &State, boat: u8) -> bool {
  let place = own.key else { return false }
  match place {
    hook {
      own.key = .aboard(boat)
      return true
    }
    aboard(n) { return n == boat }
  }
}
```

`Place` is an **enum**, a list of possibilities. Each possibility is a
**variant**. The key can hang on the hook or ride aboard a boat.
The `aboard` variant carries a **payload**, the boat number.
Its type `u8` holds an integer from 0 to 255.

`Place?` makes the key an **optional value**. The `?` allows it to be missing.
It starts as `none`. `begin` puts it on the hook.

`export` lets a boat call `take`. Only `Keys` can move the key.
`own` refers to its state, so changing `own.key` moves the actual key.

- `let` names the key’s place. If the key is missing, `else` ends the
  request with `false`.
- Each **match arm** tells `match` what to do for one variant.
  The `hook` arm gives the first boat the key.
- In `aboard(n)`, `n` is the saved number. `==` asks whether the
  same boat is asking again.

Below `take`, write down what it promises. `stack(State)` gives fresh
state with the key on the hook. Whichever boat asks first gets the key, and
the second gets it only if it is the same boat.

```puck
every(first: u8, second: u8) {
  let own = stack(State)
  take(own = &own, boat = first)
  take(own = &own, boat = second) == (first == second)
}
```

Each line that is true or false must be true. `every` tries many boats, here
all 65,536 pairs. An `example` tells one story: boat 1 can ask twice, and
boat 2 must go without. Arguments are named, in the order that `take` lists them.

```puck
example {
  let own = stack(State)
  take(own = &own, boat = 1)
  take(own = &own, boat = 1)
  not take(own = &own, boat = 2)
}
```

In `ferry.puck`, add `input keys: Keys` below `input helm: Pads.Stick`.
This **owner input** names the module instance that owns the key. It
brings in the module `Keys` too, without an `import`.
Inside `state`, add `driving: bool = false` to remember the answer,
a `bool` (true or false). Replace the tick with

```puck
begin { driving = keys.take(boat = 1) }
tick {
  if not driving { return }
  x = clamp(x + helm.dir.x * stride)
}
```

Without the key, `return` ends the tick before the ferry moves.

In `world ferry`, replace `Ferry(helm = pad)` with

```puck
  Keys()
  Ferry(helm = pad, keys = Keys)
```

Put the owner first. Puck runs the `begin` blocks in this order, so
the key is on the hook when boat 1 asks. The ticks follow the same order.

Below the ferry’s tick, test one push to the right. Give `begin` the
key owner so the ferry can ask for the key.

```puck
example {
  let own = stack(State)
  let keys = stack(Keys.State)
  begin(own = &own, keys = &keys)
  tick(own = &own, helm = Pads.Stick(dir = (1, 0), buttons = 0))
  own.x == stride
}
```

Run `puckc check out/ferry` to try both tests. `puckc compose out/ferry --out out/crossing`
checks that the pieces fit and writes a **plan** for running the world.

## Change speed during a crossing

Run `puckc run out/ferry --fresh` so the new boat asks for the key.
Nudge the stick right and release it.

Leave the window open. Change `stride` from `0.125` to `0.25` and save.
Once the new plan is ready the same push moves the ferry twice as far.
Try spelling `helm` as `Helm` in the formula. The terminal shows the
mistake and the ferry keeps using the last good rule. Put `helm` back.

Close the window to save and stop. Run `puckc run out/ferry` to resume
from `out/run/ferry`. Only a new boat runs `begin`.
[Editing](lang.md#2-migration) this boat won’t make it ask again.

### Without a screen or controller

Set `stride` to `0.125`. Replace `helm.dir.x * stride` with `stride`
to sail right on every tick.

1. Run `puckc run out/ferry --fresh --ticks 2`. Look for
   `Keys.key.aboard = 1` and `Ferry.x = 0.25`.
2. Change `stride` to `0.25` and save. Run `puckc run out/ferry --ticks 2`.
   Two more steps take you to the bank at `Ferry.x = 0.75`.

With `--headless` the ferry sails at its usual pace and takes your edits without a window.
Ctrl+C saves, prints the state and stops.

Restore `helm.dir.x * stride` and start fresh to steer again.

## Many of them

A meadow has ninety-six beds of grass, and three rabbits that eat it.
Each step below is one save. Leave the window open and watch.

### An array and a loop

Save this as `out/meadow/meadow.puck` and run `puckc run out/meadow --fresh`.

```puck
module Meadow

const wide = 12
const count = 96

state {
  grass: [u8 in 0..=10; count]
  clock: u32 in 0..30 = 0
}

tick {
  clock = (clock + 1) % 30
  if clock != 0 { return }
  for i in 0..count {
    grass[i] = clamp(grass[i] + 1)
  }
}

fn spot(bed: u32) -> float32x2 {
  return (float32(bed % wide) * 0.15 - 0.82, float32(bed / wide) * 0.2 - 0.7)
}

pass ground: graphics(screen, clear = (0.1, 0.07, 0.05, 1)) {
  vertex(i: vertex_index, n: instance_index) -> (position, ink: float32x3) {
    let bed = u32(n)
    let green = float32(shown(grass[bed])) / 10
    ((corner(i) * 0.06 + spot(bed = bed), 0, 1), (0.2, 0.2 + green * 0.5, 0.1))
  }
  fragment(ink: float32x3) -> color0 { (ink, 1) }
  draw 3, instances = count
}

world meadow {
  rate 60
  Meadow()
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

`grass` is an **array** of 96 heights, all initially zero. `0..count`
excludes `count`, so `for` visits `grass[0]` through `grass[95]`.

`clock` counts ticks. `%` gives the remainder, so after 29 comes 0 and
the grass grows twice a second.

`instances = count` draws one triangle per bed. `spot` turns its number
`n` into a row and column. `float32(...)` converts integers for drawing.
The vertex block returns a pair, the position and a colour called `ink`.
The fragment block receives `ink` by name.

### Chance

Add `import Chance` below `module Meadow` and the line `random luck` above `state`.
Replace the line inside the loop with

```puck
    if Chance.chance(draw = next(luck), p = 0.5) { grass[i] = clamp(grass[i] + 1) }
```

`next(luck)` draws a random number from the **random source** `luck`.
[`Chance`](../src/std/chance.puck) gives each bed a 50% chance to grow.
Run `puckc ask Chance` to see the module’s exports in file order. Use
`puckc ask Chance.chance` for the function’s full documentation and callers.

If the grass is already full, start again with `puckc run out/meadow --fresh --dice 1`.
A source keeps no state. Each draw depends on the world, the tick and the draws of `luck` before it in that tick,
so starting twice this way grows the same grass.

### Rabbits

Put this **struct** above `state`. It keeps one rabbit’s bed and meal count together.

```puck
struct Rabbit { bed: u8 in 0..count  meals: u32 }
```

Add `rabbits: [Rabbit; 3]` inside `state` and this function above `tick`.

```puck
fn graze(rabbit: &Rabbit, grass: &[u8 in 0..=10; count], draw: u32) {
  if grass[rabbit.bed] >= 4 {
    grass[rabbit.bed] = 0
    rabbit.meals = sat(rabbit.meals + 1)
  }
  rabbit.bed = Chance.below(draw = draw, n = count)
}
```

`&` lets `graze` change the caller’s rabbit and grass. Only `begin` and
`tick` can draw, so the tick passes a draw for the next bed. `sat` stops
`meals` at the largest `u32`, where `wrap` would start again at zero.
`clamp` stops at the range that you declared.

`Chance.below` returns a `u32`, and `bed` is a `u8`. That is fine, since the
result is below 96: a whole number of any type goes into any place that it
is proved to fit.

End the tick with a second loop.

```puck
  for r in 0..3 { graze(rabbit = &rabbits[r], grass = &grass, draw = next(luck)) }
```

Below the pass `ground`, draw the rabbits on top of it.

```puck
pass fur: graphics(screen) {
  vertex(i: vertex_index, n: instance_index) -> position {
    (corner(i) * 0.03 + spot(bed = shown(rabbits[n].bed)), 0, 1)
  }
  fragment -> color0 { (0.9, 0.85, 0.8, 1) }
  draw 3, instances = 3
}
```

The meadow keeps its grass through each save. All three rabbits start in bed zero.
Try `puckc ask Chance` to see what else a draw can do.

## A map

A map is an array of rows. `[[u8; wide]; tall]` has `tall` rows of `wide`
cells, and `light[y][x]` is the cell `x` of row `y`. The cave below is drawn
as rows of text, one byte a cell, and its lamp shines round the walls. Save
it as `out/cave/cave.puck` and run `puckc run out/cave --fresh`.

```puck
module Cave

const wide = 16
const tall = 10
const rock: [[u8; wide]; tall] = [
  "................",
  "......####......",
  "......#.........",
  "......#..####...",
  "......#.....#...",
  "......#.....#...",
  "......####..#...",
  ".........#..#...",
  "......####..#...",
  "................",
]
const ways: [i32x2; 4] = [(1, 0), (-1, 0), (0, 1), (0, -1)]

state {
  light: [[u8; wide]; tall]
}

tick {
  let next = stack([[u8; wide]; tall])
  light[5][3] = 15
  for y in 0..tall {
    for x in 0..wide {
      var most = light[y][x]
      for way in 0..4 {
        let there = light[y + ways[way].y][x + ways[way].x] else 0
        most = max(most, there)
      }
      next[y][x] = if rock[y][x] == '#' then 0 else sat(most - 1)
    }
  }
  light = next
}

pass glow: graphics(screen, clear = (0, 0, 0, 1)) {
  vertex(i: vertex_index, n: instance_index) -> (position, ink: float32x3) {
    let x = u32(n) % wide
    let y = u32(n) / wide
    let at = (float32(x) * 0.12 - 0.9, float32(y) * 0.18 - 0.8)
    ((corner(i) * 0.08 + at, 0, 1), (1, 0.8, 0.4) * (float32(shown(light[y][x])) / 15))
  }
  fragment(ink: float32x3) -> color0 { (ink, 1) }
  draw 3, instances = wide * tall
}

world cave {
  rate 60
  Cave()
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

A cell at the edge has no neighbour beyond it. `else 0` gives the value for
a place outside the map, on any of its four sides. To skip such a place
instead, end the line with `else { continue }`.
An index below zero lies outside too.

`next` keeps the new light apart while the old is still being read, and
`light = next` copies the whole map at the end of the tick. `stack` makes room
for it that lasts one tick.

`most` changes as the loop goes, so it is a `var`, where a `let` keeps its
value. `if c then a else b` picks one of two values. `'#'` is the byte that
the drawing has for a wall.

Redraw `rock` while the cave runs. If a row is too short or too long, the
message points at the place. To let the player dig, keep the rock in the
state and start it from the drawing, `rock: [[u8; wide]; tall] = drawn`.

Inside `if x + 1 < wide { ... }` the cell `light[y][x + 1]` needs no `else`.
