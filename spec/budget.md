# Budget

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

The [composer](../src/compiler/composer.puck) refuses a world that exceeds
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
It reads the section too. The [stub](../src/host/plan.puck)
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
| stack (`BUD07`) | the [steps that the source means](../src/compiler/stack_counts.puck), before functions go into each other or a processor has a part in them | yes, when the plan is made |
| stack bytes of a [code table](plan.md#the-code-table) | the machine code of one processor, the deepest of its forms | no: it is held against the room that each thread has |
| tick and frame targets, `bake`, frame ops | what is declared, and the number of passes | no |
| size of the code | the machine code | no: a node whose `code` pool is full (`BUD04`) can take the world once it has room |
| time of a tick or a frame, limits of a card | the machine | no |

`BUD07` counts each function with all its values and buffers as if nothing shared a place, with 160 bytes for the call,
and allows 512 KiB for a call with all that it calls. A thread has 768 KiB for the code of a world. A frame of the code
shares places, so it is smaller. Nothing proves that for all code, so [`puckc states`](../src/puckc/README.md) holds each
world of the checkout to it for every form of its code. Code that takes more than the 768 KiB all the same is a fault of the compiler,
which says so (`BUD07`), and then the world has no plan there.

### Reading an estimate

[`puckc prices`](../src/puckc/ticked.puck) runs each world alone and without
input for 600 ticks. Its line `world <name>` adds what `tick` of all instances
takes, usually and at the longest. Calls that answer another world are not in it.
[Stack depth](../src/compiler/linker.puck) follows
the deepest call chain, including saved registers and return addresses.
The composer allows 8 MiB for an unresolved system call. Frame recording
counts five operations per pass.

[Costs](../src/compiler/costs.puck) estimates emitted instructions
with L1 hits, averaged over dispatch alignments. Longest includes rare
paths and full quotient widths. Usual uses branch and loop estimates.
See [Cores](../src/compiler/cores.puck)
for clocks and branch penalties.

An estimate cannot predict data-dependent store dependencies. Repeated
updates to one table entry can serialize a loop that runs quickly on
distinct entries. Compare [measured loops](loops.txt) before relying on
the estimate.

`puckc ask` runs at most 2^26 instructions of a function and what it calls
through the model for each question. Beyond that, as for most functions of
the compiler, it says so and gives the time without what the function calls.

For an unknown loop length, the estimate
compares 100, 200 and 300 elements, or 25,600, 51,200 and 76,800 where a turn
takes more than one. A loop that its data ends has 10 and 20 turns.
`each` gives the slope per element.
`at 100 each` describes nested loops without a constant slope.
`no limit known` gives no duration. Foreign calls include only call overhead.
A function that calls itself takes as many calls as its workload makes. Without
one, `depth not known` stands for its usual time, and its longest has all that
the limit allows.

A [workload](lang.md#what-a-function-usually-gets) supplies branch shares, loop
counts and quotient widths. Of a loop it also supplies how its turns
[spread](../src/compiler/spreads.puck), for the branches that a pass makes on
their number, such as whether they fill a block. The estimator
needs 1,000 accepted calls in at most 2,000 seeded draws.
Each line of [the list](prices.txt) has a mark behind its two times: `-` where
the usual one was counted, `guess` for loops that nobody counted, there or in
what is called, and `depth` for such calls. `/guess` behind it says so of the
longest time. `puckc prices` compares marked lines apart from the others.
Lines `by the worlds` have what each world did in 600 ticks of its own, alone
and without input, in the interpreter: the calls, branches and turns are counted
in today's code. What only the node calls has none.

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

The stub reserves `code` before mapping the node. Each live binding takes its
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
256 KiB for the launcher and node below the tick. Helpers also get 1 MiB.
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
