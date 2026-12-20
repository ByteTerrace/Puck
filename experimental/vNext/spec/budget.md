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
| `bake` | tiles in flight × tile bytes | declared ceiling |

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

**Tick time.** Run the tick's machine code through a [model of the Deck's
Zen 2](../bootstrap/Compiler/X64/Zen2.cs) in whole cycles of 2/7 ns. Where ways
meet, the later goes on. A compare whose sides are known takes its one way. A loop
[runs](../bootstrap/Compiler/Products/Cost.cs) until its turns take alike, then its
count is multiplied: the length its caller gave, or its bound. Calls run through,
into other modules as the plan binds them. Foreign and indirect calls charge only
the call. Saturate at `u64.MAX`. The model assumes memory in the first cache and
jumps guessed right. It cannot refuse a plan.

`puckc prices` says it for each function that std exports and each world's tick. [The board](prices.txt) has
the nanoseconds of the last landing, and the command names what became dearer since. A view's length is its
caller's, so such a function has a price for the call and one for each element. Whoever lands a change writes
the board anew with `--keep`, so branches never meet in it.

**Frame operations.** Count five commands per pass (begin, bind, push, draw, end).
**Stack.** Add each frame (including return address and saved `rbp`) to its deepest callee, into
other modules as the plan binds them. Charge foreign and indirect calls 8 MiB, what Linux gives a thread, since a driver
may compile a pipeline there. A thread's stack is reserved, and is memory only as far as it was used.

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
