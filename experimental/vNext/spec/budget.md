# Budget

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

The composer enforces `cpu` (§3, `BUD01`) and `gpu` (§4, `BUD02`).
The plan records `bake`, tick and frame targets without enforcing them.
Keep timing estimates outside the plan so pricing never delays an edit.

## 2. The plan's budget section

```
u64  cpu declared        u64  cpu need          (§3)
u64  gpu declared        u64  gpu need          (§4)
u64  frame ops           CPU frame-program recording operations
u64  stack bytes         deepest proved entry-point stack (sizes worker stacks; a world's is at most 768 KiB, BUD07)
u64  bake declared
u32  n, targets[n]       {str profile, u64 tick ns, u64 frame ns}, sorted by profile
u32  max worlds          node plans: world limit; world plans: 0
u32  max retiring        node plans: retiring generation limit; world plans: 0
u32  n, pools[n]         node plans: {str name, u64 bytes}, sorted by name; world plans: none
```

Node plans set `cpu`, `gpu`, `bake`, needs and `targets` to zero. An entry’s
`worlds: [T; N]` must match `max worlds` (`W011`). World plans cannot set node limits or pools (`BUD06`).

### Estimates and admission

Use the [one-core cost](plan.md#loops-on-several-cores) for admission.
Sum scheduled module instances. The longest estimate includes rare paths,
full-width quotients and questions from possible askers. Charge a recursive
cycle at its costliest function times the total call bound.

Usual estimates use observed loop counts, branch shares and quotient widths
when available. The [model](../bootstrap/Compiler/Products/Cost.cs) assumes
L1 hits. Overlapping instructions and calls make isolated estimates
nonadditive. Keep the baseline target for comparisons with [prices.txt](prices.txt).
An edit that changes only a [workload](lang.md#what-a-function-usually-gets)
can change an estimate without changing the image.

### Call records

Each `spec/records/<world>.txt` binds observations to the code images of
the world and headless node. Each part covers 600 ticks with the world
alone and no peer inputs. Keep standard calls separate during recording
so inlining cannot shift branch counts into callers.

| Field | Meaning |
|---|---|
| `×` | Exact frequency for the 32 most common argument tuples |
| `~` | Weighted sample of up to 32 other tuples |
| `ask` | Branch taken / evaluated |
| `loop` | Iterations / entries |
| `divide` | Total quotient bits / divisions |

Branch and loop offsets start at the function body so edits above it
preserve the keys. Views record length, references the values read.
The interpreter also tracks integer view order and differing low bits.

[`usual/records`](../bootstrap/Laws/CallRecordLaws.cs) rejects stale images
and records without baseline features (SHA, no AVX-512). It compares
workloads with replayed calls. Branch shares may differ by 0.2 and estimated
times by 25%. The [gallery exception](lang.md#what-a-function-usually-gets)
requires a source citation.

Charge five frame operations per pass for begin, bind, push, draw and end.

**Stack.** Each frame, including return address and saved `rbp`, adds
to its deepest callee under the plan’s bindings. A cycle of calls takes the frames of its longest way from one counted call to the next,
times its depth. Foreign and indirect
calls count as 8 MiB to allow for driver compilation.

## 3. The CPU need

For plan `B` composed against predecessors `P` ([migration programs](plan.md#6-migration-programs)):

```
cpu need(B)      = max over A in P ∪ {none} of (arena(A) + last(A) + slots(A) + beside(A, B))
                 + arena(B) + last(B) + slots(B) + running(B)
running(X)       = envs(X) + max TickInput(X)
beside(A, B)     = running(A)                where running(A) < running(B)
                 = running(A) − running(B)   otherwise
arena(X)         = X's arena size (multiple of 64)
last(X)          = arena(X) + ⌈arena(X) / 4096⌉ × 16, the state after the last completed tick
                   and the digests of its pages                                        (spec/plan.md §4)
slots(X)         = 64 + 3 × round(64 + round(P_X, 8) + P_X, 64)                      (spec/layout.md §10)
envs(B)          = Σ over instance blocks of 40 + 8 × inputs                           (spec/abi.md §1)
max TickInput(B) = 8 + 1 + 32 + 2 + 34 × (ports + asks) + 2 + Σ seats (4 + command size)
                 + 2 + Σ ports (14 + record size)
                 + 4 + Σ answers askers × (60 + question size)
                 + 2 + Σ asks places × (18 + answer size)
```

`P_X` is the present payload size. A ticks until the switch. B reuses
A’s environments and input if they fit. Otherwise both need space.

## 4. The GPU need and the driver's check

Two frames in flight and two programs during replacement need
`4 × round(round(P, 8) + P, 64)` bytes. This excludes [slot headers](layout.md#10-present-blocks-and-snapshot-tags)
and the swapchain. See [pipeline checks](frame.md#2-the-gpu-subset).

## 5. Node pools and admission

The stub reserves `code` before mapping the node. Charge each binding once
until reclamation. Before `host.seal`, the node reserves `worlds`, `scratch`
and `saves`. Preparation commits arenas, slots and running storage in `worlds`
and indexes and layouts in `scratch`. Sharing a plan shares code, plan bytes
and layouts. If `saves` lacks room, [checkpoint on exit](release.md#installed-worlds-and-replays).

The shipped nodes allow 4,096 worlds. Memory or time can limit admission
sooner. A [new world request](input.md#a-question-that-starts-a-world)
waits for capacity. Allocation or commit failure and `host.map` status 101
give `BUD04`.

A world prepares its next plan only once its last one is reclaimed. While `max retiring` plans of the node wait for
frames to release them, admission waits too, except that the worlds of one edit do not wait for each other. A
scheduled switch can miss its deadline while waiting (`NOD15`).

## 6. Outside memory

Driver, loader and window-system allocations lie outside the pools. Measure private bytes as Windows `PrivateUsage`
or Linux `Private_Clean + Private_Dirty` in `/proc/self/smaps_rollup`. Subtract committed pools (`ours`) for `outside`.
