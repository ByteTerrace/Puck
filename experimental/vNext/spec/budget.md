# Budget

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

The composer enforces `cpu` (§3, `BUD01`) and `gpu` (§4, `BUD02`).
`bake` caps tiles in flight × tile bytes. Tick and frame targets
never block admission.

## 2. The plan's budget section

```
u64  cpu declared        u64  cpu need          (§3)
u64  gpu declared        u64  gpu need          (§4)
u64  tick time           sum of scheduled module instances’ worst-path picoseconds
u64  frame ops           CPU frame-program recording operations
u64  stack bytes         deepest proved entry-point stack (sizes worker stacks)
u64  bake declared
u32  n, targets[n]       {str profile, u64 tick ns, u64 frame ns}, sorted by profile
u32  max worlds          node plans: world limit; world plans: 0
u32  max retiring        node plans: retiring generation limit; world plans: 0
u32  n, pools[n]         node plans: {str name, u64 bytes}, sorted by name; world plans: none
```

Node plans set `cpu`, `gpu`, `bake`, needs and `targets` to zero; where the entry's state declares `worlds: [T; N]`,
`N` equals `max worlds` (`W011`). World plans with node limits or pools are refused (`BUD06`).

**Estimated tick time.** The [Deck model](../bootstrap/Compiler/X64/Zen2.cs)
charges 2/7 ns per cycle on the [worst path](../bootstrap/Compiler/Products/Cost.cs)
with L1 hits. Of 100 [choices by data](pir.md#3-instructions-and-the-text-form),
30 are guessed wrong; every other branch is predicted. Follow plan bindings. Use the
caller’s view length or the iteration limit. Charge foreign and indirect
calls for the call alone. Saturate at `u64.MAX`.

`puckc prices` and `puckc ask` say first what code usually takes, then this longest time.
The usual time leaves out code that seldom runs, such as the end of a type or the second word
of a sum, and takes each quotient as wide as most of its kind.
It still follows both branches of a program's choice and runs a loop to its iteration limit.

`puckc prices` compares the usual times with [prices.txt](prices.txt), and the longest where only that moved.
Only the landing updates that file with `puckc prices --keep`.
See [best.txt](best.txt) for per-function comparisons.

**Frame operations.** Count five per pass (begin, bind, push, draw, end).

**Stack.** Add each frame, including return address and saved `rbp`,
to its deepest callee under the plan's bindings. Charge foreign and
indirect calls 8 MiB to allow for driver compilation.

## 3. The CPU need

For plan `B` composed against predecessors `P` ([migration programs](plan.md#6-migration-programs)):

```
cpu need(B)      = max over A in P ∪ {none} of (arena(A) + slots(A) + beside(A, B))
                 + arena(B) + slots(B) + running(B)
running(X)       = envs(X) + inputs(X)
beside(A, B)     = running(A)                where running(A) < running(B)
                 = running(A) − running(B)   otherwise
arena(X)         = X's arena size (multiple of 4096)
slots(X)         = 64 + 3 × round(64 + round(P_X, 8) + P_X, 64)                      (spec/layout.md §10)
envs(B)          = Σ over instance blocks of round(24 + 8 × (reads + writes), 8)      (spec/abi.md §1)
inputs(B)        = rate(B) × max TickInput(B)
max TickInput(B) = 8 + 1 + 32 + 2 + 34 × (event ports) + 2 + Σ seats (4 + command size)
                 + 2 + Σ sampled ports (46 + record size)
                 + 2 + Σ inbound event ports capacity × (46 + max bytes)
                 + 2 + 10 × (outbound event ports)
```

`P_X` is the present payload size. A ticks until the switch. B reuses
A’s ring and environments if they fit. Otherwise reserve both.

## 4. The GPU need and the driver's check

Reserve `4 × round(round(P, 8) + P, 64)` bytes for two frames in flight
and two programs during replacement. This excludes [slot headers](layout.md#10-present-blocks-and-snapshot-tags)
and the swapchain. See [pipeline checks](frame.md#2-the-gpu-subset).

## 5. Node pools and admission

The stub reserves `code` before mapping the node. Each new binding takes its extent once until reclamation.
The node reserves `worlds` and `scratch` by name, commits initial scratch pages and calls `host.seal`. Later reserves return 0.
Prepare takes arena, slots and running storage from `worlds`, and indexes and layouts from `scratch`. It commits pages
before acknowledging. Lack of space or commit failure gives `BUD04`, as does `host.map` status 101.
The worker reserves a retirement place before acknowledging. At `max retiring` it defers admission until a place
returns on refusal or reclamation. A scheduled switch can miss its deadline while waiting (`NOD15`).

## 6. Outside memory

Driver, loader and window-system allocations lie outside the pools. Measure private bytes as Windows `PrivateUsage`
or Linux `Private_Clean + Private_Dirty` in `/proc/self/smaps_rollup`. Subtract committed pools (`ours`) for `outside`.
