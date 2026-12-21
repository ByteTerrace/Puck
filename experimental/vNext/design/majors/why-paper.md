# 9. Asking why

## The path

Follow `safe += 1` in `worlds/nightshift/moths.puck:147`. Compiler paths below start at `bootstrap/Compiler/`.

| Stage | What happens |
|---|---|
| Read | `Products/Serve.cs:27` finds imports. `Products/Session.cs:360` parses. `Front/Parser.cs:45,1398–1435` scans tokens and builds the assignment and its implicit addition. |
| Check | `Front/Checker.Statements.cs:361,946–1002,858–879` checks the target and sum, makes a `Store` and records the statement offset. `Front/Bound.cs:180–184` holds both. |
| Lower | `Lower/Lowering.cs:408,451,509–516` replaces the current SSA value. `:426–443` joins branches. `:558–600` carries `safe` through the loop. `:133–136` finally writes memory. |
| Build | `Products/Build.cs:177,214` keeps PIR. `Products/Session.cs:233–245` specializes instances. `Products/Compose.cs:180–189,259–261` places blocks and connects inputs. |
| Play | `Products/CallRecords.cs:624–664` builds the arena and environments and calls `begin` and `tick`. `Products/Bodies.cs:94–106` links imports. `../Pir/Interpreter.cs:263–278,340–395` executes memory accesses, calls, branches and loops. |
| Read back | `Products/LocalPlayer.cs:231–268` already prints nested fields using layout offsets and strides. `Front/Source.cs:52–55` turns marks into lines. |

## Three questions

These are proposed reproductions. Each directory includes the imported game sources it needs.

### 1. Where did the extra speed come from?

Use `cushions.puck` and this `ball.puck`.

```puck
module Ball
import Cushions
state { v: fixed64x2 = (0, 0) }
tick {
  v = Cushions.bounce(v = (0, from_raw(-2)), normal = (2, 1), restitution = 0)
}
world rebound {
  rate 60
  Ball()
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

```text
puckc why out/rebound Ball.v --tick 1 --dice 1 --deeper
```

The call returns two fixed-point lanes. `Lower/Formulas.cs:558` ends the exact formula at the binding of `w`. The unrounded projection in raw steps is approximately `(0.8, -1.6)`.

**The answer, worked by hand**

```text
Ball.v = (0, -1) in raw steps after tick 1 (was (0, 0))
  ball.puck:5          v = Cushions.bounce(...)
    cushions.puck:131  return w - clamp(w, -step, step)
      w was (1, -2), step was (1, 1)
    cushions.puck:127  sum(w * w) <= sum(v * v) was false
      squared speed was 5 against 4, in squared raw steps
    cushions.puck:126  let w = v - n * ((1 + restitution) * sum(n * v))
      v was (0, -2), restitution was 0
      rounding the two lanes gave (1, -2)
```

Returning `w` directly reproduces the gain.

### 2. Why did the scoop collect again?

In two copies of Eclipse, append the setup from `eclipse.puck:99–109` to `begin`, after line 54.

```puck
manual = true
live = true
silver = eject(right = false)
```

Restore the old return in one copy (`bc3b01b1d3`, line 83). Keep today's line 95 in the other.

```diff
- return Field.Ball(p = (sign * 8, -20), v = (-sign * 0.48, 0.85), serving = false)
+ return Field.Ball(p = (sign * 10.25, -18), v = (sign * 0.16, 0.8), serving = false)
```

```text
puckc why out/old Eclipse.totals[0].scoops --tick 14 --dice 1 --against out/new
```

`Field.slice` sets `sunk` at `field.puck:234–236`. It travels through `roll` and `collect`. The reference at `eclipse.puck:114` becomes an indexed address. Line 129 becomes `MemoryWrite` (`Checker.Statements.cs:1027`) then PIR `Store` (`Lowering.cs:489–494`). Follow the differing shot back to `eject`.

### 3. Why did 188 moths lose shelter?

A two-tile reduction of `be0caf00b2`’s `light.puck:70–80` and `moths.puck:150–155`.

```puck
module Moths
state {
  glow: [u8; 2]
  outage: bool = false
  safe: u32 in 0..=256 = 0
}
begin { glow[1] = 11 }
tick {
  if outage { for j in 0..2 { glow[j] = 0 } }
  glow[0] = 12
  safe = 0
  for i in 0..256 {
    let tile: u32 in 0..2 = if i < 68 then 0 else 1
    if glow[tile] >= 6 { safe += 1 }
  }
  outage = true
}
world shelter {
  rate 30
  Moths()
  budget { cpu 64 KiB, gpu 1 MiB }
}
```

```text
puckc why out/shelter Moths.safe --tick 2 --dice 1234
```

The loop carries 68 increments. Group the 188 failed comparisons by their shared read of `glow[1]`, then show the clearing write. Today's `light.puck:47–57` clears on restart and otherwise spreads light from neighbours.

## Implementation and decisions

Use [Agrawal and Horgan’s dynamic slicing](https://www.cs.purdue.edu/homes/xyzhang/fall07/Papers/p246-agrawal.pdf). Replay with bounded checkpoints. Trace the requested tick, then recover earlier writers on demand. Track execution order, call frames, loop turns, selected operands, controlling conditions and overlapping byte ranges. Distinguish last assignment from last change. Only say “never written” after checking back to genesis.

- `Products/Why.cs` owns queries, replay, backwards traversal and printing. Compare the selected field after every tick through the requested tick, then explain the first difference on both sides. Accept another seed or source directory.
- `Program.cs` adds arguments and help. `LocalPlayer.cs` shares identity, save verification and value spelling. `CallRecords.cs` exposes reusable wiring and stepping.
- `Lower/Lowering.cs` supplies assignment locations alongside unoptimized PIR for explanation only. `../Pir/Interpreter.cs` supplies trace-only execution hooks, including region arguments and returns. Keep ordinary execution free of per-instruction tracing work.
- `../Laws/WhyLaws.cs`, `../Laws/Runner.cs` and `README.md` hold the laws, registration and author instructions.

`Ticked` hashes the world name. Use `LocalPlayer.cs:126`’s identity for dice. Follow `src/node/scheduler.puck:1220–1227` for previous copies, recorded inputs, beginnings, decisions, ticks and numbering. Recordings exclude switches (`../Formats/Input.cs:216`). Require their schedule and matching sources to cross migrations. Otherwise name the checkpoint or migration where evidence ends.

**Two mistakes**

```text
Shift has no field `broken`. Try `Keeper.broken`.
Index `2` is outside `Eclipse.totals`. Use `0` or `1`.
```

## Three faults to plant

| Fault | Law |
|---|---|
| Attribute a final state flush to the last statement | A skipped assignment retains its earlier writer. An explicit equal assignment gets its own line. |
| Use the preceding loop turn | Shelter identifies increment 67 and all 188 failed guards, with the correct tile. |
| Deliver a recorded reply one tick late | Compare each tick against the node’s recorded state and check the first differing line. |

## What the page gets wrong

`puckc ask` confirms `Keeper.broken`. With dice `1234`, it was already 2 at tick 2204. Heat fell from 180 to zero at 2205. The first surge changed shelter from 222 to 225. Fresh pinball at tick 14 was still charging.

Memory writes alone lose source assignments. `Lowering.cs:916–925` also flushes fields around `&state` calls. `Valued` misses ordinary loads and stores. Neither existing hook supplies the answer.

No feature changes or fixing commits. The historical shelter seed and tick remain unidentified. The reductions, proposed output, replay cost and planted laws await implementation and verification.

**This page ends** when its part is built.
