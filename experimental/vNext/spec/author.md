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
import Gamepads
input helm: Gamepads.Gamepad
state {
  x: fixed64 in -0.75..=0.75 = 0
}
const stride: fixed64 = 0.125
tick {
  x = clamp(x + helm.left_stick.x * stride)
}

world ferry {
  rate 60
  seat pad
  Ferry(helm = pad)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

Run `puckc check out/ferry`. Look for `All checks passed.` and a summary of
what ran or came from the cache. The line also names the file, since it holds
no `property` and no `example`.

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
gets its number, 0, 1 or 2. `corner(i)` returns one corner of a triangle.
Shrink it, then add the ferry’s position. The last two numbers keep
depth and scale fixed. The **fragment** block colours the inside gold.

The centre is (0, 0). Right and down are positive. The edges are at
−1 and 1. For each picture, or **frame**, `shown(x)` blends the last
two positions without moving the ferry.

## Follow one tick

Read from `world ferry`. At `rate 60` the world takes 60 steps, or
**ticks**, a second. `Ferry(helm = pad)` puts one **module instance** of
`Ferry` in the world. It reads its **input** `helm` from the player in
**seat** `pad`. The budget limits memory.

The **state field** `x` holds the position, initially zero at midstream.
Its **declared range** `-0.75..=0.75` includes both banks. Without the
`=` in `..=`, the right bank would be out of reach.

`import Gamepads` lets us use [`Gamepads.Gamepad`](../src/std/gamepads.puck).
Its **member** `left_stick` holds the stick’s direction. Push halfway right
and `helm.left_stick.x` is about 0.5. Multiply by `stride` to move about 0.0625.
From 0.7 that would overshoot. `clamp` stops the ferry at 0.75 using
the range on `x`.

The next line sees the new position. Untouched fields keep their values.

## Where does the ferry round?

`fixed64` is a **fixed-point number** with steps of 1/65,536. Storing
`x` rounds to the nearest step, ties to even.
Imagine a stride of one step. Two halves in one [formula](arithmetic.md#fixed-formulas)
move the ferry one step. Write `let half = stride / 2` first and `half`
rounds to zero. Now `half + half` won’t move the ferry.

For speeds below half a step per tick, [`Rates.step`](../src/std/maths/rates.puck)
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

`Place` is an **enum**, a list of **variants**. The key hangs on the hook
or rides aboard a boat with a `u8` **payload** (0 to 255).
`Place?` is an **optional value** starting at `none`; `begin` puts it on the hook.

`export` lets a boat call `take`. Only `Keys` can move the key.
`own` refers to its state, so changing `own.key` moves the actual key.
If the key is missing, `else` returns `false`. Each **match arm** handles
one variant: `hook` hands the key to the first boat, and `aboard(n)` checks
whether the same boat is asking again.

Below `take`, write what it promises. `stack(State)` makes fresh state
with the key on the hook. `property` tests all 65,536 pairs of boats, and
`example` checks one sequence. Arguments are named in parameter order.
`puckc plant out/ferry` then plants one simple mistake at a time in `take`
and tells each that neither block notices.

```puck
property(first: u8, second: u8) {
  let own = stack(State)
  take(own = &own, boat = first)
  take(own = &own, boat = second) == (first == second)
}

example {
  let own = stack(State)
  take(own = &own, boat = 1)
  take(own = &own, boat = 1)
  not take(own = &own, boat = 2)
}
```

In `ferry.puck`, add `input keys: Keys` below `input helm: Gamepads.Gamepad`.
This **owner input** names the module instance that owns the key and brings
in `Keys` without an `import`. Inside `state`, add `driving: bool = false`
and `trips: u32 = 0`.

## Wait at the landing stage

Rather than counting ticks by hand with a clock field, write a **script**
that waits. Above `begin`, add:

```puck
script crossing() {
  wait 2 seconds
  wait until x >= 0.75
  trips = sat(trips + 1)
}
```

`wait 2 seconds` pauses for 120 ticks at `rate 60`. `wait until x >= 0.75`
checks the condition starting on the next tick and resumes once it holds.
When a run ends, `puckc run` names each script that has waited at a
`wait until` for 600 ticks or more.
A script’s wait tick and saved locals are part of the state. Any local read
after a `wait` must declare its type.

A part of a script that something can end stands in `until`. This form of
`crossing` gives a crossing up that takes more than 30 seconds, and puts
the ferry back at midstream:

```puck
script crossing() {
  until 30 seconds {
    wait 2 seconds
    wait until x >= 0.75
    trips = sat(trips + 1)
  } else {
    x = 0
  }
}
```

When the time is over, the script leaves the block from wherever it waits
and runs the `else` in that tick. A block that ends by itself skips the
`else`. `until c { ... }` ends the same way [when `c` holds](lang.md#scripts).
The runs below keep the first form.

Replace `begin` and `tick` with:

```puck
begin {
  driving = keys.take(boat = 1)
  crossing()
}
tick {
  if not driving { return }
  x = clamp(x + helm.left_stick.x * stride)
}

example {
  let ferry = stack(State)
  let keys = stack(Keys.State)
  begin(own = &ferry, keys = &keys)
  ferry.crossing.running
  tick(own = &ferry, helm = Gamepads.Gamepad(left_stick = (1, 0), buttons = 0))
  ferry.x == stride
}
```

`crossing()` starts the script after `tick` runs. `ferry.crossing.running`
checks whether it is active, and `ferry.crossing.ticks_left` returns remaining
ticks. Only a `script` may `wait`, and it cannot start or stop itself.

In `world ferry`, replace `Ferry(helm = pad)` with:

```puck
  Keys()
  Ferry(helm = pad, keys = Keys)
```

Put `Keys()` first so its `begin` hangs the key before boat 1 asks.
Run `puckc check out/ferry` and `puckc compose out/ferry --out out/crossing`.

## Change speed during a crossing

Run `puckc run out/ferry --fresh`. Nudge the stick right, leave the window
open, change `stride` from `0.125` to `0.25`, and save. Once the new plan
is ready the same push moves the ferry twice as far. Try spelling `helm`
as `Helm`: the terminal reports the error and the ferry keeps running the
last valid rule. Put `helm` back.

Close the window to save and stop. Run `puckc run out/ferry` to resume.
Only a new boat runs `begin`. [Editing](lang.md#2-migration) does not
make it ask for the key again.

### Without a screen or controller

Replace `helm.left_stick.x * stride` with `stride` in `tick` (and drop `helm = ...`
from the `example`) so the ferry sails right on every tick.

1. Run `puckc run out/ferry --fresh --ticks 2`. It prints:

```text
Keys.key = aboard
Keys.key.aboard = 1
Ferry.x = 0.25
Ferry.driving = true
Ferry.trips = 0
Ferry.crossing.due = 121
Ferry.crossing.at = seconds_1_of_1
```

2. While `crossing` is waiting for tick 121, change `stride` to `0.25` and
   change `wait 2 seconds` to `wait 3 seconds`. Save, then run
   `puckc run out/ferry --ticks 2`:

```text
Keys.key = aboard
Keys.key.aboard = 1
Ferry.x = 0.75
Ferry.driving = true
Ferry.trips = 0
Ferry.crossing.due = 121
Ferry.crossing.at = seconds_1_of_1
```

Two more steps reach the bank at `Ferry.x = 0.75`, and the wait that had
already begun keeps `Ferry.crossing.due = 121`. With `--headless` the ferry
sails at its usual pace and watches edits without a window; Ctrl+C saves
and stops.

### Ask why a number changed

To trace why `Ferry.x` reached `0.25` after tick 2, run `puckc why` from
the start with `--seed 0` (without `--seed`, it stops at the save):

```powershell
puckc why out/ferry Ferry.x --tick 2 --seed 0
```

```text
Ferry.x = 0.25 after tick 2 (last written at tick 2)
  ferry.puck:24  x = clamp(x + stride)  Ferry.x = 0.25 (raw 16384) (was 0.125 (raw 8192), tick 2)
    Ferry.x was 0.125 (raw 8192) from tick 1
    ferry.puck:23  if not driving { return }  was false
      Ferry.driving was true from tick 1
  ferry.puck:24  x = clamp(x + stride)  Ferry.x = 0.125 (raw 8192) (was 0 (raw 0), tick 1)
    Ferry.x was 0 (raw 0) at the start
    ferry.puck:23  if not driving { return }  was false
      ferry.puck:19  driving = keys.take(boat = 1)  Ferry.driving = true (was false, tick 1)
        ferry.puck:19  driving = keys.take(boat = 1)  Keys.take returned true
          keys.puck:11  return true  = true
            keys.puck:8  match place {  0 == 0 was true
            keys.puck:7  let place = own.key else { return false }  = 0
            keys.puck:4  begin { key = .hook }  Keys.key (tag) = 1 (was 0, tick 1)
            keys.puck:7  let place = own.key else { return false }  1 != 0 was true
  ferry.puck:19  driving = keys.take(boat = 1)  Ferry.driving = true (was false, tick 1) (shown above)
```

Restore `helm.left_stick.x * stride` and start fresh to steer again.

### Mend a world that stopped

A counted `for` loop ends by itself. A `while` loop states its limit with `bound`. If it needs more iterations in some tick, that tick does not count: the world stops with the state
after the tick before it, and is saved. Other worlds of the same run go on. Put this into `out/yard/yard.puck`:

```puck
module Yard
state { waiting: u32 = 0 }
tick {
  waiting = wrap(waiting + 1)
  var served: u32 = 0
  while served < waiting bound 9 { served = wrap(served + 1) }
}

world yard {
  rate 60
  Yard()
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

Run `puckc run out/yard --headless`:

```text
World `yard` stopped after tick 9. Tick 10 did not end: a loop in `Yard.tick` needs more iterations than its `bound` allows.
  yard.puck:6  while served < waiting bound 9 { served = wrap(served + 1) }      served = 9, waiting = 10
Save a change, and `yard` goes on from tick 9.
```

Change `bound 9` to `bound 1000` and save. The world goes on with tick 10. After the run has ended, `puckc why out/yard` tells the same again, as long
as the sources are those that stopped.

## Many of them

A meadow has ninety-six beds of grass, and rabbits that come and go.
A loop whose iterations do not touch each other runs across several cores
by itself.

### An array, a loop, and chance

Save this as `out/meadow/meadow.puck` and run `puckc run out/meadow --fresh --seed 1`.

```puck
module Meadow
import Chance

const wide = 12
const count = 96

random luck

state {
  grass: [u8 in 0..=10; count]
  clock: u32 in 0..30 = 0
}

tick {
  clock = (clock + 1) % 30
  if clock != 0 { return }
  for i in 0..count {
    if Chance.bernoulli(draw = next_random(luck), probability = 0.5) { grass[i] = clamp(grass[i] + 1) }
  }
}

fn spot(bed: u32) -> float32x2 {
  return ((bed % wide) * 0.15 - 0.82, float32(bed / wide) * 0.2 - 0.7)
}

pass ground: graphics(screen, clear = (0.1, 0.07, 0.05, 1)) {
  vertex(i: vertex_index, n: instance_index) -> (position, ink: float32x3) {
    let green = shown(grass[n]) / 10.0
    ((corner(i) * 0.06 + spot(bed = n), 0, 1), (0.2, 0.2 + green * 0.5, 0.1))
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

`grass` is an **array** of 96 heights, initially zero. `0..count` excludes
`count`, so `for` visits `grass[0]` through `grass[95]`. `clock` triggers
growth twice a second. `next_random(luck)` draws from the **random source** `luck`,
which holds no state and depends only on the world, tick, and earlier draws.
Starting again with `--fresh --seed 1` grows the exact same grass.

`instances = count` draws one triangle per bed. Dividing two integers
drops the remainder, so `float32(bed / wide)` makes the row explicit.
`puckc ask Chance` lists exports in file order.

### Rabbits

Rabbits are born and leave, so keep them in a **population** instead of a
fixed array. Add `import Lists` below `import Chance`, and put these lines
above `random luck`:

```puck
const room = 200

struct Rabbit { bed: u8 in 0..count meals: u32 }
```

In `state`, add:

```puck
  rabbits: [Rabbit; ..=room]
  watched: rabbits.Id
  best_meals: u32 = 0
```

`[Rabbit; ..=room]` holds up to 200 rabbits and starts empty. `rabbits.Id`
is the type of one rabbit’s permanent name.

### State a rule with `where`

Before writing `graze`, add a helper for eating grass below `state`:

```puck
fn eat(grass: u8 in 0..=10, bite: u8) -> u8 in 0..=10 {
  return grass - bite
}
```

`puckc check out/meadow` refuses it:

```text
out/meadow/meadow.puck:22:10: error R001: Cannot prove that `grass - bite` is nonnegative
   22 |   return grass - bite
      |          ^^^^^^^^^^^^
  note: The inferred difference is `-255..=10`. `u8` starts at `0`.
```

Rather than checking `bite <= grass` twice, promise it in the header with `where`:

```puck
fn eat(grass: u8 in 0..=10, bite: u8) -> u8 in 0..=10 where bite <= grass {
  return grass - bite
}
```

Now the checker knows `grass - bite` cannot go below zero inside `eat`, and
checks `bite <= grass` at every call site. A struct states such a
[fact](lang.md#facts) of its own members after its `}`, as in
`struct Span { low: i32 = 0 high: i32 = 0 } where low <= high`, and keeps it
in `state` and in an input. A script’s header takes a `where` too.

A module states what always holds between the fields of its state after
the `}` of `state`. A larder that counts its carrots says that none is lost:

```puck
module Larder
state {
  ground: u32 in 0..=40 = 40
  eaten: u32 in 0..=40 = 0
} where ground + eaten == 40

export fn pick(own: &State, n: u32 in 0..=40) -> bool {
  if n > own.ground { return false }
  own.ground = own.ground - n
  own.eaten = own.eaten + n
  return true
}
```

The checker knows `ground + eaten == 40` where `pick` begins and proves it
at each `return`. Between the two writes it does not hold, and need not.
Leave out the second write and the check refuses `return true` with
``R021: Cannot prove `ground + eaten == 40` of the state at this `return` ``.

### Grazing and picking the best-fed rabbit

Put `graze` and `begin` below `eat`:

```puck
fn graze(rabbit: &Rabbit, grass: &[u8 in 0..=10; count], draw: u32) {
  if grass[rabbit.bed] >= 4 {
    grass[rabbit.bed] = eat(grass = grass[rabbit.bed], bite = 4)
    rabbit.meals = sat(rabbit.meals + 1)
  }
  rabbit.bed = Chance.below(draw = draw, n = count)
}

begin {
  let first = rabbits.add(Rabbit(bed = 0, meals = 0)) else { return }
  watched = first
  rabbits.add(Rabbit(bed = 1, meals = 0))
  rabbits.add(Rabbit(bed = 2, meals = 0))
}
```

`&` lets `graze` change the caller’s rabbit and grass. `sat` stops `meals`
at the largest `u32`, where `wrap` returns to zero. `Chance.below` returns
a `u32` below 96, which fits `bed: u8`. `rabbits.add` returns `rabbits.Id?`
(`none` when full). A [script with a first parameter `rabbit: &Rabbit`](lang.md#scripts)
runs once for each rabbit that starts it, as `rabbits[id].nap()`.

Replace `tick` with:

```puck
tick {
  clock = (clock + 1) % 30
  if clock == 0 {
    for i in 0..count {
      if Chance.bernoulli(draw = next_random(luck), probability = 0.5) { grass[i] = clamp(grass[i] + 1) }
    }
  }
  for (id, rabbit) in &rabbits {
    graze(rabbit = &rabbit, grass = &grass, draw = next_random(luck))
    if rabbit.meals >= 3 { rabbits.remove(id) }
  }
  let seen = stack([Rabbit; room])
  var n: u32 in 0..=room = 0
  for rabbit in rabbits {
    if n < room {
      seen[n] = rabbit
      n += 1
    }
  }
  if let top = Lists.min_where(items = seen[0..n], predicate = (it) { it.meals > 0 }, less = (a, b) { a.meals > b.meals }) {
    best_meals = top.meals
  }
}
```

`for (id, rabbit) in &rabbits` walks only living rabbits. Calling
`rabbits.remove(id)` ends that rabbit’s life and invalidates `id` for good,
even if a later `add` reuses the same slot:

```puck
example {
  let own = stack(State)
  begin(own = &own)
  let gone = own.watched
  own.rabbits.remove(gone)
  let other = own.rabbits.add(Rabbit(bed = 5, meals = 0)) else { return false }
  other.place == gone.place and own.rabbits[gone] == none and own.rabbits[other] != none
}
```

To pick the best-fed rabbit, we hand two rules to
[`Lists.min_where`](../src/std/collections/lists.puck): `predicate` chooses which rabbits
qualify, and `less` orders them. Their blocks exist at compile time, so
they carry no runtime overhead. You could pick the nearest or oldest rabbit
the same way by changing `less`.

Where one number answers, a [query](lang.md#queries) asks a loop for it in
one line. This line gives `best_meals` the same number as the lines of
`tick` from `let seen` on:

```puck
  if let most = max(for rabbit in rabbits where rabbit.meals > 0 { rabbit.meals }) { best_meals = most }
```

`max` and `min` give an optional value, `none` when the `where` picks no
rabbit. `count(for rabbit in rabbits where rabbit.meals > 0)` counts them,
`sum` adds up, and `any` and `all` ask whether, over a population or a
range: `all(for i in 0..count { grass[i] == 10 })`.

A loop and a query also walk an array or a view by its elements, where they
only read them. `all(for bed in grass { bed == 10 })` asks the same without
an index, and `count(for bed in grass[0..wide] where bed >= 4)` counts the
beds of the first row that a rabbit can graze. To change an element, count
and write `grass[i]`, as the loop that grows the grass does.

Below `pass ground`, draw living rabbits with `if let rabbit = shown(rabbits[n])`:

```puck
pass fur: graphics(screen) {
  vertex(i: vertex_index, n: instance_index) -> position {
    var at: float32x2 = (2, 2)
    if let rabbit = shown(rabbits[n]) { at = spot(bed = rabbit.bed) }
    (corner(i) * 0.03 + at, 0, 1)
  }
  fragment -> color0 { (0.9, 0.85, 0.8, 1) }
  draw 3, instances = room
}
```

Run `puckc run out/meadow --fresh --seed 1 --ticks 180`:

```text
Meadow.rabbits.count = 2
Meadow.rabbits[0].bed = 29
Meadow.rabbits[0].meals = 2
Meadow.rabbits[1].bed = 25
Meadow.rabbits[1].meals = 2
Meadow.watched = rabbits[0], generation 1
Meadow.best_meals = 2
```

By tick 300 (`puckc run out/meadow --fresh --seed 1 --ticks 300`), all three
have eaten three meals and left:

```text
Meadow.rabbits.count = 0
Meadow.watched = rabbits[0], generation 1
Meadow.best_meals = 2
```

## A map

A map is an array of rows. `[[u8; wide]; tall]` has `tall` rows of `wide`
cells, and `light[y][x]` is cell `x` of row `y`. Save this as
`out/cave/cave.puck` and run `puckc run out/cave --fresh`.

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
    let x = n % wide
    let y = n / wide
    let at = (x * 0.12 - 0.9, y * 0.18 - 0.8)
    ((corner(i) * 0.08 + at, 0, 1), (1, 0.8, 0.4) * (shown(light[y][x]) / 15.0))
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

At an edge, `else 0` supplies a value for any cell outside the map (an index
below zero counts as outside too). `stack` allocates `next` for one tick so
reads see the old light until `light = next`. `var` allows mutation; `let`
keeps its value. `'#'` is the byte for a wall. To let the player dig, move
`rock` into `state` and initialize it from `drawn`. Inside
`if x + 1 < wide { ... }`, `light[y][x + 1]` needs no `else`.

A table may leave its count to its list: with `const ways: [i32x2] = [...]`,
`length(ways)` is 4. A constant also holds text, as in
`const greeting = "hello"`, and `w == greeting` compares two views byte by
byte. An `example` may follow a constant.

## What else there is

- A function may call itself if its header says how deep:
  [`depth N`, `bound N`, or a depth that is a formula](lang.md#functions-that-call-themselves).
- [`u256` and `i256`](lang.md#integers-of-256-bits) hold the whole product of two `u128`.
- A struct in `state` can hold a [population](lang.md#populations) of its own,
  as in `camps[3].army`.
- `puckc uses out/meadow` plays the world and ranks its functions,
  constants and tables by how often all uses of each run in a tick.
  `puckc uses numbers` ranks the whole numbers as they are written, with the
  form that the machine code gives them, and `puckc uses pieces` the small
  computations that take the most cycles
  ([what a program uses](../bootstrap/Compiler/README.md#what-a-program-uses)).
- `puckc find "max(x, y) - min(x, y)" out/meadow` lists each place whose code is
  that expression, how often it runs, what it costs and the machine code that
  it becomes. The letters `a` to `k` stand for constants, the others for any
  values.
- `puckc ask Module.function --code out/meadow` lists the machine code of a
  function of your own program, and names the constant that a number in it
  is worth ([puckc](../bootstrap/Compiler/README.md#puckc)).
