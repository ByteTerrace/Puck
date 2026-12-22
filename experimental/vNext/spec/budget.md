# Budget

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

The composer enforces `cpu` (§3, `BUD01`) and `gpu` (§4, `BUD02`).
`bake`, tick, and frame targets are recorded without enforcement. `puckc run <world> --frames n` prints what a frame takes on the card at hand beside the frame target ([passes](frame.md#7-the-time-of-each-pass)). Plans store no tick estimate; only `puckc compose` and `puckc prices` compute one.

## 2. The plan's budget section

```
u64  cpu declared        u64  cpu need          (§3)
u64  gpu declared        u64  gpu need          (§4)
u64  frame ops           CPU frame-program recording operations
u64  stack bytes         deepest proved entry-point stack (sizes worker stacks; world max 768 KiB, BUD07)
u64  bake declared
u32  n, targets[n]       {str profile, u64 tick ns, u64 frame ns}, sorted by profile
u32  max worlds          node plans: world limit; world plans: 0
u32  max retiring        node plans: retiring generation limit; world plans: 0
u32  n, pools[n]         node plans: {str name, u64 bytes}, sorted by name; world plans: none
```

Node plans zero `cpu`, `gpu`, `bake`, needs, and `targets`; entry `worlds: [T; N]` must match `max worlds` (`W011`). World plans forbid node limits and pools (`BUD06`).

**Tick time.** A world's tick sums its scheduled module instances; the longest estimate also governs questions from other worlds.
- [Cost.cs](../bootstrap/Compiler/Products/Cost.cs) computes longest (rare paths + full-width quotients) and usual (typical paths + quotient widths) estimates under plan bindings, view lengths, and iteration limits.
- A loop with no limit the compiler knows, one that is only the range of its counter's type included, gets no invented number: its function is estimated at 100, 200 and 300 iterations and reads `6.3 + 9.1 each` (a time and one per element), or `5320.0 at 100 each` where such loops nest and no element costs what the one before did. `no limit known` stands where even that gives no time: recursion without a depth, a time past a second at 100 iterations, a world tick that runs such a loop. The board, `puckc facts`, the reference and a world's plan use the same words. Data-ended loops (e.g. `Integers.gcd`) charge one misprediction at exit and report per-iteration time separately. Foreign/indirect calls count call overhead only.
- [Pipeline.cs](../bootstrap/Compiler/X64/Pipeline.cs) models target cores ([Zen 2](../bootstrap/Compiler/X64/Zen2.cs) baseline, [Zen 4](../bootstrap/Compiler/X64/Zen4.cs) upper) assuming L1 hits, adding 30% of misprediction cost on unresolved [`guessed` branches](pir.md#3-instructions-and-the-text-form) (excluding counted loop exits) at 2/7 ns per cycle, saturating at `u64.MAX`. Each estimate averages across dispatch-group start alignments.
- `prices/measured` checks the model against [best.txt](best.txt) / [best.puck](best.puck) (Steam Machine measured with trained branch prediction). It compares only rows whose function still has the machine code that was timed, which the row names, and lists the others as to be timed again; fewer than 15 comparable rows fail it.
- Multi-core loops ([plan.md](plan.md#loops-on-several-cores)) count as single-core for admission; the timing baseline adds a second 4-core line charging 10 µs wake latency on three helpers.

**Workload blocks.** Each [`workload` block](lang.md#what-a-function-usually-gets) estimates its specialized copy with literal arguments compiled in (keeping any per-element longest rate).
The interpreter runs 1,000 seeded cases to record branch taken shares, mean iterations, mean quotient bits, and `none`/redraw shares.
Mispredictions cost 23 cycles on Zen 2 (`Zen2.cs:46`) and 19 cycles on Zen 4 (`Zen4.cs:53`), adding the minority share's extra cost (loop exits charge no share; unreached loops count one iteration).
See `puckc --help` for `puckc prices --weave` and `puckc ask --code` (both support `--upper` for Zen 4).

**World ticks.** Longest stays at declared limits. For usual, `puckc prices` runs each solo world for 600 ticks without input (skipping paths taken `< 1/64` of runs; cheaper alternate paths do subtract their savings, floored at 0 in `Cost.cs:145-150`). Worlds that cannot run solo print why.

**Call records.** `spec/records/<world>.txt` stores 600-tick solo runs (ports stay `none`), keyed by world/node image digests and relative source offsets within each function.
Records come from the interpreter or `NodeHost` (Zen 2 features: SHA, no AVX-512; override directory with `PUCK_RECORDS`, or use `--record --anywhere` for trial records rejected by `usual/records`).
Each part captures call count, top 32 exact argument tuples, 32 sampled tuples with weights, view lengths/sortedness/low-bit spread, branch test/taken counts, and loop iterations (node records omit quotients).
- `usual/records` fails on stale digests or non-Zen-2 records, replays recorded calls against each `workload` block (branch shares within 0.2, estimated times within 25%), and skips blocks whose leading comment **contains** `Gallery model, not recorded` (citing gallery source file and line).
- Refresh records with `dotnet run --project bootstrap/Laws -c Release --no-build -- --record`.
- `puckc prices` prints `... by the worlds` lines using recorded counts (including constant-argument weighting where all call sites pass constants) and checks `prices/board` line-for-line against [prices.txt](prices.txt). Only landings run `puckc prices --keep`.

**Frame ops / recursion / stack.** Frame ops charge 5 per pass (begin, bind, push, draw, end). Recursive cycles charge the costliest member × `bound` (or depth-implied max). Stack frames (including return address and saved `rbp`) sum down the deepest call chain; cycles charge longest path between counted calls × `depth`; foreign/indirect calls reserve 8 MiB.

## 3. The CPU need

For plan `B` composed against predecessors `P` ([migrations](plan.md#6-migration-programs)):

```
cpu need(B)      = max over A in P ∪ {none} of (arena(A) + last(A) + slots(A) + beside(A, B))
                 + arena(B) + last(B) + slots(B) + running(B)
running(X)       = envs(X) + max TickInput(X)
beside(A, B)     = running(A)                where running(A) < running(B)
                 = running(A) − running(B)   otherwise
arena(X)         = X's arena size (multiple of 64)
last(X)          = arena(X) + ⌈arena(X) / 4096⌉ × 16, last good state + page digests (spec/plan.md §4)
slots(X)         = 64 + 3 × round(64 + round(P_X, 8) + P_X, 64)                      (spec/layout.md §10)
envs(B)          = Σ over instance blocks of 40 + 8 × inputs                           (spec/abi.md §1)
max TickInput(B) = 8 + 1 + 32 + 2 + 34 × (ports + asks) + 4 + Σ seats (4 + 14 × places + command size)
                 + 2 + Σ ports (14 + record size)
                 + 4 + Σ answers askers × (68 + question size)
                 + 2 + Σ asks places × (18 + answer size)
```

`P_X` is the present payload size. `B` reuses `A`'s environments and input if they fit; otherwise both need space.

## 4. The GPU need and the driver's check

Two frames in flight and two programs during replacement need `4 × round(round(P, 8) + P, 64)` bytes (excluding [slot headers](layout.md#10-present-blocks-and-snapshot-tags) and swapchain). See [pipeline checks](frame.md#2-the-gpu-subset).

## 5. Node pools and admission

The stub reserves `code` before mapping the node; each new binding takes its extent once until reclamation.
The node reserves `worlds` and `scratch` by name, commits initial scratch pages, and calls `host.seal` (later reserves return 0).
Prepare allocates arena/slots/running from `worlds`, indexes/layouts from `scratch`, and commits before acknowledging (exhaustion/commit failure → `BUD04`, `host.map` 101 → `BUD04`).
Worlds share plan code, bytes, and layouts while live.

The node has 4,096 world slots (OS backs pages on first use); `worlds`, `scratch`, and tick time bound concurrency, and [spawned-world questions](input.md#a-question-that-starts-a-world) wait when exhausted.
A world prepares its next plan only after its previous one is reclaimed; admission waits when `max retiring` plans await frame release (co-edited worlds do not block each other; missed deadlines log `NOD15`).

## 6. Outside memory

Measure private bytes via Windows `PrivateUsage` or Linux `Private_Clean + Private_Dirty` in `/proc/self/smaps_rollup`; subtract committed pools (`ours`) for `outside`.
