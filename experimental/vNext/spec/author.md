# Make a world

This ferry connects a controller to simulation state and draws from that
state. The same file tests a crossing without a controller or window.

## Set up

Open a terminal in `experimental/vNext` and run the [Release build](../README.md#build-and-laws)
once. For this session, call the program that checks and runs your world
`puckc`. In PowerShell use

```powershell
function puckc { dotnet bootstrap/Compiler/bin/Release/net11.0/puckc.dll @args }
```

In a Linux shell use `puckc() { dotnet bootstrap/Compiler/bin/Release/net11.0/puckc.dll "$@"; }`.

## Build and check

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
  x = clamp(x + helm.left_stick.x * stride)
}
example {
  let ferry = stack(State)
  for i in 0..8 {
    tick(own = &ferry, helm = Gamepads.Gamepad(left_stick = (1, 0), buttons = 0))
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
  seat pad
  Ferry(helm = pad)
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

Run `puckc check out/ferry`. At full input the ferry reaches the bank
on tick six. Two more ticks test that [`clamp`](lang.md#built-ins) uses
the field’s inclusive upper bound. Change `..=` to `..` and the example
fails by one [fixed-point step](arithmetic.md#1-notation). Restore `..=`.

`Ferry(helm = pad)` binds the [seat](lang.md#3-seats) to this instance.
Only `tick` moves the ferry. The [pass](lang.md#passes) can draw several
frames between ticks. `shown(x)` interpolates the two snapshots.

## Change speed during a crossing

Run `puckc run out/ferry --out out/ferry-play`. Move the left stick.
With the window open, change `stride` to `0.25` and save. The next plan
uses the new speed and keeps `x`. A rejected edit leaves the last accepted
plan running. Close the window and repeat the command to resume.

The save belongs to the world name under the output directory.
Keep unrelated experiments in separate directories. `--fresh` replaces
that run’s save. For a field rename, preserve the key with
[`from`](layout.md#5-field-identity-and-lineage). Changing units without
changing the layout needs an explicit [migration](lang.md#2-migration).

### Without a screen or controller

For automatic motion replace `helm.left_stick.x * stride` with `stride`.
With the original stride, run
`puckc run out/ferry --out out/ferry-test --fresh --ticks 2`.
The two ticks move `x` to `0.25`. Repeat without `--fresh` to reach `0.5`.
Use `--headless` for a live edit session and Ctrl+C to save.

### See what a frame costs

`puckc run worlds/pinball --out out/times --fresh --seed 1 --frames 15000` draws 15,000 frames as fast as the card can,
in a window that stays hidden, and prints what [each pass takes](frame.md#7-the-time-of-each-pass). Run the code before
a change and after it in turn, several times, and compare the means.

### Mend a world that stopped

A fault leaves the world at its last completed tick. Other worlds can
continue. Before editing, use `puckc why out/ferry --out out/ferry-play`
with the same sources and output directory as the stopped run. Trace a
specific write with [`why`](../bootstrap/Compiler/README.md#asking-why).

Check the reported inputs before raising an iteration limit. A loop that
makes no progress will fail again. Save the correction in the live run to
[retry the tick](plan.md#a-tick-that-fails). A script still at `wait until`
after 600 ticks can also appear in the end report. That wait suspends only
the [script](lang.md#scripts).
