# Budget

A world declares resource ceilings. The composer checks the CPU bytes needed across a switch and records
times and stack sizes. The reference arithmetic is `bootstrap/Formats/Budget.cs`.

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

| Item | Counts | Held by |
|---|---|---|
| `cpu` | §3's formula: swap overlap of arenas and present slots, `TickEnv`s, and 1 s of retained inputs | exact at compose (`BUD01`) |
| `gpu` | what a frame program allocates | exact at compose (`BUD02`, §4) |
| `tick @ profile` | tick time target | The composer sums the time (§2). |
| `frame @ profile` | frame time target | The composer counts CPU recording operations. |
| `bake` | tiles in flight × tile bytes | Open: admit tiles in view order. |

## 2. The plan's budget section

`spec/plan.md` §2's final section, little-endian:

```
u64  cpu declared        u64  cpu need          (§3)
u64  gpu declared        u64  gpu need          (§4)
u64  tick time           sum of scheduled instances' worst-path picoseconds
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

**Tick time.** The picoseconds of the longest path through the code that runs, on the Steam Deck: each step by the table in
`bootstrap/Compiler/Products/Cost.cs`, which says how it was measured, for each lane of its result or of what it stores. An `if` costs its test and
its dearer arm, a loop `bound × (body + turn)`, a direct call its values and the local body's time or the imported time below. A foreign
or indirect call costs its values alone. Sums and products saturate at `u64.MAX`. `puckc ask Pond.tick` gives the dearest lines.
It is an estimate, and nothing is refused by it. It takes all memory as near, every branch as foreseen and steps as running side by side.
On the Deck, warm, the steps that a world's ticks run come to 0.9 to 1.4 times what the ticks take (Moon 56 ns, Shoal 58, Court 109,
Stroll 606), and to half of it for Slice (18 ns) and Marks (11), whose few steps wait for each other. A tick after the caches were
emptied takes 0.8 to 1.7 us more, whatever its length; the time does not hold that.
**Frame operations.** Count five commands per pass (begin, bind, push, draw, end).
**Stack.** Add each frame (including return address and saved `rbp`) to its deepest callee. Charge foreign and indirect
calls 64 KiB. For both time and stack, charge an imported Puck function `2^class`, where the interface rounds
the cost or declared ceiling up to a power of two (minimum 1).
Open: check the tick time against the target (`BUD03`), measure other profiles and GPU frame time.

## 3. The CPU need

For plan `B` composed against predecessors `P` (`spec/plan.md` §6):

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

Here `P_X` is the present payload size. A ticks until the switch. If B's ring and environments fit in A's allocation,
B takes it over at the switch. Otherwise both allocations must stand together. The one-second ring holds sealed inputs. The node
can store a separate command recording (§2 of `input.md`). The composer refuses a need above `cpu declared` (`BUD01`).

## 4. The GPU need and the driver's check

A frame program has one buffer of what it shows (`frame.md` §3): a present slot's two halves, rounded up to 64 bytes, for each
of two frames in flight. The program that takes over has one beside it, so the need is four times that, and nothing where
nothing is shown. The composer refuses a need above `gpu declared` (`BUD02`). The swapchain counts as outside memory.
Open: check the driver's requirements by memory type at prepare (`BUD05`).

## 5. Node pools and admission

The stub reserves `code` before mapping the node. Each new binding takes its extent once until reclamation.
The node reserves `worlds` and `scratch` by name, commits initial scratch pages and calls `host.seal`. Later reserves return 0.
Prepare takes arena, slots and running storage from `worlds`, and indexes and layouts from `scratch`. It commits pages
before acknowledging. Lack of space or commit failure gives `BUD04`, as does `host.map` status 101.
The worker reserves a retirement place before acknowledging. At `max retiring` it defers admission until a place
returns on refusal or reclamation. A scheduled switch can miss its deadline while waiting (`NOD15`).
Open: charge products in flight to `staging` and device requirements to `gpu` at prepare.

## 6. Outside memory

Driver, loader and window-system allocations lie outside the pools. Measure private bytes as Windows `PrivateUsage`
or Linux `Private_Clean + Private_Dirty` in `/proc/self/smaps_rollup`. Subtract committed pools (`ours`) for `outside`.
Open: log `memory <stage> private <bytes> ours <bytes> outside <bytes>` after stub start, pool commitment, Vulkan instance, device, swapchain and first pipelines.

## Refusals

| Code | Text |
|---|---|
| `BUD01` | `world '{world}' needs {need} of cpu but declares {declared}: {largest terms}; lower a capacity or raise 'budget cpu'` |
| `BUD02` | `world '{world}' needs {need} of gpu but declares {declared}: four times what it shows, {size} bytes now and a tick before; show less or raise 'budget gpu'` |
| `BUD06` | `the budget section is a world plan's with node pools; recompose the plan` |

## Example of a switch

The slice has one seat with a six-byte command and no ports. Its largest `TickInput` takes 61 bytes,
including the switch hash. At 60 ticks per second, inputs and one 32-byte environment take
`60 × 61 + 32 = 3,692` bytes. With a 4,096-byte arena and 448 bytes of slots, CPU need at start is
8,236 bytes. Switching from another plan of the same sizes reuses the running storage and needs
`2 × (4,096 + 448) + 3,692 = 12,780` bytes.
