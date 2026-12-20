# Move a ferry

A world is a place with its own memory and a clock. Ours has a ferry on a
straight river. Push right to cross, left to return and let go to stop.
We’ll make the ferry move, draw it as a triangle, then change its speed
mid-crossing.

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
input helm: Stick
state {
  x: fixed64 in -0.75..=0.75 = 0
}
const stride: fixed64 = 0.125
tick {
  x = clamp(x + helm.x * stride, -0.75, 0.75)
}

world ferry {
  rate 60
  seat pad: Stick
  Ferry(helm = pad)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

Run `puckc check out/ferry`. A mistake comes back with the file, line and
column. If you want to see one, spell `helm` as `Helm` in the formula,
check again and put it back. Capital letters matter.

Read the file from the bottom up. The world sets the clock to 60 steps a
second. Each step is a **tick**. A **seat** is a place for a player’s
commands. Here it carries a stick with horizontal and vertical positions.
`Ferry` is a **module**, a named piece of the world. The line
`Ferry(helm = pad)` puts one ferry in the world and feeds the player’s
commands to the input called `helm`.

The budget reserves room in your design for the processor and graphics
card. A KiB is 1,024 bytes and a MiB is 1,024 KiB. Run
`puckc compose out/ferry --out out/crossing` to check that the pieces fit
and write a **plan**, the instructions the player needs to run this world.

## Follow one tick

**State** is what the world remembers. The first time the ferry appears,
`x` starts at zero, halfway across. The two banks are at −0.75 and 0.75.
`stride` is a constant, the distance a full push moves the ferry in one tick.

Read the right side of the assignment first. With the stick halfway right,
`helm.x` is about 0.5. Multiply by 0.125 to get about 0.0625, add the
current position, then keep the answer between the banks with `clamp`.
The `=` puts that answer in `x`. The next line would see the new value.
Any field you leave alone keeps its value.

Try starting at 0.7 and pushing all the way right. The sum is 0.825.
The formula gives 0.75. Pushing left on the next tick gives 0.625.
At rest the stick gives zero, so the boat stays where you left it.

## Choose a number

The name after a colon tells Puck which values can go there.

- Count with whole numbers. A `u8` holds 0 through 255, an `i8` −128 through
  127. The letter tells you whether negatives are allowed and the number
  counts bits. Doubling the width gives `u16`, `u32`, `u64` and `u128`, with
  matching signed types. For example, a `u16` holds 0 through 65,535.
- For distance use `fixed64`. Its steps are always 1/65,536 apart. It reaches
  one step short of 140,737,488,355,328 in either direction. `fixed32`
  has the same step and reaches one step short of 32,768. A result between
  steps rounds to the nearest, with an exact tie going to the even step.
  A result beyond the ends stops at the nearer end.
- For a direction or angle, `unit64` runs from −2 inclusive to 2 exclusive
  in steps of 2⁻⁶². A quarter turn is 0.25.
- Keep two distances together with `fixed64x2`. Write a pair as `(x, y)`.
  Adding two pairs adds their horizontal parts and their vertical parts
  separately. Multiplying a pair by one number scales both parts.

A [fixed formula](arithmetic.md#fixed-formulas) rounds once, when you
give its result a name or pass it on. Compare `x * x + y * y <= r * r`
directly or take `sqrt(x * x + y * y)` for the length. Naming the squares
first can lose the answer. In a formula `0.1` is exactly a tenth.

A smaller range is a promise. `in -0.75..=0.75` includes both banks.
Leave out the equals sign and the right bank itself is outside the range.
For eight places numbered from zero, write `u8 in 0..8`. For any positive
count write `u32 in 1..`. The type supplies the missing end. Puck checks
that each value you put there fits, including after rounding.
Removing `clamp` from the ferry would break that promise. Likewise a whole
number must have room for its next step. Decide what happens at the end
before adding one.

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

## Share the rule

A **function** gives a name to a calculation. Save this second file as
`out/ferry/river.puck`.

```puck
module River
export fn move(at: fixed64, by: fixed64) -> fixed64 in -0.75..=0.75 {
  return clamp(at + by, -0.75, 0.75)
}
```

`export` lets another module call the function. The arrow gives the
type and range of its answer. `return` sends that answer back. The
function knows only the numbers you give it, so a second boat could use
the same rule with its own position.

In the first file put `import River` immediately below `module Ferry`.
Replace the whole tick with this one.

```puck
tick {
  x = River.move(at = x, by = helm.x * stride)
}
```

Give the arguments in the order the function lists them. The caller
decides where to keep the answer. Check and compose the folder again
so Puck sees both files. Run `puckc ask River.move out/ferry` to find
the rule and its caller.

## Change speed during a crossing

Run `puckc run out/ferry`. Nudge the stick to the right and release it.
Leave the window open. Change `stride` from `0.125` to `0.25` and save.
At the next tick after the new plan is ready, the same push moves the ferry
twice as far. Try the misspelling `Helm` again. The terminal shows the
mistake and the ferry keeps moving under the last good rule. Put `helm` back.

Close the window to save and stop. Run the same command to pick up where
you left off. Puck keeps the save under `out/run/ferry`, named for the
world. Add `--fresh` to start again. Changing a starting value only affects
a new field or a fresh start. See [migration](lang.md#2-migration) for
converting saved values.

### Without a screen or controller

Set `stride` back to `0.125`. The stick rests at zero without a controller,
so change `by = helm.x * stride` to `by = stride` to cross on your own.

1. Run `puckc run out/ferry --fresh --ticks 2`. Two steps from zero give
   `Ferry.x = 0.25`.
2. Change `stride` to `0.25` and save. Run `puckc run out/ferry --ticks 2`.
   Two more steps take you to the bank at `Ferry.x = 0.75`.

Restore `by = helm.x * stride` to steer again.
