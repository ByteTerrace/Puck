# Budget

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

The composer enforces `cpu` (§3, `BUD01`) and `gpu` (§4, `BUD02`).
The plan records `bake`, tick and frame targets without enforcing them.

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

Node plans set `cpu`, `gpu`, `bake`, needs and `targets` to zero. An entry’s
`worlds: [T; N]` must match `max worlds` (`W011`). World plans cannot set node limits or pools (`BUD06`).

**Tick time.** The plan uses the [longest estimate](../bootstrap/Compiler/Products/Cost.cs),
including rare paths and full-width quotients. The usual estimate skips
rare paths and uses typical quotient widths. Both follow plan bindings
and the caller’s view length or iteration limit. A loop that only the data
ends, as Stein's in `Wholes.gcd`, has no count without cases: the usual
estimate charges one wrong guess at its end, and `puckc prices` gives the
time of a turn beside that of the call. Foreign and indirect calls count
for the call alone.

The [Deck model](../bootstrap/Compiler/X64/Zen2.cs) assumes L1 hits and
correct predictions, then adds 30% of the extra cycles for mispredicting
all unresolved [`guessed` branches](pir.md#3-instructions-and-the-text-form)
except loop exits that a count decides. It charges 2/7 ns per cycle and saturates at `u64.MAX`.

Each [`usual` block](lang.md#what-a-function-usually-gets) is priced alone, on a
line of its own beside the function's lines, as the copy that a caller gets with
the numbers written in the call. Versions and calls that no block describes keep
their price, and a block over a view keeps the function's longest per element. Its 1,000 cases run in the interpreter first, from a seed of the block's
name. They give each question the share in which it held, each loop its turns,
and `none` and redraws their shares, printed beside the price. The usual
estimate takes a question's more frequent way, charges its other share as wrong
guesses of 23 cycles, and adds that share of what the other way costs.

Each world's calls of standard functions are recorded in `spec/records/<world>.txt`,
in parts that each say how they were made. The interpreter runs the world's own
`begin` and ticks from genesis, its arena and environments laid out as the node
lays them. The laws' NodeHost runs the native node on a build that notes each
call of a standard function: the inliner keeps those calls, and each body writes
its arguments into a ring that the host reserved. Both compile a standard
function's callers as the recording build does, keeping its calls, so that its
questions stay in its own body at their source positions.

A part keeps, over 600 ticks, each function's calls and its 32 most common
argument tuples counted exactly, then 32 drawn from the rest by their counts, each
standing for its share of them. A view is kept by its length, a reference by what
the function reads through it, and the interpreter also says of a view of whole
numbers whether it came in order and how many low bits its values differ in. The
run itself counts how often each question of a function's own code was asked and
held and how each loop turned, every one listed, asked or not.

A record is keyed by the code images that shape its calls, the world's and the
node's, not by the plan, whose budget carries the price model's estimate of the
tick. A question or loop is counted by its distance from the first source position
of its function's body, so that an edit above it in the file moves nothing. A record
is made with the target's processor features, Zen 2's: the recording node is built
to see SHA and no AVX-512, so it must run on a processor with SHA, and it names
the machine it ran on. Elsewhere `--record --anywhere` makes a trial, into another
folder named by PUCK_RECORDS, which the law refuses.

The law `usual/records` names a record whose code has changed, or that was made
without the target's features. It holds
each block to the calls: run through the block's copy, they and the block's cases
must ask each question in shares within 0.2 and cost within a quarter. It runs
every recorded function again from its record and names each one whose replay
parts from the run: a question one asks and the other never does, a share 0.2
apart, or a loop's turns a quarter apart. One command refreshes every record:

```text
dotnet run --project bootstrap/Laws -c Release --no-build -- --record
```

A block whose comment begins `Gallery model, not recorded` describes calls read
from old Puck's gallery, which vNext does not have yet, and names the file and line
it rests on. No record bears on it: it is held by reading, not by a run.

Beside each exported function that a record shows a world calling, `puckc prices`
adds a line `... by the worlds`: the recorded calls, run through the function as
its module compiles it alone, give its shares. A record also names the arguments
that every call site writes as a constant; the line then gives the price with them
written in as well, as each caller's copy has them, weighed by the calls. A line
whose replay parts from the run is withdrawn, and the board says why; it keeps
the line [prices.txt](prices.txt) has, for the replay cannot price it now, which
says nothing of its price. Recording again brings it back.

`puckc prices` compares usual times with [prices.txt](prices.txt) and
lists changes to the longest alone separately. Only the landing updates
the file with `puckc prices --keep`. See [best.txt](best.txt) for comparisons.

**Frame operations.** Five per pass (begin, bind, push, draw, end).

**Stack.** Each frame, including return address and saved `rbp`, adds
to its deepest callee under the plan’s bindings. Foreign and indirect
calls count as 8 MiB to allow for driver compilation.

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
A’s ring and environments if they fit. Otherwise both need space.

## 4. The GPU need and the driver's check

Two frames in flight and two programs during replacement need
`4 × round(round(P, 8) + P, 64)` bytes. This excludes [slot headers](layout.md#10-present-blocks-and-snapshot-tags)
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
