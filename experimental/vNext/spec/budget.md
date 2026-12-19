# Budget

A world declares its budget and the composer proves it is held (choice 16); a node declares its pools and reserves them
whole at boot, so after boot there is no allocation path past a budget (driver 9, M3). This file defines what each
budget counts, the plan's budget section, admission at prepare, the GPU check against the driver's real requirements,
and outside memory, measured as M3's second number. The arithmetic is `bootstrap/Formats/Budget.cs`.

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

| Item | Counts | Held by |
|---|---|---|
| `cpu` | §3's formula: both arenas and present slots of a swap, the instances' `TickEnv`s and one second of retained inputs | exact: the language cannot allocate, so every term is a compile-time constant |
| `gpu` | every frame-program resource at its declared maximum extent, by the per-profile bound of §4 | conservative at compose, then the driver's actual requirements at prepare |
| `tick @ profile` | the schedule's proved operation count × the profile's calibrated ns per operation | proved in operations; nanoseconds are a measured calibration, reported, never a proof |
| `frame @ profile` | the frame's CPU recording operations; GPU time | operations proved; GPU time measured and reported |
| `bake` | tiles in flight × declared tile bytes | admitted tile by tile in view order (0 for the slice) |

## 2. The plan's budget section

`spec/plan.md` §2's last section, little-endian:

```
u64  cpu declared        u64  cpu need          (§3)
u64  gpu declared        u64  gpu need          (§4)
u64  tick ops            the schedule's sum of each instance's worst-path operation count
u64  frame ops           the frame's CPU recording operations
u64  stack bytes         the largest proved stack of any entry point (sizes worker stacks)
u64  bake declared
u32  n, targets[n]       {str profile, u64 tick ns, u64 frame ns}: declared time targets, sorted by profile
u32  max worlds          node plans: the most worlds the node admits; world plans 0
u32  max retiring        node plans: the most plan generations retiring at once; world plans 0
u32  n, pools[n]         node plans: {str name, u64 bytes}, sorted by name: code, gpu, scratch, staging, worlds, and any
                         other the node declares; world plans none
```

A node plan declares no `cpu`, `gpu`, `bake` or time target, so those are zero, its needs with them: its memory is its arena
and its pools. Where the entry's state holds the world table (`worlds: [T; N]`), `N` is `max worlds` (`W011`).

**An operation** (`tick ops`) is one lane of one PIR instruction's result on the longest path, or of what a store
writes; a sum with its carry is one. Constants, proved facts, moves between lanes and a region's end are free. An `if` costs 1 and its dearer arm, a
loop its bound times its body and 2, a call 1 and its callee. Counts are of the image's code, where a call the compiler inlined is its body alone. **A frame operation** is one of a pass's five commands
(begin, bind, push, draw, end), one pushed value or one barrier. **The stack** of a function is its frame, with the
return address and `rbp`, and its deepest callee's; a foreign function or host entry is charged 64 KiB. Another module's
export is charged the class its interface states, a power of two at or above its own count. The plan vectors' 40, 60
and 256 are a model's figures, as their image names are.

## 3. The CPU need

For plan `B` composed against predecessors `P` (the plans its migrations come from, `spec/plan.md` §6):

```
cpu need(B) = max over A in P ∪ {none} of (arena(A) + slots(A) + beside(A, B))     the plan being replaced, during the swap
            + arena(B) + slots(B) + running(B)
running(X)  = envs(X) + inputs(X)                                     what a ticking world has beside its arena and slots
beside(A, B) = running(A) where running(A) < running(B)               A ticks until the switch: both sets stand
             = running(A) − running(B) otherwise                      B takes over A's memory at the switch, in place
arena(X)    = X's arena size (a multiple of 4096)
slots(X)    = 64 + 3 × round(64 + round(P_X, 8) + P_X, 64)           the present region (spec/layout.md §10)
envs(B)     = Σ over instance blocks of round(24 + 8 × (reads + writes), 8)    each TickEnv (spec/abi.md §1)
inputs(B)   = rate(B) × max TickInput(B)                              one second of retained inputs
max TickInput(B) = 8 + 1 + 32                                          tick, flags, switch
                 + 2 + 34 × (event ports)                               routes
                 + 2 + Σ seats (4 + command size)
                 + 2 + Σ sampled ports (46 + record size)
                 + 2 + Σ inbound event ports capacity × (46 + max bytes)
                 + 2 + 10 × (outbound event ports)
```

The retained inputs are a ring in the world's own memory, where each tick's `TickInput` is sealed, so nothing that holds one is
sized for a kind of seat. Older inputs go to the store (durable, on disk), never to memory. The slice, with no predecessor: arena 4096, present
region 64 + 3 × 128 = 448, one `TickEnv` of 32, inputs 60 × 61 = 3660: **8236 bytes**, against 64 KiB declared. After an
edit (a predecessor of the same shape) the need is 12780. The composer refuses a plan whose need exceeds its declaration
(`BUD01`), naming the largest terms.

## 4. The GPU need and the driver's check

At compose, each resource's bound is its maximum extent's bytes (width × height × texel size, or a buffer's bytes) × 5/4,
rounded up to 64 KiB, summed; plus `frames in flight (2) × uniform buffer bytes`. Push constants travel in the command buffer and count nothing. The slice has no resources: need 0
(the swapchain is the window system's, measured as outside memory, §6). A plan over its declaration is refused
(`BUD02`). Open: the composer sets `gpu need` to 0 and does not check `BUD02` or `BUD03` yet.

At prepare, on each device, the `gpu` module asks the driver for each resource's real requirements at its maximum extent
(`vkGetDeviceImageMemoryRequirements` and `vkGetDeviceBufferMemoryRequirements`, Vulkan 1.3 core, so nothing is
created), sums them with each memory type's alignment and `bufferImageGranularity` between linear and optimal
resources, and refuses the plan on that device if the sum exceeds the plan's declared `gpu` (`BUD05`; the attack on C 5
measured a 511 × 513 attachment at 1,310,720 bytes on the 4070 against 1,048,572 bytes of payload). A resource whose
driver prefers a dedicated allocation is counted at its full size.

## 5. Node pools and admission

The node plan declares its pools (§2), and the node finds each by its name. At start, the stub reserves each whole (`host.reserve`), the node commits what it
needs, then calls `host.seal`: from then on `reserve` returns 0, the language has no allocation primitive, and every
admission sub-allocates from a pool or is refused. There is no other path to `VirtualAlloc`, `mmap` or
`vkAllocateMemory`. Open: only `worlds`, `scratch` and `code` are reserved today (`gpu` and `staging` are not); the slice's `gpu` allocates per frame resource group
and checks no `BUD05`.

**Admission at prepare** (`spec/input.md` §6), before a node acknowledges ready, reserves together, or refuses with the
pool's name and numbers:

| Pool | Charged |
|---|---|
| `worlds` | `cpu need(B)`; with A still resident, the two arenas and slot sets fit together by construction of §3 |
| `code` | the extent of each new mapped binding (`spec/image.md` §3); bindings shared with A are not charged twice |
| `staging` | fetched products in flight |
| `gpu` | the driver's real requirements of §4, sub-allocated from the node's per-memory-type allocations |
| retiring | a new generation is admitted only while fewer than `max retiring` are retiring; otherwise prepare is deferred, not refused, until one retires |

Pages are committed at prepare (Windows commit charge; on Linux every page touched), so a shortage refuses the update
then, never mid-run (`BUD04`).

The `code` pool is the **image pool**: the stub reserves it whole before it maps the node plan, takes every mapped
binding's extent from it and returns the pages when a retired plan is reclaimed (`spec/image.md` §5 and §7), so the node
never reserves it itself. A map whose extents do not fit gives 101 (`spec/abi.md` §5), which the node reports as `BUD04`:
the budget is too small, or a retired plan has not been reclaimed yet.

## 6. Outside memory

What the driver, the Vulkan loader and the window system allocate is outside the proof. Each node measures it at boot and
reports it beside the proved bound, as M3's second number: the process's private bytes (Windows `PrivateUsage`, Linux
`Private_Clean + Private_Dirty` of `/proc/self/smaps_rollup`, which leaves out shared file mappings that
`RssFile` would count) after the stub starts, after the pools are committed, after the Vulkan
instance, after the device, after the swapchain, and after the first plan's pipelines, each logged as

```
memory <stage> private <bytes> ours <bytes> outside <bytes>
```

Open: the node does not log these staged memory lines yet.

where `ours` is the sum of committed pools and `outside = private - ours`. The attack on X 8 measured 6.85 → 89.03 MiB
of private bytes on the 4070 through device creation and one pipeline: that is the size of the number this reports.

## Refusals

| Code | Text |
|---|---|
| `BUD01` | `world '{world}' needs {need} of cpu but declares {declared}: {largest terms}; lower a capacity or raise 'budget cpu'` |
| `BUD02` | `world '{world}' needs {need} of gpu at its maximum extents but declares {declared}: {largest}; lower an extent or raise 'budget gpu'` |
| `BUD03` | `world '{world}''s tick needs {ops} operations, {ns} ns at {ns per op} ns/op on {profile}, over its {target} ns target; simplify the tick or raise the target` |
| `BUD04` | `node pool '{pool}' has {free} of {size} bytes free and the update needs {need}; retire a plan or raise the node's pool at the next start` |
| `BUD05` | `on {device}, the driver needs {actual} bytes for the plan's resources at their maximum extents, over the declared {declared}; raise 'budget gpu' or lower an extent` |
| `BUD06` | `the budget section is a world plan's with node pools; recompose the plan` |

## Vectors

[Laws](vectors/README.md#budget) alone: the CPU need and the largest `TickInput` of the slice's plans, first and after an edit, what stands during a swap between
plans whose inputs differ in size, and `BUD01`. The budget section's bytes are in every [plan vector](vectors/README.md#plan), its needs among their values.
