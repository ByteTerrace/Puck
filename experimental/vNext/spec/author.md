# Move a ferry

A world is a place with its own memory and a clock. Ours has a ferry on a
straight river. Push right to cross, left to return and let go to stop.
We’ll draw the ferry, give it an ignition key and change its speed mid-crossing.

## Set up

Use the [Release build](../README.md#build-and-laws). Then open a terminal
in `experimental/vNext`. In this guide `puckc` means the program that reads
your text and checks it. In PowerShell give it a short name for this session.

```powershell
function puckc { dotnet bootstrap/Compiler/bin/Release/net11.0/puckc.dll @args }
```

In a Linux shell use `puckc() { dotnet bootstrap/Compiler/bin/Release/net11.0/puckc.dll "$@"; }`.
Make a folder called `out/ferry` here. Keep it separate from the other worlds.

## Give the ferry a position

Save this in `out/ferry/ferry.puck` as plain UTF-8 text.

```puck
module Ferry
import Pads
input helm: Pads.Stick
state {
  x: fixed64 in -0.75..=0.75 = 0
}
const stride: fixed64 = 0.125
tick {
  x = clamp(x + helm.dir.x * stride, -0.75, 0.75)
}

world ferry {
  rate 60
  seat pad
  Ferry(helm = pad)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

Run `puckc check out/ferry`. No message means it passed. Try spelling
`helm` as `Helm` in the formula. Check again, find the mistake by its
line and column, then put it back.

Read the file from the bottom up. The world sets the clock to 60 steps a
second. Each step is a **tick**. A **seat** is a place for a player’s
commands. `Pads.Stick` is what one gamepad gives: `dir`, how far its stick
is pushed right and down, and its buttons.
`Ferry` is a **module**, a named piece of the world. The line
`Ferry(helm = pad)` puts one ferry in the world and feeds the player’s
commands to the input called `helm`.

The budget sets limits on memory. Run
`puckc compose out/ferry --out out/crossing` to check that the pieces fit
and write the instructions for running the world, called a **plan**.

## Follow one tick

**State** is what the world remembers. The first time the ferry appears,
`x` starts at zero, halfway across. The two banks are at −0.75 and 0.75.
`stride` is a constant, the distance a full push moves the ferry in one tick.

Read the right side of the assignment first. With the stick halfway right,
`helm.dir.x` is about 0.5. Multiply by 0.125 to get about 0.0625, add the
current position, then keep the answer between the banks with `clamp`.
The `=` puts that answer in `x`. The next line would see the new value.
Any field you leave alone keeps its value.

At 0.7 a full push right would take you past the bank. The ferry stops
at 0.75. Push left next and you’re at 0.625.

## Where does the ferry round?

`fixed64` measures distance in steps of 1/65,536. The range
`in -0.75..=0.75` promises that the answer fits between the banks,
including both ends. Without the equals sign the right bank is outside.

Inside a sum or product, only giving a value a name rounds it. Imagine
a stride of one step. Two halves added together in one formula move the
ferry one step. Write `let half = stride / 2` first and you get zero.
Halfway between steps, Puck picks the even one. Now `half + half` won’t
move the ferry at all.

Saving `x` rounds it too. Keep a calculation together until you want
that rounding. See [fixed formulas](arithmetic.md#fixed-formulas) for the
other places a number must fit, including when you pass it to a function.

## Draw the ferry

Insert this before `world ferry` and run the same check and compose commands.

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
the ferry’s position to every corner. The last two numbers keep this
flat picture at one depth and its original scale. The **fragment** block
colours the inside gold.

The centre of the screen is (0, 0). Right and down are positive. The
edges are at −1 and 1. A picture can fall between ticks, so `shown(x)`
reads the position for that picture, blending the last two positions.
The graphics card can use approximate numbers called floats here.
Drawing never changes where the next tick starts.

## Give the ferry a key

Suppose two boats share one ignition key. Who gets it? Put one module
in charge of the key. Save this as `out/ferry/keys.puck`.

```puck
module Keys
state { available: bool = false }
begin { available = true }
export fn take(own: &State) -> bool {
  if not own.available { return false }
  own.available = false
  return true
}
```

`begin` puts the key on its hook once, before the first tick.
`export` lets other modules ask for it. Only `Keys` can change its own
state. The function `take` gets that state as `own` and answers with
a `bool`, either true or false. The first caller gets the key.

In `ferry.puck`, put `input keys: Keys` below `input helm: Pads.Stick`.
Add `driving: bool = false` inside `state`. Replace the tick with
these two blocks.

```puck
begin { driving = keys.take() }
tick {
  if not driving { return }
  let heading = unit_vector(helm.dir)
  x = clamp(x + heading.x * stride, -0.75, 0.75)
}
```

The ferry asks once and remembers the answer. Without the key,
`return` ends the tick before the ferry can move.

We’ve also changed the steering. The tick takes `helm.dir` whole now, both
pushes at once. `unit_vector` keeps their direction and gives it length
one. Even a light push straight right now moves a full stride. A diagonal
push uses just the horizontal part, `heading.x`. Let go and both parts
are zero, so the ferry stops.

In `world ferry`, replace `Ferry(helm = pad)` with these lines.

```puck
  Keys()
  Ferry(helm = pad, keys = Keys)
```

Order matters. Puck runs both `begin` blocks from top to bottom, so the
key is on the hook when the ferry asks. Each tick follows the same order.
Check and compose the folder again. Try `puckc ask Keys.take out/ferry`
to see who asks for the key.

## Change speed during a crossing

Use `puckc run out/ferry --fresh` for a new game. This replaces any
previous ferry save. Nudge the stick to the right and release it.
Leave the window open. Change `stride` from `0.125` to `0.25` and save.
At the next tick after the new plan is ready, the same push moves the ferry
twice as far. Try the misspelling `Helm` again. The terminal shows the
mistake and the ferry keeps moving under the last good rule. Put `helm` back.

Close the window to save and stop. Use `puckc run out/ferry` without
`--fresh` to pick up where you left off. Puck keeps the save under `out/run/ferry`, named for the
world. Resuming skips `begin`. If you add a boat during play, only the new
boat runs its `begin`. Adding a `begin` to an existing boat won’t start
it again. See [migration](lang.md#2-migration) for converting saved values.

### Without a screen or controller

Set `stride` back to `0.125`. The stick rests at zero without a controller,
so change `heading.x * stride` to `stride` to cross on your own.

1. Run `puckc run out/ferry --fresh --ticks 2`. Two steps from zero give
   `Ferry.x = 0.25`.
2. Change `stride` to `0.25` and save. Run `puckc run out/ferry --ticks 2`.
   Two more steps take you to the bank at `Ferry.x = 0.75`.

Restore `heading.x * stride` to steer again.
