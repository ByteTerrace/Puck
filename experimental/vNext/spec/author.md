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

Run `puckc check out/ferry`. Silence means it passed.

Read from `world ferry`. The world takes 60 steps a second. Each step is a
**tick**. A **seat** is a place for a player. The **module** `Ferry` describes
how a boat works. `Ferry(helm = pad)` puts one copy, a **module instance**,
in the world. Its **input** `helm` receives commands from the player in
seat `pad`. The budget limits memory.

Run `puckc compose out/ferry --out out/crossing`. This checks that the
pieces fit and writes a **plan**, the instructions for running the world.

## Follow one tick

**State** is what the ferry remembers. Its first **state field**, `x`,
holds the position. The ferry starts midway across at zero. The
**declared range** `-0.75..=0.75` includes both banks. Without the
`=` in `..=`, the right bank would be out of reach.

`import Pads` lets us use [`Pads.Stick`](../src/std/pads.puck).
Its **member** `dir` gives the stick’s direction. Push halfway right
and `helm.dir.x` is about 0.5. Multiply by the
constant `stride` to move about 0.0625. From 0.7 that would overshoot.
`clamp` stops the ferry at 0.75 using the range on `x`.

Read the right side of `=` first. The next line sees the new position.
Anything you leave alone keeps its value.

## Where does the ferry round?

`fixed64` is a **fixed-point number**. Its steps are 1/65,536 apart.
Saving `x` rounds to the nearest step. Halfway between steps, Puck
picks the even one.

Imagine a stride of one step. Two halves added in one
[formula](arithmetic.md#fixed-formulas) move the ferry one step.
Write `let half = stride / 2` first and `half` holds zero.
Now `half + half` won’t move the ferry.

At 60 ticks a second, a speed of 0.0004 gives less than half a step
per tick. For slow motion, [`Rates.step`](../src/std/rates.puck)
keeps the remainder for later ticks.

## Draw the ferry

Insert this before `world ferry` and check and compose again.

```puck
pass paint: graphics(screen, clear = (0.02, 0.12, 0.25, 1)) {
  vertex(i: vertex_index) -> position {
    (corner(i) * 0.2 + (shown(x), 0), 0, 1)
  }
  fragment -> color0 { (1, 0.65, 0.1, 1) }
  draw 3
}
```

A **pass** draws part of a picture. `clear` paints blue water.
The numbers give red, green, blue and opacity, from zero to one.
`draw 3` asks for three points. For each point the **vertex** block
gets its number, 0, 1 or 2. `corner(i)` gives one corner of a triangle.
Shrink it, then add the ferry’s position. The last two numbers keep
depth and scale fixed. The **fragment** block colours the inside gold.

The centre is (0, 0). Right and down are positive. The edges are at
−1 and 1. To draw a **frame**, one picture between ticks, `shown(x)`
blends the last two positions without moving the ferry.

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

Below `take`, add a test. `stack(State)` gives it fresh state with the
key on the hook. Boat 1 can ask twice. Boat 2 must go without.

```puck
example {
  let own = stack(State)
  take(own = &own, boat = 1)
  take(own = &own, boat = 1)
  not take(own = &own, boat = 2)
}
```

In `ferry.puck`, add `input keys: Keys` below `input helm: Pads.Stick`.
This **owner input** names the module instance that owns the key.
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

Run `puckc check out/ferry` to try both tests. Compose again.

## Change speed during a crossing

Run `puckc run out/ferry --fresh` for a new game. **This replaces the
previous ferry save.** Nudge the stick right and release it.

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

Restore `helm.dir.x * stride` and start fresh to steer again.
