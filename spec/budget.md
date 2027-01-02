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

A world is admitted on every machine or on none. A compose checks every supported form whatever platform it writes.

| Figure | Follows from | Decides |
|---|---|---|
| cpu need, gpu need (`BUD01`, `BUD02`) | the layouts and what is declared | yes, when the plan is made |
| stack (`BUD07`) | the finished code after the passes, on every form | yes, when the plan is made |
| stack bytes of a [code table](plan.md#the-code-table) | the machine code of one processor, the deepest of its forms | no: it is held against the room that each thread has |
| tick and frame targets, `bake`, frame ops | what is declared, and the number of passes | no |
| size of the code | the machine code | no: a node whose `code` pool is full (`BUD04`) can take the world once it has room |
| time of a tick or a frame, limits of a card | the machine | no |

Each thread has 512 KiB for a world. Start at each begin, tick, export and applicable migration. Follow the open
calls in the finished code, through the bindings of imports, and take the deepest chain. Include saved registers and
return addresses. Charge 4,096 bytes for the host under the body of each split on that chain. A
[tail call](lang.md#tail-calls) that becomes a jump opens no frame. On a cycle charge the deepest stretch between
counted calls up to the depth limit, with the entry stretch first. A proved cycle uses its widest frame at its proved
depth. Add the deepest exit once.

Check x86-64 with and without the wider instructions, ARM64 and both forms of WebAssembly. On a page follow two
stacks separately across every import. One uses the frame in linear memory. The other models the browser's call
stack with `160 + 8 * (parameters + results + locals + v128 locals)` bytes per call. Count the locals declared after
numbering, with each vector occupying two words. Each stack must fit. The model gives no guarantee about a particular
browser. [system.js](web.md#2-memory) catches exhaustion and stops the tick.

Where `puckc` [reads the code of a page back](web.md) into machine code, both stacks of the page lie on that of the
thread, one on the other, so that code may take 1 MiB. Each stack of the page is held to its 512 KiB there too.

A missing form, frame or callee, an unresolved call, overflow or an unfinished walk refuses the plan. When a chain
exceeds the limit, `BUD07` gives the world, form, bytes needed and allowed and how that chain takes them.

### Reading an estimate

Frame recording counts five operations per pass.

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

Only the changing part of the [present fields](plan.md#6-present-fields) goes through
the three CPU slots. Each slot holds two ticks so a reader can blend them while
the writer publishes another slot. Fixed fields stay in the two state arenas above.

On the card two programs can overlap during replacement. Each has two frames
in flight so a writer can fill one while the card finishes the other. Each frame
needs both ticks. For `P` changing bytes per tick and `K` fixed bytes rounded up
to a word, charge `4 × roundUp(roundUp(P, 8) + P, 64) + K` bytes. At a switch
add the predecessor's fixed bytes until its draws retire. This excludes slot headers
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

The [scheduler](../src/node/scheduler.puck) has 512 KiB of stack for a world ([§2](#who-is-admitted)). The table holds [4,096 worlds](../src/std/contracts/boots.puck), and a node does not start with more (`NOD10`).
Nor does it start without a thread for its worker (`NOD11`). Without one for saves it saves only as the game ends.
A helper gets 512 KiB more for the host and node below the tick, and the launch thread has 8 MiB and more. On a machine
a helper also has room for [both stacks of a page](#who-is-admitted), which sets addresses aside and no memory.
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
