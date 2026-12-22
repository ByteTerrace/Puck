# The loop: plain, plant, fast, inspect, price, both targets

Paths below are relative to `experimental/vNext/`. Commands run from `experimental/vNext/` using the `puckc` alias in `experimental/vNext/spec/author.md`.

## 1. Settle the contract first

Before writing code, write down:

- **What is exact** (for example: exact integer arithmetic up to 128 bits, rounded once per lane with RNE as in `experimental/vNext/src/std/physics/segments.puck`) and what tolerates bounded error (such as `Angles.sin` within two `unit64` steps, `experimental/vNext/spec/arithmetic.md` §2).
- **Declared ranges** on parameters and results that keep intermediates inside `i128` or 256-bit exact formulas without needing silent clamps (`experimental/vNext/spec/lang.md` §4, `experimental/vNext/spec/arithmetic.md` §2).
- **Tie-breaking** so every machine agrees bit for bit (for example, `Rotations.from_to` chooses the least-aligned axis breaking ties x, y, z; `Segments.closest_to_box` picks the point nearest the segment start).
- **Failure mode:** return `T?` for real misses or overflows (`Boxes.intersection`, `Integers.align_up`, `Vectors.unit`), never a magic sentinel.

## 2. Plain version and `property` first

Write the simplest version that follows the math, plus its `property` sentence and targeted `example` blocks.

- **Write `property` sentences that catch real bugs:**
  - **Algebraic or inverse laws:** `Bits.gather2` checks `spread2(x = gather2(x = x)) == x & fermat(k = 0)`; `Integers.floor_modulo` checks `wrap(q * b + r) == a` (`experimental/vNext/src/std/maths/bits.puck`, `experimental/vNext/src/std/maths/integers.puck`).
  - **Optimality and convexity:** `Segments.closest_to_box` checks that the squared-distance slope `by · gap` is zero inside or leads away at an end, and no sampled point is nearer (the `property` after `closest_to_box` in `experimental/vNext/src/std/physics/segments.puck`).
  - **Mirror and axis symmetry:** mirroring inputs (`-from`, `-by`) and rotating axes (`(y, z, x)`) lets 400 cases judge every face on every case (the same `property`).
  - **Both branches of `T?`:** use `else { return <miss condition> }` so `property` verifies `none` returns too (`experimental/vNext/src/std/maths/integers.puck:94`, `experimental/vNext/src/std/physics/boxes.puck:51`, `experimental/vNext/src/std/physics/boxes.puck:154`).
- **Add targeted `example` blocks** for rare or degenerate cases. `property` draws 400 repeatable cases (exhausting single-scalar domains up to 400 values; `experimental/vNext/bootstrap/Compiler/Products/Trials.cs:10,63`). In `Segments.closest_to_box`, dropping 1 or 2 of 6 box faces slipped past 400 draws until symmetry checks and targeted `example`s caught them.
- Run `puckc check <path>` and `puckc format <path> --check`. The check names each file given that holds no `property` and no `example` (`All checks passed. No tests to run.` proves nothing of the functions), and it makes the code of every module before it says that all checks passed. The first command leaves a process behind for 5 minutes that answers the next ones sooner. Set `PUCK_ALONE=1` when you time a command (`experimental/vNext/bootstrap/Compiler/README.md`).

## 3. Plant faults (required)

A passing `property` sentence can still be too weak. Break the body on purpose—one fault at a time—and verify `puckc check <path>` refuses each with `X004` (`experimental/vNext/bootstrap/Compiler/Products/Trials.cs:239`):

- Drop one face, axis, or branch.
- Flip a comparison or sign (`<` to `<=`, `+` to `-`).
- Shift rounding by half a step or drop a tie-to-even check.
- Swap `min`/`max` or `clamp` bounds.
- Skip a re-clamp, a trailing chunk load, or an overlap check.

`puckc plant <path>` plants the simple ones by itself (a comparison moved by one or turned, a sum for a difference, `min` for `max`, a number one off, a branch taken the other way) and tells each that no block notices; it is no law, and a mistake that no input shows is only counted.

Restore the body after each plant. If a plant passes, strengthen `property` or add an `example` that hits the broken path before moving on. Report any plant that is mathematically unobservable within rounding (for example, a 1/2⁴⁰ share offset).

## 4. Fast version second

Keep the exact same signature and `property` sentence (or assert agreement with the plain oracle in `property`). Make **one change at a time** in this order:

1. **Algorithm and branch removal** (e.g., exact slope bracketing instead of solving 12 box edges in `Segments.closest_to_box`).
2. **Narrower arithmetic** (stay within 64 bits where possible; avoid `i128` chains when `u64` suffices).
3. **Avoid unneeded rounding or checks** (`let` rounds fixed formulas; check if hoisted comparisons let the checker drop duplicate guards).
4. **Wide chunk loops and overlapping ends** (see `experimental/vNext/src/std/memory/views.puck` `copy`/`clear` and `experimental/vNext/src/std/collections/sorts.puck` `deciding` using `u64x4`).

Re-run `puckc check <path>` after each edit.

## 5. Inspect machine code with `puckc ask Module.function --code`

```text
puckc ask Bits.spread2 --code
puckc ask "Integers.align_up'u64" --code
```

Without `'type`, a generic function prints its widest specialization fitting 64 bits (`experimental/vNext/bootstrap/Compiler/Products/CodeListing.cs:31-35`). With the paths of a program after it, `puckc ask Module.function --code <path>` lists a function of that program.

What the output shows (`experimental/vNext/spec/budget.md`, `CodeListing.cs`):

1. **Header:** target (Zen 2, the Steam Deck, or Zen 4 with `--upper`), byte size, instruction count, usual and longest estimated ns (`Prices.Priced`).
2. **Recorded calls** (when world records call the function): calls per tick, ns per call by replayed calls, and total ns/tick—or a notice explaining why replay departed from the run.
3. **Per-statement blocks:** source line, usual cycles, recorded `evaluated`/`true` branch ratios, and `iterations/run` for loops. Unknown-length loops assume 100 iterations in the statement cycles.
4. **Per-instruction lines:** Intel syntax with latency, µops and holding cycles on that target. Where an instruction holds a number that a constant is worth which the function reads, by itself or in a function that it calls, the line ends with the constant and its formula: `and rax, 4095` with `; in_page = page - 1`. Two such constants that are worth the same are both named. A number that happens to equal some other constant stays bare, and so does one that the compiler made of a constant: a division by `stub_block = page` that became a shift holds 12 (`experimental/vNext/bootstrap/Compiler/README.md`).

What to look for when reading the listing (examples from `experimental/vNext/spec/best.txt`):

- Register-to-register move chains or stack spills (e.g., `Transforms.direction_to_parent` spilling via the stack, `Noise.value_and_gradient` extra moves).
- Extra range guards or redundant comparisons before arithmetic (e.g., `Vectors.within3`, `Integers.align_up`, `Bits.ceil_power_of_two`).
- Unexpected jumps on data-dependent paths (branch mispredictions cost 23 cycles in the model, `experimental/vNext/spec/budget.md` §2).
- Calls that failed to inline (e.g., `Morton.encode3` calling `Bits.spread3`).
- Slow integer divisions where a shift, multiply, or single-pass formula fits.
- Which functions have such a thing at all: `puckc facts "leaf and spills > 0"`, `"checks > 0"` or `"dear > 0" --by tick` lists them with the source lines, ranked by what they cost in a tick (`experimental/vNext/bootstrap/Compiler/README.md` §What a function is like).
- A form that is longer than its number needs, such as a `movabs` of ten bytes for a number that fits 32 bits: `puckc uses numbers` (`--upper` for the upper target) counts the numbers that the emitted instructions hold, by shape and by the 8, 32 or 64 bits that hold them, and names a function to look at for each such place (`experimental/vNext/bootstrap/Compiler/README.md` §What a program uses).

**A long loop of a tick** (40 µs or more on one Deck core for the most steps it allows) runs on several cores by itself if its steps are free of each other (`experimental/vNext/spec/plan.md` §4). `puckc ask Module.function <world path>` says how many steps a core takes at a time, or the line that keeps the loop on one core. The usual mend: declare a `stack` buffer that each step uses anew inside the loop, and write results into a buffer that is copied after the loop if a step can `return` or `break`. Check with `puckc run <world path> --ticks n --cores k`: the state is the same for every `k`.

## 6. Check prices with `puckc prices`

Run `puckc prices` from `experimental/vNext/` to print usual and longest Steam Deck estimates for every `experimental/vNext/src/std` CPU export, `workload` block, `by the worlds` line, and world tick, and compare them against `experimental/vNext/spec/prices.txt` (`experimental/vNext/bootstrap/Compiler/Products/Prices.cs`).

- **How `workload` is timed (`experimental/vNext/spec/budget.md` §2):** The interpreter runs 1,000 seeded cases, measures each branch's taken share and loop mean iterations, charges 23-cycle mispredictions on the minority branch share, and refuses blocks rejecting more than 50% of draws (`X010`).
- **How `usual/records` checks honesty (`experimental/vNext/bootstrap/Laws/CallRecordLaws.cs`, `experimental/vNext/spec/budget.md` §2):** Every world's `experimental/vNext/spec/records/<world>.txt` must match the current code digest and Zen 2 features. Replayed calls must keep branch shares within 0.2 and estimated times within 25%. If replay departs from the run, `by the worlds` is withdrawn until records are refreshed.
- **Do not run `puckc prices --keep` or edit `experimental/vNext/spec/prices.txt`.** Only the landing updates `experimental/vNext/spec/prices.txt` (`experimental/vNext/spec/budget.md` §2).
- **Do not edit a `workload` block to chase a better number.** `workload` describes real callers, not ideal inputs.
- Refreshing records (only when intended on a SHA-capable host):
  ```text
  dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- --record
  ```

## 7. Check both targets (Zen 2 and Zen 4)

| Target | Machine | Tooling status | What to watch |
|---|---|---|---|
| **Zen 2 (low end)** | Steam Deck | **Modeled** by `experimental/vNext/bootstrap/Compiler/X64/Zen2.cs` (3.5 GHz, 2/7 ns/cycle) in `puckc prices` and `puckc ask --code`. | `pdep`/`pext` are microcoded on Zen 2—use magic multiplies/masks instead (`experimental/vNext/bootstrap/Compiler/Lower/Deposits.cs`). `blsi` costs 2 cycles vs 1 on Zen 4; `neg`+`and` is faster (`experimental/vNext/spec/best.txt`). Hardware SHA is present (`experimental/vNext/src/std/cpu.puck`). |
| **Zen 4 (upper end)** | Steam Machine (AMD family 25 model 124, `experimental/vNext/spec/best.txt`) | **Modeled** by `experimental/vNext/bootstrap/Compiler/X64/Zen4.cs` (4.8 GHz) in `puckc ask --code --upper`, which compiles for the upper tier (`experimental/vNext/spec/budget.md`); calibration in `experimental/vNext/design/zen4/README.md`. `Cpu.Features.avx512` stays unset in `experimental/vNext/src/std/cpu.puck`. | Compare hardware timings against `experimental/vNext/spec/best.txt` (which lists Steam Machine and Steam Deck cycles side by side). Repeating 256 inputs lets the branch predictor memorize branches—always time **new unseen cases** for data-dependent code (`experimental/vNext/spec/best.txt`). |

## 8. Laws to run (`experimental/vNext/README.md`)

Run from `experimental/vNext/`:

```text
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- front/examples front/refused
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- front/proofs-hold usual/records
```

| Law | Checks |
|---|---|
| `front/examples` | Engine `example` and `property` blocks in both interpreter and native code |
| `front/refused` | Checker diagnostics and fixes |
| `front/cases` | Each file under `experimental/vNext/cases` as a program of its own: it says what its `// says` comments say, or checks and its examples hold (`puckc check --each experimental/vNext/cases` does the same). Also the `puck` blocks of the pages under `experimental/vNext/spec` and `experimental/vNext/design` and of the README: a block that begins with `module` is a whole program, every other block has to parse (`experimental/vNext/cases/README.md` §Pages) |
| `front/explained` | Each example under `experimental/vNext/explain` reports only its own code, and its correction passes |
| `front/proofs-hold` | Proved-range soundness on generated programs |
| `usual/records` | World call records, `workload` blocks, and replay agreement |
| `node/as-written` | Every world ends in the same state in the node and in the interpreter |
