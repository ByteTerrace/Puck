# Move a ferry

Push right to cross the river, left to return and let go to stop.
You’ll draw the ferry, give it an ignition key and change its speed
mid-crossing. You can also [play without a controller](#without-a-screen-or-controller).

## Set up

Run the [Release build](../README.md#build-and-laws) once. Open a terminal
in `experimental/vNext`. Give the program that checks and runs your world
a short name for this session. In PowerShell use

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

Run `puckc check out/ferry`. Silence means it passed. Try spelling `helm`
as `Helm` in the formula. Check again, find the mistake by its line and
column, then put it back.

Start at `world ferry`. This world takes 60 steps a second. Each step is
a **tick**. A **seat** is a place for a player. `Ferry(helm = pad)` puts
one copy of the **module** named `Ferry` in the world and feeds that
player’s commands to its input `helm`. The budget limits memory.

Run `puckc compose out/ferry --out out/crossing` to check that the pieces
fit and write a **plan**, the instructions for running the world.

## Follow one tick

**State** is what the world remembers. The ferry starts halfway across,
at `x = 0`. Its range includes both banks. Without the `=` in `..=`, the
right bank would be out of reach.

`import Pads` lets us use [`Pads.Stick`](../src/std/pads.puck).
Push the stick halfway right and `helm.dir.x` is about 0.5. Multiply by
`stride` to move about 0.0625. At 0.7 that would take you past the bank.
`clamp` uses the limits on `x` to stop you at 0.75.

Read the right side of `=` first. The next line sees the new position.
Anything you leave alone keeps its value.

## Where does the ferry round?

`fixed64` measures distance in steps of 1/65,536. Saving `x` rounds it
to the nearest step. Halfway between steps, Puck picks the even one.

Imagine a stride of one step. Two halves added in one formula move
the ferry one step. Write `let half = stride / 2` first and the name
`half` holds zero. Now `half + half` won’t move the ferry at all.
Keep the [formula](arithmetic.md#fixed-formulas) together until you
want that rounding.

Every tick rounds again. With `x = x + speed / 60` nobody sees that at
walking speed, but a tide that rises 0.0004 a second never moves: each
tick adds less than half a step. What is slow and must add up, such as
a clock, growth or an orbit, goes by
[`Rates.step`](../src/std/rates.puck), which keeps the rest for later
ticks. Import `Rates`, put `rise: Rates.Rate` in state, then write
`rise = Rates.step(rate = rise, per_second = 0.0004, hz = 60)` and
`tide = tide + rise.step`.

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

A **pass** is one drawing job. Start with blue water. The four numbers
give red, green, blue and opacity, from zero to one. `draw 3` asks for
three points. For each point the **vertex** block gets its number, 0, 1
or 2. `corner(i)` gives one corner of a triangle. Shrink it, then add
the ferry’s position to every corner. The last two numbers keep the
depth and scale fixed. The **fragment** block colours the inside gold.

The centre is (0, 0). Right and down are positive. The edges are at
−1 and 1. For a picture between ticks, `shown(x)` blends the last two
positions. Drawing leaves the next tick’s starting point alone.

## Give the ferry a key

Give the ferry the only ignition key on the dock.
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

Below `take` write what you expect of it. `puckc check` plays it through.

```puck
example {
  let own = stack(State)
  take(own = &own, boat = 1)
  take(own = &own, boat = 1)
  not take(own = &own, boat = 2)
}
```

`stack(State)` makes a `Keys` to try things on, with its key on the hook.
Each line has to be true, so boat 2 must go without.

`Place` lists every place a key can be. This list is called an **enum**.
On the hook, the key needs no more information. Aboard, it carries
the boat’s number, a `u8` (0 to 255). The question mark in `Place?`
means the key itself can be missing. It starts missing (`none`) until
`begin` puts it on the hook.

`export` lets a boat ask for the key. Only `Keys` can move it.
`own` refers to its state, so changing `own.key` moves the actual key.

- If the key is missing, `else` ends the request with `false`.
- Otherwise `let` gives its place a name. `match` runs the lines for
  that place. The first boat takes the key off the hook.
- Once aboard, `aboard(n)` gives us the number we saved. `==` asks
  whether the same boat is asking again.

In `ferry.puck`, add `input keys: Keys` below `input helm: Pads.Stick`
and `driving: bool = false` inside `state`. Replace the tick with

```puck
begin { driving = keys.take(boat = 1) }
tick {
  if not driving { return }
  x = clamp(x + helm.dir.x * stride)
}
```

The ferry remembers the answer, a `bool` (true or false). Without the
key, `return` ends the tick before the ferry moves.

In `world ferry`, replace `Ferry(helm = pad)` with

```puck
  Keys()
  Ferry(helm = pad, keys = Keys)
```

Put the owner first. Puck runs the `begin` blocks down this list, so
the key is on the hook when boat 1 asks. Then it runs the `tick` blocks
in the same order. Check and compose again.

An example can also push the stick. Put this below the ferry’s tick.

```puck
example {
  let own = stack(State)
  let keys = stack(Keys.State)
  begin(own = &own, keys = &keys)
  tick(own = &own, helm = Pads.Stick(dir = (1, 0), buttons = 0))
  own.x == 0.125
}
```

## Change speed during a crossing

Use `puckc run out/ferry --fresh` for a new game. This replaces the
previous ferry save. `run` says which dice a world began with, as in
`dice 4f291538`. With `--fresh --dice 4f291538` it begins with them again, so
a game that went wrong can be played from its beginning once more. Nudge the stick right and release it.
Leave the window open. Change `stride` from `0.125` to `0.25` and save.
Once the new plan is ready the same push moves the ferry twice as far.
Try `Helm` again. The terminal shows the mistake and the ferry keeps
using the last good rule. Put `helm` back.

Close the window to save and stop. Run `puckc run out/ferry` to resume
from `out/run/ferry`. Only a new boat gets to run `begin`.
[Editing](lang.md#2-migration) an existing boat won’t make it ask again.

### Without a screen or controller

Set `stride` to `0.125`. Replace `helm.dir.x * stride` with `stride`
to sail right on every tick.

1. Run `puckc run out/ferry --fresh --ticks 2`. Look for
   `Keys.key.aboard = 1` and `Ferry.x = 0.25`.
2. Change `stride` to `0.25` and save. Run `puckc run out/ferry --ticks 2`.
   Two more steps take you to the bank at `Ferry.x = 0.75`.

Try step 1 without the `begin` in `keys.puck`. With no key the ferry
stays at zero. Restore that line and `helm.dir.x * stride`, then start fresh to steer again.
