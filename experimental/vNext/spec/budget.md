# Budget

A world declares its resource ceilings and the composer proves they hold; a node declares its pools and reserves them
whole at boot before sealing allocation. The reference arithmetic is `bootstrap/Formats/Budget.cs`.

## 1. What a world declares

```puck
budget { cpu 64 KiB, gpu 1 MiB, tick 20 us @ deck, frame 1 ms @ deck, bake 0 }
```

| Item | Counts | Held by |
|---|---|---|
| `cpu` | §3's formula: swap overlap of arenas and present slots, `TickEnv`s, and 1 s of retained inputs | exact at compose (`BUD01`) |
| `gpu` | maximum-extent frame resources (§4) | conservative bound at compose (`BUD02`), driver requirements at prepare (`BUD05`) |
| `tick @ profile` | proved worst-path tick operations × calibrated ns/op | operation count proved (`BUD03`); ns calibrated and reported |
| `frame @ profile` | proved CPU frame recording operations; GPU frame time | operations proved; GPU time measured |
| `bake` | tiles in flight × tile bytes | admitted tile by tile (0 in v1) |

## 2. The plan's budget section

`spec/plan.md` §2's final section, little-endian:

```
u64  cpu declared        u64  cpu need          (§3)
u64  gpu declared        u64  gpu need          (§4)
u64  tick ops            sum of scheduled instances' worst-path operation counts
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

**Tick operations (`tick ops`)** count the longest path of the post-inline image: 1 per result lane (or stored lane for
`store`; `add.carry`/`sub.borrow` and `callptr` count 1 total), 0 for constants, `prove`, `vec`/`extract`/`insert` and
terminators, `1 + max(then, else)` for `if`, `bound × (body + 2)` for `loop`, and `1 + callee` for calls (local body,
or `2^class` for an imported module's export, where `class` is the smallest power-of-two exponent at or above its own
count; 0 extra ops for foreign calls). **Frame operations** count 5 commands per pass (begin, bind, push, draw, end)
plus 1 per pushed word and 1 per barrier. **Stack** sums frame bytes (including return address and `rbp`) along the
deepest call chain, charging 64 KiB for a foreign call or host entry and `2^class` for an imported Puck export. Open:
the composer does not check `BUD03` against `targets` yet.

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

Retained inputs occupy a one-second ring in the world's memory; older inputs live on disk in the store. Exceeding
`cpu declared` is refused at compose (`BUD01`).

## 4. The GPU need and the driver's check

At compose, each resource counts `round((extent bytes) × 5 / 4, 65536)`, summed, plus `2 × uniform buffer bytes`; push
constants count 0, and the window swapchain is outside memory (§6). Exceeding `gpu declared` is `BUD02`. At prepare, the
`gpu` module queries `vkGetDeviceImageMemoryRequirements` and `vkGetDeviceBufferMemoryRequirements` at maximum extents,
sums them with per-memory-type alignment, `bufferImageGranularity` and dedicated-allocation preferences, and refuses the
plan on that device if the total exceeds `gpu declared` (`BUD05`). Open: the composer sets `gpu need` to 0 (`BUD02`
unchecked), and `gpu` allocates per frame resource group without checking `BUD05`.

## 5. Node pools and admission

At startup the stub reserves the `code` pool before mapping the node, the node reserves its remaining pools via
`host.reserve`, commits initial pages and calls `host.seal`, after which `host.reserve` returns 0. Prepare admits a
candidate `B` alongside `A` by charging `worlds` (`cpu need(B)`), `code` (new mapped bindings' extents; `host.map`
status 101 reports `BUD04`), `staging` (products in flight), `gpu` (§4's driver requirements), and `retiring` (deferring
prepare while retiring generations equal `max retiring`), committing pages up front (`BUD04` on shortage). Open: only
`worlds`, `scratch` and `code` are reserved today (`gpu` and `staging` are not).

## 6. Outside memory

Driver, loader and window-system allocations sit outside the pools and are measured as process private bytes
(`PrivateUsage` on Windows; `Private_Clean + Private_Dirty` from `/proc/self/smaps_rollup` on Linux) minus committed
pools (`ours`), logged at boot stages as `memory <stage> private <bytes> ours <bytes> outside <bytes>`. Open: the node
does not log these lines yet.

## Refusals

| Code | Text |
|---|---|
| `BUD01` | `world '{world}' needs {need} of cpu but declares {declared}: {largest terms}; lower a capacity or raise 'budget cpu'` |
| `BUD06` | `the budget section is a world plan's with node pools; recompose the plan` |

Other budget refusal codes (§2, §4, §5): `BUD02` (compose GPU bound), `BUD03` (tick operation target), `BUD04` (node
pool or page commit shortage), `BUD05` (device driver memory requirements).

## Vectors

[Laws](vectors/README.md#budget) check CPU needs, `max TickInput`, swap overlap and `BUD01`; budget bytes appear in
every [plan vector](vectors/README.md#plan).
