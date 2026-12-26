# Make a world

Build a small world in which the left stick of a controller moves a ferry
between two banks. You'll test a crossing, change the ferry's speed while
the world runs and resume from a save. You can also
[try the crossing without a screen or controller](#without-a-screen-or-controller).

A **world** owns the simulation state. A **tick** updates that state once.
A graphics **pass** reads snapshots of the state and draws a frame. This
separation lets the same simulation run with or without a display.

## Set up

Run the commands from the root of the checkout. The
[seed compiler](../bootstrap/seed/README.md) is included. Define
`puckc` for the current shell so the commands below work on either platform.

In PowerShell, use

```powershell
function puckc { bootstrap/seed/puckc.exe @args }
```

In a Linux shell use `puckc() { bootstrap/seed/puckc "$@"; }`.

If [several agents share a machine](../src/puckc/README.md#several-agents-on-one-machine),
set `PUCK_KEPT_AT` to a shared directory outside the worktrees. That
allows the compiler to reuse results from another checkout.

The compiler caches successful checks. It can reuse them when the code
reached by the test blocks is unchanged. To rerun the checks and compare
with cached results, set `PUCK_KEPT` to `prove` for the command. In a
Linux shell, use `PUCK_KEPT=prove puckc check <path>`.

## The ferry

Create the `out/ferry` directory and save this UTF-8 file as
`out/ferry/ferry.puck`. Keep the [example](lang.md#documentation)
beside the tick it exercises.

```puck
module Ferry
import Gamepads
input helm: Gamepads.Gamepad
state {
  x: fixed64 in -0.75..=0.75 = 0
}
const stride: fixed64 = 0.125
tick {
  x = clamp(x + helm.push.x * stride)
}
example {
  let ferry = stack(State)
  for i in 0..8 {
    tick(own = &ferry, helm = Gamepads.Gamepad(push = (1, 0)))
  }
  ferry.x == 0.75
}

pass paint: graphics(screen, clear = (0.02, 0.12, 0.25, 1)) {
  vertex(i: vertex_index) -> position {
    (corner(i) * 0.2 + (shown(x), 0), 0, 1)
  }
  fragment -> color0 { (1, 0.65, 0.1, 1) }
  draw 3
}

world ferry {
  rate 60
  seat gamepad
  Ferry(helm = gamepad)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

### Check the crossing

Run `puckc check out/ferry`. The example creates a fresh state and calls
the tick eight times with the stick held fully to the right. A successful
check means the final comparison with `0.75` passed.

| Tick | Position `x` | Reason |
|---|---|---|
| 0 | 0 | Initial state |
| 1 | 0.125 | Full stick input adds one stride |
| 6 | 0.75 | Six strides reach the right bank |
| 7 and 8 | 0.75 | [`clamp`](lang.md#built-ins) limits the result to the declared range |

The upper endpoint is inclusive because the declaration uses `..=`.
With `..`, the ferry would stop one
[fixed-point step](arithmetic.md#1-notation) short and the example would fail.

### Connect the controller and the display

The `world` declaration sets the simulation rate to 60 ticks per second
and allocates a [budget](budget.md) for CPU and GPU memory.
`Ferry(helm = gamepad)` connects the world's [seat](lang.md#3-seats) to
the module instance's `helm` input. A module without inputs still uses
parentheses, as in `Lamps()`.

Only `tick` changes `x`. The [graphics pass](lang.md#passes) draws the
ferry as a triangle. The display can draw several frames between ticks.
`shown(x)` interpolates between snapshots so that the displayed position
can change between simulation updates.

## Change speed during a crossing

1. Run `puckc run out/ferry --out out/ferry-play` and move the left stick.
2. With the window open, change `stride` to `0.25` in the source file
   and save it. The compiler prepares a new [plan](plan.md). When it
   takes effect, the ferry keeps its position and moves twice as far
   per tick for the same input. If the edit is rejected, the last
   accepted plan continues to run.
3. Close the window and repeat the command to resume from the save.

The [run directory](../src/puckc/README.md#playing-worlds) depends on
the output location and world names. **`--fresh` replaces that run's
save.** For a field rename, preserve the key with
[`from`](layout.md#5-field-identity-and-lineage). For a change of units,
use a [new field and a conversion](lang.md#2-migration).

### Without a screen or controller

Restore `stride` to `0.125` and replace `helm.push.x * stride` with
`stride` for automatic motion. Use a separate output directory to keep
the interactive save intact.

1. Run `puckc run out/ferry --out out/ferry-test --fresh --ticks 2`.
   The two ticks move `x` from 0 to 0.25.
2. Run `puckc run out/ferry --out out/ferry-test --ticks 2`. This time
   the world resumes at 0.25 and reaches 0.5.

For a continuous session with live edits, use `--headless` in place of
`--ticks 2`. Press Ctrl+C to stop and save.

### Mend a world that stopped

A [fault](plan.md#a-tick-that-fails) leaves the ferry at its last
completed tick. Before changing the source, use the same output
directory as the stopped run. For the interactive session, run
`puckc why out/ferry --out out/ferry-play`. You can also
[trace a specific write](../src/puckc/README.md#asking-why).

Check the reported inputs before raising an iteration limit. A loop that
makes no progress will fail again. Save the correction in the live run to
[retry the tick](plan.md#a-tick-that-fails). A script still at `wait until`
after 600 ticks can also appear in the end report. That wait suspends only
the [script](lang.md#scripts).
