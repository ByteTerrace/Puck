# Budget

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

The composer enforces `cpu` (§3, `BUD01`) and `gpu` (§4, `BUD02`).
The plan records `bake`, tick and frame targets without enforcing them. It holds no estimate of the tick:
a price takes longer than the rest of an edit, so only `puckc compose` and `puckc prices` make one, after the plan.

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

**Tick time.** The tick of a world is the sum over its scheduled module instances. The longest tick also decides a
question of every world that can ask. `puckc compose` prints the [longest estimate](../bootstrap/Compiler/Products/Cost.cs),
including rare paths and full-width quotients. The usual estimate skips
rare paths and uses typical quotient widths. Both follow plan bindings
and the caller’s view length or iteration limit. An unknown count is at most
what the comparisons on the way to its loop leave it: after `n <= 8`, a loop to
`n` turns at most 8 times. A loop that carries its exit test once for each way
around is ended by those copies together. A function whose loop counts toward an
end that the call does not say, and that may lie past 200, is priced at 100 and
at 200 elements, and the board says what each takes. A function that
[leaves a type open](lang.md#a-type-left-open) is priced for `u32`, as its line says: `Maps.get for u32 to u32`. A data-ended loop, such as
Stein’s loop in `Integers.gcd`, has no iteration count without cases. The usual
estimate charges one misprediction at its exit, and `puckc prices` prints the
time per iteration (`a turn`) beside the call time. Foreign and indirect calls
count for the call alone.

The [pipeline](../bootstrap/Compiler/X64/Pipeline.cs) runs code on a
[core](../bootstrap/Compiler/X64/Core.cs): its widths, buffers, load, division
and miss costs, clock and the row of each instruction. The commands and the board use
the [Deck's core](../bootstrap/Compiler/X64/Zen2.cs); [Zen 4's](../bootstrap/Compiler/X64/Zen4.cs)
is the upper end's. Each has a row for every instruction the compiler emits. The model assumes L1 hits and
correct predictions, then adds 30% of the extra cycles for mispredicting
all unresolved [`guessed` branches](pir.md#3-instructions-and-the-text-form)
except counted loop exits. It charges 2/7 ns per cycle and saturates at `u64.MAX`.
A core begins code at any slot of a dispatch group, and a start can cascade
through a unit that many instructions share, so every price is the mean of runs
from each slot of the first group. The law `prices/measured` holds the model to
the cycles [best.txt](best.txt) measured on the Deck and the Steam Machine, each
function priced on its probe's source and cases ([best.puck](best.puck)), as compiled now: the
Steam Machine's with every jump guessed right, as it learned its cases by heart.

A loop that runs on [several cores](plan.md#loops-on-several-cores) counts as if one core ran all of its steps, as a plan has to be admitted on a machine that
has no other core to give. For a second line of such a world the board shares its loops among four cores, of which three begin 10 µs late, as a
helper sleeps between two ticks and takes that long to wake.

**Usual blocks.** Each [`workload` block](lang.md#what-a-function-usually-gets) is
timed alone on its own line beside the function’s lines, using the specialized
copy with literal arguments compiled in. Versions and calls that no block covers
keep their own estimated times. A block for a function with a per-element longest
rate keeps that rate.

The interpreter first runs 1,000 cases from a seed derived from the block’s name.
These runs measure each branch’s taken share, each loop’s mean iterations, each
division’s mean quotient bits, which set its time in place of the typical width, and
the `none` and redraw shares printed beside the estimated time. The usual
estimate takes each branch’s more frequent direction, charges the minority share
as 23-cycle mispredictions, and adds that share of the minority path’s extra cost.
A jump out of a loop takes no share: the loop ends after its measured turns,
and a loop that no case reached turns once.
`puckc prices --weave` prices each block again on the same cases with every call
kept a call, so that each function it reaches runs as its own body, for the low
end on Zen 2 or with `--upper` the upper end on Zen 4: the gap is what weaving
the functions together gives.
`puckc ask Module.function --code` prints a standard function's machine code for
the baseline target (Zen 2) with per-instruction latency, µops, per-statement
usual cycles, and recorded world call rates; `--upper` compiles standalone for
the upper target (Zen 4) and estimates timing on Zen 4.

**A world's tick.** The longest tick stays at the limits, whatever a world does.
For the usual one, `puckc prices` plays each world in the interpreter, alone and
without input, for 600 ticks from genesis, and prices each block's tick with the
branches, turns, quotients and cleared bytes of that play, as a `workload` block's
copy with those of its cases. A branch that only a less usual path meets counts
by the product of the two shares. A path taken less than once in 64 runs is left
out, and one that is cheaper than the usual path takes nothing off. A world that cannot be played alone
has no line, and the board says why.

**Call records.** Each world’s calls to standard functions are recorded in
`spec/records/<world>.txt`, in parts that state how they were made. The
interpreter runs the world’s `begin` and ticks from genesis with the same arena
and environment layout as the node. In the laws, `NodeHost` runs the native node
on a recording build whose inliner keeps calls to standard functions while each
body writes its arguments into a host-reserved ring. Both compile callers to keep
those calls so each standard function’s branches stay in its own body at their
source positions.

Each world runs alone, so its [ports](input.md#5-ports) stay `none`.

Each part covers 600 ticks. It records each function’s call count, its 32 most
common argument tuples counted exactly, and 32 tuples sampled from the rest by
frequency, each weighted by its share. A view records its length and a reference
records the values read through it. The interpreter also records whether an
integer view arrived sorted and how many low bits its elements differ in. The run
counts how often each branch of the function’s own code was tested and taken and
how many iterations each loop ran, listing every branch and loop even when
unreached.

A record is keyed by the world and node code images that shape its calls. Each branch or loop is
keyed by its offset from the first source position in the function body, so edits
above the function move nothing. Records use Zen 2 features (SHA and no AVX-512),
so recording requires a processor with SHA and names the host machine. Setting
`PUCK_RECORDS` directs records to another folder. On a processor without SHA,
`--record --anywhere` writes trial records that `usual/records` refuses.

The law `usual/records` fails on any record whose code digest changed or that was
made without Zen 2 features. For each `workload` block, it replays recorded calls
through the block’s copy and requires branch shares within 0.2 and estimated
times within 25%. A block whose leading comment contains
`Gallery model, not recorded` models calls from an unported world (naming the
source file and line it rests on) and is skipped by `usual/records`. This
replay is the only one: it asks whether a block describes the calls that the
worlds make. Refresh all records with:

```text
dotnet run --project bootstrap/Laws -c Release --no-build -- --record
```

A block whose comment begins `Gallery model, not recorded` describes calls read
from the old engine's gallery and names the file and line it rests on. No record
bears on it, so it is held by reading, not by a run.

For each exported CPU function and called generic version that a record invokes,
`puckc prices` adds a `... by the worlds` line. It runs no call again. A record
counts, in the function's own body, how often each branch held, how many turns
each loop took and how many bits each quotient had, and the line is the price of
the code with those counts, in the function and in every standard function that
it calls. The node records no quotients, so a division that only it ran keeps the
usual width. A condition of several parts is counted as a whole, and its first
part gets the whole share. When every call site in the recorded build passes a
constant for an argument, the line also reports the time with those constants
compiled in, weighted by call counts.

`puckc prices` compares usual times with [prices.txt](prices.txt) and
lists changes to the longest alone separately. Only the landing updates
the file with `puckc prices --keep`. The law `prices/board` requires the board
that the Deck's core prices to be the file, line for line. See [best.txt](best.txt) for comparisons.

**Frame operations.** Five per pass (begin, bind, push, draw, end).

**Functions that call themselves.** The estimate walks each function of a cycle of calls once, and counts the dearest of them for every
call that the [limits](lang.md#functions-that-call-themselves) allow: `bound`, or what the depth allows. That is the usual time too.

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

The stub reserves `code` before mapping the node. Each new binding takes its extent once until reclamation.
The node reserves `worlds` and `scratch` by name, commits initial scratch pages and calls `host.seal`. Later reserves return 0.
Prepare takes arena, slots and running storage from `worlds`, and indexes and layouts from `scratch`. It commits pages
before acknowledging. Lack of space or commit failure gives `BUD04`, as does `host.map` status 101.
Worlds share the code of a plan, its bytes and its layouts, which stay open while one of them runs it.

The node has places for 4,096 worlds. The OS gives a page of its tables memory once a world stands there. So `worlds`, `scratch` and the
time of an instant decide how many run, and a [question](input.md#a-question-that-starts-a-world) waits while one of them is used up.

A world prepares its next plan only once its last one is reclaimed. While `max retiring` plans of the node wait for
frames to release them, admission waits too, except that the worlds of one edit do not wait for each other. A
scheduled switch can miss its deadline while waiting (`NOD15`).

## 6. Outside memory

Driver, loader and window-system allocations lie outside the pools. Measure private bytes as Windows `PrivateUsage`
or Linux `Private_Clean + Private_Dirty` in `/proc/self/smaps_rollup`. Subtract committed pools (`ours`) for `outside`.
