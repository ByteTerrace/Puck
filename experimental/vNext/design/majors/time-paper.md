# Things that take time: the paper

## 1. The path: `begin` and the state it leaves

| Stage | Where |
|---|---|
| Text | `Parser.cs:494` |
| State, then layout, before any body | `Checker.cs:1882`, `:2009` |
| Block | `Checker.cs:473`; `Simulated`, `Checker.Statements.cs:59`; `Code`, `:227` |
| Kept | `Checker.Kept.cs:96`, key `:228` |
| PIR | `Lowering.cs:74`; `Simulation`, `:116`, loads the fields, runs, stores |
| Draws | `Draws.cs:31`, keyed by the function's name |
| Export and plan | `Build.cs:213`, `Compose.cs:228` |
| Play | `CallRecords.cs:658` |
| Live edit | `Derive.Names`, `Migration.cs:540` |

The layout stands before bodies are checked. So what a script keeps must be known from its text.

## 2. What an author writes

**A `wait` in a loop**
```puck
script alarm(times: u32 in 1..=5) {
  for i in 0..times {
    lit = true
    wait 3
    lit = false
    wait 2
  }
  rounds = sat(rounds + 1)
}
```

**Pinball's pause**: 13 lines before, 11 after. `drain` calls `own.serve()`, and the tick begins `if serve.running { return }`.
```puck
script serve {
  wait 0.4 seconds
  if stock > 0 { return }
  wait 1.6 seconds
  score = 0
  stock = 3
  lamps = 0
  player = 1 - player
}
```

**Night Shift's rest**: 19 before, 15 after. `finish` calls `own.rest()`.
```puck
script rest {
  wait 3 seconds
  phase = .working
  target = 128 + min(wins, 10) * 8
  age = 0
}
```

**Two mistakes**
```text
error R001: Cannot prove that `stock -= 1` is nonnegative
  note: Other code runs during `wait 1 second`, so what was known of `stock` no longer holds.
  help: Check `stock >= 1` after the wait.

error E015: `wait` can stand only in a script, and `ring` is a function
  note: A function returns to its caller within the same tick.
  help: Make `ring` a script, start it, and write `wait until not ring.running`.
```

## 3. What it becomes

Each script is one state field, `{ left: u32, at: enum }`. The enum has `none`, `start(parameters)` and one variant per `wait`, which holds the locals read after it. The body becomes one function that re-enters its own structure, so nothing is duplicated, however deep the loops. `alarm`, slightly shortened from what I ran:

```puck
fn go(own: &State) {
  var place: u32 in 0..=2 = 0          // 0: running, else the wait to find
  var times: u32 in 1..=5 = 1
  var i: u32 in 0..=5 = 0
  match own.alarm.at {
    none { return }
    start(n) { times = n }
    lit(k) { place = 1 times = k.times i = k.i }
    dark(k) { place = 2 times = k.times i = k.i }
  }
  while place != 0 or i < times bound 2 {
    if place == 0 {
      own.lit = true
      own.alarm = Script(left = 3, at = .lit(Kept(times = times, i = i)))
      return
    }
    if place == 1 {
      own.lit = false
      own.alarm = Script(left = 2, at = .dark(Kept(times = times, i = i)))
      return
    }
    place = 0
    i += 1
  }
  own.rounds = sat(own.rounds + 1)
  own.alarm = Script(left = 0, at = .none)
}
```

- **`bound 2`:** if every path through a turn waits, one tick runs at most two partial turns. `while true` then needs no bound. Otherwise `bound` counts the turns of one tick. In a similar loop, 100 turns were estimated at 87 ns and two at 4.1 ns.
- **An `if` or `match` around a `wait`** is entered when the place lies inside it, or when running and its condition holds.
- **After the `tick` block,** even if it returned early, every `left` counts down. Then each script that is due runs, in order of declaration.
- **The checker expands it** into Bound forms that exist.

| Played | Result |
|---|---|
| Pinball, 9,000 ticks | every other field equal |
| Night Shift, 2,400 ticks | one tick later (section 6) |
| Idle script against idle counter | 7.9 against 3.5 ns, estimated |

## 4. Files

- **New:** `Checker.Scripts.cs` (state, expansion, start, stop, liveness).
- **Mine to extend:** `Syntax`, `Parser`, `Formatter`, `References`, `Rename`, `Reference`, `Explain.Codes`, `lang.md`.
- **Shared:**
  - `Checker.cs`: `State`, and scripts before `begin`.
  - `Checker.Statements.cs`: `wait`, and loops that hold one.
  - `Checker.Kept.cs`: the kind `script`, and its name in `Means`.
  - `Lowering.cs`: scripts through `Simulation`, and the pass after the block.
  - `Worlds.cs`: the rate.
  - `Migration.cs`, `LocalPlayer.cs`: a wait that is gone.
  - Shader half (8): `shown(x.running)`.

## 5. How it can be wrong

1. **`left` is one too small.** A new law, `front/scripts`, draws scripts and plays 40 ticks against a C# iterator that yields at each `wait`. By hand, 899 for 900 failed at tick 899.
2. **A local changed late in a loop is not kept,** because liveness missed the way back to the top. Same law.
3. **Facts survive a `wait` for fields that the script never writes.** `front/refused` holds a program that must be refused. `front/ranges-hold` cannot catch this, since its witness does not run state.

I would also plant a script that changes the `tick` block's random words. Draws are keyed by function name, so each script gets its own.

## 6. What the page has wrong, and what I would decide

- **A module does not know the rate.** It is checked once for all worlds, and `TickEnv` lacks it. `seconds` should add a hidden number input that the world fills. By hand, `0.4 * rate` gave 24 ticks at 60 and 12 at 30.
- **A start cannot run the first part at the call.** Most starts belong in functions with `own: &State`, which can neither draw nor read inputs. So a start only marks, and the first part runs after the `tick` block of the same tick. If a later module starts it, that is the owner's next tick, hence Night Shift's extra tick.
- **A `match` alone cannot re-enter a loop** without copying code.
- **"Nothing new after the checker" is nearly true:** lowering must run the pass, and migration must handle lost waits.
- **The scoop and ejector wait for nothing today** (`eclipse.puck:93`). Measure the pause, multiball, Night Shift's rest and the keeper's stun. The storm gets longer as a script, so leave it.
- **`script` and `wait` are names in use** (`eclipse.puck:84`, `src/gpu`). They must be keywords only by position.
- **The page's `shut += 1` is refused** (`R001`).

**Please settle:**
1. Every `wait` ends the tick. `wait n` needs `n >= 1`, and `wait until` first asks in the next tick.
2. Starting a running script starts it over. A script that starts or stops itself, even through a function, is refused.
3. `left` is public. Pinball's bar draws the time remaining.
4. Locals kept over a `wait` declare their type, as state does.
5. **Edits:** a wait's key is its text without numbers, plus its count, such as `seconds_1_of_2`. Changing 2 to 3 seconds keeps the place and the ticks left. Adding an equal wait makes both keys new, so nobody resumes at the wrong one. A script at a lost wait stops, and `puckc run` names it. A release refuses with `LAY07`, as today's enums do.

**Populations (1):** the same record sits in the member's struct, and the pass visits living members in slot order. Removal ends the script. Pinball's `flash` needs this.
**Behaviour (4):** refuse `wait` in a block given to a function.

---

**Defects demonstrated:** none in existing code.
**Outstanding:** the five decisions.
**Unverified:** all compiler behaviour described here, including the `puckc run` notice. Times are model estimates.
**Tooling surprises:** `old` cannot name a field; examples refuse two statements on one line, though ticks allow it.

**This page ends** when its part is built.
