# Budget

A world declares how much memory it can use and, optionally, how fast it
should run. The compiler checks each world in isolation. At run time,
the node also has to fit all active worlds, incoming edits and retiring
plans into a set of shared memory pools. Passing the compiler's checks
doesn't guarantee admission to a busy node.

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

In this example, the world can use 64 KiB of CPU memory and 1 MiB of GPU
memory. Its timing targets on the `deck` profile are 20 microseconds per
tick and 1 millisecond per [frame](frame.md#7-gpu-timing-by-pass).

| Entry | Units | Meaning |
|---|---|---|
| `cpu`, `gpu` | `B`, `KiB`, `MiB` or `GiB` | Required. The [composer](../src/compiler/composer.puck) rejects a world that exceeds either limit (`BUD01` for CPU, `BUD02` for GPU). |
| `bake` | Same as `cpu` | Optional memory declaration. The compiler records the value without enforcing it. |
| `tick`, `frame` | `ns`, `us` or `ms` followed by `@ profile` | Optional performance targets. Specify each at most once per profile. A missed target does not prevent compilation. |

Use whole numbers. A memory amount of zero can omit the unit. The
[plan](plan.md#2-the-plans-bytes) stores targets in nanoseconds and
contains no tick estimate.

## 2. The plan's budget section

```
u64  cpu declared        u64  cpu need          (§3)
u64  gpu declared        u64  gpu need          (§4)
u64  frame ops           CPU frame-program recording operations
u64  stack bytes         deepest entry stack across both instruction sets
u64  bake declared
u32  n, targets[n]       {str profile, u64 tick ns, u64 frame ns}, sorted by profile
u32  max worlds          node plans: world limit; world plans: 0
u32  max retiring        node plans: retiring generation limit; world plans: 0
u32  n, pools[n]         node plans: {str name, u64 bytes}, sorted by name; world plans: none
```

[Blueprints](../src/std/contracts/blueprints.puck) reads and writes this
sequence. The [stub](../src/stub/plan.puck) skips directly to the pools,
so both plan kinds must include every field.

- A node plan sets the world budgets, memory requirements and target count
  to zero. If the entry state has a `worlds` array, its length must match
  `max worlds` (`W011`).
- A world plan must set both node limits and the pool count to zero (`BUD06`).

### Reading an estimate

[Longest tick](../src/compiler/composer.puck) adds the ticks of all
instances and one call per possible asker for each answer. A deferred answer
adds one more call. [Stack depth](../src/compiler/linker.puck)
includes saved registers and return addresses on the deepest call chain.
The composer allows 8 MiB for an unresolved system call. Each pass adds
five operations to the frame recording estimate.

The [cost model](../src/compiler/costs.puck) estimates execution time for
the emitted instructions. It assumes L1 cache hits and averages over
instruction alignments at dispatch. The *usual* estimate uses branch and
loop frequencies. The *longest* estimate includes rare paths and full-width
quotients. [Cores](../src/compiler/cores.puck) supplies the clock rates
and branch penalties.

Neither estimate bounds elapsed time. For example, each update to the
same table entry may have to wait for the previous write. Updates to
different entries may overlap. The model can't predict which indices the
program will use. Compare the [measured loops](loops.txt) to see how this
affects estimates.

For each question, `puckc ask` limits the model to 2²⁶ instructions across
the function and its callees. If the call tree exceeds that limit, the
tool says so and reports the time for the function alone.

For an unknown loop length, the estimate
compares 100, 200 and 300 iterations. `each` gives the slope per element.
`at 100 each` gives a total for nested loops whose cost per element
varies. `no limit known` gives no duration. Foreign calls contribute only
the overhead of making the call. For recursion, the usual time uses the
number of calls observed in the workload. Without that information, the
tool reports `depth not known` for the usual time and uses the declared
limit for the longest time.

A [workload](lang.md#what-a-function-usually-gets) supplies branch
frequencies, loop counts and quotient widths. The [distribution of loop
counts](../src/compiler/spreads.puck) also helps estimate compiler-generated
branches, such as a check for enough elements to fill a block. The model
requires 1,000 accepted calls from at most 2,000 seeded draws.

The [price table](prices.txt) lists the usual and longest times, followed
by a mark that describes the evidence for the usual estimate.

| Mark | Interpretation |
|---|---|
| `-` | The model had counts for the usual case. |
| `guess` | At least one loop in the function or a callee lacked a count. |
| `by N` | One iteration processes `N` elements. |
| `turn` | The number of elements per iteration is unknown. Read `each` as the cost per iteration. |
| `depth` | The recursion depth is unknown. |
| `/guess` | The longest estimate also relies on an assumed loop count. |

`puckc prices` compares entries that rely on estimates separately.
For rows marked `by the worlds`, the interpreter runs each world alone
for 600 ticks without input and counts calls, branches and loop iterations
in the current code. Functions called only by the node have no such row.

## 3. CPU memory requirements

During a switch from plan A to plan B, readers may still be using A's
state and snapshots. The [node](../src/node/scheduler.puck) keeps those
allocations and prepares B separately. It can reuse A's input buffer and
execution environments if they're large enough for B.

Use bytes throughout. Omit A when there is no predecessor. `roundUp(n, k)`
rounds `n` up to a multiple of `k`.

```
cpu need         = resting(A) + resting(B) + running(B)
                   + (running(A) if running(A) < running(B) else running(A) − running(B))
resting(X)       = 2 × arena(X) + ⌈arena(X) / 4096⌉ × 16 + slots(X)
slots(X)         = size of the present region, including headers
running(X)       = envs(X) + 16 × data + max TickInput(X)
envs(X)          = Σ instance blocks (40 + 8 × inputs)
max TickInput(X) = 55 + Σ seats (4 + 14 × max(1, places) + command size)
                   + Σ ports (48 + record size)
                   + Σ data (34)
                   + Σ asks (34 + places × (18 + answer size))
                   + Σ answers (askers × (68 + question size))
```

The second arena is a backup of the [last completed tick](plan.md#a-tick-that-fails).
Each 4 KiB page, including a partial final page, has a 16-byte digest.
The [present region](layout.md#10-present-blocks-and-snapshot-tags) holds
the snapshots that the frame thread reads.

Each [data input](lang.md#data) needs 16 bytes for its address and length
and up to 34 bytes for a route. The maximum [TickInput](input.md#2-tickinput)
size reserves space for one player entry even when a seat’s encoded
place count is zero. An individual tick may omit that entry. The [node](../src/node/plans.puck) and
composer must use the same rule.

For example, if A needs 256 bytes of running storage and B needs 200, the
switch needs 256 bytes in addition to the two resting allocations. Reverse
the sizes and the switch needs 456 bytes, because B can't reuse A's buffer.

## 4. GPU memory requirements and driver checks

One frame needs the previous and current snapshots. Align the second
snapshot to 8 bytes and the pair to 64 bytes. With `P` bytes per snapshot,
two frames in flight per program and two programs, the total is
`4 × roundUp(roundUp(P, 8) + P, 64)` bytes. For example, two 40-byte
snapshots occupy 128 bytes after rounding, so the estimate is 512 bytes.
This excludes slot headers and the swapchain. [Device limits](frame.md#4-the-frame-program)
apply separately.

## 5. Node pools and admission

A [node](lang.md#7-nodes) must declare the `code`, `gpu`, `scratch`,
`staging` and `worlds` pools. It can also declare `saves`.

Reserving a pool sets aside an address range. Committing pages makes
memory in that range available for use. The stub reserves `code` before
mapping the node. The node reserves `worlds`, `scratch` and any `saves`
pool by name and commits the initial scratch pages before `host.seal`
closes reservations.

| Pool | Use during play |
|---|---|
| `code` | Each live binding occupies its mapped extent once. Worlds running the same plan can share a mapping. |
| `worlds` | Arenas, snapshot slots and running storage. |
| `scratch` | Indexes and layouts used during preparation. |
| `saves` | Space for periodic saves. If the pool can't hold a world's arena, that world keeps running and saves only at shutdown. |

The node commits pages before [acknowledging preparation](input.md#6-prepare-switch-and-report).
Pool exhaustion, a commit failure or `host.map` error 101 gives `BUD04`.

The [scheduler](../src/node/scheduler.puck) applies these additional limits.

- Each world has a stack limit of 768 KiB (`BUD07`). On Windows the launch
  thread has a 1 MiB stack, leaving 256 KiB for the launcher and node
  below the tick. Helpers also get 1 MiB.
- The node can't start with more than [4,096 worlds](../src/std/contracts/boots.puck)
  (`NOD10`) or without a worker thread (`NOD11`). If the save thread is
  unavailable, the node saves only at shutdown.
- [Spawn requests](input.md#a-question-that-starts-a-world) wait for
  space. During live play they also wait when existing worlds consume
  more than 75% of elapsed time, based on observed work.
- An offer waits while the world is reserved or `max retiring` generations
  await reclamation. A missed scheduled switch gives `NOD15`.

## 6. Memory outside the pools

The estimate for private memory outside the pools subtracts committed pool
bytes from Windows `PrivateUsage` or Linux `Private_Clean + Private_Dirty`
in `/proc/self/smaps_rollup`.
