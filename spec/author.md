# Make a world

This ferry connects a controller to simulation state and draws from that
state. The same file tests a crossing without a controller or window.

## Set up

From the root of the checkout, name the [compiler](../bootstrap/seed/README.md) `puckc`. In
PowerShell use

```powershell
function puckc { bootstrap/seed/puckc.exe @args }
```

In a Linux shell use `puckc() { bootstrap/seed/puckc "$@"; }`.

Where [several agents share a machine](../src/puckc/README.md#several-agents-on-one-machine), give each command `--cache-at` with a
folder outside the worktrees, so that they build on what each other made.

`check` tries the blocks of a module once and takes them as passing as long as nothing that they reach changes.
`puckc check <path> --cache-verify` tries all of them again and compares.

Use `puckc help run`, `puckc -h run` or `puckc run --help` for the run options. `--out <dir>` selects the directory containing
the save. `--fresh` replaces that save. To reproduce a run, use a separate directory
and give `--seed` the same 1 to 32 hexadecimal digits. The decimal `--random-seed` of
`puckc hand` selects a random player.

## The ferry

Save this as `out/ferry/ferry.puck` in UTF-8. Keep the [example](lang.md#documentation)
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

At full input the ferry reaches the bank on tick six. Two more ticks
exercise [clamp](lang.md#built-ins) at the inclusive upper bound.
With `..` in place of `..=`, it stops one [fixed-point step](arithmetic.md#1-notation) short.

`Ferry(helm = gamepad)` binds the [seat](lang.md#3-seats) to this instance.
A module without inputs is written with empty parentheses, `Lamps()`.
Only `tick` moves the ferry. The [pass](lang.md#passes) can draw several
frames between ticks. `shown(x)` interpolates the two snapshots.

## Change speed during a crossing

Run `puckc run out/ferry --out out/ferry-play`. Move the left stick.
With the window open, change `stride` to `0.25` and save. The next plan
uses the new speed and keeps `x`. A rejected edit leaves the last accepted
plan running. Close the window and repeat the command to resume.

The [run directory](../src/puckc/README.md#playing-worlds) depends on
the world names. `--fresh` replaces that run’s save, and follows no link
into another folder. For a field rename, preserve the key with
[`from`](layout.md#5-field-identity-and-lineage). For a change of units,
use a [new field and a conversion](lang.md#2-migration).

### Without a screen or controller

For automatic motion replace `helm.push.x * stride` with `stride`.
With the original stride, run
`puckc run out/ferry --out out/ferry-test --fresh --ticks 2`.
The two ticks move `x` to `0.25`. Repeat without `--fresh` to reach `0.5`.
Use `--headless` for a live edit session and Ctrl+C to save.

### Mend a world that stopped

A [fault](plan.md#a-tick-that-fails) stops the ferry at its last completed tick.
`puckc why out/ferry --out out/ferry-play` explains the fault
using the stopped run's sources and output directory. Trace a
specific write with [`why`](../src/puckc/README.md#asking-why).

Check the reported inputs before raising an iteration limit. A loop that
makes no progress will fail again. Save the correction in the live run to
[retry the tick](plan.md#a-tick-that-fails). Asked for a
[script](lang.md#scripts), `puckc why` says at which `wait` it is and since
when. That wait suspends only the script.
