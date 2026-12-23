# Budget

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

The [composer](../src/compiler/composer.puck) refuses a world that exceeds
`cpu` (`BUD01`) or `gpu` (`BUD02`). It records `bake`, tick and frame targets
without enforcing them. The [plan](plan.md#2-the-plans-bytes) stores no tick estimate.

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

[Blueprints](../src/std/blueprints.puck) writes these fields in order.
[Plan.cs](../bootstrap/Formats/Plan.cs) reads the section. The [stub](../src/stub/plan.puck)
skips to the pools, so even a node writes the unused fields.
Node plans zero the world budgets, needs and target count. If the entry state
has a `worlds` array, its length must match `max worlds` (`W011`).
World plans have no node limits or pools (`BUD06`).

### Reading an estimate

[Longest tick](../bootstrap/Compiler/Products/Compose.cs) adds the ticks of all
instances and one call per possible asker for each answer. A deferred answer
adds one more call. [Stack depth](../bootstrap/Compiler/X64/Linker.cs) follows
the deepest call chain, including saved registers and return addresses.
The composer allows 8 MiB for an unresolved system call. Frame recording
counts five operations per pass.

[Cost](../bootstrap/Compiler/Products/Cost.cs) models the emitted instructions
with L1 hits and averages over dispatch alignments. Longest uses full quotient
widths and includes rare paths. Usual uses branch and loop estimates.
A data-dependent loop pays for one missed prediction at exit. For unresolved
data branches the default miss rate is 30%. The [Zen 2 model](../bootstrap/Compiler/X64/Zen2.cs)
uses 3.5 GHz and 23 cycles per miss. The [Zen 4 model](../bootstrap/Compiler/X64/Zen4.cs)
uses 4.8 GHz and 19 cycles. The four-core estimate includes a 10 µs wake cost.

The model cannot see that a loop writes the same place again and again, because
that depends on the data. Each turn then waits for the store of the turn before.
On Steam Deck, a loop that counts into a table took 7.0 cycles a turn where
every turn met the same entry, and 2.1 where turns met four entries or more. The
model says 2.5 for both.
[loops.txt](loops.txt) has this loop and a hundred more, each with what it took on
Steam Deck and what the model says.

The usual tick of a world is played alone. It leaves out the questions that
other worlds ask it, and what it does with their answers. The longest tick
counts the calls that answer.

For an unknown loop length, [CallTime](../bootstrap/Compiler/Products/CallTime.cs)
compares 100, 200 and 300 iterations. `each` gives the slope per element.
`at 100 each` describes nested loops without a constant slope.
`no limit known` gives no duration. Foreign calls include only call overhead.

A [workload](lang.md#what-a-function-usually-gets) supplies branch shares, loop
counts and quotient widths. The [estimator](../bootstrap/Compiler/Products/Usual.cs)
needs 1,000 accepted calls in at most 2,000 seeded draws.
The usual world estimate uses [600 ticks](../bootstrap/Compiler/Products/CallRecords.cs)
in isolation. A recorded call count includes both frequent argument tuples
and a weighted sample of the rest. A view's contents can change the path,
so the record includes sortedness and bit distribution. Zero-filled buffers
would distort the cost of sorting.

## 3. The CPU need

At a switch from A to B, the old state and its snapshots must survive until
readers release them. The [node](../src/node/scheduler.puck) can reuse A's
input and environment storage only if B fits. With no predecessor, omit A.
`roundUp(n, k)` rounds n up to a multiple of k.

```
cpu need         = resting(A) + resting(B) + running(B)
                   + (running(A) if running(A) < running(B) else running(A) − running(B))
resting(X)       = 2 × arena(X) + ⌈arena(X) / 4096⌉ × 16 + slots(X)
slots(X)         = 64 + 3 × roundUp(64 + roundUp(P_X, 8) + P_X, 64)
running(X)       = envs(X) + max TickInput(X)
envs(X)          = Σ instance blocks (40 + 8 × inputs)
max TickInput(X) = 55 + Σ seats (4 + 14 × max(1, places) + command size)
                   + Σ ports (48 + record size)
                   + Σ asks (34 + places × (18 + answer size))
                   + Σ answers (askers × (68 + question size))
```

The second arena holds the [last good tick](plan.md#a-tick-that-fails) with
a 16-byte digest per page. `P_X` is the [present payload](../src/std/presentslots.puck).
In [TickInput](input.md), a seat with zero encoded places still has one player
record. The [node reader](../src/node/plans.puck) and composer must agree
on that size even for a seat without a connected device.

## 4. The GPU need and the driver's check

Two frames in flight for each of two programs require
`4 × roundUp(roundUp(P, 8) + P, 64)` bytes. This excludes slot headers
and the swapchain. [Device limits](frame.md#2-the-gpu-subset) apply separately.

## 5. Node pools and admission

The stub reserves `code` before mapping the node. Each live binding takes its
extent once. The node reserves `worlds`, `scratch` and `saves` by name and
commits the initial scratch pages before `host.seal` closes reservations.
Preparation takes arenas, slots and running storage from `worlds`, and indexes
and layouts from `scratch`. It commits pages before acknowledging.
Exhaustion, commit failure and `host.map` error 101 give `BUD04`.
Worlds on the same plan can share a mapping. If the `saves` pool cannot hold
a world's arena, that world plays on but saves only at shutdown.

The [scheduler](../src/node/scheduler.puck) allows 768 KiB of stack per world
(`BUD07`). The table holds [4,096 worlds](../src/std/boots.puck).
On Windows the launch thread has 1 MiB of stack, so the limit leaves
256 KiB for the launcher and node below the tick. Helpers also get 1 MiB.
[Spawn requests](input.md#a-question-that-starts-a-world) wait for space.
In live play they also wait when existing worlds take over 75% of elapsed
time. The scheduler uses observed work for this decision.
Offers wait while the world is reserved or `max retiring` generations await
reclamation. A missed scheduled switch gives `NOD15`.

## 6. Outside memory

The estimate for private memory outside the pools subtracts committed pool
bytes from Windows `PrivateUsage` or Linux `Private_Clean + Private_Dirty`
in `/proc/self/smaps_rollup`.
