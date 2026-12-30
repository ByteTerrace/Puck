# Budget

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

The composer refuses a world that exceeds
`cpu` (`BUD01`) or `gpu` (`BUD02`). It records `bake`, tick and frame targets
without enforcing them. The [plan](plan.md#3-the-plans-bytes) stores no tick estimate.

## 2. The plan's budget section

```
u64  cpu declared        u64  cpu need          (§3)
u64  gpu declared        u64  gpu need          (§4)
u64  frame ops           CPU frame-program recording operations
u64  bake declared
u32  n, targets[n]       {str profile, u64 tick ns, u64 frame ns}, sorted by profile
u32  max worlds          node plans: world limit; world plans: 0
u32  max retiring        node plans: retiring generation limit; world plans: 0
u32  n, pools[n]         node plans: {str name, u64 bytes}, sorted by name; world plans: none
```

[Blueprints](../src/std/contracts/blueprints.puck) writes these fields in order.
It reads the section too. The [host](../src/host/plan.puck)
skips to the pools, so even a node writes the unused fields.
Node plans zero the world budgets, needs and target count. If the entry state
has a `worlds` array, its length must match `max worlds` (`W011`).
World plans have no node limits or pools (`BUD06`).

### Who is admitted

A world is admitted on every machine or on none. So whatever decides it follows from the world alone, and what a machine
has to say of it only tells how well it runs there:

| Figure | Follows from | Decides |
|---|---|---|
| cpu need, gpu need (`BUD01`, `BUD02`) | the layouts and what is declared | yes, when the plan is made |
| stack (`BUD07`) | the steps that the source means, before functions go into each other or a processor has a part in them | yes, when the plan is made |
| stack bytes of a [code table](plan.md#the-code-table) | the machine code of one processor, the deepest of its forms | no: it is held against the room that each thread has |
| tick and frame targets, `bake`, frame ops | what is declared, and the number of passes | no |
| size of the code | the machine code | no: a node whose `code` pool is full (`BUD04`) can take the world once it has room |
| time of a tick or a frame, limits of a card | the machine | no |

`BUD07` counts each function with all its values and buffers as if nothing shared a place, with 160 bytes for the call,
and allows 512 KiB for a call with all that it calls. A thread has 768 KiB for the code of a world. A frame of the code
shares places, so it is smaller. Nothing proves that for all code.

A loop that runs on several cores has the host under its steps, with 4,096 bytes of stack. The count has no part of
that: which loops run so the passes decide, and whether a world is admitted hangs on its source alone. What a thread
has beside the count holds it. Through the calls of a world, at most 16 loops that may run on several cores stand
inside each other, whether the passes split them or not, and `BUD07` refuses a world with more. One function adds one
to those of what it calls from inside its loops, and a loop whose turns call a function that calls itself counts for
nothing, since it stays as it is.

[`puckc states`](../src/puckc/README.md) holds each world of the checkout, for every form of its code, to its count and
the 64 KiB of 16 such loops. Code that takes more than the 768 KiB is a fault of the compiler, which says so (`BUD07`),
and then the world has no plan there.

### Reading an estimate

Stack depth follows
the deepest chain of open calls, including saved registers and return addresses.
A [tail call](lang.md#tail-calls) on a cycle opens none, so a cycle of them counts once.
The composer allows 8 MiB for an unresolved system call. Frame recording
counts five operations per pass.

`puckc ask <Module.function>` says what a call costs on a Steam Deck (Zen 2), usually and at the longest, one line
for each `workload` of the function, and `--code` says it behind the code. It builds the module for that, as code of the
baseline target for Windows whatever asks, so that a price is the same everywhere. A function that leaves a type or a
number open, a shader, and code that the passes cannot make from the module's file have no line.

The estimate is of emitted instructions with L1 hits, averaged over dispatch alignments. Longest includes rare paths and
full quotient widths. Usual uses branch and loop estimates. See [Cores](../src/compiler/cores.puck) for clocks and
branch penalties.

An estimate cannot predict data-dependent store dependencies. Repeated
updates to one table entry can serialize a loop that runs quickly on
distinct entries. Compare [measured loops](loops.txt) before relying on
the estimate.

The model runs at most 2^26 instructions of a function and what it calls for one time. Beyond that, as for most
functions of the compiler, `ask` says that no time is known. Where a loop has no limit that anybody knows, the time is
that of 100 elements and of 10 turns of a loop that its data ends, and the line says so. A line that says `guess` has
loops that nobody counted. A function that calls itself has `depth not known` for its usual time, and its longest has
all that the limit allows.

A [workload](lang.md#what-a-function-usually-gets) says how usual calls go: how often each branch holds and how often
a processor does not foresee it, the turns of each loop, the bits of the quotients and the arms of a `match`. The cases
are drawn by the name of the block, run in the interpreter over the steps that the passes leave, and counted there
([Pricing](../src/compiler/whole/pricing.puck)): 1,000 accepted calls in at most 2,000 draws, and no clock is read. Only
who asks a price or measures runs a `workload` this way. A build does not, and its code hangs on no case.

## 3. The CPU need

At a switch from A to B, the old state and its snapshots must survive until
readers release them. The [node](../src/node/scheduler.puck) can reuse A's
input and environment storage only if B fits. With no predecessor, omit A.
`roundUp(n, k)` rounds n up to a multiple of k.

```
cpu need         = resting(A) + resting(B) + running(B)
                   + (running(A) if running(A) < running(B) else running(A) − running(B))
resting(X)       = 2 × arena(X) + ⌈arena(X) / 4096⌉ × 16 + slots(X)
slots(X)         = size of the present region with 3 slots, including headers
running(X)       = envs(X) + 16 × data + max TickInput(X)
envs(X)          = Σ instance blocks (40 + 8 × inputs)
max TickInput(X) = 55 + Σ seats (4 + 14 × max(1, places) + command size)
                   + Σ ports (48 + record size)
                   + Σ data (34)
                   + Σ asks (34 + places × (18 + answer size))
                   + Σ answers (askers × (68 + question size))
```

The second arena holds the [last good tick](plan.md#a-tick-that-fails) with
a 16-byte digest per page. See [present region size](layout.md#10-present-blocks-and-snapshot-tags).
Each [data](lang.md#data) input takes 16 bytes for its address and length, and 34 for a route.
In [TickInput](input.md), a seat with zero encoded places still has one player
record. The [node reader](../src/node/plans.puck) and composer must agree
on that size even for a seat without a connected device.

## 4. The GPU need and the driver's check

For `P` bytes of present data, two frames in flight per program and two programs require
`4 × roundUp(roundUp(P, 8) + P, 64)` bytes. This excludes slot headers
and the swapchain. [Device limits](frame.md#4-the-frame-program) apply separately.

## 5. Node pools and admission

The host reserves `code` before mapping the node. Each live binding takes its
extent once. The node reserves `worlds`, `scratch` and `saves` by name and
commits the initial scratch pages before `host.seal` closes reservations.
Preparation takes arenas, slots and running storage from `worlds`, and indexes
and layouts from `scratch`. It commits pages before acknowledging.
Exhaustion, commit failure and `host.map` error 101 give `BUD04`.
Worlds on the same plan can share a mapping. If the `saves` pool cannot hold
a world's arena, that world plays on but saves only at shutdown.

The [scheduler](../src/node/scheduler.puck) has 768 KiB of stack for a world ([§2](#who-is-admitted)). The table holds [4,096 worlds](../src/std/contracts/boots.puck), and a node does not start with more (`NOD10`).
Nor does it start without a thread for its worker (`NOD11`). Without one for saves it saves only as the game ends.
On Windows the launch thread has 1 MiB of stack, so the limit leaves
256 KiB for the host and node below the tick. Helpers also get 1 MiB.
[Spawn requests](input.md#a-question-that-starts-a-world) wait for space.
In live play they also wait when existing worlds take over 75% of elapsed
time. The scheduler uses observed work for this decision.
Offers wait while the world is reserved or `max retiring` generations await
reclamation. A missed scheduled switch gives `NOD15`.

## 6. Outside memory

Nothing here measures the private memory outside the pools. For an estimate by
hand, subtract the committed pool bytes from Windows `PrivateUsage`. On Linux
subtract from `Private_Clean + Private_Dirty` in `/proc/self/smaps_rollup` the
same two of the pools' own mappings in `/proc/self/smaps`: a page that is
committed and was never touched counts in neither.
